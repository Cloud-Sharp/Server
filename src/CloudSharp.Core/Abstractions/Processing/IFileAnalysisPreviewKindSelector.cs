namespace CloudSharp.Core.Abstractions.Processing;

public interface IFileAnalysisPreviewKindSelector
{
    string? Select(MetadataExtractionResult metadata);
}
