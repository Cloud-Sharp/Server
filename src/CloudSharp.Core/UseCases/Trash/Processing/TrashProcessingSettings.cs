namespace CloudSharp.Core.UseCases.Trash.Processing;

/// <summary>
/// 작업 한 번의 lease 길이와 최대 시도 수다. lease는 <c>trash</c> 그룹의 실행 이력 점유와 같은 길이로 두고,
/// 최대 시도 수는 재시도를 결정하는 TR-08과 같은 값을 쓴다.
/// </summary>
public sealed record TrashProcessingSettings(TimeSpan LeaseDuration, int MaxAttempts);
