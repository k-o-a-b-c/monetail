using Monetail.Domain.Text;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class SearchTextTests
{
    [Theory]
    [InlineData("ｶﾞｽＡ１", "がすa1")]
    [InlineData("デポジット ①", "でぽじっと 1")]
    [InlineData("Étude", "e\u0301TUDE")]
    [InlineData("ヷ", "わ\u3099")]
    [InlineData("クヾ", "くゞ")]
    public void EquatesCompatibilityFormsKanaAndCase(string left, string right)
    {
        Assert.Equal(SearchText.Normalize(left), SearchText.Normalize(right));
        Assert.True(SearchText.Contains("〔" + left + "〕", right));
    }

    [Theory]
    [InlineData("かす", "がす")]
    [InlineData("は", "ぱ")]
    [InlineData("家賃", "家 賃")]
    [InlineData("家賃", " 家賃")]
    [InlineData("家賃", "家賃 ")]
    [InlineData("家賃", " ")]
    public void PreservesSoundMarksAndWhitespace(string candidate, string query) =>
        Assert.False(SearchText.Contains(candidate, query));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void MissingOrEmptyQueryDoesNotFilter(string? query) =>
        Assert.True(SearchText.Contains("家賃", query));

    [Fact]
    public void WhitespaceOnlyQueryStillMatchesWhitespace()
    {
        Assert.True(SearchText.Contains("家　賃", " "));
        Assert.Equal(" 家賃 ", SearchText.Normalize(" 家賃 "));
    }
}
