using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class TransferCreateApiTests
{
    [Fact]
    public async Task EveryReplayWriteRequiresTheHeaderNotTheOldJsonProperty()
    {
        await using var f = await RecordApiFixture.Create();
        var receiptId = await f.CreateReceipt(f.Input());
        var transferPath = await CreateTransfer(f, TransferInput(f));
        var receiptUpdate = f.Update(await f.Get(receiptId));
        var transferUpdate = await TransferUpdateInput(f, transferPath);
        var ledger = $"/ledgers/{f.Ledger}";
        var before = f.Snapshot();
        foreach (var (method, path, input) in new (string Method, string Path, object Input)[]
        {
            ("POST", "/ledgers", new { name = "別家計簿" }),
            ("POST", ledger + "/people", new { name = "別人物" }),
            ("POST", ledger + "/categories", new { name = "別科目", incomeExpense = "Expense", taxCategoryCode = "Standard" }),
            ("POST", ledger + "/payment-methods", new { name = "別支払方法", ownerPersonId = f.Owner }),
            ("POST", ledger + "/invitations", new { }),
            ("POST", f.Root, f.Input()),
            ("PUT", f.Root + "/" + receiptId, receiptUpdate),
            ("POST", TransferRoot(f), TransferInput(f)),
            ("PUT", transferPath, transferUpdate)
        })
        {
            var body = System.Text.Json.JsonSerializer.SerializeToNode(input)!.AsObject();
            body.Remove("requestId");
            using var request = new HttpRequestMessage(new HttpMethod(method), path)
            {
                Content = JsonContent.Create(body)
            };
            using var response = await f.Client.SendAsync(request);
            Assert.Equal(400, (int)response.StatusCode);
            var error = await response.Content.ReadFromJsonAsync<JsonObject>();
            Assert.NotNull(error?["errors"]?["Idempotency-Key"]);
            Assert.Equal(before, f.Snapshot());
        }
        transferUpdate["requestId"] = Guid.NewGuid().ToString("D");
        using var obsolete = new HttpRequestMessage(HttpMethod.Put, transferPath)
        {
            Content = JsonContent.Create(transferUpdate)
        };
        obsolete.Headers.TryAddWithoutValidation("Idempotency-Key", $"\"{Guid.NewGuid():D}\"");
        using var refused = await f.Client.SendAsync(obsolete);
        Assert.Equal(400, (int)refused.StatusCode);
        var invalid = await refused.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Null(InvalidInputAssertions.ReadField(invalid));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task TransferWriteAuthorizationPrecedesBodyAndQueryValidation(string method)
    {
        await using var f = await RecordApiFixture.Create();
        var createdPath = await CreateTransfer(f, TransferInput(f));
        var path = method == "POST" ? TransferRoot(f) : createdPath;

        async Task Check(string json, int status, string? field = null, string query = "")
        {
            var before = f.Snapshot();
            using var request = new HttpRequestMessage(new HttpMethod(method), path + query);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await f.Client.SendAsync(request);
            var error = await response.Content.ReadFromJsonAsync<JsonObject>();

            Assert.Equal(status, (int)response.StatusCode);
            if (status == 404) NotFoundAssertions.AssertResponse(response, error);
            if (status == 403) ForbiddenAssertions.AssertResponse(response, error);
            if (status == 400)
                Assert.Equal(field ?? (method == "DELETE" ? "revision" : null), InvalidInputAssertions.ReadField(error));
            else
                Assert.Equal(field, error?["field"]?.GetValue<string>());
            Assert.Equal(before, f.Snapshot());
        }

        await Check("{", 400);
        await Check("{}", 400, "unexpected", "?unexpected=1&unexpected=2");

        f.Role("Viewer");
        await Check("{", 403);
        await Check("{\"unknown\":true}", 403);
        await Check("{}", 403, query: "?unexpected=1");

        var unknownLedger = Guid.NewGuid().ToString("D");
        path = path.Replace($"/ledgers/{D(f.Ledger)}/", $"/ledgers/{unknownLedger}/", StringComparison.Ordinal);
        await Check("{", 404);
    }

    [Theory]
    [InlineData("amount")] [InlineData("name")] [InlineData("memo")] [InlineData("operation")] [InlineData("ledger")]
    public async Task TransferCreateRequestIdCannotBeReusedForDifferentContentOperationOrLedger(string kind)
    {
        await using var f = await RecordApiFixture.Create(); var input = TransferInput(f); await CreateTransfer(f, input); var before = f.Snapshot();
        if (kind == "operation")
        {
            var receipt = f.Input(); receipt["requestId"] = input["requestId"]!.GetValue<string>(); Assert.Equal(BusinessRequest.ConflictType, (await f.Call("POST", receipt, 422))!["type"]!.GetValue<string>());
        }
        else if (kind == "ledger")
        {
            using var created = await f.Client.PostBusinessAsync("/ledgers", new { requestId = Guid.NewGuid(), name = "別家計簿" }); Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var other = (await created.ReadCreatedLedgerAsync()).LedgerId.ToString("D"); before = f.Snapshot();
            using var response = await f.Client.PostBusinessAsync($"/ledgers/{D(other)}/transfers", input); Assert.Equal((HttpStatusCode)422, response.StatusCode);
            Assert.Equal(BusinessRequest.ConflictType, (await response.Content.ReadFromJsonAsync<JsonObject>())!["type"]!.GetValue<string>());
        }
        else
        {
            if (kind == "amount") input["amount"] = 2; else input[kind] = "変更";
            Assert.Equal(BusinessRequest.ConflictType, (await TransferCreateError(f, input, 422))["type"]!.GetValue<string>());
        }
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferCreateDifferentActorCannotReuseSuccessRecord()
    {
        await using var f = await RecordApiFixture.Create(); var input = TransferInput(f); await CreateTransfer(f, input); var account = await f.App.AddAccountAsync();
        f.App.Database.Execute($"INSERT INTO ledger_members(ledger_id,auth_user_id, display_order,role,joined_at_utc,revision) VALUES('{DbUuid(f.Ledger)}','{account.UserId}', 0,'Admin','2026-11-10','{DbUuid(Guid.NewGuid())}')");
        using var client = f.App.Client(); var options = await f.App.BeginAsync(client); using var login = await f.App.VerifyAsync(client, f.App.AssertionFor(options, account.UserId, account.CredentialId)); Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        await LoginTestApp.CsrfAsync(client); var before = f.Snapshot();
        Assert.Equal(BusinessRequest.ConflictType, (await TransferCreateError(f, input, 422, client))["type"]!.GetValue<string>()); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferCreateConcurrentSameRequestCommitsOnlyOneTransferAndRecord()
    {
        await using var f = await RecordApiFixture.Create(); var input = TransferInput(f);
        var responses = await Task.WhenAll(f.Client.PostBusinessAsync(TransferRoot(f), input), f.Client.PostBusinessAsync(TransferRoot(f), input));
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
            Assert.Equal(responses[0].Headers.Location, responses[1].Headers.Location); Assert.All(responses, response => Assert.NotNull(response.Headers.Location));
            foreach (var response in responses) Assert.Empty(await response.Content.ReadAsStringAsync());
        }
        finally { foreach (var response in responses) response.Dispose(); }
        Assert.Equal(1L, f.App.Database.Scalar("SELECT count(*) FROM ledger_transfers")); Assert.Equal(1L, f.App.Database.Scalar("SELECT count(*) FROM operation_requests WHERE operation_type='transfer.create'"));
    }

    [Fact]
    public async Task TransferCreateConcurrentRequestIdWithDifferentBodyHasOnlyOneWinner()
    {
        await using var f = await RecordApiFixture.Create(); var a = TransferInput(f); var b = a.DeepClone().AsObject(); b["amount"] = 2;
        var responses = await Task.WhenAll(f.Client.PostBusinessAsync(TransferRoot(f), a), f.Client.PostBusinessAsync(TransferRoot(f), b));
        try { Assert.Equal(new[] { 201, 422 }, responses.Select(r => (int)r.StatusCode).Order()); }
        finally { foreach (var response in responses) response.Dispose(); }
        Assert.Equal(1L, f.App.Database.Scalar("SELECT count(*) FROM ledger_transfers")); Assert.Equal(1L, f.App.Database.Scalar("SELECT count(*) FROM operation_requests WHERE operation_type='transfer.create'"));
    }

    [Fact]
    public async Task TransferCreateReplaySurvivesRestartAndDoesNotRecreateDeletedResult()
    {
        await using var f = await RecordApiFixture.Create(); var input = TransferInput(f); var location = await CreateTransfer(f, input); var id = Guid.Parse(location.Split('/').Last()).ToString("N");
        f.App.Database.Execute($"DELETE FROM ledger_transfers WHERE id='{DbUuid(id)}'");
        using var host = f.App.NewFactory(); using var client = f.App.Client(host); await f.App.LoginAsync(client); await LoginTestApp.CsrfAsync(client); var before = f.Snapshot();
        Assert.Equal(location, await CreateTransfer(f, input, client)); Assert.Equal(before, f.Snapshot()); Assert.Equal(0L, f.App.Database.Scalar("SELECT count(*) FROM ledger_transfers"));
    }

    [Theory]
    [InlineData("role", 403)]
    [InlineData("mapping", 201)]
    [InlineData("unmapped", 201)]
    [InlineData("member", 404)]
    [InlineData("session", 401)]
    public async Task TransferCreateReplayRequiresCurrentWriterRoleWithoutRecheckingOwnership(string change, int status)
    {
        await using var f = await RecordApiFixture.Create();
        var input = TransferInput(f);
        input["toPaymentMethodId"] = D(await OwnTransferPayment(f));
        f.Role("Editor", f.Owner);
        var location = await CreateTransfer(f, input);
        f.App.Database.Execute(change switch
        {
            "role" => "UPDATE ledger_members SET role='Viewer'",
            "mapping" => $"UPDATE ledger_members SET person_id='{DbUuid(f.Other)}'",
            "unmapped" => "UPDATE ledger_members SET person_id=NULL",
            "member" => "DELETE FROM ledger_members",
            _ => "UPDATE auth_sessions SET revoked_at_utc=created_at_utc"
        });
        var before = f.Snapshot();
        using var response = await f.Client.PostBusinessAsync(TransferRoot(f), input);

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(status == 201 ? location : null, response.Headers.Location?.ToString());
        Assert.Equal(before, f.Snapshot());

        if (status == 201)
        {
            input["requestId"] = D(Guid.NewGuid());
            await TransferCreateError(f, input, 403);
            Assert.Equal(before, f.Snapshot());
        }
    }

    [Theory]
    [InlineData("ledger_transfers")] [InlineData("operation_requests")]
    public async Task TransferCreateFailureAtEitherInsertRollsBackBothRecords(string table)
    {
        await using var f = await RecordApiFixture.Create(); var input = TransferInput(f); f.App.Database.Execute($"CREATE TRIGGER transfer_fail BEFORE INSERT ON {table} BEGIN SELECT RAISE(ABORT,'synthetic_failure'); END"); var before = f.Snapshot();
        StoreProblemAssertions.AssertInternalError(await TransferCreateError(f, input, 500));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("ledger_transfers", "role", 403)] [InlineData("operation_requests", "role", 403)]
    [InlineData("ledger_transfers", "mapping", 403)] [InlineData("operation_requests", "mapping", 403)]
    [InlineData("ledger_transfers", "member", 404)] [InlineData("operation_requests", "member", 404)]
    [InlineData("ledger_transfers", "session", 401)] [InlineData("operation_requests", "session", 401)]
    [InlineData("ledger_transfers", "payment-from", 400)] [InlineData("operation_requests", "payment-to", 400)]
    [InlineData("ledger_transfers", "person-from", 400)] [InlineData("operation_requests", "person-to", 400)]
    public async Task TransferCreateRechecksCurrentRightsAndBothMastersBeforeCommit(string table, string change, int status)
    {
        await using var f = await RecordApiFixture.Create(); var input = TransferInput(f); input["toPaymentMethodId"] = D(await OwnTransferPayment(f)); f.Role("Editor", f.Owner);
        var mutation = change switch
        {
            "role" => "UPDATE ledger_members SET role='Viewer'", "mapping" => $"UPDATE ledger_members SET person_id='{DbUuid(f.Other)}'", "member" => "DELETE FROM ledger_members",
            "session" => "UPDATE auth_sessions SET revoked_at_utc=created_at_utc",
            "payment-from" => $"UPDATE ledger_payment_methods SET valid_to='2026-11-09' WHERE id='{DbUuid(f.Payment)}'",
            "payment-to" => $"UPDATE ledger_payment_methods SET valid_to='2026-11-09' WHERE id='{DbUuid(input["toPaymentMethodId"]!.GetValue<string>())}'",
            _ => $"UPDATE ledger_people SET valid_to='2026-11-09' WHERE id='{DbUuid(f.Owner)}'"
        };
        f.App.Database.Execute($"CREATE TRIGGER transfer_mutate AFTER INSERT ON {table} BEGIN {mutation}; END"); var before = f.Snapshot();
        var error = await TransferCreateError(f, input, status); Assert.Null(error["latest"]); Assert.False(error.ContainsKey("reason")); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferCreateRechecksOwnerAfterOperationRecordInsert()
    {
        await using var f = await RecordApiFixture.Create(); var input = TransferInput(f); input["toPaymentMethodId"] = D(await OwnTransferPayment(f)); f.Role("Editor", f.Owner);
        var mutation = new TransferOwnerMutation(f.Other, f.Payment);
        using var host = f.App.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddDbContext<ApiDbContext>(options => options.AddInterceptors(mutation))));
        using var client = f.App.Client(host); await f.App.LoginAsync(client); await LoginTestApp.CsrfAsync(client); var before = f.Snapshot(); mutation.Armed = true;
        await TransferCreateError(f, input, 403, client); Assert.False(mutation.Armed); Assert.Equal(before, f.Snapshot());
    }

}
