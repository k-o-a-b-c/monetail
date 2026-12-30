using Monetail.Domain.Masters;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class ValidityPeriodTests
{
    private static readonly DateOnly Day = new(2026, 12, 18);

    [Fact]
    public void IncludesBothEndsAndAllowsAnUnboundedEnd()
    {
        var oneDay = new ValidityPeriod(Day, Day);
        var noStart = new ValidityPeriod(null, Day);
        var noEnd = new ValidityPeriod(Day, null);

        Assert.True(oneDay.Contains(Day));
        Assert.False(oneDay.Contains(Day.AddDays(-1)));
        Assert.False(oneDay.Contains(Day.AddDays(1)));
        Assert.True(noStart.Contains(DateOnly.MinValue));
        Assert.True(noEnd.Contains(DateOnly.MaxValue));
        Assert.True(default(ValidityPeriod).Contains(Day));
    }

    [Fact]
    public void ChecksStoredBoundsWithoutConstructingAPeriod()
    {
        Assert.True(ValidityPeriod.Contains(Day, Day, Day));
        Assert.True(ValidityPeriod.Contains(DateOnly.MinValue, null, Day));
        Assert.True(ValidityPeriod.Contains(DateOnly.MaxValue, Day, null));
        Assert.False(ValidityPeriod.Contains(Day, Day.AddDays(1), null));
        Assert.False(ValidityPeriod.Contains(Day, null, Day.AddDays(-1)));
        Assert.False(ValidityPeriod.Contains(Day, Day, Day.AddDays(-1)));
    }

    [Fact]
    public void AcceptsUnspecifiedEqualOrIncreasingBounds()
    {
        Assert.True(ValidityPeriod.IsOrdered(null, null));
        Assert.True(ValidityPeriod.IsOrdered(null, DateOnly.MinValue));
        Assert.True(ValidityPeriod.IsOrdered(DateOnly.MaxValue, null));
        Assert.True(ValidityPeriod.IsOrdered(Day, Day));
        Assert.True(ValidityPeriod.IsOrdered(Day, Day.AddDays(1)));
        Assert.False(ValidityPeriod.IsOrdered(Day, Day.AddDays(-1)));
    }

    [Fact]
    public void RejectsAnEndBeforeTheStart()
    {
        Assert.Throws<ArgumentException>("to", () => new ValidityPeriod(Day, Day.AddDays(-1)));
    }

    [Fact]
    public void RequiresBothThePaymentMethodAndItsOwnerToBeActiveOnTheTargetDay()
    {
        (DateOnly? From, DateOnly? To) payment = (Day, null);
        (DateOnly? From, DateOnly? To) owner = (null, Day);

        Assert.False(PaymentMethodAvailability.IsActiveOn(Day.AddDays(-1), payment, owner));
        Assert.True(PaymentMethodAvailability.IsActiveOn(Day, payment, owner));
        Assert.False(PaymentMethodAvailability.IsActiveOn(Day.AddDays(1), payment, owner));
        Assert.False(PaymentMethodAvailability.IsActiveOn(Day, (Day, Day.AddDays(-1)), owner));
        Assert.False(PaymentMethodAvailability.IsActiveOn(Day, payment, (Day.AddDays(1), Day)));
    }
}
