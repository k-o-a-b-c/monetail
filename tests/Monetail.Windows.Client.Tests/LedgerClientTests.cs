using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class LedgerClientTests
{
    private static readonly LedgerInfo First = new(Guid.NewGuid(), "同じ家計簿名", LedgerRole.Viewer, Guid.NewGuid(), null);
    private static readonly LedgerInfo Second = new(Guid.NewGuid(), "同じ家計簿名", LedgerRole.Editor, Guid.NewGuid(), null);

    private static readonly Guid OrderRevision = Guid.NewGuid();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MissingHistoryReturnsMembershipWithoutAutomaticallyOpeningAnyLedger(int count)
    {
        var rows = new[] { First, Second }.Take(count).ToArray();
        using var fixture = new Fixture(request => request.RequestUri!.AbsolutePath switch
        {
            "/ledgers/open-last" => Json(new { ledger = (LedgerInfo?)null }),
            "/ledgers" => Json(new LedgerList(rows, OrderRevision)),
            _ => throw new InvalidOperationException("Unexpected request")
        });
        var destination = await fixture.Api.StartLedgersAsync();
        Assert.Null(destination.Opened);
        Assert.Equal(rows, destination.List!.Ledgers);
        Assert.Equal(OrderRevision, destination.List.OrderRevision);
        Assert.Equal(new[] { (HttpMethod.Post, "/ledgers/open-last"), (HttpMethod.Get, "/ledgers") }, fixture.Requests);
        Assert.NotNull(fixture.Store.Current);
    }

    [Fact]
    public async Task LastOpenedIsOpenedInOneRequestWithoutAnotherIdLookup()
    {
        using var fixture = new Fixture(request => request.RequestUri!.AbsolutePath == "/ledgers/open-last"
            ? Json(new { ledger = First }) : Json(First));
        var destination = await fixture.Api.StartLedgersAsync();
        Assert.Equal(First, destination.Opened);
        Assert.Equal(new[] { "/ledgers/open-last" }, fixture.Requests.Select(row => row.Path));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"ledgers":[]}""")]
    [InlineData("""{"ledgers":[],"orderRevision":null}""")]
    [InlineData("""{"ledgers":[],"orderRevision":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"ledgers":null,"orderRevision":"2bdc5e16-a224-4b50-9c4a-47d5ddaf39ca"}""")]
    public async Task InvalidListEnvelopeIsNotUsableForReadingOrCreation(string json)
    {
        using var fixture = new Fixture(_ => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListLedgersAsync());
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(new("家計簿")));
        Assert.Equal([(HttpMethod.Get, "/ledgers"), (HttpMethod.Post, "/ledgers")], fixture.Requests);
    }

    [Fact]
    public async Task DuplicateLedgerIdsAndUnexpectedCreationSuccessStatusAreRejected()
    {
        using var fixture = new Fixture(request =>
        {
            var response = Json(new LedgerList(request.Method == HttpMethod.Get ? [First, First] : [First], OrderRevision));
            if (request.Method == HttpMethod.Post)
                response.StatusCode = HttpStatusCode.Accepted;
            return response;
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListLedgersAsync());
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(new("家計簿")));
        Assert.NotNull(fixture.Store.Current);
    }

    [Fact]
    public async Task RemovedPreviousSelectionReturnsMembershipAndOnlyExplicitOpeningWritesTheSelection()
    {
        using var fixture = new Fixture(request => request.RequestUri!.AbsolutePath switch
        {
            "/ledgers/open-last" => Json(new { ledger = (LedgerInfo?)null }),
            "/ledgers" => Json(new LedgerList([Second], OrderRevision)),
            var path when path == $"/ledgers/{Second.LedgerId:D}/open" => Json(Second),
            _ => throw new InvalidOperationException("Unexpected request")
        });
        var destination = await fixture.Api.StartLedgersAsync();
        Assert.Null(destination.Opened);
        Assert.Equal(new[] { Second }, destination.List!.Ledgers);
        Assert.Equal(new[] { (HttpMethod.Post, "/ledgers/open-last"), (HttpMethod.Get, "/ledgers") }, fixture.Requests);
        Assert.Equal(Second, await fixture.Api.OpenLedgerAsync(Second.LedgerId));
        Assert.Equal((HttpMethod.Post, $"/ledgers/{Second.LedgerId:D}/open"), fixture.Requests[2]);
        Assert.Equal(3, fixture.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task MembershipFailureDoesNotPretendThereAreNoLedgersOrDiscardAuthentication(HttpStatusCode status)
    {
        using var fixture = new Fixture(request => request.RequestUri!.AbsolutePath switch
        {
            "/ledgers/open-last" => Json(new { ledger = (LedgerInfo?)null }),
            "/ledgers" => new(status),
            _ => throw new InvalidOperationException("Unexpected request")
        });
        var tokens = fixture.Store.Current;
        var error = await Record.ExceptionAsync(() => fixture.Api.StartLedgersAsync());
        if (status == HttpStatusCode.ServiceUnavailable)
            Assert.IsType<ApiConnectionException>(error);
        else
            Assert.Equal(status, Assert.IsType<LedgerRequestException>(error).StatusCode);
        Assert.Same(tokens, fixture.Store.Current);
        Assert.Equal(new[] { (HttpMethod.Post, "/ledgers/open-last"), (HttpMethod.Get, "/ledgers") }, fixture.Requests);
    }

    [Fact]
    public async Task DefinitiveAuthenticationLossDuringMembershipReadNeverOpensALedger()
    {
        using var fixture = new Fixture(request => request.RequestUri!.AbsolutePath switch
        {
            "/ledgers/open-last" => Json(new { ledger = (LedgerInfo?)null }),
            "/ledgers" => new(HttpStatusCode.Unauthorized),
            "/connect/token" => new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant" }) },
            _ => throw new InvalidOperationException("Unexpected request")
        });
        await Assert.ThrowsAsync<AuthenticationRejectedException>(() => fixture.Api.StartLedgersAsync());
        Assert.Null(fixture.Store.Current);
        Assert.Equal(new[] { "/ledgers/open-last", "/ledgers", "/connect/token" }, fixture.Requests.Select(row => row.Path));
    }

    [Fact]
    public async Task LastOpenedCommunicationFailureDoesNotPretendThereIsNoHistory()
    {
        using var fixture = new Fixture(_ => new(HttpStatusCode.ServiceUnavailable));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.StartLedgersAsync());
        Assert.Single(fixture.Requests);
        Assert.NotNull(fixture.Store.Current);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(101)]
    public void PureCreationNameValidationMatchesTheDraftContract(int length)
    {
        var name = "  " + new string('a', length) + "  ";
        if (length is 0 or 101)
        {
            var validation = Assert.Throws<FormatException>(() => LedgerCreationDraft.ValidateName(name));
            var creation = Assert.Throws<FormatException>(() => new LedgerCreationDraft(name));
            Assert.Equal(creation.Message, validation.Message);
        }
        else
        {
            Assert.Equal(new LedgerCreationDraft(name).Name, LedgerCreationDraft.ValidateName(name));
            Assert.Equal(new string('a', length), LedgerCreationDraft.ValidateName(name));
        }
    }

    [Fact]
    public void CreationNameValidationRetainsUtf16AndUnicodeWhitespaceRules()
    {
        Assert.Throws<FormatException>(() => LedgerCreationDraft.ValidateName(" \u3000\t"));
        var name = string.Concat(Enumerable.Repeat("😀", 50));
        Assert.Equal(name, LedgerCreationDraft.ValidateName("\u3000" + name + "\u3000"));
        Assert.Throws<FormatException>(() => LedgerCreationDraft.ValidateName(name + "a"));
    }

    [Fact]
    public async Task CreationRetryUsesTheSameNormalizedNameAndRequestId()
    {
        var keys = new List<string>();
        var bodies = new List<JsonElement>();
        var failed = false;
        using var fixture = new Fixture(request =>
        {
            if (request.RequestUri!.AbsolutePath == $"/ledgers/{Second.LedgerId:D}/open")
                return Json(Second);
            Assert.Equal("/ledgers", request.RequestUri.AbsolutePath);
            keys.Add(request.Headers.GetValues("Idempotency-Key").Single());
            bodies.Add(JsonSerializer.Deserialize<JsonElement>(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()));
            if (!failed) { failed = true; return new(HttpStatusCode.ServiceUnavailable); }
            return Json(new LedgerList([First], OrderRevision));
        });
        await fixture.Api.OpenLedgerAsync(Second.LedgerId);
        var generation = fixture.Api.Masters.Capture();
        var draft = new LedgerCreationDraft("  家計\r\n  簿  ");
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(draft));
        var list = await fixture.Api.CreateLedgerAsync(draft, replay: true);
        Assert.Equal(First, Assert.Single(list.Ledgers));
        Assert.Equal(OrderRevision, list.OrderRevision);
        // 再送成功の全件に以前開いていた家計簿がない。作成要求の同一性を保ったまま参加喪失を反映する。
        Assert.False(fixture.Api.Masters.IsCurrent(generation.Ledger));
        Assert.Equal(new PeoplePermissions(null, null), fixture.Api.LedgerPermissions(Second.LedgerId));
        Assert.Null(fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.Equal(bodies[0].GetRawText(), bodies[1].GetRawText());
        Assert.Equal("家計  簿", bodies[1].GetProperty("name").GetString());
        Assert.All(keys, key => Assert.Equal($"\"{draft.RequestId:D}\"", key));
        Assert.All(bodies, body => Assert.DoesNotContain("requestId", body.GetRawText()));
        Assert.Equal([(HttpMethod.Post, $"/ledgers/{Second.LedgerId:D}/open"),
            (HttpMethod.Post, "/ledgers"), (HttpMethod.Post, "/ledgers")], fixture.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndividualGetReadsCurrentMappingWithoutOpening(bool mapped)
    {
        var expected = First with { MyPersonId = mapped ? Guid.NewGuid() : null };
        using var fixture = new Fixture(_ => Json(expected));

        Assert.Equal(expected, await fixture.Api.GetLedgerAsync(expected.LedgerId));
        Assert.Equal([(HttpMethod.Get, $"/ledgers/{expected.LedgerId:D}")], fixture.Requests);
    }

    [Theory]
    [InlineData("N")]
    [InlineData("D")]
    public async Task LedgerIdsAndRevisionAreReadByValueWithoutChangingTheOutgoingPath(string format)
    {
        var expected = First with { MyPersonId = Guid.NewGuid() };
        string Format(Guid id) => id.ToString(format).ToUpperInvariant();
        using var fixture = new Fixture(_ => Json(new
        {
            ledgerId = Format(expected.LedgerId),
            expected.Name,
            expected.Role,
            revision = Format(expected.Revision),
            myPersonId = Format(expected.MyPersonId!.Value)
        }));

        Assert.Equal(expected, await fixture.Api.GetLedgerAsync(expected.LedgerId));
        Assert.Equal((HttpMethod.Get, $"/ledgers/{expected.LedgerId:D}"), Assert.Single(fixture.Requests));
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"myPersonId\":42")]
    [InlineData(",\"myPersonId\":\"bad\"")]
    [InlineData(",\"myPersonId\":\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData(",\"myPersonId\":null,\"myPersonId\":null")]
    public async Task InvalidMappingIsAResponseFailure(string mapping)
    {
        var json = $$"""{"ledgerId":"{{First.LedgerId}}","name":"家計簿","role":"Admin","revision":"{{First.Revision}}"{{mapping}}}""";
        using var fixture = new Fixture(_ => new(HttpStatusCode.OK) { Content = new StringContent(json) });
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.GetLedgerAsync(First.LedgerId));
    }

    [Fact]
    public async Task IndividualGetRejectsAnotherLedger()
    {
        using var fixture = new Fixture(_ => Json(Second));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.GetLedgerAsync(First.LedgerId));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("html")]
    [InlineData("old")]
    [InlineData("invitationInvalid")]
    [InlineData("wrongType")]
    [InlineData("wrongStatus")]
    [InlineData("wrongMedia")]
    [InlineData("missingStatus")]
    [InlineData("missingType")]
    [InlineData("429")]
    [InlineData("403")]
    [InlineData("field")]
    [InlineData("latest")]
    [InlineData("errors")]
    [InlineData("permissions")]
    [InlineData("title")]
    [InlineData("detail")]
    [InlineData("status")]
    [InlineData("duplicate")]
    [InlineData("invalidUnicode")]
    [InlineData("charset")]
    public async Task MalformedIndividualNotFoundDoesNotRemoveMembershipOrCache(string defect)
    {
        var people = new PeopleInfo([], Guid.NewGuid());
        using var fixture = new Fixture(request => request.Method == HttpMethod.Post ? Json(First) :
            request.RequestUri!.AbsolutePath.EndsWith("/people") ? Json(people) : InvalidNotFound(defect));
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        await fixture.Api.GetPeopleAsync(First.LedgerId);
        var generation = fixture.Api.Masters.Capture();
        var cached = fixture.Api.CachedPeople(First.LedgerId);
        Assert.NotNull(cached);

        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.GetLedgerAsync(First.LedgerId));

        Assert.Equal(new PeoplePermissions(First.Role, First.MyPersonId), fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.Same(cached, fixture.Api.CachedPeople(First.LedgerId));
        Assert.True(fixture.Api.Masters.IsCurrent(generation.Ledger));
        Assert.NotNull(fixture.Store.Current);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("html")]
    [InlineData("old")]
    [InlineData("invitationInvalid")]
    [InlineData("wrongType")]
    [InlineData("wrongStatus")]
    [InlineData("wrongMedia")]
    [InlineData("missingStatus")]
    [InlineData("missingType")]
    [InlineData("429")]
    [InlineData("403")]
    [InlineData("field")]
    [InlineData("latest")]
    [InlineData("errors")]
    [InlineData("permissions")]
    [InlineData("title")]
    [InlineData("detail")]
    [InlineData("status")]
    [InlineData("duplicate")]
    [InlineData("invalidUnicode")]
    [InlineData("charset")]
    public async Task MalformedNotFoundDoesNotEndCreationReplayOrOpenAnotherLedger(string defect)
    {
        var sent = new List<(string Key, string Body)>();
        using var fixture = new Fixture(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/ledgers")
            {
                sent.Add((request.Headers.GetValues("Idempotency-Key").Single(), request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()));
                return sent.Count is 1 or 3 ? IndividualFailure(HttpStatusCode.NotFound) : InvalidNotFound(defect);
            }
            return request.RequestUri.AbsolutePath.Contains(First.LedgerId.ToString("D")) ? Json(First) : InvalidNotFound(defect);
        });
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var generation = fixture.Api.Masters.Capture();
        var draft = new LedgerCreationDraft("作成中");
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(draft));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(draft, replay: true));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.OpenLedgerAsync(Second.LedgerId));
        Assert.Equal(HttpStatusCode.NotFound, (await Assert.ThrowsAsync<LedgerRequestException>(() =>
            fixture.Api.CreateLedgerAsync(draft, replay: true))).StatusCode);
        Assert.Equal(3, sent.Count);
        Assert.All(sent, row => Assert.Equal(sent[0], row));
        Assert.Equal($"\"{draft.RequestId:D}\"", sent[0].Key);
        Assert.True(fixture.Api.Masters.IsCurrent(generation.Ledger));
        Assert.Equal(new PeoplePermissions(First.Role, First.MyPersonId), fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.NotNull(fixture.Store.Current);
        Assert.Equal(5, fixture.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MembershipAndOpenLastCannotAdoptNotFound(bool openLast)
    {
        using var fixture = new Fixture(_ => IndividualFailure(HttpStatusCode.NotFound));
        if (openLast)
            await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.StartLedgersAsync());
        else
            await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListLedgersAsync());
        Assert.Single(fixture.Requests);
        Assert.NotNull(fixture.Store.Current);
    }

    [Fact]
    public async Task ValidIndividualNotFoundConfirmsRemovalAndClearsCache()
    {
        var people = new PeopleInfo([], Guid.NewGuid());
        using var fixture = new Fixture(request => request.Method == HttpMethod.Post ? Json(First) :
            request.RequestUri!.AbsolutePath.EndsWith("/people") ? Json(people) : IndividualFailure(HttpStatusCode.NotFound));
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        await fixture.Api.GetPeopleAsync(First.LedgerId);
        var generation = fixture.Api.Masters.Capture();
        Assert.NotNull(fixture.Api.CachedPeople(First.LedgerId));

        var error = await Assert.ThrowsAsync<LedgerRequestException>(() => fixture.Api.GetLedgerAsync(First.LedgerId));

        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
        Assert.Equal(new PeoplePermissions(null, null), fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.Null(fixture.Api.CachedPeople(First.LedgerId));
        Assert.False(fixture.Api.Masters.IsCurrent(generation.Ledger));
    }

    [Theory]
    [InlineData("people", false)]
    [InlineData("people", true)]
    [InlineData("payment-methods", false)]
    [InlineData("payment-methods", true)]
    public async Task HomeMasterGetPreservesTransportCauseAndDoesNotRetry(string master, bool timeout)
    {
        using var fixture = new Fixture(request =>
        {
            if (request.Method == HttpMethod.Post)
                return Json(First);
            if (request.RequestUri!.AbsolutePath.EndsWith("/" + master, StringComparison.Ordinal))
            {
                if (timeout)
                    throw new TaskCanceledException();
                throw new HttpRequestException();
            }
            Assert.EndsWith("/people", request.RequestUri.AbsolutePath);
            return Json(new PeopleInfo([], Guid.NewGuid()));
        });
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var error = await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.LoadTransferMastersAsync(First.LedgerId, default));
        Assert.True(timeout ? error.InnerException is OperationCanceledException : error.InnerException is HttpRequestException);
        Assert.Equal(master == "people" ? 2 : 3, fixture.Requests.Count);
        Assert.EndsWith("/" + master, fixture.Requests[^1].Path);
        Assert.Equal(new PeoplePermissions(First.Role, First.MyPersonId), fixture.Api.LedgerPermissions(First.LedgerId));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task MalformedNotFoundDuringPermissionConfirmationRemainsUnknown(HttpStatusCode denial)
    {
        using var fixture = new Fixture(request => request.Method == HttpMethod.Post ? Json(First) :
            request.RequestUri!.AbsolutePath.EndsWith("/people") ? IndividualFailure(denial) : InvalidNotFound("wrongStatus"));
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var generation = fixture.Api.Masters.Capture();

        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.LoadTransferMastersAsync(First.LedgerId, default));

        Assert.Null(fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.True(fixture.Api.Masters.IsCurrent(generation.Ledger));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("html")]
    [InlineData("old")]
    [InlineData("oldPermissions")]
    [InlineData("invitationInvalid")]
    [InlineData("wrongType")]
    [InlineData("wrongStatus")]
    [InlineData("wrongMedia")]
    [InlineData("missingStatus")]
    [InlineData("missingType")]
    [InlineData("429")]
    [InlineData("403")]
    [InlineData("field")]
    [InlineData("latest")]
    [InlineData("errors")]
    [InlineData("permissions")]
    [InlineData("title")]
    [InlineData("detail")]
    [InlineData("status")]
    [InlineData("duplicate")]
    [InlineData("invalidUnicode")]
    [InlineData("charset")]
    public async Task MalformedBusinessNotFoundDoesNotRemoveMembershipOrCache(string defect)
    {
        var people = new PeopleInfo([], Guid.NewGuid());
        var seeded = false;
        using var fixture = new Fixture(request => request.Method == HttpMethod.Post ? Json(First) :
            request.RequestUri!.AbsolutePath.EndsWith("/people") && !seeded ? Json(people) : InvalidNotFound(defect));
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        await fixture.Api.GetPeopleAsync(First.LedgerId);
        seeded = true;
        var generation = fixture.Api.Masters.Capture();
        var cached = fixture.Api.CachedPeople(First.LedgerId);
        Assert.NotNull(cached);

        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListPeopleAsync(First.LedgerId));

        Assert.Equal(new PeoplePermissions(First.Role, First.MyPersonId), fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.Same(cached, fixture.Api.CachedPeople(First.LedgerId));
        Assert.True(fixture.Api.Masters.IsCurrent(generation.Ledger));
        Assert.NotNull(fixture.Store.Current);
        Assert.Equal(3, fixture.Requests.Count);
    }

    [Theory]
    [InlineData("member")]
    [InlineData("removed")]
    [InlineData("unknown")]
    public async Task BusinessNotFoundUsesIndividualGetToConfirmMembership(string confirmation)
    {
        var people = new PeopleInfo([], Guid.NewGuid());
        var seeded = false;
        using var fixture = new Fixture(request => request.Method == HttpMethod.Post ? Json(First) :
            request.RequestUri!.AbsolutePath.EndsWith("/people")
                ? seeded ? IndividualFailure(HttpStatusCode.NotFound) : Json(people)
                : confirmation == "member" ? Json(First)
                    : confirmation == "removed" ? IndividualFailure(HttpStatusCode.NotFound) : InvalidNotFound("wrongStatus"));
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        await fixture.Api.GetPeopleAsync(First.LedgerId);
        seeded = true;
        var generation = fixture.Api.Masters.Capture();
        var cached = fixture.Api.CachedPeople(First.LedgerId);
        Assert.NotNull(cached);

        if (confirmation == "member")
        {
            var error = await Assert.ThrowsAsync<PeopleRequestException>(() => fixture.Api.ListPeopleAsync(First.LedgerId));
            Assert.Equal("not_found", error.Code);

            Assert.Equal(new PeoplePermissions(First.Role, First.MyPersonId), fixture.Api.LedgerPermissions(First.LedgerId));
        }
        else if (confirmation == "removed")
        {
            var error = await Assert.ThrowsAsync<LedgerRequestException>(() => fixture.Api.ListPeopleAsync(First.LedgerId));
            Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
            Assert.Equal(new PeoplePermissions(null, null), fixture.Api.LedgerPermissions(First.LedgerId));
            Assert.Null(fixture.Api.CachedPeople(First.LedgerId));
            Assert.False(fixture.Api.Masters.IsCurrent(generation.Ledger));
        }
        else
        {
            await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListPeopleAsync(First.LedgerId));
            Assert.Null(fixture.Api.LedgerPermissions(First.LedgerId));
            Assert.True(fixture.Api.Masters.IsCurrent(generation.Ledger));
        }
        Assert.Equal(4, fixture.Requests.Count);
        Assert.Equal((HttpMethod.Get, $"/ledgers/{First.LedgerId:D}"), fixture.Requests[^1]);
        Assert.NotNull(fixture.Store.Current);
    }

    internal static HttpResponseMessage InvalidNotFound(string defect)
    {
        if (defect == "empty") return new(HttpStatusCode.NotFound);
        if (defect == "html") return new(HttpStatusCode.NotFound) { Content = new StringContent("<html>404</html>", System.Text.Encoding.UTF8, "text/html") };
        if (defect == "oldPermissions") return new(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { code = "not_found", permissions = new { currentRole = "Admin", myPersonId = Guid.NewGuid() } }) };
        if (defect == "old") return new(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { code = "not_found" }) };
        if (defect == "duplicate" || defect == "invalidUnicode")
        {
            const string prefix = """{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#not_found","title":"不存在","detail":"確認できません。","status":404,""";
            var suffix = defect == "duplicate" ? """ "extension":{"key":1,"key":2}} """ : """ "extension":"\uD800"} """;
            return new(HttpStatusCode.NotFound) { Content = new StringContent(prefix + suffix, System.Text.Encoding.UTF8, "application/problem+json") };
        }
        var body = new Dictionary<string, object?>
        {
            ["type"] = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#not_found",
            ["title"] = "不存在", ["detail"] = "確認できません。", ["status"] = 404
        };
        switch (defect)
        {
            case "wrongStatus": body["status"] = 409; break;
            case "wrongType": body["type"] = "urn:not_found"; break;
            case "invitationInvalid": body["type"] = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invitation_invalid"; break;
            case "missingType": body.Remove("type"); break;
            case "missingStatus": body.Remove("status"); break;
            case "wrongMedia": case "charset": case "429": case "403": break;
            default: body[defect] = null; break;
        }
        return new(defect == "429" ? HttpStatusCode.TooManyRequests : defect == "403" ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound)
        {
            Content = JsonContent.Create(body, mediaType: System.Net.Http.Headers.MediaTypeHeaderValue.Parse(
                defect == "wrongMedia" ? "application/json" : defect == "charset" ? "application/problem+json; charset=utf-16" : "application/problem+json"))
        };
    }

    internal static HttpResponseMessage IndividualFailure(HttpStatusCode status) => status == HttpStatusCode.NotFound
        ? new(status)
        {
            Content = JsonContent.Create(new
            {
                type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#not_found",
                title = "不存在", detail = "確認できません。", status = 404, extension = new { extra = 1 }, code = "invitation_invalid"
            }, mediaType: new("application/problem+json"))
        }
        : new(status);

    [Fact]
    public async Task OpeningReturnsDataAndRecordsTheSelectionInOneRequest()
    {
        using var fixture = new Fixture(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal($"/ledgers/{First.LedgerId:D}/open", request.RequestUri!.AbsolutePath);
            Assert.Null(request.Content);
            return Json(First);
        });
        Assert.Equal(First, await fixture.Api.OpenLedgerAsync(First.LedgerId));
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task BusinessRequestRefreshesOnceOnUnauthorizedWithoutDiscardingRotatedToken()
    {
        using var fixture = new Fixture(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/connect/token")
                return Json(new { access_token = "new-access", refresh_token = "new-refresh", token_type = "Bearer", expires_in = 900 });
            return request.Headers.Authorization!.Parameter == "old-access" ? new(HttpStatusCode.Unauthorized) : Json(First);
        });
        Assert.Equal(First, await fixture.Api.OpenLedgerAsync(First.LedgerId));
        Assert.Equal("new-refresh", fixture.Store.Current!.RefreshToken);
        Assert.Equal(3, fixture.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreationAuthenticationRefreshDoesNotChangeExplicitReplayClassification(bool replay)
    {
        var sent = new List<(string Key, string Body)>();
        using var fixture = new Fixture(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/connect/token")
                return Json(new { access_token = "new-access", refresh_token = "new-refresh", token_type = "Bearer", expires_in = 900 });
            Assert.Equal("/ledgers", request.RequestUri.AbsolutePath);
            sent.Add((request.Headers.GetValues("Idempotency-Key").Single(), request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()));
            return request.Headers.Authorization!.Parameter == "old-access" ? new(HttpStatusCode.Unauthorized) : IndividualFailure(HttpStatusCode.NotFound);
        });
        var draft = new LedgerCreationDraft("作成中");
        var error = await Record.ExceptionAsync(() => fixture.Api.CreateLedgerAsync(draft, replay: replay));
        if (replay)
            Assert.Equal(HttpStatusCode.NotFound, Assert.IsType<LedgerRequestException>(error).StatusCode);
        else
            Assert.IsType<ApiConnectionException>(error);
        Assert.Equal(2, sent.Count);
        Assert.Equal(sent[0], sent[1]);
        Assert.Equal($"\"{draft.RequestId:D}\"", sent[0].Key);
        Assert.Equal("new-refresh", fixture.Store.Current!.RefreshToken);
        Assert.Equal(new[] { (HttpMethod.Post, "/ledgers"), (HttpMethod.Post, "/connect/token"), (HttpMethod.Post, "/ledgers") }, fixture.Requests);
    }

    [Fact]
    public async Task DefinitiveRejectionAfterRefreshClearsLogin()
    {
        using var fixture = new Fixture(request => request.RequestUri!.AbsolutePath == "/connect/token"
            ? Json(new { access_token = "new-access", refresh_token = "new-refresh", token_type = "Bearer", expires_in = 900 })
            : new(HttpStatusCode.Unauthorized));
        await Assert.ThrowsAsync<AuthenticationRejectedException>(() => fixture.Api.OpenLedgerAsync(First.LedgerId));
        Assert.Null(fixture.Store.Current);
        Assert.Equal(3, fixture.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task OperationRejectionDoesNotExpireLogin(HttpStatusCode status)
    {
        using var fixture = new Fixture(_ => status == HttpStatusCode.BadRequest ? InputProblemResponse.Create() : IndividualFailure(status));
        var error = await Assert.ThrowsAsync<LedgerRequestException>(() => fixture.Api.OpenLedgerAsync(First.LedgerId));
        Assert.Equal(status, error.StatusCode);
        Assert.NotNull(fixture.Store.Current);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnrecognizedConflictCannotConfirmLedgerOperation(bool hasOldBody)
    {
        var sent = new List<(string Key, string Body)>();
        using var fixture = new Fixture(request =>
        {
            if (request.Headers.TryGetValues("Idempotency-Key", out var keys))
                sent.Add((keys.Single(), request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()));
            return hasOldBody ? new HttpResponseMessage(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { code = "old_conflict" }) }
                : new HttpResponseMessage(HttpStatusCode.Conflict);
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.OpenLedgerAsync(First.LedgerId));
        var draft = new LedgerCreationDraft("保持する名前");
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(draft));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(draft, replay: true));
        Assert.Equal(2, sent.Count);
        Assert.Equal($"\"{draft.RequestId:D}\"", sent[0].Key);
        Assert.Equal(sent[0], sent[1]);
        Assert.Equal(3, fixture.Requests.Count);
        Assert.NotNull(fixture.Store.Current);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task OldLedgerConfirmationCannotReplaceOrRemoveTheNewLedger(HttpStatusCode status)
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fixture = new Fixture(request => request.Method == HttpMethod.Get
            ? response.Task : Task.FromResult(Json(request.RequestUri!.AbsolutePath.Contains(Second.LedgerId.ToString("D")) ? Second : First)));
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var old = fixture.Api.GetLedgerAsync(First.LedgerId);

        var cache = fixture.Api.Masters;
        cache.Activate(cache.Capture(), Second, default);
        response.SetResult(status == HttpStatusCode.OK ? Json(First) : IndividualFailure(status));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old);
        Assert.Null(fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.Equal(new PeoplePermissions(LedgerRole.Editor, null), fixture.Api.LedgerPermissions(Second.LedgerId));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task NewDenialWhileUnconfirmedRejectsOlderLedgerConfirmation(HttpStatusCode status)
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var latest = First with { Role = LedgerRole.Editor };
        using var fixture = new Fixture(request =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(Json(First));
            return ++reads == 1 ? response.Task : Task.FromResult(Json(latest));
        });
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var cache = fixture.Api.Masters;
        var initial = cache.Capture();
        Assert.True(cache.InvalidatePermissions(initial, First.LedgerId, default));

        var notifications = 0;
        cache.Changed += (_, _) => notifications++;
        var pending = fixture.Api.GetLedgerAsync(First.LedgerId);
        // 送信済みの個別GETより後の業務拒否が権限確認を無効にする。
        Assert.False(cache.InvalidatePermissions(cache.Capture(), First.LedgerId, default));
        response.SetResult(status == HttpStatusCode.OK ? Json(First) : IndividualFailure(status));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Null(fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.True(cache.IsCurrent(initial.Ledger));
        Assert.Equal(0, notifications);
        Assert.Equal(1, reads);

        Assert.Equal(latest, await fixture.Api.GetLedgerAsync(First.LedgerId));
        Assert.Equal(new PeoplePermissions(LedgerRole.Editor, null), fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.Equal(2, reads);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task OlderMasterResponseCannotTriggerAnotherConfirmation()
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mapping = Guid.NewGuid();
        using var fixture = new Fixture(request => request.RequestUri!.AbsolutePath.EndsWith("/people")
            ? response.Task : Task.FromResult(Json(request.Method == HttpMethod.Get ? First with { MyPersonId = mapping } : First)));
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var pending = fixture.Api.ListPeopleAsync(First.LedgerId);
        var cache = fixture.Api.Masters;
        cache.ConfirmPermissions(cache.Capture(), First.LedgerId, new(LedgerRole.Viewer, mapping), default);
        response.SetResult(Json(new PeopleInfo([], Guid.NewGuid())));
        await pending;
        await fixture.Api.GetPeopleAsync(First.LedgerId);

        Assert.DoesNotContain(fixture.Requests, request => request == (HttpMethod.Get, $"/ledgers/{First.LedgerId:D}"));
        Assert.Equal(new PeoplePermissions(LedgerRole.Viewer, mapping), fixture.Api.LedgerPermissions(First.LedgerId));
    }

    [Fact]
    public async Task ConfirmingWaiterCanHandleDenialFromAStandaloneSharedRead()
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fixture = new Fixture(request => request.RequestUri!.AbsolutePath.EndsWith("/people")
            ? response.Task : Task.FromResult(Json(First)));
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var direct = fixture.Api.GetPeopleAsync(First.LedgerId);
        var group = fixture.Api.LoadTransferMastersAsync(First.LedgerId, default);
        response.SetResult(IndividualFailure(HttpStatusCode.NotFound));

        await Assert.ThrowsAsync<PeopleRequestException>(() => direct);
        await Assert.ThrowsAsync<PeopleRequestException>(() => group);
        Assert.Single(fixture.Requests, row => row.Path.EndsWith("/people"));
        Assert.Single(fixture.Requests, row => row == (HttpMethod.Get, $"/ledgers/{First.LedgerId:D}"));
        Assert.Equal(new PeoplePermissions(First.Role, First.MyPersonId), fixture.Api.LedgerPermissions(First.LedgerId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedDenialConfirmationSurvivesWaiterCancellation(bool succeeds)
    {
        using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fixture = new Fixture(request =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(Json(First));
            if (request.RequestUri!.AbsolutePath.EndsWith("/people"))
                return Task.FromResult(IndividualFailure(HttpStatusCode.NotFound));
            started.SetResult();
            return response.Task;
        });
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var first = fixture.Api.LoadTransferMastersAsync(First.LedgerId, cancel.Token);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        var joined = fixture.Api.LoadTransferMastersAsync(First.LedgerId, default);
        response.SetResult(succeeds ? Json(First) : new(HttpStatusCode.ServiceUnavailable));
        if (succeeds)
            await Assert.ThrowsAsync<PeopleRequestException>(() => joined);
        else
            await Assert.ThrowsAsync<ApiConnectionException>(() => joined);

        Assert.Single(fixture.Requests, row => row == (HttpMethod.Get, $"/ledgers/{First.LedgerId:D}"));
        Assert.Single(fixture.Requests, row => row.Path.EndsWith("/people"));
        Assert.Null(fixture.Api.CachedPeople(First.LedgerId));
        Assert.Equal(succeeds ? new PeoplePermissions(First.Role, First.MyPersonId) : null,
            fixture.Api.LedgerPermissions(First.LedgerId));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.NotFound, false)]
    public async Task SharedConfirmationAdoptsOnlyCurrentResponse(HttpStatusCode status, bool superseded)
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var admin = First with { Role = LedgerRole.Admin };
        using var fixture = new Fixture(request =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(Json(admin));
            if (request.RequestUri!.AbsolutePath.EndsWith("/people"))
                return Task.FromResult(IndividualFailure(HttpStatusCode.NotFound));
            started.SetResult();
            return response.Task;
        });
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var cache = fixture.Api.Masters;
        MasterCache.Generation generation = default;
        void CaptureBeforeConfirmation(Guid _, long __) => generation = cache.Capture();
        cache.Changed += CaptureBeforeConfirmation;
        var read = fixture.Api.LoadTransferMastersAsync(First.LedgerId, default);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);
        cache.Changed -= CaptureBeforeConfirmation;
        if (superseded)
            cache.InvalidatePermissions(generation, First.LedgerId, default);
        response.SetResult(status == HttpStatusCode.OK ? Json(First) : IndividualFailure(status));

        if (superseded)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
            Assert.True(cache.IsCurrent(generation.Ledger));
            Assert.Null(cache.Permissions(First.LedgerId));
        }
        else
        {
            var error = await Assert.ThrowsAsync<LedgerRequestException>(() => read);
            Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
            Assert.False(cache.IsCurrent(generation.Ledger));
            Assert.Equal(new PeoplePermissions(null, null), cache.Permissions(First.LedgerId));
        }
        Assert.Null(cache.People(First.LedgerId));
        Assert.Single(fixture.Requests, row => row == (HttpMethod.Get, $"/ledgers/{First.LedgerId:D}"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.NotFound, false)]
    public async Task SharedMasterDenialInvalidatesPermissionWithoutAnEligibleWaiter(HttpStatusCode status, bool abandon)
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var path = $"/ledgers/{First.LedgerId:D}";
        using var fixture = new Fixture(request => request.Method == HttpMethod.Post
            ? Task.FromResult(Json(First)) : response.Task);
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        fixture.Api.Masters.Changed += (_, _) => observed.TrySetResult();

        using var cancel = new CancellationTokenSource();
        Task ReadAsync() => fixture.Api.GetPeopleAsync(First.LedgerId, cancel.Token);
        var read = ReadAsync();
        if (abandon)
        {
            var joined = ReadAsync();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => joined);
        }
        response.SetResult(IndividualFailure(status));
        await observed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        if (!abandon)
            Assert.Equal(status, (await Assert.ThrowsAsync<PeopleRequestException>(() => read)).StatusCode);
        Assert.Null(fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.Single(fixture.Requests, row => row.Method == HttpMethod.Get);
        Assert.DoesNotContain((HttpMethod.Get, path), fixture.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    public async Task SharedConfirmationFailureCannotEscapeItsOldContext(HttpStatusCode status, bool authentication)
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var admin = First with { Role = LedgerRole.Admin };
        using var fixture = new Fixture(request =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(Json(admin));
            if (request.RequestUri!.AbsolutePath.EndsWith("/people"))
                return Task.FromResult(IndividualFailure(HttpStatusCode.NotFound));
            started.SetResult();
            return response.Task;
        });
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var read = fixture.Api.LoadTransferMastersAsync(First.LedgerId, default);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);
        if (authentication)
            fixture.Api.Masters.Clear();
        else
            fixture.Api.ClearLedgerMasters();
        fixture.Api.Masters.Activate(fixture.Api.Masters.Capture(), Second, default);
        response.SetResult(IndividualFailure(status));

        if (authentication)
            await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => read);
        else
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        Assert.Null(fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.Equal(new PeoplePermissions(LedgerRole.Editor, null), fixture.Api.LedgerPermissions(Second.LedgerId));
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Forbidden, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.NotFound, HttpStatusCode.NotFound)]
    [InlineData(true, HttpStatusCode.Forbidden, HttpStatusCode.NotFound)]
    [InlineData(true, HttpStatusCode.NotFound, HttpStatusCode.OK)]
    public async Task SecondMasterDenialLeavesPermissionsUnconfirmedAndRejectsTheOlderConfirmation(
        bool refresh, HttpStatusCode denial, HttpStatusCode oldConfirmation)
    {
        using var fixture = new Fixture(request => request.Method == HttpMethod.Post
            ? Json(First) : IndividualFailure(denial));
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var cache = fixture.Api.Masters;
        var response = new TaskCompletionSource<HttpStatusCode>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = StartPermissionConfirmation(cache, response.Task);
        var generation = cache.Capture();
        var second = refresh ? fixture.Api.RefreshTransferMastersAsync(First.LedgerId, default)
            : fixture.Api.LoadTransferMastersAsync(First.LedgerId, default);
        var secondError = await Record.ExceptionAsync(() => second);

        response.SetResult(oldConfirmation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.IsType<ApiConnectionException>(secondError);
        Assert.Null(fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.Null(fixture.Api.CachedPeople(First.LedgerId));
        Assert.True(cache.IsCurrent(generation.Ledger));
        Assert.Single(fixture.Requests, row => row.Path.EndsWith("/people"));
        Assert.DoesNotContain((HttpMethod.Get, $"/ledgers/{First.LedgerId:D}"), fixture.Requests);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.OK)]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.ServiceUnavailable)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)]
    [InlineData(false, HttpStatusCode.NotFound)]
    [InlineData(true, HttpStatusCode.NotFound)]
    public async Task MasterDenialIsReturnedOnlyAfterCurrentMembershipIsConfirmed(bool refresh, HttpStatusCode confirmation)
    {
        using var fixture = new Fixture(request =>
        {
            if (request.Method == HttpMethod.Post)
                return Json(First);
            if (request.RequestUri!.AbsolutePath.EndsWith("/people"))
                return new(HttpStatusCode.Forbidden);
            return confirmation == HttpStatusCode.OK ? Json(First) : IndividualFailure(confirmation);
        });
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var error = await Record.ExceptionAsync(() => refresh
            ? fixture.Api.RefreshTransferMastersAsync(First.LedgerId, default)
            : fixture.Api.LoadTransferMastersAsync(First.LedgerId, default));

        if (confirmation == HttpStatusCode.OK)
            Assert.Equal(HttpStatusCode.Forbidden, Assert.IsType<PeopleRequestException>(error).StatusCode);
        else if (confirmation == HttpStatusCode.NotFound)
            Assert.Equal(HttpStatusCode.NotFound, Assert.IsType<LedgerRequestException>(error).StatusCode);
        else
            Assert.IsType<ApiConnectionException>(error);
        Assert.Single(fixture.Requests, row => row == (HttpMethod.Get, $"/ledgers/{First.LedgerId:D}"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task CommonTaxFailureKeepsLedgerPermissionsAndOtherMastersUntilExplicitRetry(HttpStatusCode denial)
    {
        var attempts = 0;
        using var fixture = new Fixture(request =>
        {
            if (request.Method == HttpMethod.Post)
                return Json(First);
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/people"))
                return Json(new PeopleInfo([], Guid.NewGuid()));
            if (path.EndsWith("/payment-methods"))
                return Json(new PaymentMethodsInfo([], []));
            if (path.EndsWith("/categories"))
                return Json(new CategoriesInfo([], Guid.NewGuid()));
            Assert.Equal("/tax-rates", path);
            if (++attempts == 1)
                return denial == HttpStatusCode.ServiceUnavailable ? StoreProblemResponse.Create() : IndividualFailure(denial);
            return Json(new { rates = Array.Empty<object>() });
        });
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var error = await Record.ExceptionAsync(() => fixture.Api.LoadReceiptMastersAsync(First.LedgerId, default));
        if (denial == HttpStatusCode.NotFound)
            Assert.IsType<ApiConnectionException>(error);
        else
            Assert.Equal(denial, Assert.IsType<TaxRateRequestException>(error).StatusCode);
        Assert.Equal(1, attempts);
        Assert.Null(fixture.Api.Masters.CurrentTaxRates);
        Assert.Equal(new PeoplePermissions(LedgerRole.Viewer, null), fixture.Api.LedgerPermissions(First.LedgerId));
        Assert.NotNull(fixture.Api.CachedPeople(First.LedgerId));
        Assert.NotNull(fixture.Api.CachedPayments(First.LedgerId));
        Assert.NotNull(fixture.Api.CachedCategories(First.LedgerId));
        var before = fixture.Requests.Count;
        var history = await fixture.Api.LoadReceiptMastersAsync(First.LedgerId, default);
        Assert.Empty(history.Rates);
        Assert.Same(history, fixture.Api.Masters.CurrentTaxRates);
        Assert.Equal((HttpMethod.Get, "/tax-rates"), Assert.Single(fixture.Requests.Skip(before)));
    }

    private static Task<MasterCache.Generation> StartPermissionConfirmation(MasterCache cache, Task<HttpStatusCode> response)
    {
        // 認証セッションの通信排他を介さず、別の読取と個別GETの確定順を制御する。
        var mismatch = cache.ObserveReadDenial(cache.Capture(), First.LedgerId, default)!;
        return cache.ConfirmReadAsync(mismatch, async (read, token) =>
        {
            var status = await response;
            if (status == HttpStatusCode.ServiceUnavailable)
                throw new ApiConnectionException();
            var removed = status == HttpStatusCode.NotFound;
            var confirmed = cache.ConfirmPermissions(read, First.LedgerId, new(removed ? null : First.Role, null), token);
            return new(confirmed, removed ? null : First, removed ? new(status) : null);
        }, default);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefreshUsesLedgerPermissionsWithoutConfirmingMasterResponseExtensions(bool includeLegacy)
    {
        var opened = First with { Role = LedgerRole.Editor, MyPersonId = Guid.NewGuid() };
        using var fixture = new Fixture(request => request.RequestUri!.AbsolutePath switch
        {
            var path when path.EndsWith("/open") => Json(opened),
            var path when path.EndsWith("/people") => includeLegacy
                ? Json(new { people = Array.Empty<object>(), orderRevision = Guid.NewGuid(), currentRole = "Admin", myPersonId = (Guid?)null })
                : Json(new PeopleInfo([], Guid.NewGuid())),
            var path when path.EndsWith("/payment-methods") => includeLegacy
                ? Json(new { paymentMethods = Array.Empty<object>(), ownerOrderRevisions = Array.Empty<object>(), currentRole = "Admin", myPersonId = (Guid?)null })
                : Json(new PaymentMethodsInfo([], [])),
            _ => throw new InvalidOperationException("Unexpected permission check")
        });
        await fixture.Api.OpenLedgerAsync(opened.LedgerId);
        var refreshed = await fixture.Api.RefreshTransferMastersAsync(opened.LedgerId, default);
        Assert.Same(refreshed.People, fixture.Api.CachedPeople(opened.LedgerId));
        Assert.Same(refreshed.Payments, fixture.Api.CachedPayments(opened.LedgerId));
        Assert.Equal(new PeoplePermissions(opened.Role, opened.MyPersonId), fixture.Api.LedgerPermissions(opened.LedgerId));
        Assert.Equal(3, fixture.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SuccessfulMasterReadCannotRestoreUnconfirmedPermissions(bool refresh)
    {
        using var fixture = new Fixture(request => request.Method == HttpMethod.Post ? Json(First)
            : Json(new { people = Array.Empty<object>(), orderRevision = Guid.NewGuid(), currentRole = "Admin", myPersonId = Guid.NewGuid() }));
        await fixture.Api.OpenLedgerAsync(First.LedgerId);
        var cache = fixture.Api.Masters;
        Assert.True(cache.InvalidatePermissions(cache.Capture(), First.LedgerId, default));

        if (refresh)
            await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.RefreshTransferMastersAsync(First.LedgerId, default));
        else
            await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.GetPeopleAsync(First.LedgerId));

        Assert.Null(cache.Permissions(First.LedgerId));
        Assert.Null(cache.People(First.LedgerId));
        Assert.Equal($"/ledgers/{First.LedgerId:D}/people", Assert.Single(fixture.Requests, row => row.Method == HttpMethod.Get).Path);
    }

    [Fact]
    public async Task SuccessfulMasterWriteDoesNotReadLedgerOrReplacePermissions()
    {
        var created = new PersonInfo(Guid.NewGuid(), "新しい人物", null, null, Guid.NewGuid());
        var opened = First with { Role = LedgerRole.Admin };
        using var fixture = new Fixture(request => request.RequestUri!.AbsolutePath.EndsWith("/open")
            ? Json(opened)
            : Json(new { people = new[] { created }, orderRevision = Guid.NewGuid(), currentRole = "Editor", myPersonId = created.PersonId }));
        await fixture.Api.OpenLedgerAsync(opened.LedgerId);
        var saved = await fixture.Api.CreatePersonAsync(opened.LedgerId, new(new("新しい人物", null, null)));

        Assert.Equal(created, Assert.Single(saved.People));
        Assert.Same(saved, fixture.Api.CachedPeople(opened.LedgerId));
        Assert.Equal(new PeoplePermissions(opened.Role, opened.MyPersonId), fixture.Api.LedgerPermissions(opened.LedgerId));
        Assert.DoesNotContain(fixture.Requests, request => request.Method == HttpMethod.Get);
        Assert.Single(fixture.Requests, request => request.Method == HttpMethod.Post && request.Path.EndsWith("/people"));
    }

    [Theory]
    [InlineData("store")]
    [InlineData("unavailable")]
    [InlineData("removed")]
    public async Task ConfirmedParticipantWriteStillSucceedsIfFollowUpLedgerReadFails(string failure)
    {
        var self = new MemberInfo(Guid.NewGuid(), "本人", LedgerRole.Admin, null, Guid.NewGuid());
        var mapped = self with { PersonId = Guid.NewGuid(), Revision = Guid.NewGuid() };
        var opened = First with { Role = LedgerRole.Admin };
        using var fixture = new Fixture(request => request.Method == HttpMethod.Post ? Json(opened)
            : request.Method == HttpMethod.Patch ? Json(new MembersInfo([mapped]))
            : IndividualFailure(failure == "removed" ? HttpStatusCode.NotFound : HttpStatusCode.ServiceUnavailable));
        await fixture.Api.OpenLedgerAsync(opened.LedgerId);
        if (failure == "store")
            fixture.Api.MastersChanged += (_, _, _) => fixture.Store.FailLoad = true;

        var result = await fixture.Api.UpdateMemberAsync(opened.LedgerId, self, self.Role, mapped.PersonId, self.AccountId);
        Assert.Null(result.AuthenticationFailure);
        Assert.Equal(mapped, Assert.Single(result.Saved.Members));
        Assert.Equal(failure == "removed" ? new PeoplePermissions(null, null) : null,
            fixture.Api.LedgerPermissions(opened.LedgerId));
        Assert.Equal(failure == "store" ? 0 : 1, fixture.Requests.Count(request => request.Method == HttpMethod.Get));
        Assert.Single(fixture.Requests, request => request.Method == HttpMethod.Patch);
    }

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: BusinessResponseJson.Options) };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherWindowChangingAuthenticationNeverPerformsAnOperationAsTheOtherAccount(bool logout)
    {
        var endpoint = ApiEndpoint.Parse("https://synthetic-api.example");
        var store = new Store();
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal("/auth/me", request.RequestUri!.AbsolutePath);
            return Json(new { authUserId = Guid.NewGuid(), displayName = "アカウントA",
                expiresAtUtc = DateTimeOffset.UtcNow.AddDays(1), verifiedAtUtc = DateTimeOffset.UtcNow });
        }));
        var session = new ClientSession(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, store);
        using var api = new MonetailApiClient(session, http);
        Assert.NotNull(await session.RestoreAsync());
        var other = new TokenSet("account-b-access", "account-b-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
        store.Current = other;
        if (logout) await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => session.LogoutAsync());
        else await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => api.OpenLedgerAsync(First.LedgerId));
        Assert.Same(other, store.Current);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly HttpClient http;
        public Store Store { get; } = new();
        public List<(HttpMethod Method, string Path)> Requests { get; } = [];
        public MonetailApiClient Api { get; }
        public Fixture(Func<HttpRequestMessage, HttpResponseMessage> respond) : this(request => Task.FromResult(respond(request))) { }

        public Fixture(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond)
        {
            http = new HttpClient(new AsyncHandler(request =>
            {
                Requests.Add((request.Method, request.RequestUri!.AbsolutePath));
                Assert.Equal("https", request.RequestUri.Scheme);
                return respond(request);
            }));
            var endpoint = ApiEndpoint.Parse("https://synthetic-api.example");
            Api = new MonetailApiClient(new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, Store), http);
        }
        public void Dispose() => http.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoginChangedDuringRefreshIsNeitherOverwrittenNorDeleted(bool refreshSucceeded)
    {
        var endpoint = ApiEndpoint.Parse("https://synthetic-api.example");
        var store = new Store();
        var other = new TokenSet("account-b-access", "account-b-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/auth/me")
                return Json(new { authUserId = Guid.NewGuid(), displayName = "アカウントA",
                    expiresAtUtc = DateTimeOffset.UtcNow.AddDays(1), verifiedAtUtc = DateTimeOffset.UtcNow });
            if (request.RequestUri.AbsolutePath == "/connect/token")
            {
                store.Current = other;
                return refreshSucceeded
                    ? Json(new { access_token = "rotated-a-access", refresh_token = "rotated-a-refresh", token_type = "Bearer", expires_in = 900 })
                    : new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant" }) };
            }
            Assert.Equal("old-access", request.Headers.Authorization!.Parameter);
            return new(HttpStatusCode.Unauthorized);
        }));
        var session = new ClientSession(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, store);
        using var api = new MonetailApiClient(session, http);
        Assert.NotNull(await session.RestoreAsync());
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => api.OpenLedgerAsync(First.LedgerId));
        Assert.Same(other, store.Current);
    }
    private sealed class AsyncHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => respond(request);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(respond(request));
    }
    private sealed class Store : ITokenStore
    {
        public TokenSet? Current { get; set; } = new("old-access", "old-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
        public bool FailLoad { get; set; }
        public TokenSet? Load(ApiEndpoint endpoint) => FailLoad ? throw new IOException("認証情報の読取失敗") : Current;
        public void Save(ApiEndpoint endpoint, TokenSet tokens) => Current = tokens;
        public void Clear() => Current = null;
    }
}
