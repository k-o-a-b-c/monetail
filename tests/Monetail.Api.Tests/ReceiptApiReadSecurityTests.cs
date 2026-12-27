using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptWriteApiTests
{
    [Theory]
    [InlineData("owner", 403)] [InlineData("member", 404)] [InlineData("expire", 401)]
    public async Task WriteConflictRechecksAccessBeforeResponding(string change, int expected)
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input()); var input = f.Update(await f.Get(id));
        input["revision"] = Guid.NewGuid().ToString("D"); f.Role("Editor", f.Owner);
        var mutation = new ReceiptConflictMutation(f.App.Time, change, f.Other);
        using var host = f.App.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddDbContext<ApiDbContext>(options => options.AddInterceptors(mutation))));
        using var client = f.App.Client(host); await f.App.LoginAsync(client); await LoginTestApp.CsrfAsync(client);
        mutation.Armed = true; var before = f.Snapshot();
        using var response = await client.PutBusinessAsync(f.Root + "/" + id, input);
        Assert.Equal(expected, (int)response.StatusCode); Assert.False(mutation.Armed);
        if (expected == 404) await NotFoundAssertions.AssertResponseAsync(response);
        var text = await response.Content.ReadAsStringAsync(); Assert.DoesNotContain("\"receiptId\"", text);
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task NoChangePutStillRollsBackOperationRecordAfterLosingOwnerMapping()
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input()); var input = f.Update(await f.Get(id)); f.Role("Editor", f.Owner);
        f.App.Database.Execute($"CREATE TRIGGER revoke_noop AFTER INSERT ON operation_requests WHEN NEW.operation_type='receipt.update' BEGIN UPDATE ledger_members SET person_id='{DbUuid(f.Other)}'; END");
        var before = f.Snapshot(); await f.Call("PUT", input, 403, "/" + id); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task CommonReadAndWriteLimitsIncludeReceiptEndpoints()
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input());
        for (var i = 0; i < 120; i++) await f.Get(id);
        using var read = await f.Client.GetAsync($"/ledgers/{f.Ledger}/people"); Assert.Equal(HttpStatusCode.TooManyRequests, read.StatusCode);
        var created = 0;
        for (var i = 0; i < 14; i++)
        {
            using var write = await f.Client.PostBusinessAsync(f.Root, f.Input());
            if (write.StatusCode == HttpStatusCode.TooManyRequests) break;
            Assert.Equal(HttpStatusCode.Created, write.StatusCode); created++;
        }
        Assert.Equal(12, created); // 初期マスタ7操作＋最初のレシート1操作と同じ20回枠。
    }

    private sealed class ReceiptConflictMutation(LoginTestApp.LoginTime clock, string kind, string other) : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        private int paymentReads;
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            // 旧版の409は子グラフを読まないため、対象支払方法の最終再確認時に注入する。
            if (Armed && command.CommandText.Contains("FROM \"ledger_payment_methods\"", StringComparison.Ordinal) && ++paymentReads == 3)
            {
                Armed = false;
                if (kind == "expire") clock.Advance(TimeSpan.FromDays(15));
                else
                {
                    using var mutation = command.Connection!.CreateCommand(); mutation.Transaction = command.Transaction;
                    mutation.CommandText = kind == "member" ? "DELETE FROM ledger_members" : $"UPDATE ledger_members SET person_id='{DbUuid(other)}'";
                    await mutation.ExecuteNonQueryAsync(cancellationToken);
                }
            }
            return result;
        }
    }
}
