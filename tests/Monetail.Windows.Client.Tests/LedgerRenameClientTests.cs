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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RenameSendsTheSelectedIdAndRowRevisionAndAdoptsTheReturnedWholeList(bool unchanged)
    {
        var row = Second with { Role = LedgerRole.Admin, Name = "共通 名" };
        var opened = First with { Name = row.Name };
        var revision = unchanged ? row.Revision : Guid.NewGuid();
        using var f = new Fixture(async request =>
        {
            Assert.False(request.Headers.Contains("Idempotency-Key"));
            Assert.Equal("zstd, identity", request.Headers.AcceptEncoding.ToString());
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            using var json = JsonDocument.Parse(await request.Content.ReadAsByteArrayAsync());
            Assert.Equal(2, json.RootElement.EnumerateObject().Count());
            Assert.Equal(revision.ToString("D"), json.RootElement.GetProperty("revision").GetString());
            Assert.Equal(row.Name, json.RootElement.GetProperty("name").GetString());
            using var source = Json(new { ledgers = new[] { opened, row }, orderRevision = OrderRevision, extension = new { nested = "拡張" } });
            return CompressedRenameResponse(await source.Content.ReadAsByteArrayAsync());
        });
        var cache = f.Api.Masters;
        cache.Activate(cache.Capture(), opened, default);

        var result = await f.Api.RenameLedgerAsync(row.LedgerId, revision, " 共\r\n通 名　");

        Assert.Equal([opened, row], result.Ledgers);
        Assert.Equal(OrderRevision, result.OrderRevision);
        Assert.Equal((HttpMethod.Patch, $"/ledgers/{row.LedgerId:D}"), Assert.Single(f.Requests));
        Assert.Equal(new PeoplePermissions(opened.Role, opened.MyPersonId), f.Api.LedgerPermissions(opened.LedgerId));
        Assert.Null(f.Api.LedgerPermissions(row.LedgerId));
    }

    [Fact]
    public async Task InvalidRenameIsRejectedBeforeSending()
    {
        using var f = new Fixture(_ => Json(First));
        await Assert.ThrowsAsync<FormatException>(() => f.Api.RenameLedgerAsync(First.LedgerId, First.Revision, " \r\n "));
        await Assert.ThrowsAsync<FormatException>(() => f.Api.RenameLedgerAsync(First.LedgerId, First.Revision, new string('a', 101)));
        Assert.Empty(f.Requests);
    }

    [Theory]
    [InlineData("missing-target")]
    [InlineData("wrong-name")]
    [InlineData("wrong-role")]
    [InlineData("duplicate-target")]
    [InlineData("missing-order-revision")]
    [InlineData("201")]
    [InlineData("media")]
    [InlineData("charset")]
    [InlineData("duplicate-extension")]
    [InlineData("unknown-unicode")]
    [InlineData("broken-zstd")]
    public async Task AbnormalRenameCannotCompleteAndExplicitRetryUsesTheSamePathAndBytes(string defect)
    {
        var target = First with { Role = LedgerRole.Admin, Name = "new" };
        var revision = Guid.NewGuid();
        var writes = new List<(Uri?, string)>();
        using var f = new Fixture(async request =>
        {
            Assert.Equal(HttpMethod.Patch, request.Method);
            Assert.False(request.Headers.Contains("Idempotency-Key"));
            writes.Add((request.RequestUri, await request.Content!.ReadAsStringAsync()));
            if (writes.Count > 1)
                return Json(new LedgerList([Second, target], OrderRevision));

            LedgerInfo[] rows = defect switch
            {
                "missing-target" => [Second with { Name = target.Name }],
                "wrong-name" => [target with { Name = "other" }, Second with { Name = target.Name }],
                "wrong-role" => [target with { Role = LedgerRole.Editor }],
                "duplicate-target" => [target, target],
                _ => [target]
            };
            var json = JsonSerializer.Serialize(new { ledgers = rows, orderRevision = OrderRevision, extra = "~" }, BusinessResponseJson.Options);
            json = defect switch
            {
                "missing-order-revision" => json.Replace("orderRevision", "removed"),
                "duplicate-extension" => json.Replace("\"extra\":", "\"extra\":null,\"extra\":"),
                "unknown-unicode" => json.Replace("~", "\\uD800"),
                _ => json
            };
            var response = LedgerBody(Encoding.UTF8.GetBytes(json), defect == "201" ? HttpStatusCode.Created : HttpStatusCode.OK,
                defect == "broken-zstd" ? "zstd" : null);
            if (defect == "media")
                response.Content.Headers.ContentType = new("text/html");
            if (defect == "charset")
                response.Content.Headers.ContentType!.CharSet = "utf-16";
            return response;
        });

        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.RenameLedgerAsync(target.LedgerId, revision, target.Name));
        Assert.Single(writes);
        var retried = await f.Api.RenameLedgerAsync(target.LedgerId, revision, target.Name);
        Assert.Equal([Second, target], retried.Ledgers);
        Assert.Equal(2, writes.Count);
        Assert.Equal(writes[0], writes[1]);
    }

    [Fact]
    public async Task RenameConflictReturnsOnlyTheValidatedCurrentRowWithoutReadingOrApplyingIt()
    {
        var target = Second with { Role = LedgerRole.Admin, MyPersonId = Guid.NewGuid() };
        using var f = new Fixture(_ => RecordRevisionResponse.Row(target));
        var cache = f.Api.Masters;
        cache.Activate(cache.Capture(), First, default);

        var error = await Assert.ThrowsAsync<LedgerRenameConflictException>(() => f.Api.RenameLedgerAsync(target.LedgerId, Guid.NewGuid(), "修正"));

        Assert.Equal(target, error.Latest);
        Assert.Null(f.Api.LedgerPermissions(target.LedgerId));
        Assert.Equal(new PeoplePermissions(First.Role, First.MyPersonId), f.Api.LedgerPermissions(First.LedgerId));
        Assert.Equal((HttpMethod.Patch, $"/ledgers/{target.LedgerId:D}"), Assert.Single(f.Requests));
    }

    [Theory]
    [InlineData("other-target")]
    [InlineData("same-revision")]
    [InlineData("order-latest")]
    [InlineData("wrong-role")]
    [InlineData("missing-latest")]
    [InlineData("status")]
    [InlineData("charset")]
    [InlineData("extension-duplicate")]
    [InlineData("unicode")]
    [InlineData("field")]
    public async Task InvalidRenameConflictIsNotConfirmed(string defect)
    {
        var target = First with { Role = LedgerRole.Admin };
        var latest = target with { Revision = Guid.NewGuid() };
        object row = defect switch
        {
            "other-target" => latest with { LedgerId = Second.LedgerId },
            "same-revision" => target,
            "order-latest" => new LedgerList([latest], OrderRevision),
            "wrong-role" => latest with { Role = LedgerRole.Viewer },
            _ => latest
        };
        using var f = new Fixture(_ => RecordRevisionResponse.Row(row, variant: defect));

        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.RenameLedgerAsync(target.LedgerId, target.Revision, "修正"));
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(400, "name")]
    [InlineData(400, null)]
    [InlineData(403, null)]
    [InlineData(404, null)]
    [InlineData(413, null)]
    [InlineData(415, null)]
    [InlineData(429, null)]
    [InlineData(503, null)]
    public async Task RenameRecognizesOnlyOperationSpecificDefiniteRejections(int status, string? field)
    {
        using var f = new Fixture(_ => status switch
        {
            400 => InputProblemResponse.Create(field),
            403 => ForbiddenProblemResponse.Create(),
            404 => IndividualFailure(HttpStatusCode.NotFound),
            503 => StoreProblemResponse.Create(),
            _ => new((HttpStatusCode)status)
        });

        var error = await Assert.ThrowsAsync<LedgerRequestException>(() => f.Api.RenameLedgerAsync(First.LedgerId, First.Revision, "修正"));

        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Equal(field, error.Field);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABodylessOrHtmlBoundaryForbiddenIsARejectionNotEvidenceOfMembershipLoss(bool html)
    {
        using var f = new Fixture(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = html ? new StringContent("<html>403</html>", Encoding.UTF8, "text/html") : null
        });
        var opened = First with { Role = LedgerRole.Admin };
        f.Api.Masters.Activate(f.Api.Masters.Capture(), opened, default);

        var error = await Assert.ThrowsAsync<LedgerRequestException>(() => f.Api.RenameLedgerAsync(opened.LedgerId, opened.Revision, "修正"));

        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.NotNull(f.Api.AdminAccessVersion(opened.LedgerId));
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task RenameChecksTheDecodedResponseLimitBeforeReturningTheList(int extra)
    {
        var row = First with { Role = LedgerRole.Admin, Name = "修正" };
        var payload = new byte[MaximumLedgerResponse + extra];
        payload.AsSpan().Fill((byte)' ');
        using var source = Json(new LedgerList([row], OrderRevision));
        (await source.Content.ReadAsByteArrayAsync()).CopyTo(payload, 0);
        using var f = new Fixture(_ => CompressedRenameResponse(payload));

        if (extra == 0)
            Assert.Equal(row, Assert.Single((await f.Api.RenameLedgerAsync(row.LedgerId, First.Revision, row.Name)).Ledgers));
        else
            await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.RenameLedgerAsync(row.LedgerId, First.Revision, row.Name));
        Assert.Single(f.Requests);
    }

    private static HttpResponseMessage CompressedRenameResponse(byte[] json) =>
        LedgerBody(CompressLedgerBody(json), HttpStatusCode.OK, "zstd", knownLength: false);

    [Theory]
    [InlineData("wrong-403")]
    [InlineData("empty-json-403")]
    [InlineData("wrong-404")]
    [InlineData("wrong-429")]
    [InlineData("duplicate-name")]
    [InlineData("request-conflict")]
    public async Task AnUnrelatedProblemIsNotADefiniteRenameRejection(string defect)
    {
        using var f = new Fixture(_ => defect switch
        {
            "wrong-403" => ForbiddenProblemResponse.Invalid("wrongStatus"),
            "empty-json-403" => LedgerBody([], HttpStatusCode.Forbidden, null),
            "wrong-404" => InvalidNotFound("wrongStatus"),
            "wrong-429" => RecordRevisionResponse.Row(First, status: 429),
            "duplicate-name" => MasterConflictProblemResponse.Create("duplicate_name"),
            _ => RequestConflictResponse.Create()
        });

        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.RenameLedgerAsync(First.LedgerId, First.Revision, "修正"));
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ATargetPermissionReadNeverSwitchesTheOpenLedger(bool sameLedger, bool removed)
    {
        var opened = First with { Role = LedgerRole.Admin };
        var target = (sameLedger ? First : Second) with { Role = LedgerRole.Viewer, MyPersonId = Guid.NewGuid() };
        using var f = new Fixture(_ => removed ? IndividualFailure(HttpStatusCode.NotFound) : Json(target));
        var cache = f.Api.Masters;
        cache.Activate(cache.Capture(), opened, default);
        var before = f.Api.AdminAccessVersion(opened.LedgerId);
        Assert.NotNull(before);

        if (removed)
        {
            var error = await Assert.ThrowsAsync<LedgerRequestException>(() => f.Api.ReadLedgerRenameTargetAsync(target.LedgerId, opened.LedgerId));
            Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
        }
        else
            Assert.Equal(target, await f.Api.ReadLedgerRenameTargetAsync(target.LedgerId, opened.LedgerId));

        if (sameLedger)
        {
            Assert.Null(f.Api.AdminAccessVersion(opened.LedgerId));
            Assert.Equal(removed ? new PeoplePermissions(null, null) : new(target.Role, target.MyPersonId), f.Api.LedgerPermissions(opened.LedgerId));
        }
        else
        {
            Assert.Equal(before, f.Api.AdminAccessVersion(opened.LedgerId));
            Assert.Equal(new PeoplePermissions(opened.Role, opened.MyPersonId), f.Api.LedgerPermissions(opened.LedgerId));
            Assert.Null(f.Api.LedgerPermissions(target.LedgerId));
        }
        Assert.Equal((HttpMethod.Get, $"/ledgers/{target.LedgerId:D}"), Assert.Single(f.Requests));
    }

    [Theory]
    [InlineData("wrong-id")]
    [InlineData("bad-not-found")]
    [InlineData("invalid-extension")]
    [InlineData("wrong-media")]
    public async Task InvalidRenameConfirmationDoesNotEstablishRemovalOrDowngrade(string defect)
    {
        var opened = First with { Role = LedgerRole.Admin };
        var viewer = opened with { Role = LedgerRole.Viewer };
        using var f = new Fixture(_ => defect switch
        {
            "wrong-id" => Json(Second),
            "bad-not-found" => InvalidNotFound("wrongStatus"),
            "invalid-extension" => LedgerBody(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(viewer, BusinessResponseJson.Options)[..^1] +
                ",\"extra\":\"\\uD800\"}"), HttpStatusCode.OK, null),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(viewer, BusinessResponseJson.Options)) }
        });
        f.Api.Masters.Activate(f.Api.Masters.Capture(), opened, default);

        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ReadLedgerRenameTargetAsync(opened.LedgerId, opened.LedgerId));

        Assert.NotNull(f.Api.AdminAccessVersion(opened.LedgerId));
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("conflict")]
    [InlineData("removed")]
    public async Task AChangedPermissionGenerationDiscardsLateRenameOrConfirmation(string reply)
    {
        var delayed = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var f = new Fixture(_ => delayed.Task);
        var opened = First with { Role = LedgerRole.Admin };
        var cache = f.Api.Masters;
        cache.Activate(cache.Capture(), opened, default);
        Task pending = reply == "removed" ? f.Api.ReadLedgerRenameTargetAsync(opened.LedgerId, opened.LedgerId) :
            f.Api.RenameLedgerAsync(opened.LedgerId, Guid.NewGuid(), opened.Name);
        Assert.Single(f.Requests);
        cache.Activate(cache.Capture(), Second, default);
        delayed.SetResult(reply switch
        {
            "removed" => IndividualFailure(HttpStatusCode.NotFound),
            "conflict" => RecordRevisionResponse.Row(opened),
            _ => Json(new LedgerList([opened], OrderRevision))
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(new PeoplePermissions(Second.Role, Second.MyPersonId), f.Api.LedgerPermissions(Second.LedgerId));
        Assert.Null(f.Api.LedgerPermissions(opened.LedgerId));
    }
}
