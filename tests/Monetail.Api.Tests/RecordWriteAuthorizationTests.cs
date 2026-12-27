using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptWriteApiTests
{
    // 受付ゲートと本文読取の後、書込トランザクション開始直前に別接続から確定する。
    // 既存ハンドラーのトランザクション内に、実運用にない変更トリガーを追加しない。
    [Theory]
    [InlineData("receipt", "POST", "session", 201)]
    [InlineData("receipt", "PUT", "session", 204)]
    [InlineData("receipt", "DELETE", "session", 204)]
    [InlineData("transfer", "POST", "session", 201)]
    [InlineData("transfer", "PUT", "session", 204)]
    [InlineData("transfer", "DELETE", "session", 204)]
    [InlineData("receipt", "POST", "role", 403)]
    [InlineData("receipt", "PUT", "mapping", 403)]
    [InlineData("receipt", "DELETE", "member", 404)]
    [InlineData("transfer", "POST", "member", 404)]
    [InlineData("transfer", "PUT", "role", 403)]
    [InlineData("transfer", "DELETE", "mapping", 403)]
    [InlineData("receipt", "PUT", "stale-mapping", 403)]
    [InlineData("transfer", "PUT", "stale-role", 403)]
    [InlineData("transfer", "DELETE", "stale-mapping", 403)]
    [InlineData("receipt", "PUT", "old-payment", 403)]
    [InlineData("receipt", "DELETE", "old-payment", 403)]
    [InlineData("transfer", "PUT", "old-from", 403)]
    [InlineData("transfer", "PUT", "old-to", 403)]
    [InlineData("transfer", "DELETE", "old-from", 403)]
    [InlineData("transfer", "DELETE", "old-to", 403)]
    [InlineData("receipt", "POST", "tax", 400)]
    [InlineData("receipt", "PUT", "tax", 400)]
    [InlineData("transfer", "POST", "payment-from", 400)]
    [InlineData("transfer", "PUT", "payment-to", 400)]
    [InlineData("transfer", "POST", "person", 400)]
    [InlineData("transfer", "PUT", "person", 400)]
    public async Task RecordWriteUsesAdmittedIdentityAndAuthorizesAgainstCurrentBusinessData(
        string resource, string method, string change, int status)
    {
        await using var f = await RecordApiFixture.Create();
        var receipt = resource == "receipt";
        var path = receipt ? f.Root : TransferRoot(f);
        var input = receipt ? f.Input() : TransferInput(f);
        var to = receipt ? null : await OwnTransferPayment(f);
        if (to is not null)
            input["toPaymentMethodId"] = to;
        if (method != "POST")
        {
            path = receipt ? f.Root + "/" + await f.CreateReceipt(input) : await CreateTransfer(f, input);
            var detail = receipt ? await f.Get(path.Split('/').Last()) : await ReadTransfer(f.Client, path);
            input = method == "DELETE"
                ? new JsonObject { ["requestId"] = D(Guid.NewGuid()), ["revision"] = detail["revision"]!.GetValue<string>() }
                : receipt ? f.Update(detail) : await TransferUpdateInput(f, path);
            if (change.StartsWith("stale-", StringComparison.Ordinal))
                input["revision"] = D(Guid.NewGuid());
        }
        await AddOtherLedgerAdmin(f);
        f.Role("Editor", f.Owner);
        var membership = $" WHERE ledger_id='{DbUuid(f.Ledger)}' AND auth_user_id='{f.App.UserId}'";
        var sql = change switch
        {
            "session" => "UPDATE auth_sessions SET revoked_at_utc=created_at_utc",
            "role" or "stale-role" => "UPDATE ledger_members SET role='Viewer'" + membership,
            "mapping" or "stale-mapping" => $"UPDATE ledger_members SET person_id='{DbUuid(f.Other)}'" + membership,
            "member" => "DELETE FROM ledger_members" + membership,
            "old-payment" => $"UPDATE ledger_receipts SET payment_method_id='{DbUuid(f.OtherPayment)}',revision='{DbUuid(Guid.NewGuid())}'",
            "old-from" or "old-to" => $"UPDATE ledger_transfers SET {(change == "old-from" ? "from" : "to")}_payment_method_id='{DbUuid(f.OtherPayment)}',revision='{DbUuid(Guid.NewGuid())}'",
            "tax" => "DELETE FROM tax_rate_history",
            "person" => $"UPDATE ledger_people SET valid_to='2026-11-09' WHERE id='{DbUuid(f.Owner)}'",
            "payment-from" or "payment-to" => $"UPDATE ledger_payment_methods SET valid_to='2026-11-09' WHERE id='{DbUuid(change == "payment-to" ? to : f.Payment)}'",
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        var tables = new[] { "ledger_receipts", "ledger_receipt_groups", "ledger_receipt_details",
            "ledger_receipt_detail_people", "ledger_transfers", "operation_requests" };
        string? before = null;
        var mutation = new BeforeRecordTransaction(f.App.Database, sql, () => before = f.App.Database.Snapshot(tables));
        using var host = f.App.NewFactory().WithWebHostBuilder(b => b.ConfigureServices(services =>
            services.AddDbContext<ApiDbContext>(options => options.AddInterceptors(mutation))));
        using var client = f.App.Client(host);
        await f.App.LoginAsync(client);
        await LoginTestApp.CsrfAsync(client);
        mutation.Armed = true;
        using var request = BusinessRequest.Create(method, path, input);
        using var response = await client.SendAsync(request);
        Assert.False(mutation.Armed);
        Assert.Equal(status, (int)response.StatusCode);
        if (change == "session")
        {
            Assert.Equal(1L, f.App.Database.Scalar($"SELECT COUNT(*) FROM operation_requests WHERE request_id='{DbUuid(input["requestId"]!.GetValue<string>())}'"));
            using var next = await client.GetAsync($"/ledgers/{f.Ledger}");
            Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
        }
        else
        {
            Assert.Equal(before, f.App.Database.Snapshot(tables));
            var error = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            if (status == 403)
                ForbiddenAssertions.AssertBody(error);
            else if (status == 404)
                NotFoundAssertions.AssertBody(error);
            else
            {
                var field = receipt ? "groups[0].details[0].taxRate" :
                    change == "payment-to" ? "toPaymentMethodId" : "fromPaymentMethodId";
                if (method == "PUT")
                    MasterChangeAssertions.Field(error, field);
                else
                    Assert.Equal(field, InvalidInputAssertions.ReadField(error));
            }
        }
    }

    [Theory]
    [InlineData("receipt")]
    [InlineData("transfer")]
    public async Task RecordOwnerReadHoldsWriteReservationThroughCommit(string resource)
    {
        await using var f = await RecordApiFixture.Create();
        await AddOtherLedgerAdmin(f);
        var sql = $"UPDATE ledger_members SET role='Viewer' WHERE ledger_id='{DbUuid(f.Ledger)}' AND auth_user_id='{f.App.UserId}'";
        var probe = new CompetingRecordWriter(f.App.Database, sql);
        using var host = HistoryHost(f, probe);
        using var client = f.App.Client(host);
        await f.App.LoginAsync(client);
        await LoginTestApp.CsrfAsync(client);
        var path = resource == "receipt" ? f.Root : TransferRoot(f);
        var input = resource == "receipt" ? f.Input() : TransferInput(f);
        probe.Armed = true;
        using var current = await client.PostBusinessAsync(path, input);
        Assert.Equal(HttpStatusCode.Created, current.StatusCode);
        Assert.False(probe.Armed);
        Assert.Equal(1, probe.OwnerReads);
        Assert.Equal(1L, f.App.Database.Scalar($"SELECT COUNT(*) FROM operation_requests WHERE request_id='{DbUuid(input["requestId"]!.GetValue<string>())}'"));
        using var writer = f.App.Database.OpenForeignKeyConnection();
        Execute(writer, sql);
        using var next = await client.PostBusinessAsync(path, input);
        Assert.Equal(HttpStatusCode.Forbidden, next.StatusCode);
    }

    private sealed class BeforeRecordTransaction(AuthDatabaseFixture database, string sql, Action afterCommit) : DbTransactionInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (Armed)
            {
                Armed = false;
                using var writer = database.OpenForeignKeyConnection();
                Execute(writer, sql);
                afterCommit();
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class CompetingRecordWriter(AuthDatabaseFixture database, string sql) : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public int OwnerReads { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"ledger_payment_methods\"", StringComparison.Ordinal))
            {
                OwnerReads++;
                if (Armed)
                {
                    Armed = false;
                    Assert.NotNull(command.Transaction);
                    using var writer = database.OpenForeignKeyConnection();
                    using var competing = writer.CreateCommand();
                    competing.CommandTimeout = 1;
                    competing.CommandText = sql;
                    Assert.Equal(5, Assert.Throws<SqliteException>(() => competing.ExecuteNonQuery()).SqliteErrorCode);
                }
            }
            return ValueTask.FromResult(result);
        }
    }
}
