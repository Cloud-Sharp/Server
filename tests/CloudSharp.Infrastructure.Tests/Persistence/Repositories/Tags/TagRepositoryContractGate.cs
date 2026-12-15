using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;

internal static class TagRepositoryContractGate
{
    public const string EnvironmentVariable = "CLOUDSHARP_RUN_TAG_REPOSITORY_CONTRACTS";

    public static void EnsureEnabled()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable(EnvironmentVariable), "1", StringComparison.Ordinal))
        {
            Assert.Ignore($"Set {EnvironmentVariable}=1 to run tag repository contract tests.");
        }
    }
}
