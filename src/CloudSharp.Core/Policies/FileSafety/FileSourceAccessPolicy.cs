using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using FluentResults;

namespace CloudSharp.Core.Policies.FileSafety;

/// <summary>FL-03. 호출자가 식별자와 소속을 대조한 파일의 상태와 용도별 원문 접근을 판정한다.</summary>
internal static class FileSourceAccessPolicy
{
    /// <summary>스캔 설정을 읽기 전에 파일과 조상의 상태만으로 거부할 수 있는지 확인한다.</summary>
    internal static Result CheckStatus(FileAccessReadSnapshot? snapshot)
    {
        if (snapshot is null
            || snapshot.SpaceStatus is not (SpaceStatus.Active or SpaceStatus.Archived)
            || snapshot.MountStatus is not (MountStatus.Active or MountStatus.Archived)
            || snapshot.File.LifecycleStatus is ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged)
        {
            return Result.Fail(CommonError.ResourceNotFound());
        }

        if (snapshot.File.LifecycleStatus != ContentLifecycleStatus.Active
            || snapshot.Ancestors.Any(folder => folder.Status != ContentLifecycleStatus.Active))
        {
            return Result.Fail(new ContentError(ErrorCodes.File.InvalidStatus, "File access requires an active file and ancestors."));
        }

        return Result.Ok();
    }

    internal static Result<FileAccessTarget> Evaluate(
        FileAccessReadSnapshot? snapshot,
        FileAccessPurpose purpose,
        MalwareScanPolicy scanPolicy)
    {
        var status = CheckStatus(snapshot);
        if (status.IsFailed)
        {
            return Result.Fail<FileAccessTarget>(status.Errors);
        }

        var file = snapshot!.File;
        var access = purpose switch
        {
            FileAccessPurpose.Download => file.CanDownload(scanPolicy),
            FileAccessPurpose.Preview or FileAccessPurpose.Thumbnail => file.CanPreview(scanPolicy),
            FileAccessPurpose.Share => file.CanShare(scanPolicy),
            _ => throw new ArgumentOutOfRangeException(nameof(purpose)),
        };
        return access.IsFailed
            ? Result.Fail<FileAccessTarget>(access.Errors)
            : Result.Ok(new FileAccessTarget(snapshot, file.GetAccessStatus(scanPolicy)));
    }
}
