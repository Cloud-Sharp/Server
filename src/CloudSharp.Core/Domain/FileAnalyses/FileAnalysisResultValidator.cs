using System.Text;
using System.Text.Json;
using CloudSharp.Core.Common.Errors;
using FluentValidation;

namespace CloudSharp.Core.Domain.FileAnalyses;

internal sealed class FileAnalysisResultValidator
    : AbstractValidator<(FileAnalysisType AnalysisType, int SchemaVersion, string? ResultJson)>
{
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowDuplicateProperties = false };

    public FileAnalysisResultValidator()
    {
        RuleFor(input => input.ResultJson)
            .Must((input, json) => MatchesSchema(input.AnalysisType, input.SchemaVersion, json))
            .WithErrorCode(ErrorCodes.FileAnalysis.SchemaInvalid)
            .WithMessage("The result must match the analysis type and schema version.")
            .OverridePropertyName(nameof(FileAnalysis.ResultJson));
    }

    internal static bool SupportsVersion(int schemaVersion) => schemaVersion == 1;

    private static bool MatchesSchema(FileAnalysisType analysisType, int schemaVersion, string? json)
    {
        if (json is null || !SupportsVersion(schemaVersion))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            var result = document.RootElement;
            if (result.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            return analysisType switch
            {
                FileAnalysisType.MalwareScan => result.TryGetProperty("verdict", out var verdict)
                    && verdict.ValueKind == JsonValueKind.String
                    && (verdict.ValueEquals("PASSED"u8) || verdict.ValueEquals("MALICIOUS"u8)),
                FileAnalysisType.Metadata => HasText(result, "magikaGroup")
                    && (!result.TryGetProperty("previewKind", out var previewKind)
                        || previewKind.ValueKind == JsonValueKind.Null || IsText(previewKind)),
                FileAnalysisType.Thumbnail => HasText(result, "storageObjectKey"),
                _ => false,
            };
        }
        catch (JsonException)
        {
            return false;
        }
        catch (ArgumentException exception) when (exception.InnerException is EncoderFallbackException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            // JSON 문자열을 해석할 때 짝이 없는 surrogate가 발견될 수 있다.
            return false;
        }
    }

    private static bool HasText(JsonElement result, string propertyName) =>
        result.TryGetProperty(propertyName, out var value) && IsText(value);

    private static bool IsText(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { } text
        && !string.IsNullOrWhiteSpace(text) && !text.Contains('\0');
}
