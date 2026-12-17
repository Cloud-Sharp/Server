namespace CloudSharp.Core.Domain.Common.Event;

/// <summary>파일·폴더가 속한 Space와 Mount의 공개 식별자다.</summary>
public readonly record struct ContentLocation(Guid SpacePublicId, Guid MountPublicId);
