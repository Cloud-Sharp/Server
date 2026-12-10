using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Abstractions.Processing;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.Execution;

public sealed class ExecuteFileAnalysisUseCase : IUseCase<ExecuteFileAnalysisCommand, ExecuteFileAnalysisResultDto>
{
    private IFileAnalysisReader AnalysisReader { get; } = null!;
    private IFileAccessReader FileAccessReader { get; } = null!;
    private IFileAnalysisWriter AnalysisWriter { get; } = null!;
    private IFileWriter FileWriter { get; } = null!;
    private IFileAnalysisResultPointerWriter ResultPointerWriter { get; } = null!;
    private IFileAnalysisAutoTagReader AutoTagReader { get; } = null!;
    private ITagWriter TagWriter { get; } = null!;
    private IFileTagReader FileTagReader { get; } = null!;
    private IFileTagWriter FileTagWriter { get; } = null!;
    private IFileAnalysisEventWriter EventWriter { get; } = null!;
    private IFileScanEventWriter ScanEventWriter { get; } = null!;
    private ITagCreatedEventWriter TagCreatedEventWriter { get; } = null!;
    private IFileTagsChangedEventWriter TagsChangedEventWriter { get; } = null!;
    private IMalwareScanner MalwareScanner { get; } = null!;
    private IMetadataExtractor MetadataExtractor { get; } = null!;
    private IThumbnailGenerator ThumbnailGenerator { get; } = null!;
    private IFileAnalysisPreviewKindSelector PreviewKindSelector { get; } = null!;
    private IFileAnalysisAutoTagColorSelector AutoTagColorSelector { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;
    private FileAnalysisWorkerSettings Settings { get; } = null!;

    public ExecuteFileAnalysisUseCase() { }

    internal ExecuteFileAnalysisUseCase(
        IFileAnalysisReader analysisReader,
        IFileAccessReader fileAccessReader,
        IFileAnalysisWriter analysisWriter,
        IFileWriter fileWriter,
        IFileAnalysisResultPointerWriter resultPointerWriter,
        IFileAnalysisAutoTagReader autoTagReader,
        ITagWriter tagWriter,
        IFileTagReader fileTagReader,
        IFileTagWriter fileTagWriter,
        IFileAnalysisEventWriter eventWriter,
        IFileScanEventWriter scanEventWriter,
        ITagCreatedEventWriter tagCreatedEventWriter,
        IFileTagsChangedEventWriter tagsChangedEventWriter,
        IMalwareScanner malwareScanner,
        IMetadataExtractor metadataExtractor,
        IThumbnailGenerator thumbnailGenerator,
        IFileAnalysisPreviewKindSelector previewKindSelector,
        IFileAnalysisAutoTagColorSelector autoTagColorSelector,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        FileAnalysisWorkerSettings settings)
    {
        AnalysisReader = analysisReader;
        FileAccessReader = fileAccessReader;
        AnalysisWriter = analysisWriter;
        FileWriter = fileWriter;
        ResultPointerWriter = resultPointerWriter;
        AutoTagReader = autoTagReader;
        TagWriter = tagWriter;
        FileTagReader = fileTagReader;
        FileTagWriter = fileTagWriter;
        EventWriter = eventWriter;
        ScanEventWriter = scanEventWriter;
        TagCreatedEventWriter = tagCreatedEventWriter;
        TagsChangedEventWriter = tagsChangedEventWriter;
        MalwareScanner = malwareScanner;
        MetadataExtractor = metadataExtractor;
        ThumbnailGenerator = thumbnailGenerator;
        PreviewKindSelector = previewKindSelector;
        AutoTagColorSelector = autoTagColorSelector;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
        Settings = settings;
    }
    public Task<Result<ExecuteFileAnalysisResultDto>> ExecuteAsync(
        ExecuteFileAnalysisCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new ExecuteFileAnalysisCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ExecuteFileAnalysisResultDto>());
        }

        throw new NotImplementedException();
    }
}
