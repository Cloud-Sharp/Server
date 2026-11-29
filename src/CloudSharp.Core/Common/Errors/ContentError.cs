namespace CloudSharp.Core.Common.Errors;

internal sealed class ContentError(string code, string message)
    : CloudSharpError(new ErrorDefinition(code), message);
