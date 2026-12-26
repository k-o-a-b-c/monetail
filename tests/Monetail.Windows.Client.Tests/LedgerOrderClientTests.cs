using Monetail.Domain.Ledgers;
using System.Net;
using System.Text;
using System.Text.Json;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class LedgerClientTests
{
    [Theory]
    [InlineData(LedgerRole.Admin)]
    [InlineData(LedgerRole.Viewer)]
    public async Task RecoveryUsesOnlyTheOpenedMembershipFromTheSameList(LedgerRole role)
    {
        var opened = First with { Role = role, MyPersonId = Guid.NewGuid() };
        using var fixture = new Fixture(_ => Json(new LedgerList([Second, opened], OrderRevision)));
        Assert.Null(fixture.Api.LedgerPermissions(opened.LedgerId));

        var latest = await fixture.Api.ReadAccountOrderRecoveryAsync(opened.LedgerId);

        Assert.Equal([Second, opened], latest.Ledgers);
        Assert.Equal(new PeoplePermissions(role, opened.MyPersonId), fixture.Api.LedgerPermissions(opened.LedgerId));
        Assert.Equal(role == LedgerRole.Admin, fixture.Api.AdminAccessVersion(opened.LedgerId).HasValue);
        Assert.Null(fixture.Api.LedgerPermissions(Second.LedgerId));
        Assert.Equal((HttpMethod.Get, "/ledgers"), Assert.Single(fixture.Requests));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryDoesNotActivateAnotherLedgerWhenNoOpenedMembershipIsAvailable(bool previouslyOpened)
    {
        using var fixture = new Fixture(_ => Json(new LedgerList([Second], OrderRevision)));

        var latest = await fixture.Api.ReadAccountOrderRecoveryAsync(previouslyOpened ? First.LedgerId : null);

        Assert.Equal(Second, Assert.Single(latest.Ledgers));
        Assert.Equal(previouslyOpened ? new PeoplePermissions(null, null) : null, fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.Null(fixture.Api.LedgerPermissions(Second.LedgerId));
        Assert.Equal((HttpMethod.Get, "/ledgers"), Assert.Single(fixture.Requests));
    }

    [Theory]
    [InlineData("login")]
    [InlineData("switch")]
    [InlineData("update-permission")]
    public async Task LateOrderRecoveryCannotRestoreStalePermissions(string change)
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fixture = new Fixture(_ => response.Task);
        var stale = First with { Role = LedgerRole.Admin };
        var cache = fixture.Api.Masters;
        var pending = fixture.Api.ReadAccountOrderRecoveryAsync(stale.LedgerId);
        Assert.Equal((HttpMethod.Get, "/ledgers"), Assert.Single(fixture.Requests));
        if (change == "login")
            cache.Clear();
        else
            cache.Activate(cache.Capture(), change == "switch" ? Second : First, default);
        response.SetResult(Json(new LedgerList([stale, Second], OrderRevision)));

        if (change == "login")
            await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => pending);
        else
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        Assert.Null(fixture.Api.AdminAccessVersion(stale.LedgerId));
        Assert.Equal(change == "update-permission" ? new PeoplePermissions(First.Role, First.MyPersonId) : null,
            fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.Equal(change == "switch" ? new PeoplePermissions(Second.Role, Second.MyPersonId) : null,
            fixture.Api.LedgerPermissions(Second.LedgerId));
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task OrderPutSendsTheAccountOrderWithoutOpeningOrRefreshingALedger(int count)
    {
        var rows = new[] { Second, First }.Take(count).ToArray();
        var sentRevision = Guid.NewGuid();
        using var fixture = new Fixture(async request =>
        {
            Assert.Equal("zstd, identity", request.Headers.AcceptEncoding.ToString());
            Assert.False(request.Headers.Contains("Idempotency-Key"));
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            using var json = JsonDocument.Parse(await request.Content.ReadAsByteArrayAsync());
            Assert.Equal(["revision", "ledgerIds"], json.RootElement.EnumerateObject().Select(p => p.Name));
            Assert.Equal(sentRevision.ToString("D"), json.RootElement.GetProperty("revision").GetString());
            Assert.Equal(rows.Select(row => row.LedgerId.ToString("D")),
                json.RootElement.GetProperty("ledgerIds").EnumerateArray().Select(id => id.GetString()));
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { ledgers = rows, orderRevision = OrderRevision, extra = "拡張" },
                BusinessResponseJson.Options);
            return LedgerBody(CompressLedgerBody(payload), HttpStatusCode.OK, "zstd");
        });

        var result = await fixture.Api.SaveLedgerOrderAsync(sentRevision, rows.Select(row => row.LedgerId).ToArray());

        Assert.Equal(rows, result.Ledgers);
        Assert.Equal(OrderRevision, result.OrderRevision);
        Assert.Equal((HttpMethod.Put, "/ledgers/order"), Assert.Single(fixture.Requests));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrderConflictAcceptsTheCurrentMembershipEvenWhenItIsEmpty(bool empty)
    {
        LedgerInfo[] latest = empty ? [] : [Second];
        using var fixture = new Fixture(_ => RecordRevisionResponse.Row(new LedgerList(latest, OrderRevision)));

        var error = await Assert.ThrowsAsync<LedgerOrderConflictException>(() =>
            fixture.Api.SaveLedgerOrderAsync(Guid.NewGuid(), [First.LedgerId]));

        Assert.Equal(latest, error.Latest.Ledgers);
        Assert.Equal(OrderRevision, error.Latest.OrderRevision);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData("wrong-order")]
    [InlineData("extra")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("201")]
    [InlineData("media")]
    [InlineData("charset")]
    [InlineData("unicode")]
    public async Task InvalidOrderSuccessDoesNotConfirmTheWrite(string defect)
    {
        LedgerInfo[] rows = defect switch
        {
            "wrong-order" => [First, Second],
            "extra" => [Second, First, First with { LedgerId = Guid.NewGuid() }],
            "missing" => [Second],
            "duplicate" => [Second, Second],
            _ => [Second, First]
        };
        var json = JsonSerializer.Serialize(new { ledgers = rows, orderRevision = OrderRevision, extra = "~" }, BusinessResponseJson.Options);
        using var fixture = new Fixture(_ =>
        {
            var response = LedgerBody(Encoding.UTF8.GetBytes(defect == "unicode" ? json.Replace("~", "\\uD800") : json),
                defect == "201" ? HttpStatusCode.Created : HttpStatusCode.OK, null);
            if (defect == "media")
                response.Content.Headers.ContentType = new("text/html");
            if (defect == "charset")
                response.Content.Headers.ContentType!.CharSet = "utf-16";
            return response;
        });

        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.SaveLedgerOrderAsync(Guid.NewGuid(), [Second.LedgerId, First.LedgerId]));
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData("missing-latest")]
    [InlineData("same-revision")]
    [InlineData("missing-list")]
    [InlineData("duplicate-id")]
    [InlineData("status")]
    [InlineData("media")]
    [InlineData("charset")]
    [InlineData("field")]
    [InlineData("extension-duplicate")]
    [InlineData("key-unicode")]
    [InlineData("unicode")]
    public async Task InvalidOrderConflictDoesNotSupplyLatestOrConfirmTheWrite(string defect)
    {
        using var fixture = new Fixture(_ => RecordRevisionResponse.Row(defect == "missing-list" ? (object)First :
            new LedgerList(defect == "duplicate-id" ? [Second, Second] : [Second],
                defect == "same-revision" ? OrderRevision : Guid.NewGuid()), variant: defect));

        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.SaveLedgerOrderAsync(OrderRevision, [First.LedgerId]));
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(413)]
    [InlineData(415)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task OrderPutRecognizesOnlyOperationAppropriateDefiniteRejections(int status)
    {
        using var fixture = new Fixture(_ => status switch
        {
            400 => InputProblemResponse.Create("ledgerIds"),
            503 => StoreProblemResponse.Create(),
            _ => new((HttpStatusCode)status)
        });

        var error = await Assert.ThrowsAsync<LedgerRequestException>(() => fixture.Api.SaveLedgerOrderAsync(OrderRevision, [First.LedgerId]));
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(413)]
    [InlineData(415)]
    [InlineData(422)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task MislabelledOrderConflictCannotConfirmRejection(int status)
    {
        using var fixture = new Fixture(_ => RecordRevisionResponse.Row(new LedgerList([], Guid.NewGuid()), status));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.SaveLedgerOrderAsync(OrderRevision, [First.LedgerId]));
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData("forbidden")]
    [InlineData("not_found")]
    [InlineData("request_conflict")]
    [InlineData("duplicate_name")]
    [InlineData("empty-503")]
    [InlineData("empty-json-429")]
    public async Task UnrelatedProblemsCannotEndAnAccountOrderWrite(string defect)
    {
        using var fixture = new Fixture(_ => defect switch
        {
            "forbidden" => ForbiddenProblemResponse.Create(),
            "not_found" => IndividualFailure(HttpStatusCode.NotFound),
            "request_conflict" => RequestConflictResponse.Create(),
            "duplicate_name" => MasterConflictProblemResponse.Create("duplicate_name"),
            "empty-503" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            _ => LedgerBody([], HttpStatusCode.TooManyRequests, null)
        });

        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.SaveLedgerOrderAsync(OrderRevision, [First.LedgerId]));
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task AValidOrderProblemIsNotAcceptedForListingOrCreatingLedgers()
    {
        using var fixture = new Fixture(_ => RecordRevisionResponse.Row(new LedgerList([First], Guid.NewGuid())));

        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListLedgersAsync());
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(new("家計簿")));

        Assert.Equal([(HttpMethod.Get, "/ledgers"), (HttpMethod.Post, "/ledgers")], fixture.Requests);
    }

    [Fact]
    public async Task OrderPutMeasuresItsActualUtf8PayloadBeforeSending()
    {
        var ids = Enumerable.Range(0, 1679).Select(_ => Guid.NewGuid()).ToArray();
        using var fixture = new Fixture(async request =>
        {
            Assert.Equal(65_507, (await request.Content!.ReadAsByteArrayAsync()).Length);
            return InputProblemResponse.Create("ledgerIds");
        });

        var tooLarge = await Assert.ThrowsAsync<LedgerRequestException>(() => fixture.Api.SaveLedgerOrderAsync(OrderRevision, ids));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Empty(fixture.Requests);

        var fits = await Assert.ThrowsAsync<LedgerRequestException>(() => fixture.Api.SaveLedgerOrderAsync(OrderRevision, ids[..^1]));
        Assert.Equal(HttpStatusCode.BadRequest, fits.StatusCode);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OversizedDecodedOrderSuccessOrConflictCannotCompleteTheWrite(bool conflict)
    {
        var bytes = new byte[MaximumLedgerResponse + 1];
        bytes.AsSpan().Fill((byte)' ');
        if (conflict)
        {
            using var source = RecordRevisionResponse.Row(new LedgerList([], Guid.NewGuid()));
            (await source.Content.ReadAsByteArrayAsync()).CopyTo(bytes, 0);
        }
        else
        {
            JsonSerializer.SerializeToUtf8Bytes(new LedgerList([], Guid.NewGuid()), BusinessResponseJson.Options).CopyTo(bytes, 0);
        }
        using var fixture = new Fixture(_ =>
        {
            var response = LedgerBody(CompressLedgerBody(bytes), conflict ? HttpStatusCode.Conflict : HttpStatusCode.OK, "zstd", knownLength: false);
            if (conflict)
                response.Content.Headers.ContentType = new("application/problem+json");
            return response;
        });

        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.SaveLedgerOrderAsync(OrderRevision, []));
        Assert.Single(fixture.Requests);
    }
}
