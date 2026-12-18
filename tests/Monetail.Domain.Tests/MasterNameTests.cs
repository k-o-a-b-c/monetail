using Monetail.Domain.Masters;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class MasterNameTests
{
    private static readonly Guid A = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid B = new("22222222-2222-4222-8222-222222222222");

    [Fact]
    public void ExcludesTheEditedRowButNeverOtherProvidedRows()
    {
        Assert.False(MasterName.IsInUse("食費", A, [(A, "食費")]));
        Assert.True(MasterName.IsInUse("食費", null, [(A, "食費")]));
        Assert.True(MasterName.IsInUse("食費", A, [(A, "食費"), (B, "食費")]));
    }

    [Theory]
    [InlineData("ABC", "abc")]
    [InlineData("ABC", "ＡＢＣ")]
    [InlineData("é", "e\u0301")]
    [InlineData("食費", " 食費 ")]
    public void ComparesWithoutChangingTheSavedName(string normalizedName, string savedName)
    {
        Assert.False(MasterName.IsInUse(normalizedName, null, [(A, savedName)]));
    }
}
