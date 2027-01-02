using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Xunit;
using Fixture = Monetail.Windows.Client.Tests.ReceiptsClientTests.Fixture;

namespace Monetail.Windows.Client.Tests;

public sealed class InspectionClientTests
{
    private static readonly Guid Ledger = Guid.NewGuid();
    private static JsonObject Row(bool receipt)
    {
        var row = new JsonObject
        {
            ["paymentMethodId"] = Guid.NewGuid().ToString("D"), ["paymentMethodName"] = "現金",
            ["ownerPersonId"] = Guid.NewGuid().ToString("D"), ["ownerName"] = "所有者",
            ["future"] = new JsonObject { ["test"] = "未知の拡張" }
        };
        if (receipt)
        {
            row["receiptId"] = Guid.NewGuid().ToString("D");
            row["transactionAt"] = "2026-03-31T23:59:59";
            row["shopName"] = "店";
            row["shopLocation"] = null;
            row["memo"] = "メモ";
            row["totalAmount"] = -15;
            row["isProvisional"] = true;
            row["hasUnassignedDetail"] = true;
        }
        else
        {
            row["date"] = "2026-03-31";
            row["balance"] = "-9223372036854775808";
            row["estimatedBalance"] = "9223372036854775807";
        }
        return row;
    }

    private static HttpResponseMessage Page(JsonObject[] rows, string? nextCursor = null) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(new { rows, nextCursor, extension = 1 }) };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyRequestsTheSelectedInspectionWithOpaqueCursor(bool receipt)
    {
        var row = Row(receipt);
        using var f = new Fixture(req =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.Null(req.Content);
            Assert.Equal($"/ledgers/{Ledger:D}/inspections/{(receipt ? "receipts" : "balances")}?cursor=%2B%2F",
                req.RequestUri!.PathAndQuery);
            return Page([row]);
        });
        if (receipt)
        {
            var result = Assert.Single((await f.Api.GetReceiptInspectionAsync(Ledger, "+/")).Rows);
            Assert.True(result.IsProvisional && result.HasUnassignedDetail);
            Assert.Equal(-15, result.TotalAmount);
        }
        else
        {
            var result = Assert.Single((await f.Api.GetBalanceInspectionAsync(Ledger, "+/")).Rows);
            Assert.Equal((long.MinValue, long.MaxValue), (result.Balance, result.EstimatedBalance));
        }
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(true, "no-reason")]
    [InlineData(true, "missing-key")]
    [InlineData(true, "duplicate")]
    [InlineData(false, "same")]
    [InlineData(false, "value-type")]
    [InlineData(false, "duplicate")]
    [InlineData(false, "cursor")]
    [InlineData(false, "too-many")]
    [InlineData(true, "short-cursor-page")]
    public async Task RejectsInvalidRowsAndBrokenPages(bool receipt, string kind)
    {
        var row = Row(receipt);
        if (kind == "no-reason")
        {
            row["isProvisional"] = false;
            row["hasUnassignedDetail"] = false;
        }
        if (kind == "missing-key") row.Remove("hasUnassignedDetail");
        if (kind == "value-type") row["balance"] = 15;
        if (kind == "same") row["balance"] = "9223372036854775807";
        var rows = kind switch
        {
            "duplicate" => new[] { row, row },
            "cursor" => Enumerable.Range(0, 100).Select(_ => Row(receipt)).ToArray(),
            "too-many" => Enumerable.Range(0, 101).Select(_ => Row(receipt)).ToArray(),
            _ => [row]
        };
        using var f = new Fixture(_ => Page(rows, kind is "cursor" or "short-cursor-page" ? "old" : null));
        if (receipt)
            await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.GetReceiptInspectionAsync(Ledger, "old"));
        else
            await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.GetBalanceInspectionAsync(Ledger, "old"));
    }
}
