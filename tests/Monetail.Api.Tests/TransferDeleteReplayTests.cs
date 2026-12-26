using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class TransferDeleteApiTests
{
    [Fact]
    public async Task TransferDeleteReplaySurvivesRestartAndUuidCaseChangesWithoutWriting()
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferDeleteInput(f, path); await DeleteTransfer(f, path, input);
        using var host = f.App.NewFactory(); using var client = f.App.Client(host); await f.App.LoginAsync(client); await LoginTestApp.CsrfAsync(client);
        foreach (var field in new[] { "requestId", "revision" }) input[field] = Guid.Parse(input[field]!.GetValue<string>()).ToString("N").ToUpperInvariant();
        var before = f.Snapshot(); await DeleteTransfer(f, path, input, client); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("receipt")]
    [InlineData("transfer")]
    public async Task DeleteReplaysPreviouslyRecordedJsonRequests(string kind)
    {
        await using var f = await RecordApiFixture.Create();
        var id = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var key = Guid.NewGuid();
        // 旧JSON方式の成功記録と同じ、対象3値の小文字N形式のJSON配列をハッシュ化する。
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"[\"{Guid.Parse(f.Ledger):N}\",\"{id:N}\",\"{revision:N}\"]")));
        f.App.Database.Execute($"""
            INSERT INTO operation_requests(request_id, operation_type, actor_auth_user_id, request_hash, result_id, created_at_utc)
            SELECT '{DbUuid(key)}', '{kind}.delete', created_by_auth_user_id, X'{hash}', '{DbUuid(id)}', created_at_utc
            FROM ledgers WHERE id='{DbUuid(f.Ledger)}';
            """);
        var before = f.Snapshot();
        var path = $"/ledgers/{Guid.Parse(f.Ledger):N}/{kind}s/{id:N}";
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"{path}?REVISION={revision:N}");
        request.Headers.TryAddWithoutValidation("Idempotency-Key", $"\"{key:N}\"");
        using var replay = await f.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, replay.StatusCode);
        using var mismatch = new HttpRequestMessage(HttpMethod.Delete, $"{path}?revision={Guid.NewGuid():D}");
        mismatch.Headers.TryAddWithoutValidation("Idempotency-Key", $"\"{key:D}\"");
        using var conflict = await f.Client.SendAsync(mismatch);
        Assert.Equal(422, (int)conflict.StatusCode);
        var problem = await conflict.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(BusinessRequest.ConflictType, problem!["type"]!.GetValue<string>());
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("Admin", true, 204)] [InlineData("Editor", true, 204)] [InlineData("Viewer", true, 403)] [InlineData("Editor", false, 404)]
    public async Task TransferDeleteReplayUsesCurrentRoleAndParticipationOnly(string role, bool member, int status)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferDeleteInput(f, path); await DeleteTransfer(f, path, input);
        if (member) f.Role(role, f.Other); else f.App.Database.Execute("DELETE FROM ledger_members"); var before = f.Snapshot();
        if (status == 204) await DeleteTransfer(f, path, input); else { var error = await TransferDeleteError(f, path, input, status); Assert.Null(error["latest"]); }
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferDeleteReplayRejectsExpiredAuthentication()
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferDeleteInput(f, path); await DeleteTransfer(f, path, input); f.App.Time.Advance(TimeSpan.FromDays(15)); var before = f.Snapshot();
        using var response = await SendTransferDelete(f.Client, path, input); Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("revision")] [InlineData("transfer")] [InlineData("ledger")] [InlineData("operation")]
    public async Task TransferDeleteRequestIdBindsRevisionTargetLedgerAndOperation(string kind)
    {
        await using var f = await RecordApiFixture.Create(); var create = TransferInput(f); var path = await CreateTransfer(f, create); var input = await TransferDeleteInput(f, path);
        if (kind == "operation") input["requestId"] = create["requestId"]!.GetValue<string>();
        else
        {
            await DeleteTransfer(f, path, input);
            if (kind == "revision") input["revision"] = Guid.NewGuid().ToString("D");
            if (kind == "transfer") path = TransferRoot(f) + "/" + Guid.NewGuid();
            if (kind == "ledger")
            {
                using var response = await f.Client.PostBusinessAsync("/ledgers", new { requestId = Guid.NewGuid(), name = "別家計簿" }); Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                var ledger = (await response.ReadCreatedLedgerAsync()).LedgerId.ToString("D"); path = $"/ledgers/{D(ledger)}/transfers/{path.Split('/').Last()}";
            }
        }
        var before = f.Snapshot(); var error = await TransferDeleteError(f, path, input, 422); Assert.Equal(BusinessRequest.ConflictType, error["type"]!.GetValue<string>()); Assert.Null(error["latest"]); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferDeleteRequestIdCannotBeReusedByAnotherActor()
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferDeleteInput(f, path); await DeleteTransfer(f, path, input); var account = await f.App.AddAccountAsync();
        f.App.Database.Execute($"INSERT INTO ledger_members(ledger_id,auth_user_id, display_order,role,joined_at_utc,revision) VALUES('{DbUuid(f.Ledger)}','{account.UserId}', 0,'Admin','2026-11-10','{DbUuid(Guid.NewGuid())}')");
        using var client = f.App.Client(); var options = await f.App.BeginAsync(client); using var login = await f.App.VerifyAsync(client, f.App.AssertionFor(options, account.UserId, account.CredentialId)); Assert.Equal(HttpStatusCode.NoContent, login.StatusCode); await LoginTestApp.CsrfAsync(client); var before = f.Snapshot();
        Assert.Equal(BusinessRequest.ConflictType, (await TransferDeleteError(f, path, input, 422, client))["type"]!.GetValue<string>()); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task TransferDeleteConcurrentRequestsRemoveAndRecordOnlyOnce(bool sameRequest)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var a = await TransferDeleteInput(f, path); var b = a.DeepClone().AsObject(); if (!sameRequest) b["requestId"] = Guid.NewGuid().ToString("D");
        var responses = await Task.WhenAll(SendTransferDelete(f.Client, path, a), SendTransferDelete(f.Client, path, b));
        try
        {
            Assert.Equal(sameRequest ? new[] { 204, 204 } : [204, 404], responses.Select(r => (int)r.StatusCode).Order());
            foreach (var response in responses.Where(r => r.IsSuccessStatusCode)) Assert.Empty(await response.Content.ReadAsStringAsync());
        }
        finally { foreach (var response in responses) response.Dispose(); }
        Assert.Equal(0L, f.App.Database.Scalar("SELECT count(*) FROM ledger_transfers")); Assert.Equal(1L, f.App.Database.Scalar("SELECT count(*) FROM operation_requests WHERE operation_type='transfer.delete'"));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task TransferDeleteAndPutHaveOnlyOneWinnerAndNeverPartiallyCommit(bool sameRequest)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var delete = await TransferDeleteInput(f, path); var update = await TransferUpdateInput(f, path); update["amount"] = 2; if (sameRequest) update["requestId"] = delete["requestId"]!.GetValue<string>();
        var responses = await Task.WhenAll(SendTransferDelete(f.Client, path, delete), f.Client.PutBusinessAsync(path, update));
        try
        {
            var removed = responses[0].StatusCode == HttpStatusCode.NoContent;
            if (removed) Assert.Equal(sameRequest ? 422 : 404, (int)responses[1].StatusCode);
            else { Assert.Equal(sameRequest ? (HttpStatusCode)422 : HttpStatusCode.Conflict, responses[0].StatusCode); Assert.Equal(HttpStatusCode.NoContent, responses[1].StatusCode); Assert.Equal(2, (await StoredTransfer(f)).Amount); }
            var conflict = responses.FirstOrDefault(r => (int)r.StatusCode is 409 or 422);
            if (conflict is not null)
            {
                Assert.Equal("application/problem+json", conflict.Content.Headers.ContentType?.MediaType);
                var problem = (await conflict.Content.ReadFromJsonAsync<JsonObject>())!;
                if (sameRequest) Assert.Equal(BusinessRequest.ConflictType, problem["type"]!.GetValue<string>());
                else RecordRevisionAssertions.Check(problem);
            }
            Assert.Equal(removed ? 0L : 1L, f.App.Database.Scalar("SELECT count(*) FROM ledger_transfers"));
        }
        finally { foreach (var response in responses) response.Dispose(); }
        Assert.Equal(1L, f.App.Database.Scalar("SELECT count(*) FROM operation_requests WHERE operation_type IN ('transfer.delete','transfer.update')"));
    }
}
