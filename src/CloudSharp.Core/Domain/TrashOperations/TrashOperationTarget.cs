namespace CloudSharp.Core.Domain.TrashOperations;

public enum TrashOperationTargetType
{
    Folder = 1,
    File,
}

/// <summary>작업 대상인 하나의 디렉터리 항목의 내부 ID, 종류, 외부 식별자다.</summary>
public readonly record struct TrashOperationTarget(long EntryId, TrashOperationTargetType Type, Guid PublicId);
