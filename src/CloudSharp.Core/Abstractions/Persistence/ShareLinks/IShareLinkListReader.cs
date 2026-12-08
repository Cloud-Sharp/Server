using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.ShareLinks;

public sealed record ShareLinkListCriteria(
    long MountId,
    DateTimeOffset Now,
    IReadOnlyList<ShareLinkStatus> Statuses,
    Guid? TargetPublicId,
    long? CreatedByUserId,
    string? Cursor,
    int Limit,
    bool Descending);

public sealed record ShareLinkReadPage(IReadOnlyList<ShareLinkReadSnapshot> Items, string? NextCursor);

public interface IShareLinkListReader
{
    /// <summary>유효 상태와 대상·생성자 조건으로 거르고, 생성 시각과 PublicId 순서로 읽는다.</summary>
    Task<Result<ShareLinkReadPage>> ReadPageAsync(
        ShareLinkListCriteria criteria, CancellationToken cancellationToken = default);
}
