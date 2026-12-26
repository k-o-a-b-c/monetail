using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class TransferUpdateApiTests
{
    [Theory]
    [InlineData("requestId")] [InlineData("revision")] [InlineData("transactionAt")] [InlineData("name")]
    [InlineData("fromPaymentMethodId")] [InlineData("toPaymentMethodId")] [InlineData("amount")] [InlineData("memo")]
    public async Task TransferUpdateRequiresAllEightProperties(string field)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferUpdateInput(f, path); input.Remove(field); var before = f.Snapshot();
        var error = await TransferUpdateError(f, path, input, 400);
        if (field == "requestId")
            Assert.NotNull(error["errors"]?["Idempotency-Key"]);
        else
        {
            Assert.Equal(field, InvalidInputAssertions.ReadField(error));
        }
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("revision", "null")] [InlineData("revision", "123")] [InlineData("revision", "\"bad\"")]
    [InlineData("revision", "\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData("revision", "\"00000000000040008000000000000001\"")]
    [InlineData("amount", "0")] [InlineData("amount", "2147483648")] [InlineData("amount", "1.0")] [InlineData("amount", "\"1\"")]
    [InlineData("transactionAt", "\"2026-11-10T12:34:56Z\"")] [InlineData("transactionAt", "\"2026-02-29T00:00:00\"")]
    [InlineData("name", "\"　 \\t\"")] [InlineData("memo", "false")] [InlineData("fromPaymentMethodId", "\"bad\"")]
    public async Task TransferUpdateRejectsInvalidScalarsAndMalformedJsonRevisions(string field, string raw)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferUpdateInput(f, path); input[field] = JsonNode.Parse(raw); var before = f.Snapshot();
        var error = await TransferUpdateError(f, path, input, 400);
        if (field == "requestId")
            Assert.NotNull(error["errors"]?["Idempotency-Key"]);
        else
        {
            Assert.Equal(field, InvalidInputAssertions.ReadField(error));
        }
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("00000000-0000-4000-0000-000000000001")]
    [InlineData("00000000-0000-7000-8000-000000000001")]
    public async Task TransferUpdateComparesNonzeroRevisionRegardlessOfVersionAndVariant(string revision)
    {
        await using var f = await RecordApiFixture.Create();
        var path = await CreateTransfer(f, TransferInput(f));
        var current = await ReadTransfer(f.Client, path);
        var input = await TransferUpdateInput(f, path);
        input["revision"] = revision;
        var before = f.Snapshot();

        var conflict = await TransferUpdateError(f, path, input, 409);
        RecordRevisionAssertions.Check(conflict);
        Assert.True(JsonNode.DeepEquals(current, await ReadTransfer(f.Client, path)));
        AssertD(current["revision"]!, '4');
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("extra")] [InlineData("duplicate")] [InlineData("array")] [InlineData("malformed")]
    public async Task TransferUpdateStrictJsonRejectsUnknownDuplicateAndMalformedBodies(string kind)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferUpdateInput(f, path);
        f.Client.DefaultRequestHeaders.Add("Idempotency-Key", $"\"{input["requestId"]!.GetValue<string>()}\"");
        input.Remove("requestId");
        var text = input.ToJsonString();
        text = kind switch { "extra" => text[..^1] + ",\"transferId\":null}", "duplicate" => text[..^1] + ",\"revision\":null}", "array" => "[]", "malformed" => "{bad", _ => text };
        using var content = new StringContent(text, Encoding.UTF8, "application/json");
        var before = f.Snapshot();
        using var response = await f.Client.PutAsync(path, content); Assert.Equal(400, (int)response.StatusCode);
        InvalidInputAssertions.ReadField((await response.Content.ReadFromJsonAsync<JsonObject>())); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("name", 50, true)] [InlineData("name", 51, false)] [InlineData("memo", 50, true)] [InlineData("memo", 51, false)]
    public async Task TransferUpdateCountsUtf16AndPreservesOriginalText(string field, int count, bool valid)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferUpdateInput(f, path); var value = string.Concat(Enumerable.Repeat("😀", count)); input[field] = value; var before = f.Snapshot();
        if (valid) { await UpdateTransfer(f, path, input); Assert.Equal(value, (await ReadTransfer(f.Client, path))[field]!.GetValue<string>()); }
        else { Assert.Equal(field, InvalidInputAssertions.ReadField((await TransferUpdateError(f, path, input, 400)))); Assert.Equal(before, f.Snapshot()); }
    }

    [Theory]
    [InlineData("amount", false)]
    [InlineData("amount", true)]
    [InlineData("toPaymentMethodId", false)]
    [InlineData("toPaymentMethodId", true)]
    [InlineData("memo", false)]
    [InlineData("memo", true)]
    public async Task TransferUpdateValidatesMovementAndMemoAfterAccessAndBeforeRevision(string field, bool denied)
    {
        await using var f = await RecordApiFixture.Create();
        var path = await CreateTransfer(f, TransferInput(f));
        var input = await TransferUpdateInput(f, path);
        input["revision"] = Guid.NewGuid().ToString("D");
        if (field == "amount")
            input["amount"] = (long)int.MaxValue + 1;
        else if (field == "memo")
            input["memo"] = "  " + new string('x', 101) + "\r\n ";
        else
            input["toPaymentMethodId"] = input["fromPaymentMethodId"]!.GetValue<string>();
        if (denied)
            f.Role("Editor", f.Other);
        var before = f.Snapshot();

        var error = await TransferUpdateError(f, path, input, denied ? 403 : 400);

        if (!denied)
            if (field == "requestId")
                Assert.NotNull(error["errors"]?["Idempotency-Key"]);
            else
            {
                Assert.Equal(field, InvalidInputAssertions.ReadField(error));
            }
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferUpdateRejectsSamePaymentAndInvalidUrlIds()
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferUpdateInput(f, path); input["toPaymentMethodId"] = input["fromPaymentMethodId"]!.GetValue<string>(); var before = f.Snapshot();
        Assert.Equal("toPaymentMethodId", InvalidInputAssertions.ReadField((await TransferUpdateError(f, path, input, 400))));
        foreach (var invalid in new[] { TransferRoot(f) + "/bad", "/ledgers/bad/transfers/" + Guid.NewGuid() })
        {
            using var missing = await f.Client.PutBusinessAsync(invalid, input);
            Assert.Equal(404, (int)missing.StatusCode);
            Assert.Empty(await missing.Content.ReadAsStringAsync());
        }
        Assert.Equal(before, f.Snapshot());
    }
}
