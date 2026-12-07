using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Mounts;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Mounts;
using FluentResults;

namespace CloudSharp.Core.UseCases.Contents.Searches;

public sealed class SearchSpaceContentUseCase : IUseCase<SearchSpaceContentQuery, ContentSearchPageDto>
{
    private const int MountBatchSize = 100;

    private ISpaceAuthorizationReader? AuthorizationReader { get; }
    private IMountListCandidateReader? CandidateReader { get; }
    private ContentSearchPageReader? PageReader { get; }

    public SearchSpaceContentUseCase() { }

    public SearchSpaceContentUseCase(
        ISpaceAuthorizationReader authorizationReader,
        IMountListCandidateReader candidateReader,
        IContentSearchReader searchReader,
        IFolderAncestryBatchReader ancestryReader,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader)
    {
        AuthorizationReader = authorizationReader;
        CandidateReader = candidateReader;
        PageReader = new ContentSearchPageReader(searchReader, ancestryReader, annotationReader, scanPolicyReader);
    }

    public async Task<Result<ContentSearchPageDto>> ExecuteAsync(
        SearchSpaceContentQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = await new SearchSpaceContentQueryValidator().ValidateAsync(query, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ContentSearchPageDto>();
        }

        if (AuthorizationReader is null || CandidateReader is null || PageReader is null)
        {
            return Result.Fail<ContentSearchPageDto>(CommonError.DependencyUnavailable());
        }

        var context = query.Space;
        var snapshotResult = await MountWorkflowReads.ReadSpaceAsync(AuthorizationReader, context, cancellationToken);
        if (snapshotResult.IsFailed)
        {
            return Result.Fail<ContentSearchPageDto>(snapshotResult.Errors);
        }

        var snapshot = snapshotResult.Value;
        if (!MountPermissionPolicy.HasSpaceAccess(snapshot.Space, context.UserId, snapshot.Membership))
        {
            return Result.Fail<ContentSearchPageDto>(SpaceAuthorizationError.AccessDenied());
        }

        if (snapshot.Space.Status is not (SpaceStatus.Active or SpaceStatus.Archived))
        {
            return Result.Fail<ContentSearchPageDto>(SpaceAuthorizationError.StateNotAllowed(snapshot.Space.Status));
        }

        var mountsResult = await ReadReadableMountsAsync(CandidateReader, snapshot, context.UserId, cancellationToken);
        if (mountsResult.IsFailed)
        {
            return Result.Fail<ContentSearchPageDto>(mountsResult.Errors);
        }

        if (mountsResult.Value.Count == 0)
        {
            return Result.Ok(new ContentSearchPageDto([], null));
        }

        return await PageReader.ReadAsync(
            context.SpaceId, mountsResult.Value, query.Criteria, query.Cursor, query.Limit, cancellationToken);
    }

    private static async Task<Result<Dictionary<long, Guid>>> ReadReadableMountsAsync(
        IMountListCandidateReader candidateReader,
        SpaceAuthorizationSnapshot snapshot,
        long userId,
        CancellationToken cancellationToken)
    {
        var readableMounts = new Dictionary<long, Guid>();
        var traversedCursors = new HashSet<string>(StringComparer.Ordinal);
        string? mountCursor = null;
        while (true)
        {
            var pageResult = await candidateReader.ReadAsync(
                snapshot.Space.Id, mountCursor, MountBatchSize, sort: null, descending: true, cancellationToken);
            if (pageResult.IsFailed)
            {
                return Result.Fail<Dictionary<long, Guid>>(pageResult.Errors);
            }

            var page = pageResult.Value;
            foreach (var candidate in page.Candidates)
            {
                var mount = candidate.Mount;
                if (MountPermissionPolicy.Evaluate(snapshot, userId, mount).Permissions.Contains(SpacePermission.FilesRead))
                {
                    readableMounts.TryAdd(mount.Id, mount.PublicId);
                }
            }

            if (!page.HasMore)
            {
                return Result.Ok(readableMounts);
            }

            mountCursor = page.Candidates.LastOrDefault()?.CursorAfter;
            if (string.IsNullOrWhiteSpace(mountCursor) || !traversedCursors.Add(mountCursor))
            {
                throw new InvalidOperationException("Mount list candidate reader did not advance the cursor.");
            }
        }
    }
}
