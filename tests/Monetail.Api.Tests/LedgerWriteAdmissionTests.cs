using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class CategoryApiTests
{
    [Theory]
    [InlineData("category", "logout", 201)]
    [InlineData("category", "disable", 201)]
    [InlineData("category", "demote", 403)]
    [InlineData("category", "remove", 404)]
    [InlineData("category-order", "demote", 403)]
    [InlineData("category-order", "logout", 200)]
    [InlineData("own-person", "unmap", 403)]
    [InlineData("own-person-date", "demote", 403)]
    [InlineData("payment", "unmap", 403)]
    [InlineData("ledger-create", "logout", 201)]
    [InlineData("invite", "demote", 403)]
    [InlineData("preview", "logout", 200)]
    [InlineData("accept", "logout", 200)]
    public async Task BusinessWriteUsesAdmissionIdentityAndAuthorizesAfterBodyRead(string operation, string change, int status)
    {
        await using var f = await RecordApiFixture.Create();
        var otherAdmin = await f.App.AddAccountAsync();
        var ledger = DbUuid(f.Ledger);
        f.App.Database.Execute($"INSERT INTO ledger_members(ledger_id,auth_user_id,display_order,role,joined_at_utc,revision) VALUES('{ledger}','{otherAdmin.UserId}',0,'Admin','2026-01-01','{DbUuid(Guid.NewGuid())}')");
        var root = $"/ledgers/{f.Ledger}";
        var key = Guid.NewGuid();
        var path = root + "/categories";
        var method = "POST";
        object body = CreateInput("追加", key);
        if (operation == "category-order")
        {
            path += "/order";
            method = "PUT";
            var order = f.App.Database.Scalar($"SELECT category_order_revision FROM ledgers WHERE id='{ledger}'");
            body = new { revision = Guid.Parse((string)order!), categoryIds = new[] { f.OtherCategory, f.Category } };
        }
        else if (operation is "own-person" or "own-person-date")
        {
            path = root + "/people/" + f.Owner;
            method = "PATCH";
            var editingDate = operation == "own-person-date";
            f.Role(editingDate ? "Admin" : "Editor", f.Owner);
            // 古い版でも、本文受信中に失った個別権限の拒否が先。
            body = editingDate ? new { revision = Guid.NewGuid(), validTo = (string?)null }
                : (object)new { revision = Guid.NewGuid(), name = "変更" };
        }
        else if (operation == "payment")
        {
            path = root + "/payment-methods";
            f.Role("Editor", f.Owner);
            body = new { requestId = key, ownerPersonId = f.Owner, name = "追加" };
        }
        else if (operation == "ledger-create")
        {
            path = "/ledgers";
            body = new { requestId = key, name = "追加" };
        }
        else if (operation == "invite")
        {
            path = root + "/invitations";
            body = new { requestId = key };
        }
        else if (operation is "preview" or "accept")
        {
            using var issued = await f.Client.PostBusinessAsync(root + "/invitations", new { requestId = key });
            Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
            var result = await issued.Content.ReadFromJsonAsync<JsonElement>();
            var url = new Uri(result.GetProperty("url").GetString()!);
            body = new { token = url.Fragment["#token=".Length..] };
            path = "/ledger-invitations/" + operation;
        }

        var filter = new DuringBusinessBodyRead(path);
        await using var factory = f.App.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(filter)));
        using var client = f.App.Client(factory);
        if (operation is "preview" or "accept")
        {
            var guest = await f.App.AddAccountAsync();
            var options = await f.App.BeginAsync(client);
            using var login = await f.App.VerifyAsync(client, f.App.AssertionFor(options, guest.UserId, guest.CredentialId));
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        }
        else
            client.DefaultRequestHeaders.Add("Cookie", f.App.SessionCookie.Split(';')[0]);
        await LoginTestApp.CsrfAsync(client);
        var businessTables = new[] { "ledgers", "ledger_account_state", "ledger_categories", "ledger_people", "ledger_payment_methods", "ledger_invitations", "operation_requests" };
        var before = f.App.Database.Snapshot(businessTables);
        filter.Change = async () =>
        {
            if (change == "logout")
            {
                using var logout = await client.PostAsync("/auth/logout", null);
                Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
            }
            else if (change == "disable")
                f.App.Database.Execute($"UPDATE AspNetUsers SET is_enabled=0 WHERE Id='{f.App.UserId}'");
            else if (change == "remove")
                f.App.Database.Execute($"DELETE FROM ledger_members WHERE ledger_id='{ledger}' AND auth_user_id='{f.App.UserId}'");
            else if (change == "demote")
                f.Role(operation == "own-person-date" ? "Editor" : "Viewer", f.Owner);
            else
                f.Role("Editor", f.Other);
        };

        using var request = BusinessRequest.Create(method, path, body);
        using var response = await client.SendAsync(request);
        Assert.Null(filter.Change);
        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        if (status is 403 or 404)
        {
            var error = await response.Content.ReadFromJsonAsync<JsonElement>();
            if (status == 403)
                ForbiddenAssertions.AssertResponse(response, error);
            else
                NotFoundAssertions.AssertResponse(response, error);
            Assert.Equal(before, f.App.Database.Snapshot(businessTables));
        }
        else
        {
            if (operation == "category" || operation == "ledger-create")
                Assert.Equal(1L, f.App.Database.Scalar($"SELECT COUNT(*) FROM operation_requests WHERE request_id='{DbUuid(key)}'"));
            if (operation is "preview" or "accept")
            {
                var result = await response.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(operation == "preview" ? "valid" : "joined", result.GetProperty("status").GetString());
            }
            using var next = await client.GetAsync("/ledgers");
            Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpeningLedgerConsultsSessionAndMembershipOnceAndNextRequestSeesExpiry(bool last)
    {
        await using var f = await Fixture.Create();
        var path = $"/ledgers/{f.Ledger}/open";
        using var first = await f.Client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var probe = new LedgerReadProbe();
        await using var factory = probe.Observe(f.App);
        using var reader = probe.Reader(f.App, factory);
        await LoginTestApp.CsrfAsync(reader);
        probe.Commands.Clear();
        probe.BeforeRead = sql =>
        {
            if (sql.Contains("\"ledger_members\"", StringComparison.Ordinal))
            {
                probe.BeforeRead = null;
                f.App.Time.Advance(TimeSpan.FromDays(15));
            }
            return Task.CompletedTask;
        };

        using var admitted = await reader.PostAsync(last ? "/ledgers/open-last" : path, null);
        Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
        var response = await admitted.Content.ReadFromJsonAsync<JsonElement>();
        var ledger = last ? response.GetProperty("ledger") : response;
        Assert.Equal(Guid.Parse(f.Ledger), ledger.GetProperty("ledgerId").GetGuid());
        Assert.Null(probe.BeforeRead);
        probe.AssertReads(1);
        using var next = await reader.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
    }

    [Theory]
    [InlineData("POST", 201, 2)]
    [InlineData("PATCH", 409, 2)]
    [InlineData("DELETE", 200, 1)]
    public async Task CategoryWriteChecksOnlyTheBodyGateAndTransactionMembership(string method, int status, int memberReads)
    {
        await using var f = await Fixture.Create();
        var row = await f.Category();
        var probe = new LedgerReadProbe();
        await using var factory = probe.Observe(f.App);
        using var client = probe.Reader(f.App, factory);
        await LoginTestApp.CsrfAsync(client);
        probe.Commands.Clear();
        var path = method == "POST" ? f.Root : f.Root + Path(row);
        var body = method switch
        {
            "POST" => CreateInput("野菜"),
            "PATCH" => new { revision = Guid.NewGuid(), name = "未保存" },
            _ => (object)new { revision = Revision(row) }
        };
        var response = await Send(client, method, path, body, status);
        if (status == 409)
            RecordRevisionAssertions.Check(response);
        probe.AssertReads(memberReads);
    }

    // 最初の本文チャンクを取得したとき、別の要求またはSQLite接続で変更を確定する。
    private sealed class DuringBusinessBodyRead(string path) : IStartupFilter
    {
        public Func<Task>? Change { get; set; }

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, run) =>
            {
                if (context.Request.Path != path || Change is null)
                {
                    await run(context);
                    return;
                }
                var original = context.Request.Body;
                context.Request.Body = new ObservedBody(original, this);
                try { await run(context); }
                finally { context.Request.Body = original; }
            });
            next(app);
        };

        private sealed class ObservedBody(Stream source, DuringBusinessBodyRead owner) : Stream
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                var count = await source.ReadAsync(buffer, cancellationToken);
                if (count > 0 && owner.Change is { } change)
                {
                    owner.Change = null;
                    await change();
                }
                return count;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void Flush() => throw new NotSupportedException();
        }
    }
}
