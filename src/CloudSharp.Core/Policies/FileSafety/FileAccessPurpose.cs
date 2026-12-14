namespace CloudSharp.Core.Policies.FileSafety;

/// <summary>공유 링크를 통한 다운로드·미리보기에는 Share를 사용한다.</summary>
internal enum FileAccessPurpose
{
    Download = 1,
    Preview,
    Thumbnail,
    Share,
}
