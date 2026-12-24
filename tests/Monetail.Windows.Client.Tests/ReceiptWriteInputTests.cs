using Monetail.Domain.Receipts;
using Monetail.Windows.Authentication;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class ReceiptsClientTests
{
    [Theory]
    [InlineData("date", "transactionAt")] [InlineData("name", "shopName")] [InlineData("groups", "groups")]
    [InlineData("details", "groups[0].details")] [InlineData("quantity", "groups[0].details[0].quantity")]
    [InlineData("discount", "groups[0].details[0].discountRate")] [InlineData("order", "groups[0].details[0].displayOrder")]
    [InlineData("person", "groups[0].details[0].personIds[1]")] [InlineData("id", "groups[0].groupId")]
    [InlineData("expense", "groups[0].details[0].expenseType")]
    [InlineData("period", "recurrenceUnit")] [InlineData("regular", "groups")]
    [InlineData("memo", "memo")] [InlineData("emojiMemo", "memo")]
    public void WriteInputRejectsInvalidValuesWithoutCorrection(string kind, string field)
    {
        var input = Snapshot(); var group = input.Groups[0]; var row = group.Details[0];
        input = kind switch {
            "date" => input with { TransactionAt = At.AddTicks(1) }, "name" => input with { ShopName = new string('あ', 101) },
            "groups" => input with { Groups = [] }, "details" => input with { Groups = [group with { Details = [] }] },
            "memo" => input with { Memo = new string('a', 101) }, "emojiMemo" => input with { Memo = string.Concat(Enumerable.Repeat("😀", 51)) },
            "quantity" => input with { Groups = [group with { Details = [row with { Quantity = 0 }] }] },
            "discount" => input with { Groups = [group with { Details = [row with { DiscountRate = 100.01m }] }] },
            "expense" => input with { Groups = [group with { Details = [row with { ExpenseType = (ExpenseType)(-1) }] }] },
            "order" => input with { Groups = [group with { Details = [row with { DisplayOrder = -1 }] }] },
            "person" => input with { Groups = [group with { Details = [row with { PersonIds = [Owner, Owner] }] }] },
            "id" => input with { Groups = [group with { GroupId = Guid.Empty }] },
            "period" => input with { RecurrenceInterval = 1 }, _ => input with { RecurrenceInterval = 1, RecurrenceUnit = RecurrenceUnit.Month }
        };
        var error = Assert.Throws<ReceiptInputException>(() => ReceiptWriteRequest.Create(Ledger, input)); Assert.Equal(field, error.Field);
    }
    [Theory]
    [InlineData(DateTimeKind.Unspecified)] [InlineData(DateTimeKind.Local)] [InlineData(DateTimeKind.Utc)]
    public async Task WriteUsesLocalComponentsAndInvariantDecimalStrings(DateTimeKind kind)
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var input = Snapshot() with { TransactionAt = DateTime.SpecifyKind(At, kind) };
            using var f = new WriteFixture((_, _) => Task.FromResult(Written(ReceiptWriteOperation.Create))); await Write(f, WriteRequest(ReceiptWriteOperation.Create, input));
            using var body = JsonDocument.Parse(Assert.Single(f.Requests).Body);
            Assert.Equal("2026-11-10T23:59:59", body.RootElement.GetProperty("transactionAt").GetString()); Assert.Equal("12.50", body.RootElement.GetProperty("groups")[0].GetProperty("details")[0].GetProperty("discountRate").GetString());
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }
    [Theory]
    [InlineData(ReceiptWriteOperation.Create)]
    [InlineData(ReceiptWriteOperation.Update)]
    [InlineData(ReceiptWriteOperation.Delete)]
    public async Task RequestCannotBeSentThroughAnotherLedgerOrOperation(ReceiptWriteOperation operation)
    {
        using var f = new WriteFixture((_, _) => throw new InvalidOperationException());
        var request = WriteRequest(operation);
        foreach (var target in new[] { Ledger, Guid.NewGuid() })
        {
            foreach (var called in Enum.GetValues<ReceiptWriteOperation>())
            {
                if (target == Ledger && called == operation)
                    continue;

                var error = await Assert.ThrowsAsync<ReceiptInputException>(() => called switch
                {
                    ReceiptWriteOperation.Create => f.Api.CreateReceiptAsync(target, request),
                    ReceiptWriteOperation.Update => f.Api.UpdateReceiptAsync(target, request),
                    _ => f.Api.DeleteReceiptAsync(target, request)
                });
                Assert.Equal("requestId", error.Field);
            }
        }

        Assert.Empty(f.Requests);
    }

    [Fact]
    public async Task ProactiveRefreshCannotChangeCapturedSnapshotAndNewAccountCannotSendIt()
    {
        var input = Snapshot();
        var rows = input.Groups.ToArray();
        rows[0] = rows[0] with { Memo = " \r\n ", Details = rows[0].Details.Select(row => row with { Memo = " 明\r\n細  メモ " }).ToArray() };
        var request = WriteRequest(ReceiptWriteOperation.Update, input with { Memo = " レシー\r\nト ", Groups = rows });
        using var f = new WriteFixture((message, _) => {
            if (message.RequestUri!.AbsolutePath == "/connect/token") { rows[0] = rows[0] with { Memo = "更新中に変更" }; return Task.FromResult(RefreshedTokens()); }
            return Task.FromResult(Written(ReceiptWriteOperation.Update));
        });
        f.Store.Current = new("old", "refresh", DateTimeOffset.UtcNow.AddSeconds(-1)); await Write(f, request);
        Assert.Equal(2, f.Requests.Count); Assert.Equal("/connect/token", new Uri(f.Requests[0].Uri).AbsolutePath);
        using var json = JsonDocument.Parse(f.Requests[1].Body);
        Assert.False(json.RootElement.TryGetProperty("requestId", out _));
        Assert.Equal($"\"{request.RequestId:D}\"", f.Requests[1].Key);
        Assert.Equal(Owner, json.RootElement.GetProperty("revision").GetGuid());
        Assert.Equal("レシート", json.RootElement.GetProperty("memo").GetString());
        var group = json.RootElement.GetProperty("groups")[0];
        Assert.Equal(JsonValueKind.Null, group.GetProperty("memo").ValueKind);
        Assert.Equal("明細  メモ", group.GetProperty("details")[0].GetProperty("memo").GetString());
        f.Store.Current = new("other", "other-refresh", DateTimeOffset.UtcNow.AddMinutes(5));
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => Write(f, request)); Assert.Equal(2, f.Requests.Count);
    }
    [Fact]
    public async Task AuthenticationNetworkFailureBeforeDispatchIsNotAnUncertainReceiptWrite()
    {
        using var f = new WriteFixture((_, _) => throw new HttpRequestException()); f.Store.Current = new("old", "refresh", DateTimeOffset.UtcNow.AddSeconds(-1));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Write(f, WriteRequest(ReceiptWriteOperation.Create)));
        Assert.Equal("/connect/token", new Uri(Assert.Single(f.Requests).Uri).AbsolutePath); Assert.NotNull(f.Store.Current);
    }
}
