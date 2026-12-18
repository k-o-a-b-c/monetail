using Monetail.Domain.Transfers;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class TransferSearchFilterTests
{
    private static readonly Guid OwnerA = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid OwnerB = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid MethodA = Guid.Parse("00000000-0000-0000-0000-000000000003");
    private static readonly Guid MethodB = Guid.Parse("00000000-0000-0000-0000-000000000004");
    private static readonly Guid Unrelated = Guid.Parse("00000000-0000-0000-0000-000000000005");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnerAndPaymentMethodMayMatchOppositeEndsRegardlessOfDirection(bool reverse)
    {
        var from = reverse ? (MethodB, OwnerB) : (MethodA, OwnerA);
        var to = reverse ? (MethodA, OwnerA) : (MethodB, OwnerB);

        Assert.Equal((true, true), TransferSearchFilter.Match(from, to, OwnerA, MethodB));
    }

    [Fact]
    public void ReportsWhichOfTheTwoSpecifiedConditionsDidNotMatch()
    {
        Assert.Equal((true, false), TransferSearchFilter.Match((MethodA, OwnerA), (MethodB, OwnerB), OwnerA, Unrelated));
        Assert.Equal((false, true), TransferSearchFilter.Match((MethodA, OwnerA), (MethodB, OwnerB), Unrelated, MethodB));
        Assert.Equal((false, false), TransferSearchFilter.Match((MethodA, OwnerA), (MethodB, OwnerB), Unrelated, Unrelated));
    }

    [Fact]
    public void AnUnspecifiedConditionDoesNotFilter()
    {
        Assert.Equal((true, true), TransferSearchFilter.Match((MethodA, OwnerA), (MethodB, OwnerB), null, null));
        Assert.Equal((true, false), TransferSearchFilter.Match((MethodA, OwnerA), (MethodB, OwnerB), null, Unrelated));
        Assert.Equal((false, true), TransferSearchFilter.Match((MethodA, OwnerA), (MethodB, OwnerB), Unrelated, null));
    }

    [Fact]
    public void MissingOwnerDoesNotPreventMatchingTheOtherOwnerOrThePaymentMethod()
    {
        Assert.Equal((true, true), TransferSearchFilter.Match((MethodA, null), (MethodB, OwnerB), OwnerB, MethodA));
        Assert.Equal((false, true), TransferSearchFilter.Match((MethodA, null), (MethodB, null), OwnerB, MethodA));
    }
}
