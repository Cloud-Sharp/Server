using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases.Contents.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Contents.Searches;

internal sealed class ContentSearchPageReader(
    IContentSearchReader searchReader,
    IFolderAncestryBatchReader ancestryReader,
    IFileAnnotationReader annotationReader,
    IMalwareScanPolicyReader scanPolicyReader)
{
    internal async Task<Result<ContentSearchPageDto>> ReadAsync(
        long spaceId,
        IReadOnlyDictionary<long, Guid> mountPublicIds,
        ContentSearchCriteria criteria,
        string? cursor,
        int limit,
        CancellationToken cancellationToken)
    {
        var pageResult = await searchReader.ReadAsync(
            spaceId, mountPublicIds.Keys.ToArray(), criteria.ToReadCriteria(), cursor, limit, cancellationToken);
        if (pageResult.IsFailed)
        {
            return Result.Fail<ContentSearchPageDto>(pageResult.Errors);
        }

        var page = pageResult.Value;
        if (page.Items.Any(item => !mountPublicIds.ContainsKey(item.MountId)))
        {
            throw new InvalidOperationException("Content search reader returned an item outside the authorized mounts.");
        }

        var ancestorsResult = await ReadAncestorsAsync(spaceId, page.Items, cancellationToken);
        if (ancestorsResult.IsFailed)
        {
            return Result.Fail<ContentSearchPageDto>(ancestorsResult.Errors);
        }

        var entriesResult = await ContentEntryProjector.ProjectAsync(
            page.Items, annotationReader, scanPolicyReader, cancellationToken);
        if (entriesResult.IsFailed)
        {
            return Result.Fail<ContentSearchPageDto>(entriesResult.Errors);
        }

        var hits = new ContentSearchHitDto[page.Items.Count];
        for (var index = 0; index < page.Items.Count; index++)
        {
            var snapshot = page.Items[index];
            IReadOnlyList<ContentAncestorDto> ancestors = snapshot.ParentFolderId is { } parentId
                ? ancestorsResult.Value[parentId]
                : [];
            if (ancestors.LastOrDefault()?.FolderPublicId != snapshot.ParentFolderPublicId)
            {
                return Result.Fail<ContentSearchPageDto>(CommonError.ResourceNotFound());
            }

            hits[index] = new ContentSearchHitDto(mountPublicIds[snapshot.MountId], ancestors, entriesResult.Value[index]);
        }

        return Result.Ok(new ContentSearchPageDto(hits, page.NextCursor));
    }

    private async Task<Result<Dictionary<long, IReadOnlyList<ContentAncestorDto>>>> ReadAncestorsAsync(
        long spaceId,
        IReadOnlyList<ContentEntryReadSnapshot> items,
        CancellationToken cancellationToken)
    {
        var parentIds = items
            .Where(item => item.ParentFolderId.HasValue)
            .Select(item => item.ParentFolderId.GetValueOrDefault())
            .Distinct()
            .ToArray();
        var ancestors = new Dictionary<long, IReadOnlyList<ContentAncestorDto>>(parentIds.Length);
        if (parentIds.Length == 0)
        {
            return Result.Ok(ancestors);
        }

        var chainsResult = await ancestryReader.ReadAsync(spaceId, parentIds, cancellationToken);
        if (chainsResult.IsFailed)
        {
            return Result.Fail<Dictionary<long, IReadOnlyList<ContentAncestorDto>>>(chainsResult.Errors);
        }

        foreach (var parentId in parentIds)
        {
            if (!chainsResult.Value.TryGetValue(parentId, out var chain) || chain.Count == 0 || chain[0].Id != parentId)
            {
                return Result.Fail<Dictionary<long, IReadOnlyList<ContentAncestorDto>>>(CommonError.ResourceNotFound());
            }

            ancestors.Add(parentId, ContentUseCaseSupport.ToAncestors(chain));
        }

        return Result.Ok(ancestors);
    }
}
