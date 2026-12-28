using System.Net;
using System.Text;
using System.Text.Json;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class LedgerClientTests
{
    public static TheoryData<string, string> ManagementResponseCases()
    {
        var cases = new TheoryData<string, string>();
        foreach (var operation in new[] { "open-last", "open", "people", "categories", "payments", "members" })
            foreach (var response in new[] { "valid-zstd", "wrong-status", "wrong-media", "duplicate", "invalid-extension" })
                cases.Add(operation, response);
        return cases;
    }

    [Theory]
    [MemberData(nameof(ManagementResponseCases))]
    public async Task ManagementReadsOnlyAdoptValidatedResponses(string operation, string response)
    {
        var actor = Guid.NewGuid();
        var row = First with { Role = LedgerRole.Admin };
        object value = operation switch
        {
            "open-last" => new { ledger = row },
            "open" => row,
            "people" => new PeopleInfo([], OrderRevision),
            "categories" => new CategoriesInfo([], OrderRevision),
            "payments" => new PaymentMethodsInfo([], []),
            _ => new MembersInfo([new(actor, "管理者", LedgerRole.Admin, null, Guid.NewGuid())])
        };
        var document = JsonSerializer.Serialize(value, BusinessResponseJson.Options);
        var extra = response switch
        {
            "valid-zstd" => new string('x', 70_000),
            "duplicate" => "\",\"note\":\"",
            "invalid-extension" => "\\uD800",
            _ => "ok"
        };
        var bytes = Encoding.UTF8.GetBytes(document[..^1] + ",\"note\":\"" + extra + "\"}");
        using var fixture = new Fixture(request =>
        {
            Assert.Equal("zstd, identity", request.Headers.AcceptEncoding.ToString());
            var message = LedgerBody(response == "valid-zstd" ? CompressLedgerBody(bytes) : bytes,
                response == "wrong-status" ? HttpStatusCode.Accepted : HttpStatusCode.OK,
                response == "valid-zstd" ? "zstd" : null);
            if (response == "wrong-media")
                message.Content.Headers.ContentType = new("text/html");
            return message;
        });

        Task Read() => operation switch
        {
            "open-last" => fixture.Api.StartLedgersAsync(),
            "open" => fixture.Api.OpenLedgerAsync(row.LedgerId),
            "people" => fixture.Api.ListPeopleAsync(row.LedgerId),
            "categories" => fixture.Api.ListCategoriesAsync(row.LedgerId),
            "payments" => fixture.Api.ListPaymentMethodsAsync(row.LedgerId),
            _ => fixture.Api.ListMembersAsync(row.LedgerId, actor)
        };

        if (response == "valid-zstd")
        {
            await Read();
            if (operation is "open-last" or "open")
                Assert.Equal(new PeoplePermissions(LedgerRole.Admin, row.MyPersonId), fixture.Api.LedgerPermissions(row.LedgerId));
        }
        else
        {
            await Assert.ThrowsAsync<ApiConnectionException>(Read);
            Assert.Null(fixture.Api.LedgerPermissions(row.LedgerId));
            Assert.Null(fixture.Api.CachedPeople(row.LedgerId));
            Assert.Null(fixture.Api.CachedCategories(row.LedgerId));
            Assert.Null(fixture.Api.CachedPayments(row.LedgerId));
        }
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData("list", false)]
    [InlineData("cancel", false)]
    [InlineData("issue", false)]
    [InlineData("list", true)]
    [InlineData("cancel", true)]
    [InlineData("issue", true)]
    public async Task InvitationsNeverAdvertiseOrAdoptCompressedResponses(string operation, bool compressed)
    {
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var body = operation == "issue" ? new
        {
            invitationId = id,
            invitations = new[] { new { invitationId = id, createdAtUtc = now, expiresAtUtc = now.AddDays(1) } },
            url = (string?)null
        } : (object)new { invitations = Array.Empty<object>() };
        var json = JsonSerializer.Serialize(body, BusinessResponseJson.Options);
        var bytes = Encoding.UTF8.GetBytes(json + new string(' ', 70_000));
        using var fixture = new Fixture(request =>
        {
            Assert.Empty(request.Headers.AcceptEncoding);
            return LedgerBody(compressed ? CompressLedgerBody(bytes) : bytes, HttpStatusCode.OK, compressed ? "zstd" : null);
        });
        Task Send() => operation switch
        {
            "list" => fixture.Api.ListInvitationsAsync(First.LedgerId),
            "cancel" => fixture.Api.CancelLedgerInvitationAsync(First.LedgerId, id),
            _ => fixture.Api.CreateInvitationAsync(First.LedgerId, new(), default, null, replay: true)
        };
        if (compressed)
            await Assert.ThrowsAsync<ApiConnectionException>(Send);
        else
            await Send();
        Assert.Single(fixture.Requests);
    }
}
