using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed class PeopleClientTests
{
    private static readonly Guid LedgerId = Guid.NewGuid();
    private static readonly PersonInfo Person = new(Guid.NewGuid(), "本人", new(2026, 4, 1), null, Guid.NewGuid());
    private static readonly PeopleInfo People = new([Person], Guid.NewGuid());

    [Fact]
    public async Task ListKeepsReceivedOrderWithoutRankingRows()
    {
        var a = Person with { PersonId = Guid.Parse("00000000-0000-0000-0000-000000000001"), Name = "A" };
        var b = Person with { PersonId = Guid.Parse("00000000-0000-0000-0000-000000000002"), Name = "B" };
        var c = Person with { PersonId = Guid.Parse("00000000-0000-0000-0000-000000000003"), Name = "C" };
        var response = People with { People = [c, a, b] };
        using var fixture = new Fixture(_ => Json(response));

        var result = await fixture.Api.ListPeopleAsync(LedgerId);
        Assert.Equal(response.People, result.People);
        Assert.Same(result, fixture.Api.CachedPeople(LedgerId));
        Assert.Single(fixture.Paths);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Accepted)]
    [InlineData(HttpStatusCode.Created)]
    [InlineData(HttpStatusCode.OK)]
    public async Task CreateRetryKeepsNormalizedInputAndRequestIdWithoutFetchingAgain(HttpStatusCode firstStatus)
    {
        var keys = new List<string>();
        var bodies = new List<string>();
        using var fixture = new Fixture(request =>
        {
            keys.Add(request.Headers.GetValues("Idempotency-Key").Single());
            bodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            if (bodies.Count != 1) return Json(People, HttpStatusCode.Created);
            return firstStatus switch
            {
                HttpStatusCode.ServiceUnavailable => new(firstStatus),
                HttpStatusCode.Accepted => Json(People, firstStatus),
                _ => Json(People with { People = [] }, firstStatus)
            };
        });
        var draft = new PersonCreationDraft(new("  本\r\n人  ", new(2026, 4, 1), null));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreatePersonAsync(LedgerId, draft));
        Assert.Null(fixture.Api.CachedPeople(LedgerId));
        Assert.Equal(Person, Assert.Single((await fixture.Api.CreatePersonAsync(LedgerId, draft)).People));
        Assert.Equal(bodies[0], bodies[1]);
        using var document = JsonDocument.Parse(bodies[1]);
        Assert.All(keys, key => Assert.Equal($"\"{draft.RequestId:D}\"", key));
        Assert.All(bodies, body => Assert.DoesNotContain("requestId", body));
        Assert.Equal("本人", document.RootElement.GetProperty("name").GetString());
        Assert.Equal("2026-04-01", document.RootElement.GetProperty("validFrom").GetString());
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("validTo").ValueKind);
        Assert.Equal(2, fixture.Paths.Count);
        Assert.All(fixture.Paths, path => Assert.Equal((HttpMethod.Post, $"/ledgers/{LedgerId:D}/people"), path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NameOnlyUpdateOmitsProtectedPeriodWhileAdminCanExplicitlyClearIt(bool admin)
    {
        using var fixture = new Fixture(request =>
        {
            Assert.Equal(HttpMethod.Patch, request.Method);
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            Assert.Equal(Person.Revision, body.RootElement.GetProperty("revision").GetGuid());
            Assert.Equal(admin, body.RootElement.TryGetProperty("validFrom", out var from));
            Assert.Equal(admin, body.RootElement.TryGetProperty("validTo", out _));
            if (admin) Assert.Equal(JsonValueKind.Null, from.ValueKind);
            return Json(People);
        });
        await fixture.Api.UpdatePersonAsync(LedgerId, Person, new("新しい名前", null, null), admin);
        Assert.Single(fixture.Paths);
    }

    [Fact]
    public async Task DeleteSendsRevisionInQueryAndUsesReturnedList()
    {
        using var fixture = new Fixture(request =>
        {
            Assert.Equal(HttpMethod.Delete, request.Method);
            Assert.Null(request.Content);
            Assert.Equal($"?revision={Person.Revision:D}", request.RequestUri!.Query);
            Assert.False(request.Headers.Contains("Idempotency-Key"));
            return Json(new PeopleInfo([], Guid.NewGuid()));
        });
        Assert.Empty((await fixture.Api.DeletePersonAsync(LedgerId, Person)).People);
        Assert.Single(fixture.Paths);
    }

    [Theory]
    [InlineData("patch")] [InlineData("delete")] [InlineData("order")]
    public async Task RevisionConflictIsConfirmedWithoutFetchingOrApplyingAList(string operation)
    {
        using var f = new Fixture(_ => RecordRevisionResponse.Create());
        var error = await Assert.ThrowsAsync<PeopleRequestException>(() => Act(f, operation));
        Assert.Equal("revision_conflict", error.Code);
        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
        Assert.Null(error.Field);
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    [Fact]
    public async Task OrderUsesCommonRevisionAndAllIdsInOnePut()
    {
        using var fixture = new Fixture(request =>
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.EndsWith("/people/order", request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            Assert.Equal(People.OrderRevision, body.RootElement.GetProperty("revision").GetGuid());
            Assert.Equal(Person.PersonId, body.RootElement.GetProperty("personIds")[0].GetGuid());
            return Json(People);
        });
        await fixture.Api.SavePeopleOrderAsync(LedgerId, People.OrderRevision, [Person.PersonId]);
        Assert.Single(fixture.Paths);
    }

    [Fact]
    public async Task OrderKeepsTheSameBodyAfterCallerChangesIdsDuringRefresh()
    {
        var ids = new[] { Person.PersonId };
        var bodies = new List<string>();
        using var fixture = new Fixture(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/connect/token")
            {
                ids[0] = Guid.NewGuid();
                return Json(new { access_token = "updated", refresh_token = "rotated", token_type = "Bearer", expires_in = 900 });
            }

            bodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return request.Headers.Authorization!.Parameter == "old" ? new(HttpStatusCode.Unauthorized) : Json(People);
        });

        await fixture.Api.SavePeopleOrderAsync(LedgerId, People.OrderRevision, ids);

        Assert.Equal(3, fixture.Paths.Count);
        Assert.Equal(2, bodies.Count);
        Assert.Equal(bodies[0], bodies[1]);
        using var body = JsonDocument.Parse(bodies[1]);
        Assert.Equal(Person.PersonId, body.RootElement.GetProperty("personIds")[0].GetGuid());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task AuthorityLossAndLimitsDoNotClearLoginOrFetchLatest(HttpStatusCode status)
    {
        using var fixture = new Fixture(_ => LedgerClientTests.IndividualFailure(status));
        var error = await Assert.ThrowsAsync<PeopleRequestException>(() => fixture.Api.ListPeopleAsync(LedgerId));
        Assert.Equal(status, error.StatusCode);

        Assert.NotNull(fixture.Store.Current);
        Assert.Single(fixture.Paths);
    }

    [Fact]
    public async Task FieldErrorIsSeparatedFromRevisionConflict()
    {
        using var fixture = new Fixture(_ => MasterConflictProblemResponse.Create("duplicate_name"));
        var error = await Assert.ThrowsAsync<PeopleRequestException>(() => fixture.Api.CreatePersonAsync(LedgerId, new(new("本人", null, null))));
        Assert.Equal("name", error.Field);

    }

    [Fact]
    public async Task UnauthorizedRefreshUsesSameCreationRequestAndRotatedToken()
    {
        var sent = new List<(HttpContent Content, byte[] Bytes, string Key)>();
        var draft = new PersonCreationDraft(new(" 本\r\n人😀 ", null, null));
        using var fixture = new Fixture(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/connect/token")
                return Json(new { access_token = "updated", refresh_token = "rotated", token_type = "Bearer", expires_in = 900 });
            var content = request.Content!;
            sent.Add((content, content.ReadAsByteArrayAsync().GetAwaiter().GetResult(), request.Headers.GetValues("Idempotency-Key").Single()));
            return request.Headers.Authorization!.Parameter == "old" ? new(HttpStatusCode.Unauthorized) : Json(People);
        });
        await fixture.Api.CreatePersonAsync(LedgerId, draft);
        Assert.Equal(2, sent.Count);
        Assert.NotSame(sent[0].Content, sent[1].Content);
        Assert.Equal(sent[0].Bytes, sent[1].Bytes);
        Assert.Equal($"\"{draft.RequestId:D}\"", sent[0].Key);
        Assert.Equal(sent[0].Key, sent[1].Key);
        using var json = JsonDocument.Parse(sent[0].Bytes);
        Assert.Equal("本人😀", json.RootElement.GetProperty("name").GetString());
        Assert.Equal("rotated", fixture.Store.Current!.RefreshToken);
        Assert.Equal(3, fixture.Paths.Count);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("date")]
    [InlineData("revision")]
    public async Task MalformedSuccessDoesNotBecomeAnEmptyOrUsableList(string kind)
    {
        var row = new { personId = Person.PersonId, name = Person.Name, validFrom = kind == "date" ? "2026-02-30" : "2026-04-01",
            validTo = (string?)null,
            revision = kind == "revision" ? Guid.Empty : Person.Revision };
        using var fixture = new Fixture(_ => Json(new { people = kind == "duplicate" ? new[] { row, row } : new[] { row },
            orderRevision = Guid.NewGuid() }));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListPeopleAsync(LedgerId));
        Assert.NotNull(fixture.Store.Current);
    }

    [Theory]
    [InlineData("", "name")]
    [InlineData("long", "name")]
    [InlineData("period", "validTo")]
    public void InvalidInputsAreRejectedBeforeSending(string kind, string field)
    {
        var error = Assert.Throws<PersonInputException>(() => new PersonInput(kind == "long" ? new string('あ', 101) : kind,
            kind == "period" ? new(2026, 10, 1) : null, kind == "period" ? new(2026, 9, 30) : null));
        Assert.Equal(field, error.Field);
    }

    [Theory]
    [InlineData("legacy")] [InlineData("wrongStatus")] [InlineData("wrongType")]
    [InlineData("missingTitle")] [InlineData("permissions")] [InlineData("field")]
    [InlineData("latest")] [InlineData("errors")] [InlineData("duplicate")]
    [InlineData("unicode")] [InlineData("malformed")] [InlineData("wrongMedia")] [InlineData("wrongHttp")]
    public async Task InvalidForbiddenNeverConfirmsCreationRefusal(string variant)
    {
        using var f = new Fixture(_ => ForbiddenProblemResponse.Invalid(variant));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, "create"));
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    [Fact]
    public async Task NormalForbiddenOnOrdinaryReadIsInvalid()
    {
        using var f = new Fixture(_ => ForbiddenProblemResponse.Create());
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, "list"));
        Assert.Single(f.Paths);
    }

    [Fact]
    public async Task NormalForbiddenReportsDenialWithoutPrivateContext()
    {
        using var f = new Fixture(_ => ForbiddenProblemResponse.Create());
        var error = await Assert.ThrowsAsync<PeopleRequestException>(() => Act(f, "create"));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Equal("forbidden", error.Code);
        Assert.Null(error.Field);
        Assert.Single(f.Paths);
    }

    [Theory]
    [InlineData("{\"currentRole\":\"Owner\",\"myPersonId\":null}")]
    [InlineData("{\"currentRole\":null,\"myPersonId\":\"7c46bcc2-bd09-4a35-a458-7e83848c35d0\"}")]
    [InlineData("{\"currentRole\":\"Admin\"}")]
    [InlineData("{\"currentRole\":\"Viewer\",\"myPersonId\":\"invalid\"}")]
    public async Task MalformedPermissionContextDoesNotBecomeUsablePermissions(string permission)
    {
        using var fixture = new Fixture(_ => new(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("{\"permissions\":" + permission + "}", Encoding.UTF8, "application/json")
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListPeopleAsync(LedgerId));
        Assert.NotNull(fixture.Store.Current);
    }

    [Theory]
    [InlineData("create", "duplicate_name", "valid", "name")]
    [InlineData("patch", "duplicate_name", "valid", "name")]
    [InlineData("create", "created_result_deleted", "valid", null)]
    [InlineData("delete", "referenced", "valid", null)]
    [InlineData("patch", "period_conflict", "valid", "validFrom")]
    [InlineData("patch", "period_conflict", "validTo", "validTo")]
    public async Task MasterConflictProblemIsTypedForItsOperation(string operation, string code, string variant, string? field)
    {
        using var f = new Fixture(_ => MasterConflictProblemResponse.Create(code, variant));
        var error = await Assert.ThrowsAsync<PeopleRequestException>(() => code == "period_conflict"
            ? f.Api.UpdatePersonAsync(LedgerId, Person, new("変更", new DateOnly(2026, 5, 1), new DateOnly(2026, 8, 1)), true)
            : Act(f, operation));
        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
        Assert.Equal(code, error.Code);
        Assert.Equal(field, error.Field);

        Assert.DoesNotContain("サーバー本文", error.Message);
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(400, "category_income_expense_conflict")]
    [InlineData(400, "duplicate_name")]
    [InlineData(400, "created_result_deleted")]
    [InlineData(400, "duplicate_person_name")]
    [InlineData(400, "duplicate_category_name")]
    [InlineData(400, "duplicate_payment_method_name")]
    [InlineData(422, "category_income_expense_conflict")]
    [InlineData(422, "duplicate_name")]
    [InlineData(422, "created_result_deleted")]
    [InlineData(422, "duplicate_person_name")]
    [InlineData(422, "duplicate_category_name")]
    [InlineData(422, "duplicate_payment_method_name")]
    [InlineData(503, "category_income_expense_conflict")]
    [InlineData(503, "duplicate_name")]
    [InlineData(503, "created_result_deleted")]
    [InlineData(503, "duplicate_person_name")]
    [InlineData(503, "duplicate_category_name")]
    [InlineData(503, "duplicate_payment_method_name")]
    [InlineData(400, "referenced")]
    [InlineData(400, "period_conflict")]
    [InlineData(400, "person_referenced")]
    [InlineData(400, "category_referenced")]
    [InlineData(400, "payment_method_referenced")]
    [InlineData(400, "person_period_conflict")]
    [InlineData(400, "category_period_conflict")]
    [InlineData(400, "payment_method_period_conflict")]
    [InlineData(422, "referenced")]
    [InlineData(422, "period_conflict")]
    [InlineData(422, "person_referenced")]
    [InlineData(422, "category_referenced")]
    [InlineData(422, "payment_method_referenced")]
    [InlineData(422, "person_period_conflict")]
    [InlineData(422, "category_period_conflict")]
    [InlineData(422, "payment_method_period_conflict")]
    [InlineData(503, "referenced")]
    [InlineData(503, "period_conflict")]
    [InlineData(503, "person_referenced")]
    [InlineData(503, "category_referenced")]
    [InlineData(503, "payment_method_referenced")]
    [InlineData(503, "person_period_conflict")]
    [InlineData(503, "category_period_conflict")]
    [InlineData(503, "payment_method_period_conflict")]
    public async Task OtherProblemTypesIgnoreUnknownLegacyCodeExtension(int status, string extension)
    {
        var body = status switch
        {
            400 => """{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input","title":"入力エラー","status":400,"detail":"入力内容を確認してください。","errors":{"name":["名前を確認してください。"]}}""",
            422 => RequestConflictResponse.Body,
            _ => StoreProblemResponse.Body
        };
        var extended = body.Insert(body.Length - 1, ",\"code\":\"" + extension + "\"");
        using var f = new Fixture(_ => new((HttpStatusCode)status)
        {
            Content = new StringContent(extended, Encoding.UTF8, "application/problem+json")
        });

        var error = await Assert.ThrowsAsync<PeopleRequestException>(() => Act(f, "create"));
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Equal(status switch { 400 => "invalid_input", 422 => "request_conflict", _ => "store_unavailable" }, error.Code);
        Assert.Equal(status == 400 ? "name" : null, error.Field);
        Assert.Equal((HttpMethod.Post, $"/ledgers/{LedgerId:D}/people"), Assert.Single(f.Paths));
        Assert.NotNull(f.Store.Current);
    }

    public static IEnumerable<object[]> MalformedBoundaryProblemCases()
    {
        foreach (var status in new[] { 403, 404, 429 })
        {
            foreach (var code in new[] { "duplicate_name", "created_result_deleted", "other" })
            {
                foreach (var variant in new[] { "truncated", "duplicateType", "nestedDuplicate", "bom", "invalidUtf8", "unicode", "charset" })
                    yield return [status, code, variant];
            }
        }
    }

    [Theory]
    [MemberData(nameof(MalformedBoundaryProblemCases))]
    public async Task MalformedDeclaredBoundaryProblemIsNotADefiniteRejection(int status, string code, string variant)
    {
        using var f = new Fixture(_ => MasterConflictProblemResponse.CreateAtStatus(code, variant, status));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, "create"));
        Assert.Equal((HttpMethod.Post, $"/ledgers/{LedgerId:D}/people"), Assert.Single(f.Paths));
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(403, "otherType")]
    [InlineData(404, "otherType")]
    [InlineData(429, "otherType")]
    [InlineData(429, "html")]
    [InlineData(429, "text")]
    [InlineData(429, "empty")]
    public async Task BoundaryResponseDoesNotRequireBusinessProblemJson(int status, string variant)
    {
        var ledger = new LedgerInfo(LedgerId, "家計簿", LedgerRole.Admin, Guid.NewGuid(), Person.PersonId);
        using var f = new Fixture(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/open")) return Json(ledger);
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith("/people")) return Json(People);
            return new((HttpStatusCode)status)
            {
                Content = variant switch
                {
                    "otherType" => new StringContent("""{"type":"about:blank","code":"duplicate_name","title":"拒否","status":403,"detail":"境界応答"}""".Replace("\"status\":403", $"\"status\":{status}"), Encoding.UTF8, "application/problem+json"),
                    "html" => new StringContent("<html>rate limited</html>", Encoding.UTF8, "text/html"),
                    "text" => new StringContent("rate limited", Encoding.UTF8, "text/plain"),
                    _ => new ByteArrayContent([])
                }
            };
        });
        if (status is 403 or 404)
        {
            await f.Api.OpenLedgerAsync(LedgerId);
            await f.Api.GetPeopleAsync(LedgerId);
            var cached = f.Api.CachedPeople(LedgerId);
            Assert.NotNull(cached);
            var generation = f.Api.Masters.Capture();
            f.Paths.Clear();

            await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, "create"));

            Assert.Same(cached, f.Api.CachedPeople(LedgerId));
            Assert.Equal(new PeoplePermissions(LedgerRole.Admin, Person.PersonId), f.Api.LedgerPermissions(LedgerId));
            Assert.True(f.Api.Masters.IsCurrent(generation.Ledger));
        }
        else
        {
            var error = await Assert.ThrowsAsync<PeopleRequestException>(() => Act(f, "create"));
            Assert.Equal((HttpStatusCode)status, error.StatusCode);
        }
        Assert.Equal((HttpMethod.Post, $"/ledgers/{LedgerId:D}/people"), Assert.Single(f.Paths));
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("patch", "category_income_expense_conflict", "valid", 0)]
    [MemberData(nameof(MasterConflictProblemResponse.InvalidCases), MemberType = typeof(MasterConflictProblemResponse))]
    public async Task InvalidMasterConflictProblemIsNotADefiniteRejection(string operation, string code, string variant, int status)
    {
        using var f = new Fixture(_ => MasterConflictProblemResponse.CreateAtStatus(code, variant, status));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, operation));
        var collectionPath = $"/ledgers/{LedgerId:D}/people";
        var expected = operation switch
        {
            "list" => (HttpMethod.Get, collectionPath),
            "create" => (HttpMethod.Post, collectionPath),
            "patch" => (HttpMethod.Patch, $"{collectionPath}/{Person.PersonId:D}"),
            "delete" => (HttpMethod.Delete, $"{collectionPath}/{Person.PersonId:D}"),
            "order" => (HttpMethod.Put, $"{collectionPath}/order"),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        Assert.Equal(expected, Assert.Single(f.Paths));
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [MemberData(nameof(RecordRevisionResponse.InvalidMasterCases), MemberType = typeof(RecordRevisionResponse))]
    public async Task InvalidRevisionConflictIsNotADefiniteRejection(string operation, string variant, int status)
    {
        using var f = new Fixture(_ => RecordRevisionResponse.Create(status, variant));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, operation));
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    private static Task Act(Fixture f, string operation) => operation switch
    {
        "list" => f.Api.ListPeopleAsync(LedgerId),
        "create" => f.Api.CreatePersonAsync(LedgerId, new(new("本人", null, null))),
        "patch" => f.Api.UpdatePersonAsync(LedgerId, Person, new("変更", null, null), false),
        "delete" => f.Api.DeletePersonAsync(LedgerId, Person),
        _ => f.Api.SavePeopleOrderAsync(LedgerId, People.OrderRevision, [Person.PersonId])
    };

    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(value, options: BusinessResponseJson.Options) };
    private sealed class Fixture : IDisposable
    {
        private readonly HttpClient http;
        public Store Store { get; } = new();
        public List<(HttpMethod, string)> Paths { get; } = [];
        public MonetailApiClient Api { get; }
        public Fixture(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            var endpoint = ApiEndpoint.Parse("https://synthetic-api.example");
            http = new(new Handler(request =>
            {
                Assert.Equal("https", request.RequestUri!.Scheme);
                if (request.RequestUri.AbsolutePath != "/connect/token") Assert.NotNull(request.Headers.Authorization);
                Paths.Add((request.Method, request.RequestUri.AbsolutePath));
                return respond(request);
            }));
            Api = new MonetailApiClient(new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, Store), http);
        }
        public void Dispose() => http.Dispose();
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(respond(request));
    }
    internal sealed class Store : ITokenStore
    {
        public TokenSet? Current { get; set; } = new("old", "refresh", DateTimeOffset.UtcNow.AddMinutes(10));
        public int Loads { get; private set; }
        public TokenSet? Load(ApiEndpoint endpoint)
        {
            Loads++;
            return Current;
        }
        public void Save(ApiEndpoint endpoint, TokenSet tokens) => Current = tokens;
        public void Clear() => Current = null;
    }
}
