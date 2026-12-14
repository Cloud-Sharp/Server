using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Files;

internal static class AdminFileUseCaseSupport
{
    internal static Result<AdminFileReadSnapshot> RequireVisible(
        AdminFileReadSnapshot? snapshot,
        Guid filePublicId)
    {
        if (snapshot is null
            || snapshot.File.PublicId != filePublicId
            || snapshot.File.LifecycleStatus is ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged)
        {
            return Result.Fail<AdminFileReadSnapshot>(CommonError.ResourceNotFound());
        }

        return Result.Ok(snapshot);
    }

    internal static async Task<Result<AdminFileResultDto>> ReadResultAsync(
        AdminFileReadSnapshot snapshot,
        IFolderAncestryReader ancestryReader,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader,
        CancellationToken cancellationToken)
    {
        var file = snapshot.File;
        IReadOnlyList<ContentAncestorDto> ancestors = [];
        if (file.ParentFolderId is { } parentFolderId)
        {
            var ancestryResult = await ancestryReader.ReadAsync(
                file.MountId,
                parentFolderId,
                cancellationToken);
            if (ancestryResult.IsFailed)
            {
                return Result.Fail<AdminFileResultDto>(ancestryResult.Errors);
            }

            var chain = ancestryResult.Value;
            if (chain.Count == 0 || chain[0].Id != parentFolderId)
            {
                return Result.Fail<AdminFileResultDto>(CommonError.ResourceNotFound());
            }

            ancestors = ContentUseCaseSupport.ToAncestors(chain);
        }

        var fileResult = await FileUseCaseSupport.ReadFileDtoAsync(
            file,
            snapshot.SpacePublicId,
            snapshot.MountPublicId,
            snapshot.ParentFolderPublicId,
            ancestors,
            annotationReader,
            scanPolicyReader,
            cancellationToken);
        return fileResult.IsFailed
            ? Result.Fail<AdminFileResultDto>(fileResult.Errors)
            : Result.Ok(new AdminFileResultDto(fileResult.Value, file.MalwareReleasedAt, file.Version));
    }
}
