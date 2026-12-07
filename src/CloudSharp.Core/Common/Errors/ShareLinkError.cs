namespace CloudSharp.Core.Common.Errors;

public sealed class ShareLinkError : CloudSharpError
{
    private ShareLinkError(string code, string message) : base(new ErrorDefinition(code), message) { }

    public static ShareLinkError InvalidState(string message) =>
        new(ErrorCodes.ShareLink.InvalidState, message);

    public static ShareLinkError InvalidTarget() =>
        new(ErrorCodes.ShareLink.InvalidTarget, "Invalid share link target.");

    public static ShareLinkError Revoked() =>
        new(ErrorCodes.ShareLink.Revoked, "Share link has been revoked.");

    public static ShareLinkError Expired() =>
        new(ErrorCodes.ShareLink.Expired, "Share link has expired.");

    public static ShareLinkError DownloadLimitTooSmall() =>
        new(ErrorCodes.ShareLink.DownloadLimitTooSmall, "Download limit cannot be below the completed download count.");
}
