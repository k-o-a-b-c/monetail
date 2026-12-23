using Monetail.Domain.Text;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class SavedTextTests
{
    [Fact]
    public void RemovesLineBreaksAndTrimsWithoutChangingTheInterior()
    {
        Assert.True(SavedText.TryNormalize(" \rＡ\r\nB\vC\fD\u0085E\u2028F\u2029  ｶ\té　", true, out var normalized));
        Assert.Equal("ＡBCDEF  ｶ\té", normalized);
    }

    [Fact]
    public void NormalizeRejectsNullRatherThanTreatingItAsEmpty()
    {
        Assert.Throws<ArgumentNullException>(() => SavedText.Normalize(null!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \r\n\u0085\u2028 ")]
    public void OnlyOptionalTextMayBeEmpty(string? value)
    {
        Assert.True(SavedText.TryNormalize(value, false, out var optional));
        Assert.Null(optional);
        Assert.False(SavedText.TryNormalize(value, true, out _));
    }

    [Fact]
    public void CountsUtf16UnitsAfterNormalizationWithoutTruncation()
    {
        var hundredUnits = string.Concat(Enumerable.Repeat("😀", 50));

        Assert.True(SavedText.TryNormalize(" " + hundredUnits + "\r\n ", true, out var normalized));
        Assert.Equal(hundredUnits, normalized);
        Assert.False(SavedText.TryNormalize(hundredUnits + "A", true, out var rejected));
        Assert.Null(rejected);
    }
}
