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

public sealed class PaymentMethodsClientTests
{
    private static readonly Guid Ledger = Guid.NewGuid(), Owner = Guid.NewGuid(), Other = Guid.NewGuid(), EmptyOwner = Guid.NewGuid();
    private static readonly PaymentMethodInfo Row = new(Guid.NewGuid(), Owner, "現金", new(2026, 1, 1), new(2027, 12, 31), Guid.NewGuid());
    private static readonly PaymentMethodInfo Expired = new(Guid.NewGuid(), Owner, "終了済み", null, new(2000, 1, 1), Guid.NewGuid());
    private static readonly PaymentMethodsInfo State = new([Expired, Row], [new(Other, Guid.NewGuid()), new(Owner, Guid.NewGuid()), new(EmptyOwner, Guid.NewGuid())], Owner, LedgerRole.Admin);
    private static PaymentMethodCreationDraft Draft() => new(Owner, new("  現\u2028金  ", new(2026, 1, 1), null));

    [Fact]
    public async Task ListPreservesAllDatesApiArrayOrderAndZeroPaymentOwners()
    {
        using var f = new Fixture(_ => Json(State)); var value = await f.Api.ListPaymentMethodsAsync(Ledger);
        Assert.Equal(State.PaymentMethods, value.PaymentMethods); Assert.Equal(State.OwnerOrderRevisions, value.OwnerOrderRevisions);
        Assert.Equal(Owner, value.MyPersonId); Assert.Equal(LedgerRole.Admin, value.CurrentRole);
        Assert.Single(f.Paths); Assert.Equal((HttpMethod.Get, $"/ledgers/{Ledger:D}/payment-methods"), f.Paths[0]);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task CreationRetryAndAuthenticationRefreshKeepDraftIdAndExactBody(bool refresh)
    {
        var keys = new List<string>();
        var bodies = new List<string>();
        using var f = new Fixture(request => {
            if (request.RequestUri!.AbsolutePath == "/connect/token") return Json(new { access_token = "updated", refresh_token = "rotated", token_type = "Bearer", expires_in = 900 });
            Assert.Equal(HttpMethod.Post, request.Method);
            keys.Add(request.Headers.GetValues("Idempotency-Key").Single());
            bodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return bodies.Count == 1 ? new(refresh ? HttpStatusCode.Unauthorized : HttpStatusCode.ServiceUnavailable) : Json(State);
        });
        var draft = Draft();
        if (!refresh) await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.CreatePaymentMethodAsync(Ledger, draft));
        var created = await f.Api.CreatePaymentMethodAsync(Ledger, draft);
        Assert.Equal(State.PaymentMethods, created.PaymentMethods);
        Assert.Equal(State.OwnerOrderRevisions, created.OwnerOrderRevisions);
        Assert.Equal(bodies[0], bodies[1]); using var json = JsonDocument.Parse(bodies[1]);
        Assert.All(keys, key => Assert.Equal($"\"{draft.RequestId:D}\"", key));
        Assert.All(bodies, body => Assert.DoesNotContain("requestId", body));
        Assert.Equal(Owner, json.RootElement.GetProperty("ownerPersonId").GetGuid()); Assert.Equal("現金", json.RootElement.GetProperty("name").GetString());
        Assert.Equal("2026-01-01", json.RootElement.GetProperty("validFrom").GetString()); Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("validTo").ValueKind);
        Assert.Equal(refresh ? 3 : 2, f.Paths.Count);
        if (refresh) Assert.Equal("rotated", f.Store.Current!.RefreshToken);
    }

    [Theory]
    [InlineData("name")] [InlineData("clearFrom")] [InlineData("setTo")] [InlineData("all")]
    public async Task PatchDistinguishesOmittedNameAndDatesFromExplicitNull(string kind)
    {
        var change = kind switch {
            "name" => new PaymentMethodChanges("  カード  "),
            "clearFrom" => new PaymentMethodChanges(validFrom: new(null)),
            "setTo" => new PaymentMethodChanges(validTo: new(new DateOnly(2028, 1, 1))),
            _ => new PaymentMethodChanges("  カード ", new(null), new(null))
        };
        using var f = new Fixture(request => {
            Assert.Equal(HttpMethod.Patch, request.Method); Assert.EndsWith($"/{Row.PaymentMethodId:D}", request.RequestUri!.AbsolutePath);
            using var json = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()); var body = json.RootElement;
            Assert.Equal(Row.Revision, body.GetProperty("revision").GetGuid());
            Assert.Equal(kind is "name" or "all", body.TryGetProperty("name", out var name));
            if (kind is "name" or "all") Assert.Equal("カード", name.GetString());
            Assert.Equal(kind is "clearFrom" or "all", body.TryGetProperty("validFrom", out var from));
            if (kind is "clearFrom" or "all") Assert.Equal(JsonValueKind.Null, from.ValueKind);
            Assert.Equal(kind is "setTo" or "all", body.TryGetProperty("validTo", out var to));
            if (kind == "setTo") Assert.Equal("2028-01-01", to.GetString());
            if (kind == "all") Assert.Equal(JsonValueKind.Null, to.ValueKind);
            Assert.False(body.TryGetProperty("ownerPersonId", out _)); Assert.False(body.TryGetProperty("displayOrder", out _));
            return Json(State);
        });
        await f.Api.UpdatePaymentMethodAsync(Ledger, Row, change); Assert.Single(f.Paths);
    }

    [Fact]
    public async Task DeleteUsesRowRevisionAndReturnedListWithoutGet()
    {
        using var f = new Fixture(request => {
            Assert.Equal(HttpMethod.Delete, request.Method); Assert.EndsWith($"/{Row.PaymentMethodId:D}", request.RequestUri!.AbsolutePath);
            Assert.Null(request.Content);
            Assert.Equal($"?revision={Row.Revision:D}", request.RequestUri!.Query);
            Assert.False(request.Headers.Contains("Idempotency-Key"));
            return Json(State with { PaymentMethods = [] });
        });
        Assert.Empty((await f.Api.DeletePaymentMethodAsync(Ledger, Row)).PaymentMethods); Assert.Single(f.Paths);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task OrderSendsOneOwnerRevisionAndFullIdsWithoutDateFiltering(int count)
    {
        var ids = State.PaymentMethods.Take(count).Select(r => r.PaymentMethodId).ToArray(); var revision = State.OwnerOrderRevisions[1].OrderRevision;
        using var f = new Fixture(request => {
            Assert.Equal(HttpMethod.Put, request.Method); Assert.EndsWith("/payment-methods/order", request.RequestUri!.AbsolutePath);
            using var json = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            Assert.Equal(Owner.ToString("D"), json.RootElement.GetProperty("ownerPersonId").GetString());
            Assert.Equal(revision.ToString("D"), json.RootElement.GetProperty("revision").GetString());
            Assert.Equal(ids.Select(id => id.ToString("D")), json.RootElement.GetProperty("paymentMethodIds").EnumerateArray().Select(p => p.GetString()));
            return Json(State);
        });
        await f.Api.SavePaymentMethodOrderAsync(Ledger, Owner, revision, ids); Assert.Single(f.Paths);
    }

    [Theory]
    [InlineData("patch")] [InlineData("delete")] [InlineData("order")]
    public async Task RevisionConflictsHaveOperationSpecificTypedLatestAndNoAutomaticFetch(string operation)
    {
        var order = new PaymentMethodOrderInfo(Owner, Guid.NewGuid(), [Expired, Row]);
        using var f = new Fixture(_ => operation == "order"
            ? RecordRevisionResponse.Row(order)
            : RecordRevisionResponse.Row(Row));
        var error = await Assert.ThrowsAsync<PaymentMethodRequestException>(() => Act(f, operation));
        Assert.Equal("revision_conflict", error.Code);
        if (operation == "order") { Assert.Equal(order.OrderRevision, error.LatestOrder!.OrderRevision); Assert.Equal(order.PaymentMethods, error.LatestOrder.PaymentMethods); }
        else Assert.Equal(Row, error.LatestPaymentMethod);
        Assert.Single(f.Paths); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("duplicate_name")]
    [InlineData("created_result_deleted")] [InlineData("request_conflict")]
    public async Task OtherConflictsPreserveCodesAndDoNotRequireLatest(string code)
    {
        using var f = new Fixture(_ => code == "request_conflict" ? RequestConflictResponse.Create() : code is "duplicate_name" or "created_result_deleted" ? MasterConflictProblemResponse.Create(code) : Json(new { code, field = "name", message = "表示しないサーバー本文" }, HttpStatusCode.Conflict));
        var error = await Assert.ThrowsAsync<PaymentMethodRequestException>(() => f.Api.CreatePaymentMethodAsync(Ledger, Draft()));
        Assert.Equal(code, error.Code); Assert.Equal(code is "request_conflict" or "created_result_deleted" ? null : "name", error.Field); Assert.Null(error.LatestPaymentMethod); Assert.Null(error.LatestOrder);
        Assert.DoesNotContain("サーバー本文", error.Message); Assert.Single(f.Paths);
    }

    [Theory]
    [InlineData("Admin", false)] [InlineData("Editor", true)] [InlineData("Editor", false)]
    [InlineData("Viewer", true)] [InlineData("Admin", true)]
    public async Task ListPreservesTheRoleAndMappingReportedByTheServer(string role, bool mapped)
    {
        var state = State with { CurrentRole = Enum.Parse<LedgerRole>(role), MyPersonId = mapped ? Owner : null };
        using var f = new Fixture(_ => Json(state));

        var info = await f.Api.ListPaymentMethodsAsync(Ledger);

        Assert.Equal(role, info.CurrentRole.ToString());
        Assert.Equal(state.MyPersonId, info.MyPersonId);
    }

    [Theory]
    [InlineData(403)] [InlineData(404)] [InlineData(429)]
    public async Task AuthorityLossAndLimitsRetainLoginWithoutGet(int status)
    {
        using var f = new Fixture(_ => status is 404 or 429 ? LedgerClientTests.IndividualFailure((HttpStatusCode)status) : ForbiddenProblemResponse.Create());
        var error = await Assert.ThrowsAsync<PaymentMethodRequestException>(() => f.Api.UpdatePaymentMethodAsync(Ledger, Row, new("新しい名前")));
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        if (status == 403) Assert.Equal("forbidden", error.Code);
        Assert.NotNull(f.Store.Current); Assert.Single(f.Paths);
    }

    [Fact]
    public async Task RefreshFailureClearsOnlyRejectedAuthentication()
    {
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath == "/connect/token"
            ? Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest) : new(HttpStatusCode.Unauthorized));
        await Assert.ThrowsAsync<AuthenticationRejectedException>(() => f.Api.ListPaymentMethodsAsync(Ledger)); Assert.Null(f.Store.Current); Assert.Equal(2, f.Paths.Count);
    }

    [Fact]
    public async Task ExternalLoginChangeDoesNotCarryDraftIntoAnotherAccount()
    {
        using var f = new Fixture(_ => Json(State)); await f.Api.ListPaymentMethodsAsync(Ledger);
        f.Store.Current = new("another", "another-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => f.Api.CreatePaymentMethodAsync(Ledger, Draft())); Assert.Single(f.Paths);
        Assert.Equal("another", f.Store.Current.AccessToken);
    }

    [Theory]
    [InlineData("name")] [InlineData("long")] [InlineData("emoji")] [InlineData("period")] [InlineData("patchPeriod")]
    [InlineData("emptyPatch")] [InlineData("owner")] [InlineData("revision")] [InlineData("duplicateIds")] [InlineData("emptyId")]
    public async Task InvalidInputDoesNotSendHttp(string kind)
    {
        using var f = new Fixture(_ => throw new InvalidOperationException("送信不可"));
        await Assert.ThrowsAsync<PaymentMethodInputException>(async () => {
            switch (kind)
            {
                case "name": await f.Api.CreatePaymentMethodAsync(Ledger, new(Owner, new("　 "))); break;
                case "long": await f.Api.CreatePaymentMethodAsync(Ledger, new(Owner, new(new string('あ', 101)))); break;
                case "emoji": await f.Api.CreatePaymentMethodAsync(Ledger, new(Owner, new(string.Concat(Enumerable.Repeat("😀", 51))))); break;
                case "period": await f.Api.CreatePaymentMethodAsync(Ledger, new(Owner, new("現金", new(2027, 1, 1), new(2026, 1, 1)))); break;
                case "patchPeriod": await f.Api.UpdatePaymentMethodAsync(Ledger, Row, new(validTo: new(new DateOnly(2020, 1, 1)))); break;
                case "emptyPatch": await f.Api.UpdatePaymentMethodAsync(Ledger, Row, new()); break;
                case "owner": await f.Api.CreatePaymentMethodAsync(Ledger, new(Guid.Empty, new("現金"))); break;
                case "revision": await f.Api.DeletePaymentMethodAsync(Ledger, Row with { Revision = Guid.Empty }); break;
                case "duplicateIds": await f.Api.SavePaymentMethodOrderAsync(Ledger, Owner, Guid.NewGuid(), [Row.PaymentMethodId, Row.PaymentMethodId]); break;
                default: await f.Api.SavePaymentMethodOrderAsync(Ledger, Owner, Guid.NewGuid(), [Guid.Empty]); break;
            }
        });
        Assert.Empty(f.Paths);
    }

    [Fact]
    public void Utf16LimitAllows100UnitsAnd50Emoji()
    {
        Assert.Equal(100, new PaymentMethodInput(new string('あ', 100)).Name.Length);
        Assert.Equal(100, new PaymentMethodInput(string.Concat(Enumerable.Repeat("😀", 50))).Name.Length);
    }

    [Theory]
    [InlineData("duplicatePayment")] [InlineData("duplicateOwner")] [InlineData("missingOwner")]
    [InlineData("oldOwnerKey")]
    [InlineData("unknownSelf")] [InlineData("role")] [InlineData("date")] [InlineData("period")]
    [InlineData("revision")] [InlineData("ownerShape")]
    [InlineData("missingPeriod")] [InlineData("emptyName")]
    public async Task MalformedListsNeverBecomeUsableOrEmptyState(string kind)
    {
        var payload = JsonSerializer.SerializeToNode(State, BusinessResponseJson.Options)!;
        var rows = payload["paymentMethods"]!.AsArray(); var owners = payload["ownerOrderRevisions"]!.AsArray();
        switch (kind)
        {
            case "duplicatePayment": rows.Add(rows[0]!.DeepClone()); break;
            case "duplicateOwner": owners.Add(owners[0]!.DeepClone()); break;
            case "missingOwner": rows[0]!["ownerPersonId"] = Guid.NewGuid().ToString(); break;
            case "oldOwnerKey":
                owners[0]!["personId"] = owners[0]!["ownerPersonId"]!.DeepClone();
                owners[0]!.AsObject().Remove("ownerPersonId");
                break;
            case "unknownSelf": payload["myPersonId"] = Guid.NewGuid().ToString(); break;
            case "role": payload["currentRole"] = "Owner"; break;
            case "date": rows[0]!["validFrom"] = "2026-02-30"; break;
            case "period": rows[0]!["validFrom"] = "2026-01-01"; break;
            case "revision": owners[0]!["orderRevision"] = Guid.Empty.ToString(); break;
            case "ownerShape": owners[0] = null; break;
            case "missingPeriod": rows[0]!.AsObject().Remove("validTo"); break;
            default: rows[0]!["name"] = " "; break;
        }
        using var f = new Fixture(_ => new(HttpStatusCode.OK) { Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json") });
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListPaymentMethodsAsync(Ledger)); Assert.NotNull(f.Store.Current); Assert.Single(f.Paths);
    }

    [Theory]
    [InlineData("missing")] [InlineData("wrongRow")] [InlineData("wrongOwner")] [InlineData("duplicateIds")]
    [InlineData("badOrderRevision")] [InlineData("badOrderId")]
    [InlineData("wrongRowOwner")] [InlineData("missingRows")] [InlineData("rowOwner")] [InlineData("emptyRevision")]
    public async Task MalformedOrMisdirectedConflictsDoNotReplaceInput(string kind)
    {
        var order = kind is "wrongOwner" or "duplicateIds" or "badOrderRevision" or "badOrderId" or "wrongRowOwner" or "missingRows";
        object? latest = kind switch {
            "wrongRowOwner" => new PaymentMethodOrderInfo(Owner, Guid.NewGuid(), [Row with { OwnerPersonId = Other }]),
            "missingRows" => new { ownerPersonId = Owner, orderRevision = Guid.NewGuid() },
            "rowOwner" => Row with { OwnerPersonId = Other },
            "emptyRevision" => Row with { Revision = Guid.Empty },
            "wrongRow" => Row with { PaymentMethodId = Guid.NewGuid() },
            "wrongOwner" => new PaymentMethodOrderInfo(Other, Guid.NewGuid(), [Row]),
            "duplicateIds" => new PaymentMethodOrderInfo(Owner, Guid.NewGuid(), [Row, Row]),
            "badOrderRevision" => new PaymentMethodOrderInfo(Owner, Guid.Empty, []),
            "badOrderId" => new PaymentMethodOrderInfo(Owner, Guid.NewGuid(), [Row with { PaymentMethodId = Guid.Empty }]), _ => null
        };
        using var f = new Fixture(_ => RecordRevisionResponse.Row(latest));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, order ? "order" : "patch")); Assert.NotNull(f.Store.Current); Assert.Single(f.Paths);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("other-owner-only")]
    [InlineData("invalid-owner-version")]
    [InlineData("accepted")]
    public async Task InvalidCreateResponseDoesNotReplacePaymentCache(string kind)
    {
        using var f = new Fixture(request => request.Method == HttpMethod.Get ? Json(State) : kind switch
        {
            "empty" => Json(State with { PaymentMethods = [] }),
            "other-owner-only" => Json(State with { PaymentMethods = [Row with { OwnerPersonId = Other }] }),
            "invalid-owner-version" => Json(State with { OwnerOrderRevisions = [] }),
            _ => Json(State, HttpStatusCode.Accepted)
        });
        var before = await f.Api.ListPaymentMethodsAsync(Ledger);
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.CreatePaymentMethodAsync(Ledger, Draft()));
        Assert.Same(before, f.Api.CachedPayments(Ledger));
        Assert.Equal(2, f.Paths.Count);
    }

    [Fact]
    public async Task EmptyPaymentMethodsListIsStillValidOnGet()
    {
        using var f = new Fixture(_ => Json(State with { PaymentMethods = [] }));
        Assert.Empty((await f.Api.ListPaymentMethodsAsync(Ledger)).PaymentMethods);
        Assert.Single(f.Paths);
    }

    [Fact]
    public async Task CreationAdoptsCurrentPaymentListIgnoringObsoleteTopLevelId()
    {
        var renamed = Row with { Name = "改名後" };
        using var f = new Fixture(_ => Json(new { paymentMethods = new[] { renamed, Expired }, State.OwnerOrderRevisions, State.CurrentRole, State.MyPersonId, paymentMethodId = false }, HttpStatusCode.Created));
        var result = await f.Api.CreatePaymentMethodAsync(Ledger, Draft());
        Assert.Equal(new[] { renamed, Expired }, result.PaymentMethods);
        Assert.Equal(State.OwnerOrderRevisions, result.OwnerOrderRevisions);
        Assert.Same(result, f.Api.CachedPayments(Ledger));
    }

    [Theory]
    [InlineData("{\"currentRole\":\"Owner\",\"myPersonId\":null}")]
    [InlineData("{\"currentRole\":null,\"myPersonId\":\"7c46bcc2-bd09-4a35-a458-7e83848c35d0\"}")]
    public async Task InvalidPermissionContextDoesNotGrantCapabilities(string permissions)
    {
        using var f = new Fixture(_ => new(HttpStatusCode.Forbidden) { Content = new StringContent("{\"permissions\":" + permissions + "}", Encoding.UTF8, "application/json") });
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListPaymentMethodsAsync(Ledger)); Assert.NotNull(f.Store.Current);
    }

    [Fact]
    public async Task PreCancelledOperationDoesNotSendOrClearAuthentication()
    {
        using var f = new Fixture(_ => Json(State)); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Api.ListPaymentMethodsAsync(Ledger, cancellation.Token));
        Assert.Empty(f.Paths); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("get")] [InlineData("patch")] [InlineData("delete")] [InlineData("order")]
    public async Task AuthenticationRefreshWorksForEveryOtherOperation(string operation)
    {
        var bodies = new List<string?>();
        using var f = new Fixture(request => {
            if (request.RequestUri!.AbsolutePath == "/connect/token") return Json(new { access_token = "updated", refresh_token = "rotated", token_type = "Bearer", expires_in = 900 });
            bodies.Add(request.Content?.ReadAsStringAsync().GetAwaiter().GetResult());
            return request.Headers.Authorization!.Parameter == "old" ? new(HttpStatusCode.Unauthorized) : Json(State);
        });
        if (operation == "get") await f.Api.ListPaymentMethodsAsync(Ledger); else await Act(f, operation);
        Assert.Equal(2, bodies.Count); Assert.Equal(bodies[0], bodies[1]); Assert.Equal("rotated", f.Store.Current!.RefreshToken);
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
        var error = await Assert.ThrowsAsync<PaymentMethodRequestException>(() => code == "period_conflict"
            ? f.Api.UpdatePaymentMethodAsync(Ledger, Row, new(validFrom: new(new DateOnly(2026, 2, 1)), validTo: new(new DateOnly(2027, 11, 1))))
            : Act(f, operation));
        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
        Assert.Equal(code, error.Code);
        Assert.Equal(field, error.Field);

        Assert.DoesNotContain("サーバー本文", error.Message);
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("patch", "category_income_expense_conflict", "valid", 0)]
    [MemberData(nameof(MasterConflictProblemResponse.InvalidCases), MemberType = typeof(MasterConflictProblemResponse))]
    public async Task InvalidMasterConflictProblemIsNotADefiniteRejection(string operation, string code, string variant, int status)
    {
        using var f = new Fixture(_ => MasterConflictProblemResponse.CreateAtStatus(code, variant, status));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, operation));
        var collectionPath = $"/ledgers/{Ledger:D}/payment-methods";
        var expected = operation switch
        {
            "list" => (HttpMethod.Get, collectionPath),
            "create" => (HttpMethod.Post, collectionPath),
            "patch" => (HttpMethod.Patch, $"{collectionPath}/{Row.PaymentMethodId:D}"),
            "delete" => (HttpMethod.Delete, $"{collectionPath}/{Row.PaymentMethodId:D}"),
            "order" => (HttpMethod.Put, $"{collectionPath}/order"),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        Assert.Equal(expected, Assert.Single(f.Paths));
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [MemberData(nameof(RecordRevisionResponse.InvalidMasterRows), MemberType = typeof(RecordRevisionResponse))]
    public async Task InvalidRowRevisionIsNotADefiniteRejection(string operation, string variant, int status)
    {
        using var f = new Fixture(_ => variant switch
        {
            "legacy-row" => Json(new { code = "revision_conflict", latest = Row }, HttpStatusCode.Conflict),
            "legacy-list" => Json(new { code = "revision_conflict", latest = State }, HttpStatusCode.Conflict),
            _ => RecordRevisionResponse.Row(Row, status, variant)
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, operation));
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [MemberData(nameof(RecordRevisionResponse.InvalidMasterOrders), MemberType = typeof(RecordRevisionResponse))]
    public async Task InvalidOrderRevisionDoesNotReplaceTheOrder(string operation, string variant, int status)
    {
        using var f = new Fixture(_ => RecordRevisionResponse.MasterOrder("paymentMethods", Row, Owner, variant, status));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, operation));
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("empty")] [InlineData("replacement")] [InlineData("foreign-id")]
    public async Task OrderConflictOnlyChangesSelectedOwnersCachedRowsAndRevision(string kind)
    {
        var outside = Row with { OwnerPersonId = Other, PaymentMethodId = Guid.NewGuid(), Name = "別の所有者" };
        var secondOutside = outside with { PaymentMethodId = Guid.NewGuid(), Name = "同じ所有者の別の方法" };
        var current = State with { PaymentMethods = [outside, secondOutside, Expired, Row] };
        var revision = Guid.NewGuid();
        PaymentMethodInfo[] replacement = kind switch
        {
            "empty" => [],
            "foreign-id" => [Row with { PaymentMethodId = outside.PaymentMethodId }],
            _ => [Row with { PaymentMethodId = Guid.NewGuid() }, Row]
        };
        using var f = new Fixture(request => request.Method == HttpMethod.Get ? Json(current)
            : RecordRevisionResponse.Row(new PaymentMethodOrderInfo(Owner, revision, replacement)));
        var before = await f.Api.ListPaymentMethodsAsync(Ledger);
        if (kind == "foreign-id")
        {
            await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, "order"));
            Assert.Same(before, f.Api.CachedPayments(Ledger));
        }
        else
        {
            await Assert.ThrowsAsync<PaymentMethodRequestException>(() => Act(f, "order"));
            var after = f.Api.CachedPayments(Ledger)!;
            Assert.Equal(replacement, after.PaymentMethods.Where(row => row.OwnerPersonId == Owner));
            Assert.Equal(new[] { outside, secondOutside }, after.PaymentMethods.Where(row => row.OwnerPersonId == Other));
            Assert.Equal(revision, after.OwnerOrderRevisions.Single(row => row.OwnerPersonId == Owner).OrderRevision);
            Assert.Equal(before.OwnerOrderRevisions.Where(row => row.OwnerPersonId != Owner), after.OwnerOrderRevisions.Where(row => row.OwnerPersonId != Owner));
            Assert.Equal((before.CurrentRole, before.MyPersonId), (after.CurrentRole, after.MyPersonId));
        }
        Assert.Equal(2, f.Paths.Count);
    }

    [Fact]
    public async Task DelayedConflictForAnotherOwnerCannotRollBackNewerCachedOrder()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newer = new PaymentMethodOrderInfo(Other, Guid.NewGuid(), [Row with { OwnerPersonId = Other, PaymentMethodId = Guid.NewGuid() }]);
        using var f = new Fixture((request, token) => request.Method == HttpMethod.Get ? Task.FromResult(Json(State)) : pending.Task.WaitAsync(token));
        await f.Api.ListPaymentMethodsAsync(Ledger);
        var earlier = Act(f, "order");
        // 新しい所有者別応答の公開と古いPUTのcache反映の順を、認証の排他と独立に再現する。
        f.Api.Masters.UpdatePaymentsOrder(f.Api.Masters.Capture(), Ledger, newer);
        var before = f.Api.CachedPayments(Ledger);
        pending.SetResult(RecordRevisionResponse.Row(new PaymentMethodOrderInfo(Owner, Guid.NewGuid(), [])));
        await Assert.ThrowsAsync<PaymentMethodRequestException>(() => earlier);
        var latest = f.Api.CachedPayments(Ledger)!;
        Assert.Same(before, latest);
        Assert.Equal(newer.OrderRevision, latest.OwnerOrderRevisions.Single(row => row.OwnerPersonId == Other).OrderRevision);
        Assert.Equal(newer.PaymentMethods, latest.PaymentMethods.Where(row => row.OwnerPersonId == Other));
        Assert.Equal(2, f.Paths.Count);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task OwnerRevisionNeverFabricatesAMissingSnapshotOrOwner(bool cached)
    {
        var unknownOwner = Guid.NewGuid();
        using var f = new Fixture(request => request.Method == HttpMethod.Get ? Json(State) :
            RecordRevisionResponse.Row(new PaymentMethodOrderInfo(unknownOwner, Guid.NewGuid(), [])));
        if (cached) await f.Api.ListPaymentMethodsAsync(Ledger);
        var before = f.Api.CachedPayments(Ledger);
        await Assert.ThrowsAsync<PaymentMethodRequestException>(() => f.Api.SavePaymentMethodOrderAsync(Ledger, unknownOwner, Guid.NewGuid(), []));
        Assert.Same(before, f.Api.CachedPayments(Ledger));
        Assert.Equal(cached ? 2 : 1, f.Paths.Count);
    }

    private static Task Act(Fixture f, string operation) => operation switch {
        "list" => f.Api.ListPaymentMethodsAsync(Ledger), "create" => f.Api.CreatePaymentMethodAsync(Ledger, Draft()), "patch" => f.Api.UpdatePaymentMethodAsync(Ledger, Row, new("変更")),
        "delete" => f.Api.DeletePaymentMethodAsync(Ledger, Row), _ => f.Api.SavePaymentMethodOrderAsync(Ledger, Owner, Guid.NewGuid(), [Row.PaymentMethodId])
    };
    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(value, options: BusinessResponseJson.Options) };
    private sealed class Fixture : IDisposable
    {
        private readonly HttpClient http;
        public PeopleClientTests.Store Store { get; } = new();
        public List<(HttpMethod, string)> Paths { get; } = [];
        public MonetailApiClient Api { get; }
        public Fixture(Func<HttpRequestMessage, HttpResponseMessage> respond) : this((request, _) => Task.FromResult(respond(request))) { }
        public Fixture(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            var endpoint = ApiEndpoint.Parse("https://synthetic-api.example");
            http = new(new Handler((request, token) => {
                Assert.Equal("https", request.RequestUri!.Scheme);
                if (request.RequestUri.AbsolutePath != "/connect/token") Assert.NotNull(request.Headers.Authorization);
                Paths.Add((request.Method, request.RequestUri.AbsolutePath)); return respond(request, token);
            }));
            Api = new MonetailApiClient(new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, Store), http);
        }
        public void Dispose() => http.Dispose();
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => respond(request, token);
    }
}
