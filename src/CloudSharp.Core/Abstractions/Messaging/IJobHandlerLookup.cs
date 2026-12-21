namespace CloudSharp.Core.Abstractions.Messaging;

/// <summary>소비자 그룹과 이벤트 종류에 등록된 처리기를 찾는다. 없으면 null이다.</summary>
public interface IJobHandlerLookup
{
    IJobHandler? Find(string consumerGroup, string eventType);
}
