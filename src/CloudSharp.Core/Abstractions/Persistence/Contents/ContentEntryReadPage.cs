namespace CloudSharp.Core.Abstractions.Persistence.Contents;

public sealed record ContentEntryReadPage(
    IReadOnlyList<ContentEntryReadSnapshot> Items,
    string? NextCursor);
