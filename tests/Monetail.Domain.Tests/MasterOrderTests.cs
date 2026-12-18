using Monetail.Domain.Masters;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class MasterOrderTests
{
    private static readonly Guid A = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid B = new("22222222-2222-4222-8222-222222222222");
    private static readonly Guid Outside = new("33333333-3333-4333-8333-333333333333");

    [Fact]
    public void EmptyOrIdenticalOrderDoesNotChangeAnything()
    {
        Assert.Equal(MasterOrderDecision.Unchanged, MasterOrder.Evaluate([], []));
        Assert.Equal(MasterOrderDecision.Unchanged, MasterOrder.Evaluate([A, B], [A, B]));
    }

    [Fact]
    public void AcceptsACompletePermutationInADifferentOrder()
    {
        Assert.Equal(MasterOrderDecision.Changed, MasterOrder.Evaluate([A, B], [B, A]));
    }

    [Fact]
    public void RejectsDuplicatesMissingAndOutsideIds()
    {
        Assert.Equal(MasterOrderDecision.Invalid, MasterOrder.Evaluate([A, B], [A, A]));
        Assert.Equal(MasterOrderDecision.Invalid, MasterOrder.Evaluate([A, B], [A]));
        Assert.Equal(MasterOrderDecision.Invalid, MasterOrder.Evaluate([A, B], [A, Outside]));
        Assert.Equal(MasterOrderDecision.Invalid, MasterOrder.Evaluate([A, B], [A, B, Outside]));
        Assert.Equal(MasterOrderDecision.Invalid, MasterOrder.Evaluate([], [Outside]));
    }
}
