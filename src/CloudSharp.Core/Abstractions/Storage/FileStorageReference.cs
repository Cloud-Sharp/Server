namespace CloudSharp.Core.Abstractions.Storage;

/// <summary>파일 처리 포트가 원문을 여는 데 사용하는 내부 저장 참조다.</summary>
public sealed record FileStorageReference(string StorageProvider, string StorageObjectKey);
