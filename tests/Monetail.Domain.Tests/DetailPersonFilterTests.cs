using Monetail.Domain.Analytics;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class DetailPersonFilterTests
{
    private static readonly Guid A = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid B = new("00000000-0000-0000-0000-000000000002");
    private static readonly Guid C = new("00000000-0000-0000-0000-000000000003");

    [Fact]
    public void EmptySelectionMatchesAllDetailsOnlyInPartialMode()
    {
        var empty = new HashSet<Guid>();
        var assigned = new HashSet<Guid> { A };
        Assert.True(DetailPersonFilter.Matches(empty, empty, exactMatch: false));
        Assert.True(DetailPersonFilter.Matches(empty, assigned, exactMatch: false));
        Assert.True(DetailPersonFilter.Matches(empty, empty, exactMatch: true));
        Assert.False(DetailPersonFilter.Matches(empty, assigned, exactMatch: true));
    }

    [Fact]
    public void PartialChecksForAnySharedIdentityAndExactComparesTheWholeSet()
    {
        var selected = new HashSet<Guid> { A, B };
        var overlap = new HashSet<Guid> { B, C };
        var reversed = new HashSet<Guid> { B, A };
        Assert.True(DetailPersonFilter.Matches(selected, overlap, exactMatch: false));
        Assert.False(DetailPersonFilter.Matches(selected, overlap, exactMatch: true));
        Assert.True(DetailPersonFilter.Matches(selected, reversed, exactMatch: true));
        Assert.False(DetailPersonFilter.Matches(selected, new HashSet<Guid> { C }, exactMatch: false));
        Assert.False(DetailPersonFilter.Matches(selected, new HashSet<Guid>(), exactMatch: false));
    }

    [Fact]
    public void OnePersonShareRequiresPartialModeAndExactlyOneSelectedIdentity()
    {
        var selected = new HashSet<Guid>();
        Assert.False(DetailPersonFilter.AllowsOnePersonShare(selected, exactMatch: false));
        selected.Add(A);
        selected.Add(A);
        Assert.True(DetailPersonFilter.AllowsOnePersonShare(selected, exactMatch: false));
        Assert.False(DetailPersonFilter.AllowsOnePersonShare(selected, exactMatch: true));
        selected.Add(B);
        Assert.False(DetailPersonFilter.AllowsOnePersonShare(selected, exactMatch: false));
    }
}
