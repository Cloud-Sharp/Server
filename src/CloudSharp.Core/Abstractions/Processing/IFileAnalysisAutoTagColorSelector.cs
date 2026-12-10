namespace CloudSharp.Core.Abstractions.Processing;

/// <summary>자동 태그로 시스템이 만드는 Tag의 색상을 Magika 그룹으로 정한다. 그룹마다 고정된 <c>#RRGGBB</c> 값을 돌려준다.</summary>
public interface IFileAnalysisAutoTagColorSelector
{
    string Select(string magikaGroup);
}
