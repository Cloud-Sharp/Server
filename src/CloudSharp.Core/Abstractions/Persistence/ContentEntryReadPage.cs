namespace CloudSharp.Core.Abstractions.Persistence;

public sealed record ContentEntryReadPage(
    IReadOnlyList<ContentEntryReadSnapshot> Items,
    string? NextCursor);
