using FluentValidation;

namespace CloudSharp.Core.UseCases.Trash.RetentionPurges;

/// <summary>보존 기간이 지난 휴지통 루트의 영구 삭제 작업을 예약하는 주기 Worker 입력이다.</summary>
public sealed record PurgeExpiredTrashCommand;

internal sealed class PurgeExpiredTrashCommandValidator : AbstractValidator<PurgeExpiredTrashCommand>
{
}
