using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Trash;
using CloudSharp.Core.UseCases.Trash.Listings;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Trash.Listings;

[TestFixture]
public class ListTrashUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldReturnRootPageWithCurrentAncestryAndRetentionDate()
    {
        // Arrange
        var mount = ReadContext(SpaceStatus.Archived, MountStatus.Archived);
        var top = new FolderAncestor(10, PublicId(10), "Current top", ContentLifecycleStatus.Active);
        var parent = new FolderAncestor(11, PublicId(11), "Renamed parent", ContentLifecycleStatus.Trashed);
        var folder = new TrashRootReadSnapshot(
            new TrashTarget(ContentEntryType.Folder, PublicId(101)), "Archive", null, null, null, Now.AddDays(-5));
        var file = new TrashRootReadSnapshot(
            new TrashTarget(ContentEntryType.File, PublicId(102)), "Report.pdf", parent.Id, parent.PublicId, 2048,
            Now.AddDays(-3));
        var ports = new ReadPorts { Page = new([folder, file], "next-position") };
        ports.Ancestors.Add(parent.Id, [parent, top]);
        var retention = TimeSpan.FromDays(45);
        var useCase = new ListTrashUseCase(ports, ports, retention);
        var query = new ListTrashQuery(mount, "previous-position", 2, ContentEntryTypeFilter.All, TrashListSort.Size,
            Descending: false);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.NextCursor, Is.EqualTo("next-position"));
        Assert.That(result.Value.Items.Select(item => item.TargetPublicId),
            Is.EqualTo(new[] { folder.Target.PublicId, file.Target.PublicId }));

        var folderItem = result.Value.Items[0];
        Assert.That(folderItem.TargetType, Is.EqualTo(ContentEntryType.Folder));
        Assert.That(folderItem.SizeBytes, Is.Null);
        Assert.That(folderItem.OriginalParentFolderPublicId, Is.Null);
        Assert.That(folderItem.Ancestors, Is.Empty);

        var fileItem = result.Value.Items[1];
        Assert.That(fileItem.Name, Is.EqualTo(file.Name));
        Assert.That(fileItem.TargetType, Is.EqualTo(ContentEntryType.File));
        Assert.That(fileItem.OriginalParentFolderPublicId, Is.EqualTo(parent.PublicId));
        Assert.That(fileItem.SizeBytes, Is.EqualTo(file.SizeBytes));
        Assert.That(fileItem.LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Trashed));
        Assert.That(fileItem.TrashedAt, Is.EqualTo(file.TrashedAt));
        Assert.That(fileItem.PurgeEligibleAt, Is.EqualTo(file.TrashedAt + retention));
        Assert.That(fileItem.Ancestors, Is.EqualTo(new[]
        {
            new ContentAncestorDto(top.PublicId, top.Name),
            new ContentAncestorDto(parent.PublicId, parent.Name),
        }));
        Assert.That(ports.Reads.Single(), Is.EqualTo(
            (SpaceId, mount.MountId, query.Cursor, query.Limit, query.Type, query.Sort, query.Descending)));
        Assert.That(ports.AncestryReads.Single().SpaceId, Is.EqualTo(SpaceId));
        Assert.That(ports.AncestryReads.Single().ParentIds, Is.EqualTo(new[] { parent.Id }));
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnDefaultEmptyPageWithoutAncestryLookup()
    {
        // Arrange
        var ports = new ReadPorts();
        var mount = ReadContext();
        var useCase = new ListTrashUseCase(ports, ports, TrashTestData.RetentionPeriod);

        // Act
        var result = await useCase.ExecuteAsync(new ListTrashQuery(mount));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Items, Is.Empty);
        Assert.That(result.Value.NextCursor, Is.Null);
        Assert.That(ports.Reads.Single(), Is.EqualTo(
            (SpaceId, mount.MountId, (string?)null, 50, ContentEntryTypeFilter.All, TrashListSort.TrashedAt, true)));
        Assert.That(ports.AncestryReads, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagatePageReadFailure()
    {
        // Arrange
        var ports = new ReadPorts { Failure = CommonError.DependencyUnavailable() };
        var useCase = new ListTrashUseCase(ports, ports, TrashTestData.RetentionPeriod);

        // Act
        var result = await useCase.ExecuteAsync(new ListTrashQuery(ReadContext()));

        // Assert
        AssertError(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(ports.AncestryReads, Is.Empty);
    }

    [TestCase(0)]
    [TestCase(101)]
    public async Task ExecuteAsync_ShouldRejectInvalidListFieldsWithoutReads(int limit)
    {
        // Arrange
        var ports = new ReadPorts();
        var useCase = new ListTrashUseCase(ports, ports, TrashTestData.RetentionPeriod);
        var query = new ListTrashQuery(ReadContext(), " ", limit, (ContentEntryTypeFilter)0, (TrashListSort)0);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        AssertValidationError(result, ErrorCodes.Content.ListLimitInvalid, nameof(query.Limit));
        AssertValidationError(result, ErrorCodes.Common.CursorInvalid, nameof(query.Cursor));
        AssertValidationError(result, ErrorCodes.Content.ListTypeInvalid, nameof(query.Type));
        AssertValidationError(result, ErrorCodes.Content.ListSortInvalid, nameof(query.Sort));
        Assert.That(ports.Reads, Is.Empty);
        Assert.That(ports.AncestryReads, Is.Empty);
    }

    private sealed class ReadPorts : ITrashListReader, IFolderAncestryBatchReader
    {
        public TrashListReadPage Page { get; init; } = new([], null);
        public IError? Failure { get; init; }
        public Dictionary<long, IReadOnlyList<FolderAncestor>> Ancestors { get; } = [];
        public List<(long SpaceId, long MountId, string? Cursor, int Limit, ContentEntryTypeFilter Type,
            TrashListSort Sort, bool Descending)> Reads { get; } = [];
        public List<(long SpaceId, IReadOnlyCollection<long> ParentIds)> AncestryReads { get; } = [];

        public Task<Result<TrashListReadPage>> ReadPageAsync(
            long spaceId, long mountId, string? cursor, int limit, ContentEntryTypeFilter type, TrashListSort sort,
            bool descending, CancellationToken cancellationToken = default)
        {
            Reads.Add((spaceId, mountId, cursor, limit, type, sort, descending));
            return Task.FromResult(Failure is { } failure
                ? Result.Fail<TrashListReadPage>(failure)
                : Result.Ok(Page));
        }

        public Task<Result<IReadOnlyDictionary<long, IReadOnlyList<FolderAncestor>>>> ReadAsync(
            long spaceId, IReadOnlyCollection<long> folderIds, CancellationToken cancellationToken = default)
        {
            AncestryReads.Add((spaceId, folderIds.ToArray()));
            return Task.FromResult(Result.Ok<IReadOnlyDictionary<long, IReadOnlyList<FolderAncestor>>>(Ancestors));
        }
    }
}
