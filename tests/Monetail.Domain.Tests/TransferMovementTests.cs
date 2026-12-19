using Monetail.Domain.Transfers;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class TransferMovementTests
{
    private static readonly Guid From = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid To = new("22222222-2222-4222-8222-222222222222");

    [Theory]
    [InlineData(1)]
    [InlineData(450)]
    [InlineData(int.MaxValue)]
    public void DecreasesTheSourceAndIncreasesTheDestination(int amount)
    {
        var movement = new TransferMovement(From, To, amount);

        Assert.Equal(From, movement.FromPaymentMethodId);
        Assert.Equal(To, movement.ToPaymentMethodId);
        Assert.True(TransferMovement.IsValidAmount(amount));
        Assert.True(TransferMovement.HasDistinctEndpoints(From, To));
        Assert.Equal(amount, movement.Amount);
        Assert.Equal(-amount, movement.FromBalanceDelta);
        Assert.Equal(amount, movement.ToBalanceDelta);
        Assert.Equal(0, movement.FromBalanceDelta + movement.ToBalanceDelta);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData((long)int.MaxValue + 1)]
    public void AmountMustBeAPositiveInt32(long amount)
    {
        Assert.False(TransferMovement.IsValidAmount(amount));
        Assert.Throws<ArgumentOutOfRangeException>("amount", () => new TransferMovement(From, To, amount));
    }

    [Fact]
    public void BothPaymentMethodsAreRequiredAndMustDiffer()
    {
        Assert.Throws<ArgumentException>("fromPaymentMethodId", () => new TransferMovement(Guid.Empty, To, 1));
        Assert.Throws<ArgumentException>("toPaymentMethodId", () => new TransferMovement(From, Guid.Empty, 1));
        Assert.Throws<ArgumentException>("toPaymentMethodId", () => new TransferMovement(From, From, 1));
    }
}
