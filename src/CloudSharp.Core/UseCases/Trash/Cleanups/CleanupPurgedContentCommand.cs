using FluentValidation;

namespace CloudSharp.Core.UseCases.Trash.Cleanups;

/// <summary>보존 기간이 지난 영구 삭제 메타데이터와 완료 작업을 정리하는 주기 Worker 입력이다.</summary>
public sealed record CleanupPurgedContentCommand;

internal sealed class CleanupPurgedContentCommandValidator : AbstractValidator<CleanupPurgedContentCommand>
{
}
