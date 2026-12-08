using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Files;

internal static class FileRepositoryContractGate
{
    public const string EnvironmentVariable = "CLOUDSHARP_RUN_FILE_REPOSITORY_CONTRACTS";

    public static void EnsureEnabled()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable(EnvironmentVariable), "1", StringComparison.Ordinal))
        {
            Assert.Ignore($"Set {EnvironmentVariable}=1 to run file repository contract tests.");
        }
    }
}
