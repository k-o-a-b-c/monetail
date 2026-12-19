using Monetail.Domain.Receipts;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class ReceiptGroupCategoryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExistingGroupKeepsItsCategory(bool sameCategory)
    {
        var stored = Guid.NewGuid();
        var requested = sameCategory ? stored : Guid.NewGuid();

        Assert.Equal(sameCategory, ReceiptGroupCategory.CanKeepGroupId(stored, requested));
    }
}
