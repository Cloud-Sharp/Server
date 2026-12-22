using FluentResults;

namespace CloudSharp.Core.Workers;

/// <summary>
/// WK-01. 수신한 메시지 한 건의 담당·중복·계약을 확인하고, 실행 이력을 확보한 뒤 처리기로 업무 유즈케이스를 부른다.
/// 유즈케이스를 감싸는 실행 계층이므로 <c>IUseCase</c>가 아니며, 유즈케이스는 이 계층을 참조하지 않는다.
/// </summary>
public interface IWorkerJobPipeline
{
    Task<Result<WorkerJobResult>> ExecuteAsync(
        ReceivedJobMessage received, CancellationToken cancellationToken = default);
}
