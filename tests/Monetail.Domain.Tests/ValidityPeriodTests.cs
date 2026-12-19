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
    public void RejectsAnEndBeforeTheStart()
    {
        Assert.Throws<ArgumentException>("to", () => new ValidityPeriod(Day, Day.AddDays(-1)));
    }

    [Fact]
    public void RequiresBothThePaymentMethodAndItsOwnerToBeActiveOnTheTargetDay()
    {
        var payment = new ValidityPeriod(Day, null);
        var owner = new ValidityPeriod(null, Day);
        var availability = new PaymentMethodAvailability(payment, owner);

        Assert.False(availability.IsActiveOn(Day.AddDays(-1)));
        Assert.True(availability.IsActiveOn(Day));
        Assert.False(availability.IsActiveOn(Day.AddDays(1)));
    }
}
