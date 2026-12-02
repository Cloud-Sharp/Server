using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.Tags.Dtos;
using CloudSharp.Core.UseCases.Tags.MetadataUpdates;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using static CloudSharp.Core.Tests.UseCases.Tags.TagTestData;

namespace CloudSharp.Core.Tests.UseCases.Tags.MetadataUpdates;

[TestFixture]
public class UpdateTagUseCaseTests
{
    [TestCase("  IMPORTANT  ", null, "IMPORTANT", TagColor)]
    [TestCase(null, "#1080fF", TagName, "#1080fF")]
    [TestCase("  Pending  ", "#bBaAbB", "Pending", "#bBaAbB")]
    public async Task ExecuteAsync_ShouldSaveOneVersionOfChangedTag(
        string? name, string? color, string expectedName, string expectedColor)
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var stored = StoredTag(autoTagKey: "magika:image");
        harness.Tags.Seed(stored);
        var command = new UpdateTagCommand(harness.Context, stored.PublicId, stored.Version, name, color);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var lookup = harness.Tags.UpdateReads.Single();
        Assert.That(lookup.SpaceId, Is.EqualTo(command.Space.SpaceId));
        Assert.That(lookup.PublicIds, Is.EqualTo(new[] { stored.PublicId }));
        var (tag, version) = harness.Tags.Updates.Single();
        Assert.That(version, Is.EqualTo(stored.Version));
        Assert.That(tag.Id, Is.EqualTo(stored.Id));
        Assert.That(tag.PublicId, Is.EqualTo(stored.PublicId));
        Assert.That(tag.Name, Is.EqualTo(expectedName));
        Assert.That(tag.NormalizedName, Is.EqualTo(expectedName.ToUpperInvariant()));
        Assert.That(tag.Color, Is.EqualTo(expectedColor));
        Assert.That(tag.AutoTagKey, Is.EqualTo(stored.AutoTagKey));
        Assert.That(tag.Version, Is.EqualTo(stored.Version + 1));
        Assert.That(tag.CreatedAt, Is.EqualTo(stored.CreatedAt));
        Assert.That(tag.UpdatedAt, Is.EqualTo(Now));
        Assert.That(result.Value, Is.EqualTo(new TagResultDto(TagDtoFor(tag), tag.Version)));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (0, 1, 0, 0) }));
        harness.AssertCommitted();
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnCurrentTagWithoutSaving()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var tag = StoredTag();
        harness.Tags.Seed(tag);
        var command = new UpdateTagCommand(harness.Context, tag.PublicId, tag.Version, $" {tag.Name} ", tag.Color);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(new TagResultDto(TagDtoFor(tag), tag.Version)));
        Assert.That(harness.Tags.UpdateReads, Has.Count.EqualTo(1));
        Assert.That(harness.Tags.NameChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertCommitted();
    }

    [Test]
    public async Task ExecuteAsync_ShouldCheckVersionBeforeDetectingNoChange()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var tag = StoredTag();
        harness.Tags.Seed(tag);
        var command = new UpdateTagCommand(harness.Context, tag.PublicId, tag.Version - 1, tag.Name, tag.Color);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.PreconditionFailed);
        Assert.That(harness.Tags.NameChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectOccupiedNameWithinSpace()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var tag = StoredTag();
        harness.Tags.Seed(tag, StoredTag(TagId + 1, name: "Pending"));
        var command = new UpdateTagCommand(harness.Context, tag.PublicId, tag.Version, Name: " pending ");
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Tag.NameConflict);
        Assert.That(harness.Tags.NameChecks.Single(), Is.EqualTo((command.Space.SpaceId, "PENDING", (long?)tag.Id)));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectArchivedLatestSpaceBeforeTagLock()
    {
        // Arrange
        var harness = new TagWriteTestHarness(SpaceStatus.Archived);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(new UpdateTagCommand(harness.Context, TagPublicId, 5, Name: "Pending"));

        // Assert
        AssertError(result, ErrorCodes.Space.Archived);
        Assert.That(harness.Tags.UpdateReads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldMaskDeletedTagBeforeVersionCheck()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var tag = StoredTag(status: TagStatus.Deleted);
        harness.Tags.Seed(tag);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(new UpdateTagCommand(harness.Context, tag.PublicId, tag.Version - 1, Name: "Pending"));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.Tags.NameChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldTranslateDomainStateFailureAndRollback()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var tag = StoredTag(version: long.MaxValue);
        harness.Tags.Seed(tag);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(new UpdateTagCommand(harness.Context, tag.PublicId, tag.Version, Name: "Pending"));

        // Assert
        AssertError(result, ErrorCodes.Common.RequestConflict);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ErrorCodes.Common.PreconditionFailed)]
    [TestCase(ErrorCodes.Tag.NameConflict)]
    public async Task ExecuteAsync_ShouldRollbackAfterSaveFailure(string errorCode)
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var tag = StoredTag();
        harness.Tags.Seed(tag);
        harness.UnitOfWork.SaveChangesFailureFactory = _ => ReadError(errorCode);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(new UpdateTagCommand(harness.Context, tag.PublicId, tag.Version, Name: "Pending"));

        // Assert
        AssertError(result, errorCode);
        Assert.That(harness.Tags.Updates.Single().ExpectedVersion, Is.EqualTo(tag.Version));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (0, 1, 0, 0) }));
        harness.AssertRolledBack();
    }

    [TestCaseSource(nameof(InvalidCommands))]
    public async Task ExecuteAsync_ShouldRejectInvalidInputBeforeTransaction(UpdateTagCommand command, string code, string property)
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
        var command = new UpdateTagCommand(AuthorizeSpace(), TagPublicId, 5, Name: "Pending");
        yield return new TestCaseData(command with { Space = null! }, ErrorCodes.Space.AuthorizationContextRequired,
            nameof(UpdateTagCommand.Space)).SetName("{m}(missing Space context)");
        yield return new TestCaseData(command with { TagPublicId = Guid.Empty }, ErrorCodes.Tag.PublicIdInvalid,
            nameof(UpdateTagCommand.TagPublicId)).SetName("{m}(invalid tag UUID)");
        yield return new TestCaseData(command with { Name = null }, ErrorCodes.Tag.ChangesRequired, string.Empty)
            .SetName("{m}(empty patch)");
        yield return new TestCaseData(command with { Name = "  " }, ErrorCodes.Tag.NameInvalid, nameof(UpdateTagCommand.Name))
            .SetName("{m}(blank name)");
        yield return new TestCaseData(command with { Name = null, Color = "#abc" }, ErrorCodes.Tag.InvalidColor,
            nameof(UpdateTagCommand.Color)).SetName("{m}(short color)");
        yield return new TestCaseData(command with { ExpectedVersion = 0 }, ErrorCodes.Tag.ExpectedVersionInvalid,
            nameof(UpdateTagCommand.ExpectedVersion)).SetName("{m}(zero expected version)");
    }

    private static UpdateTagUseCase CreateUseCase(TagWriteTestHarness harness) =>
        new(harness.Spaces, harness.Tags, harness.Tags, harness.Tags, harness.UnitOfWork, harness.Transaction, harness.Clock);
}
