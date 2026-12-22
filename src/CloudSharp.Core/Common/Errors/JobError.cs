namespace CloudSharp.Core.Common.Errors;

internal sealed class JobError(string code, string message)
    : CloudSharpError(new ErrorDefinition(code), message);
