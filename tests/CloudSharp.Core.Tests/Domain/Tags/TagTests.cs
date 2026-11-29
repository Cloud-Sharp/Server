using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Tags;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Domain.Tags;

public sealed class TagTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);

    [Test]
    public void Create_ShouldNormalizeNameAndPreserveColor()
    {
        var result = Tag.Create(1, 2, "  Important  ", "#ffaA00", Now);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.PublicId.Version, Is.EqualTo(7));
        Assert.That(result.Value.Name, Is.EqualTo("Important"));
        Assert.That(result.Value.NormalizedName, Is.EqualTo("IMPORTANT"));
        Assert.That(result.Value.Color, Is.EqualTo("#ffaA00"));
    }

    [TestCase(null)]
    [TestCase("#GGAA00")]
    [TestCase("#FA0")]
    public void ChangeColor_ShouldRejectInvalidHexValue(string? color)
    {
        var tag = Tag.Create(1, 2, "Important", "#FFAA00", Now).Value;

        var result = tag.ChangeColor(color, Now.AddMinutes(1));

        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Tag.InvalidColor));
        Assert.That(tag.Color, Is.EqualTo("#FFAA00"));
        Assert.That(tag.Version, Is.EqualTo(1));
    }
}
