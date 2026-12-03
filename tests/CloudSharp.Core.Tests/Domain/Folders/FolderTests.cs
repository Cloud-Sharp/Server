using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Folders;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Domain.Folders;

public sealed class FolderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);

    [Test]
    public void Restore_ShouldActivateAtMountRootAndClearTrashState()
    {
        var folder = Folder.Create(1, 2, 3, 4, "Reports", Now).Value;
        Assert.That(folder.BeginTrash(5, Now.AddMinutes(1)).IsSuccess, Is.True);
        Assert.That(folder.MarkTrashed(Now.AddMinutes(2)).IsSuccess, Is.True);

        var restoredAt = Now.AddMinutes(3);
        var result = folder.Restore(null, "  Annual Reports  ", restoredAt);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(folder.Status, Is.EqualTo(ContentLifecycleStatus.Active));
        Assert.That(folder.ParentFolderId, Is.Null);
        Assert.That(folder.Name, Is.EqualTo("Annual Reports"));
        Assert.That(folder.NormalizedName, Is.EqualTo("ANNUAL REPORTS"));
        Assert.That(folder.TrashOperationId, Is.Null);
        Assert.That(folder.TrashedAt, Is.Null);
        Assert.That(folder.UpdatedAt, Is.EqualTo(restoredAt));
        Assert.That(folder.Version, Is.EqualTo(4));
    }

    [TestCase("..")]
    [TestCase("nested/name")]
    public void Restore_ShouldPreserveTrashedFolderOnInvalidName(string name)
    {
        var folder = Folder.Create(1, 2, 3, 4, "Reports", Now).Value;
        Assert.That(folder.BeginTrash(5, Now).IsSuccess, Is.True);
        Assert.That(folder.MarkTrashed(Now).IsSuccess, Is.True);

        var result = folder.Restore(null, name, Now.AddMinutes(1));

        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Content.NameInvalid));
        Assert.That(folder.Status, Is.EqualTo(ContentLifecycleStatus.Trashed));
        Assert.That(folder.ParentFolderId, Is.EqualTo(3));
        Assert.That(folder.TrashOperationId, Is.EqualTo(5));
        Assert.That(folder.Version, Is.EqualTo(3));
    }

    [Test]
    public void BeginRestore_ShouldReserveDestinationAndKeepTrashState()
    {
        // Arrange
        var folder = Folder.Create(1, 2, 3, 4, "Reports", Now).Value;
        var trashedAt = Now.AddMinutes(2);
        Assert.That(folder.BeginTrash(5, Now.AddMinutes(1)).IsSuccess, Is.True);
        Assert.That(folder.MarkTrashed(trashedAt).IsSuccess, Is.True);
        var restoringAt = Now.AddMinutes(3);

        // Act
        var result = folder.BeginRestore(null, " Annual Reports ", restoringAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(folder.Status, Is.EqualTo(ContentLifecycleStatus.Restoring));
        Assert.That(folder.ParentFolderId, Is.Null);
        Assert.That(folder.Name, Is.EqualTo("Annual Reports"));
        Assert.That(folder.NormalizedName, Is.EqualTo("ANNUAL REPORTS"));
        Assert.That(folder.TrashOperationId, Is.EqualTo(5));
        Assert.That(folder.TrashedAt, Is.EqualTo(trashedAt));
        Assert.That(folder.Version, Is.EqualTo(4));
        Assert.That(folder.UpdatedAt, Is.EqualTo(restoringAt));
    }

    [Test]
    public void BeginRestore_ShouldRejectSelfParentWithoutChangingTrashState()
    {
        // Arrange
        var folder = Folder.Reconstitute(
            3, Guid.CreateVersion7(Now), 1, 2, null, 4, "Reports", "REPORTS",
            ContentLifecycleStatus.Trashed, 5, 7, Now, Now.AddMinutes(1), Now.AddMinutes(1), null);

        // Act
        var result = folder.BeginRestore(folder.Id, "New name", Now.AddMinutes(2));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single().Metadata[CloudSharpError.ErrorCodeMetadataKey], Is.EqualTo(ErrorCodes.Folder.Cycle));
        Assert.That(folder.Status, Is.EqualTo(ContentLifecycleStatus.Trashed));
        Assert.That(folder.ParentFolderId, Is.Null);
        Assert.That(folder.Name, Is.EqualTo("Reports"));
        Assert.That(folder.Version, Is.EqualTo(7));
    }

    [Test]
    public void BeginRestore_ShouldKeepOmittedNameExactlyAsStored()
    {
        // Arrange
        var folder = Folder.Reconstitute(
            3, Guid.CreateVersion7(Now), 1, 2, null, 4, " Reports ", " REPORTS ",
            ContentLifecycleStatus.Trashed, 5, 7, Now, Now.AddMinutes(1), Now.AddMinutes(1), null);

        // Act
        var result = folder.BeginRestore(8, name: null, Now.AddMinutes(2));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(folder.ParentFolderId, Is.EqualTo(8));
        Assert.That(folder.Name, Is.EqualTo(" Reports "));
        Assert.That(folder.NormalizedName, Is.EqualTo(" REPORTS "));
    }

    [Test]
    public void MoveTo_ShouldRejectSelfParent()
    {
        var folder = Folder.Reconstitute(
            3, Guid.CreateVersion7(Now), 1, 2, null, 4, "Reports", "REPORTS",
            ContentLifecycleStatus.Active, null, 7, Now, Now, null, null);

        var result = folder.MoveTo(folder.Id, Now.AddMinutes(1));

        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Folder.Cycle));
        Assert.That(folder.ParentFolderId, Is.Null);
        Assert.That(folder.Version, Is.EqualTo(7));
    }

    [Test]
    public void UpdateNameAndParent_ShouldPreserveStateForInvalidParent()
    {
        var folder = Folder.Reconstitute(
            3, Guid.CreateVersion7(Now), 1, 2, 5, 4, "Reports", "REPORTS",
            ContentLifecycleStatus.Active, null, 7, Now, Now.AddMinutes(1), null, null);

        var result = folder.UpdateNameAndParent("Renamed", 0, Now.AddMinutes(2));

        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Content.InvalidReference));
        Assert.Multiple(() =>
        {
            Assert.That(folder.Name, Is.EqualTo("Reports"));
            Assert.That(folder.ParentFolderId, Is.EqualTo(5));
            Assert.That(folder.Version, Is.EqualTo(7));
            Assert.That(folder.UpdatedAt, Is.EqualTo(Now.AddMinutes(1)));
        });
    }

    [Test]
    public void UpdateNameAndParent_ShouldPreserveStateForInvalidTimestamp()
    {
        var folder = Folder.Reconstitute(
            3, Guid.CreateVersion7(Now), 1, 2, 5, 4, "Reports", "REPORTS",
            ContentLifecycleStatus.Active, null, 7, Now, Now.AddMinutes(1), null, null);

        var result = folder.UpdateNameAndParent("Renamed", 6, Now);

        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Content.InvalidState));
        Assert.Multiple(() =>
        {
            Assert.That(folder.Name, Is.EqualTo("Reports"));
            Assert.That(folder.ParentFolderId, Is.EqualTo(5));
            Assert.That(folder.Version, Is.EqualTo(7));
            Assert.That(folder.UpdatedAt, Is.EqualTo(Now.AddMinutes(1)));
        });
    }
}
