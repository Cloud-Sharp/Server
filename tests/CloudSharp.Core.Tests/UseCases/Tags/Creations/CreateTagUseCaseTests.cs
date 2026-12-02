using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.Tags.Creations;
using CloudSharp.Core.UseCases.Tags.Dtos;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using static CloudSharp.Core.Tests.UseCases.Tags.TagTestData;

namespace CloudSharp.Core.Tests.UseCases.Tags.Creations;

[TestFixture]
public class CreateTagUseCaseTests
{
    private const string LongestName = "012345678901234567890123456789";

    [TestCase(TagName)]
    [TestCase(LongestName)]
    public async Task ExecuteAsync_ShouldCreateActiveTagAndCommit(string name)
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        harness.Tags.Seed(
            StoredTag(name: name, status: TagStatus.Deleted),
            StoredTag(TagId + 1, spaceId: SpaceId + 1, name: name));
        var command = new CreateTagCommand(harness.Context, $"  {name}  ", TagColor);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.Spaces.SearchedIds, Is.EqualTo(new[] { command.Space.SpaceId }));
        Assert.That(harness.Tags.NameChecks.Single(), Is.EqualTo((command.Space.SpaceId, name.ToUpperInvariant(), (long?)null)));
        var added = harness.Tags.Adds.Single();
        Assert.That(added.PublicId.Version, Is.EqualTo(7));
        Assert.That(added.SpaceId, Is.EqualTo(command.Space.SpaceId));
        Assert.That(added.CreatedByUserId, Is.EqualTo(command.Space.UserId));
        Assert.That(added.AutoTagKey, Is.Null);
        Assert.That(added.Name, Is.EqualTo(name));
        Assert.That(added.NormalizedName, Is.EqualTo(name.ToUpperInvariant()));
        Assert.That(added.Color, Is.EqualTo(TagColor));
        Assert.That(added.Status, Is.EqualTo(TagStatus.Active));
        Assert.That(added.CreatedAt, Is.EqualTo(Now));
        Assert.That(added.UpdatedAt, Is.EqualTo(Now));
        Assert.That(added.Version, Is.EqualTo(1));
        Assert.That(result.Value, Is.EqualTo(new TagResultDto(TagDtoFor(added), 1)));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 0, 0, 0) }));
        harness.AssertCommitted();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectOccupiedNormalizedName()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        harness.Tags.Seed(StoredTag());
        var command = new CreateTagCommand(harness.Context, "  iMPORTANT ", TagColor);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Tag.NameConflict);
        Assert.That(harness.Tags.NameChecks.Single(), Is.EqualTo((command.Space.SpaceId, "IMPORTANT", (long?)null)));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(SpaceStatus.Archived, ErrorCodes.Space.Archived)]
    [TestCase(SpaceStatus.Deleting, ErrorCodes.Common.ResourceNotFound)]
    [TestCase(SpaceStatus.Deleted, ErrorCodes.Common.ResourceNotFound)]
    [TestCase(null, ErrorCodes.Common.ResourceNotFound)]
    public async Task ExecuteAsync_ShouldRejectUnavailableLatestSpace(SpaceStatus? status, string errorCode)
    {
        // Arrange
        var harness = new TagWriteTestHarness(status);
        var command = new CreateTagCommand(harness.Context, TagName, TagColor);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertError(result, errorCode);
        Assert.That(harness.Spaces.SearchedIds, Is.EqualTo(new[] { command.Space.SpaceId }));
        Assert.That(harness.Tags.NameChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ErrorCodes.Tag.NameConflict)]
    [TestCase(ErrorCodes.Common.DependencyUnavailable)]
    public async Task ExecuteAsync_ShouldRollbackAfterSaveFailure(string errorCode)
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        harness.UnitOfWork.SaveChangesFailureFactory = _ => ReadError(errorCode);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(new CreateTagCommand(harness.Context, TagName, TagColor));

        // Assert
        AssertError(result, errorCode);
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 0, 0, 0) }));
        harness.AssertRolledBack();
    }

    [TestCaseSource(nameof(InvalidCommands))]
    public async Task ExecuteAsync_ShouldRejectInvalidInputBeforeTransaction(CreateTagCommand command, string code, string property)
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertValidationError(result, code, property);
        harness.AssertNoDependenciesCalled();
    }

    private static IEnumerable<TestCaseData> InvalidCommands()
    {
        var command = new CreateTagCommand(AuthorizeSpace(), TagName, TagColor);
        yield return new TestCaseData(command with { Space = null! }, ErrorCodes.Space.AuthorizationContextRequired,
            nameof(CreateTagCommand.Space)).SetName("{m}(missing Space context)");
        yield return new TestCaseData(command with { Name = null! }, ErrorCodes.Tag.NameInvalid,
            nameof(CreateTagCommand.Name)).SetName("{m}(missing name)");
        yield return new TestCaseData(command with { Name = "  " }, ErrorCodes.Tag.NameInvalid,
            nameof(CreateTagCommand.Name)).SetName("{m}(blank name)");
        yield return new TestCaseData(command with { Name = $"  {LongestName}0  " }, ErrorCodes.Tag.NameInvalid,
            nameof(CreateTagCommand.Name)).SetName("{m}(name longer than 30 after trimming)");
        yield return new TestCaseData(command with { Color = null! }, ErrorCodes.Tag.InvalidColor,
            nameof(CreateTagCommand.Color)).SetName("{m}(missing color)");
        yield return new TestCaseData(command with { Color = "#ffaa0x" }, ErrorCodes.Tag.InvalidColor,
            nameof(CreateTagCommand.Color)).SetName("{m}(invalid hex color)");
    }

    private static CreateTagUseCase CreateUseCase(TagWriteTestHarness harness) =>
        new(harness.Spaces, harness.Tags, harness.Tags, harness.UnitOfWork, harness.Transaction, harness.Clock);
}
