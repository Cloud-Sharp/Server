using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases.Shares.DownloadGrants;
using CloudSharp.Core.UseCases.Shares.Expirations;
using CloudSharp.Core.UseCases.Shares.Verifications;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.UseCases.Shares;

public sealed class ShareScaffoldingTests
{
    [Test]
    public async Task Verify_InvalidPasswordReturnsFieldErrorBeforeExecution()
    {
        var result = await new VerifyShareLinkUseCase().ExecuteAsync(new("share-secret", " "));

        var error = result.Errors.Single();
        Assert.That(error.Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.User.PasswordInvalid));
        Assert.That(error.Metadata["PropertyName"], Is.EqualTo("Password"));
    }

    [Test]
    public async Task Expire_RejectsNonPositiveBatchSize()
    {
        var result = await new ExpireShareLinksUseCase().ExecuteAsync(new(0));

        var error = result.Errors.Single();
        Assert.That(error.Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.ShareLink.BatchSizeInvalid));
        Assert.That(error.Metadata["PropertyName"], Is.EqualTo("BatchSize"));
    }

    [Test]
    public void GrantInput_RedactsTokenAndPassword()
    {
        var input = new IssueShareDownloadGrantCommand("share-secret", "password-secret", Guid.CreateVersion7());

        Assert.That(input.ToString(), Does.Not.Contain("share-secret").And.Not.Contain("password-secret"));
    }
}
