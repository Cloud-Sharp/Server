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

    public static ShareLinkError NotFound() =>
        new(ErrorCodes.ShareLink.NotFound, "Share link was not found.");

    public static ShareLinkError ItemNotFound() =>
        new(ErrorCodes.ShareLink.ItemNotFound, "Shared item was not found.");

    public static ShareLinkError PasswordRequired() =>
        new(ErrorCodes.ShareLink.PasswordRequired, "Share link password is required.");

    public static ShareLinkError PasswordInvalid() =>
        new(ErrorCodes.ShareLink.PasswordInvalid, "Share link password is incorrect.");

    public static ShareLinkError DownloadDisabled() =>
        new(ErrorCodes.ShareLink.DownloadDisabled, "The share link does not allow downloads.");

    public static ShareLinkError PreviewDisabled() =>
        new(ErrorCodes.ShareLink.PreviewDisabled, "The share link does not allow previews.");

    public static ShareLinkError LimitExceeded() =>
        new(ErrorCodes.ShareLink.LimitExceeded, "The share link reached its download limit.");

    public static ShareLinkError NotBrowsable() =>
        new(ErrorCodes.ShareLink.InvalidTarget, "Only a folder share link can be browsed.");
}
