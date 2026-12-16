namespace CloudSharp.Core.Domain.Common.Event;

/// <summary>
/// 외부 소비자가 없는 도메인 이벤트에만 붙인다. 상속으로 새 이벤트까지 제외되지 않게 한다.
/// 소비자를 연결할 때 이 표시를 제거하고 공개 계약과 처리 규칙을 함께 등록한다.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class InternalOnlyAttribute : Attribute;
