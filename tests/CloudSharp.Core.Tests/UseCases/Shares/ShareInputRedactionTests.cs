using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.UseCases.Shares.Browsing;
using CloudSharp.Core.UseCases.Shares.Creations;
using CloudSharp.Core.UseCases.Shares.DownloadGrants;
using CloudSharp.Core.UseCases.Shares.Dtos;
using CloudSharp.Core.UseCases.Shares.PolicyUpdates;
using CloudSharp.Core.UseCases.Shares.Verifications;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;
using TargetInput = CloudSharp.Core.UseCases.Shares.ShareLinkTarget;

namespace CloudSharp.Core.Tests.UseCases.Shares;

/// <summary>로그에 남을 수 있는 공유 입력·결과 타입이 token과 비밀번호를 문자열로 드러내지 않는지 확인한다.</summary>
[TestFixture]
public sealed class ShareInputRedactionTests
{
    private const string SecretToken = "share-token-secret";
    private const string SecretPassword = "password-secret";

    [TestCaseSource(nameof(SecretBearingValues))]
    public void ToString_ShouldRedactSecrets(object value)
    {
        // Act
        var text = value.ToString();

        // Assert
        Assert.That(text, Does.Not.Contain(SecretToken).And.Not.Contain(SecretPassword));
        Assert.That(text, Does.Contain("[redacted]"));
    }

    private static IEnumerable<TestCaseData> SecretBearingValues()
    {
        yield return new TestCaseData(new VerifyShareLinkQuery(SecretToken, SecretPassword))
            .SetName("{m}(verify query)");
        yield return new TestCaseData(new BrowseShareLinkQuery(SecretToken, SecretPassword))
            .SetName("{m}(browse query)");
        yield return new TestCaseData(new IssueShareDownloadGrantCommand(SecretToken, SecretPassword, SharedFilePublicId))
            .SetName("{m}(download grant command)");
        yield return new TestCaseData(new CreateShareLinkCommand(
                Authorize(), new TargetInput(ShareLinkTargetType.Folder, SharedFolderPublicId), Password: SecretPassword))
            .SetName("{m}(create command)");
        yield return new TestCaseData(new UpdateShareLinkCommand(
                Authorize(), PublicId(800_501), 8, PasswordChange: new SharePasswordChange.Set(SecretPassword)))
            .SetName("{m}(update command)");
        yield return new TestCaseData(new SharePasswordChange.Set(SecretPassword))
            .SetName("{m}(password change)");
        yield return new TestCaseData(new CreateShareLinkResultDto(
                CreatedLink(), SecretToken, $"/share/{SecretToken}", 1))
            .SetName("{m}(create result)");
        yield return new TestCaseData(new ShareDownloadGrantDto(SecretToken, Now.AddMinutes(5), false))
            .SetName("{m}(download grant result)");
    }

    private static ShareLinkDto CreatedLink() =>
        new(PublicId(800_501), "Review",
            new ShareLinkTargetDto(ShareLinkTargetType.Folder, SharedFolderPublicId, "Documents", ContentLifecycleStatus.Active),
            ShareLinkStatus.Active, true, false, true, null, null, 0,
            new ShareLinkCreatorDto(User(ActorUserId).PublicId, "User"), null, Now, Now);
}
