using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;

internal static class ContentRepositoryContractGate
{
    public const string EnvironmentVariable = "CLOUDSHARP_RUN_CONTENT_REPOSITORY_CONTRACTS";

    public static void EnsureEnabled()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable(EnvironmentVariable), "1", StringComparison.Ordinal))
        {
            Assert.Ignore($"Set {EnvironmentVariable}=1 to run content repository contract tests.");
        }
    }
}
