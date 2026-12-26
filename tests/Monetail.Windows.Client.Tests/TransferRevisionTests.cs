using Monetail.Windows.Authentication;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class TransfersClientTests
{
    [Theory]
    [InlineData("v4")] [InlineData("v7")] [InlineData("v1")] [InlineData("variant")] [InlineData("empty")]
    public async Task TransferDetailRevisionAcceptsOnlyRfcUuidV4(string kind)
    {
        var revision = kind switch {
            "v4" => Guid.NewGuid(), "v7" => Guid.CreateVersion7(), "v1" => Guid.Parse("01234567-89ab-1def-8123-456789abcdef"),
            "variant" => Guid.Parse("01234567-89ab-4def-0123-456789abcdef"), _ => Guid.Empty
        };
        var latest = Detail() with { Revision = revision };
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(Json(latest)));
        if (kind == "v4")
            Assert.Equal(revision, (await f.Api.GetTransferAsync(Ledger, Transfer)).Revision);
        else
            await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.GetTransferAsync(Ledger, Transfer));
        Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Fact]
    public async Task TransferRevisionV4RequirementDoesNotRestrictTransferOrPaymentMethodIds()
    {
        var latest = Detail() with { TransferId = Guid.CreateVersion7(), FromPaymentMethodId = Guid.CreateVersion7(), ToPaymentMethodId = Guid.CreateVersion7() };
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(Json(latest)));
        Assert.Equal(latest with { Memo = null }, await f.Api.GetTransferAsync(Ledger, latest.TransferId)); Assert.Single(f.Requests);
    }
}
