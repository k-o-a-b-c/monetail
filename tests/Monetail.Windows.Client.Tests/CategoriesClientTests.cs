using Monetail.Domain.Masters;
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

public sealed class CategoriesClientTests
{
    private static readonly Guid Ledger = Guid.NewGuid();
    private static readonly CategoryInfo Row = new(Guid.NewGuid(), "食費", IncomeExpenseKind.Expense, "ReducedFood", new(2026,4,1), new(2026,9,30), Guid.NewGuid());
    private static readonly CategoryInfo Expired = new(Guid.NewGuid(), "給与", IncomeExpenseKind.Income, "Exempt", null, new(2000,1,1), Guid.NewGuid());
    private static readonly CategoriesInfo State = new([Expired, Row], Guid.NewGuid(), LedgerRole.Admin);
    private static CategoryCreationDraft Draft() => new(new("　食費　", IncomeExpenseKind.Expense, "ReducedFood", new(2026,4,1), new(2026,9,30)));

    [Fact]
    public async Task ListKeepsApiOrderAndExpiredRowsWithoutExtraGet()
    {
        using var f = new Fixture(_ => Json(State)); var state = await f.Api.ListCategoriesAsync(Ledger);
        Assert.Equal(State.Categories, state.Categories); Assert.Equal(State.OrderRevision, state.OrderRevision); Assert.Equal(LedgerRole.Admin, state.CurrentRole);
        Assert.Single(f.Paths); Assert.Equal((HttpMethod.Get, $"/ledgers/{Ledger:D}/categories"), f.Paths[0]);
    }

    [Fact]
    public async Task Empty503IsNotAConfirmedBusinessStoreFailure()
    {
        using var f = new Fixture(_ => new(HttpStatusCode.ServiceUnavailable));
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListCategoriesAsync(Ledger));
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("Income", "Standard")] [InlineData("Expense", "ReducedFood")]
    [InlineData("Expense", "ReducedNewspaper")] [InlineData("Income", "Exempt")]
    public async Task CreateSendsOnlyConfirmedCodesAndReturnsUpdatedList(string income, string tax)
    {
        using var f = new Fixture(request => {
            Assert.Equal(HttpMethod.Post, request.Method); var body = Body(request);
            Assert.Equal(5, body.EnumerateObject().Count());
            Assert.Equal(JsonValueKind.Null,body.GetProperty("validFrom").ValueKind); Assert.Equal(JsonValueKind.Null,body.GetProperty("validTo").ValueKind); Assert.Equal("食費", body.GetProperty("name").GetString());
            Assert.Equal(income, body.GetProperty("incomeExpense").GetString()); Assert.Equal(tax, body.GetProperty("taxCategoryCode").GetString());
            return Json(State with { Categories = [Row with { IncomeExpense = Enum.Parse<IncomeExpenseKind>(income), TaxCategoryCode = tax }] }, HttpStatusCode.Created);
        });
        var created = await f.Api.CreateCategoryAsync(Ledger, new(new(" 食費 ", Enum.Parse<IncomeExpenseKind>(income), tax)));
        var row = Assert.Single(created.Categories);
        Assert.Equal(Row.CategoryId, row.CategoryId);
        Assert.Equal(tax, row.TaxCategoryCode);
        Assert.Single(f.Paths);
    }

    [Theory]
    [InlineData("network")] [InlineData("store")] [InlineData("refresh")]
    public async Task CreationRetryKeepsRequestIdAndNormalizedInput(string failure)
    {
        var keys = new List<string>();
        var bodies = new List<string>();
        using var f = new Fixture(request => {
            if (request.RequestUri!.AbsolutePath == "/connect/token") return Refreshed();
            keys.Add(request.Headers.GetValues("Idempotency-Key").Single());
            bodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            if (bodies.Count == 1)
            {
                if (failure == "network") throw new HttpRequestException("synthetic");
                return failure == "refresh" ? new(HttpStatusCode.Unauthorized) : StoreProblemResponse.Create();
            }
            return Json(State);
        });
        var draft = Draft();
        if (failure == "network") await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.CreateCategoryAsync(Ledger, draft));
        if (failure == "store") await Assert.ThrowsAsync<CategoryRequestException>(() => f.Api.CreateCategoryAsync(Ledger, draft));
        var created = await f.Api.CreateCategoryAsync(Ledger, draft);
        Assert.Equal(State.Categories, created.Categories);
        Assert.Equal(bodies[0], bodies[1]);
        using var json = JsonDocument.Parse(bodies[1]); Assert.All(keys, key => Assert.Equal($"\"{draft.RequestId:D}\"", key));
        Assert.All(bodies, body => Assert.DoesNotContain("requestId", body));
        Assert.Equal("2026-04-01",json.RootElement.GetProperty("validFrom").GetString()); Assert.Equal("2026-09-30",json.RootElement.GetProperty("validTo").GetString());
        Assert.Equal("食費", json.RootElement.GetProperty("name").GetString()); Assert.Equal(failure == "refresh" ? 3 : 2, f.Paths.Count);
        Assert.NotEqual(draft.RequestId, Draft().RequestId);
    }

    [Theory]
    [InlineData("name")] [InlineData("tax")] [InlineData("income")] [InlineData("clearFrom")] [InlineData("setTo")] [InlineData("all")]
    public async Task PatchSendsOnlySpecifiedMutableFieldsAndRowRevision(string kind)
    {
        var change = kind switch {
            "name" => new CategoryChanges("　生活費 "), "tax" => new(taxCategoryCode: "Standard"), "income" => new(incomeExpense: IncomeExpenseKind.Income),
            "clearFrom" => new(validFrom: new(null)), "setTo" => new(validTo:new(new DateOnly(2026,12,31))),
            _ => new("生\u0085活費", IncomeExpenseKind.Income, "Standard", new(null), new(null)) };
        using var f = new Fixture(request => {
            Assert.Equal(HttpMethod.Patch, request.Method); Assert.EndsWith($"/{Row.CategoryId:D}", request.RequestUri!.AbsolutePath); var body = Body(request);
            Assert.Equal(Row.Revision, body.GetProperty("revision").GetGuid());
            Assert.Equal(kind is "name" or "all", body.TryGetProperty("name", out var name)); if (kind is "name" or "all") Assert.Equal("生活費", name.GetString());
            Assert.Equal(kind is "tax" or "all", body.TryGetProperty("taxCategoryCode", out var tax)); if (kind is "tax" or "all") Assert.Equal("Standard", tax.GetString());
            Assert.Equal(kind is "income" or "all",body.TryGetProperty("incomeExpense",out var income)); if(kind is "income" or "all") Assert.Equal("Income",income.GetString());
            Assert.Equal(kind is "clearFrom" or "all",body.TryGetProperty("validFrom",out var from)); if(kind is "clearFrom" or "all") Assert.Equal(JsonValueKind.Null,from.ValueKind);
            Assert.Equal(kind is "setTo" or "all",body.TryGetProperty("validTo",out var to)); if(kind=="setTo") Assert.Equal("2026-12-31",to.GetString()); if(kind=="all") Assert.Equal(JsonValueKind.Null,to.ValueKind);
            Assert.DoesNotContain(body.EnumerateObject(), p => p.Name is "isEnabled" or "displayOrder" or "categoryId" or "orderRevision");
            return Json(State);
        });
        Assert.Equal(State.Categories, (await f.Api.UpdateCategoryAsync(Ledger, Row, change)).Categories); Assert.Single(f.Paths);
        Assert.Equal("食費", Row.Name); Assert.Equal(new DateOnly(2026,4,1),Row.ValidFrom);
    }

    [Fact]
    public async Task DeleteSendsOnlyRowRevisionAndUsesReturnedList()
    {
        using var f = new Fixture(request => {
            Assert.Equal(HttpMethod.Delete, request.Method); Assert.EndsWith($"/{Row.CategoryId:D}", request.RequestUri!.AbsolutePath);
            Assert.Null(request.Content);
            Assert.Equal($"?revision={Row.Revision:D}", request.RequestUri.Query);
            Assert.False(request.Headers.Contains("Idempotency-Key"));
            return Json(State with { Categories = [] });
        });
        Assert.Empty((await f.Api.DeleteCategoryAsync(Ledger, Row)).Categories); Assert.Single(f.Paths);
    }

    [Fact]
    public async Task DeleteWithoutRequestIdCannotConfirmARequestConflict()
    {
        using var f = new Fixture(_ => RequestConflictResponse.Create());
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.DeleteCategoryAsync(Ledger, Row));
        Assert.Single(f.Paths);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task OrderSendsCollectionRevisionAndFullArrayIncludingExpired(int count)
    {
        var ids = State.Categories.Take(count).Select(r => r.CategoryId).ToArray();
        using var f = new Fixture(request => {
            Assert.Equal(HttpMethod.Put, request.Method); Assert.EndsWith("/categories/order", request.RequestUri!.AbsolutePath); var body = Body(request);
            Assert.Equal(2, body.EnumerateObject().Count()); Assert.Equal(State.OrderRevision, body.GetProperty("revision").GetGuid());
            Assert.Equal(ids, body.GetProperty("categoryIds").EnumerateArray().Select(r => r.GetGuid())); return Json(State with { Categories = State.Categories.Take(count).ToArray() });
        });
        Assert.Equal(count, (await f.Api.SaveCategoryOrderAsync(Ledger, State.OrderRevision, ids)).Categories.Length); Assert.Single(f.Paths);
    }

    [Theory]
    [InlineData("Admin")] [InlineData("Editor")] [InlineData("Viewer")]
    public async Task ListPreservesTheRoleReportedByTheServer(string role)
    {
        using var f = new Fixture(_ => Json(State with { CurrentRole = Enum.Parse<LedgerRole>(role) }));
        Assert.Equal(role, (await f.Api.ListCategoriesAsync(Ledger)).CurrentRole.ToString());
    }

    [Theory]
    [InlineData("patch", false)] [InlineData("delete", false)] [InlineData("order", true)]
    public async Task ConflictReadsLatestRowOrCollectionWithoutApplyingOrFetching(string operation, bool collection)
    {
        var row = Row with { Name = "最新名称", ValidTo = new DateOnly(2026,6,30), Revision = Guid.NewGuid() };
        var state = State with { OrderRevision = Guid.NewGuid(), Categories = [Expired, row, Row with { CategoryId = Guid.NewGuid(), Name = "追加" }] };
        using var f = new Fixture(_ => collection ? RecordRevisionResponse.Row(new { state.Categories, state.OrderRevision }) : RecordRevisionResponse.Row(row));
        var error = await Assert.ThrowsAsync<CategoryRequestException>(() => Act(f, operation));
        Assert.Equal("revision_conflict", error.Code);
        if (collection) { Assert.Equal(state.Categories, error.LatestOrder!.Categories); Assert.Equal(state.OrderRevision, error.LatestOrder.OrderRevision); Assert.Null(error.LatestCategory); }
        else { Assert.Equal(row, error.LatestCategory); Assert.Null(error.LatestOrder); }
        Assert.Equal("食費", Row.Name); Assert.NotEqual(state.OrderRevision, State.OrderRevision); Assert.Single(f.Paths); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(400, "invalid_input")] [InlineData(409, "duplicate_name")]
    [InlineData(422, "request_conflict")] [InlineData(409, "created_result_deleted")] [InlineData(503, "store_unavailable")]
    public async Task BusinessErrorsKeepCodeAndFieldWithoutReadingLatestOrFetching(int status, string code)
    {
        using var f = new Fixture(_ => status == 503 ? StoreProblemResponse.Create() : status == 422 ? RequestConflictResponse.Create() : code is "duplicate_name" or "created_result_deleted" ? MasterConflictProblemResponse.Create(code) : InputProblemResponse.Create("name"));
        var error = await Assert.ThrowsAsync<CategoryRequestException>(() => f.Api.CreateCategoryAsync(Ledger, Draft()));
        Assert.Equal((HttpStatusCode)status, error.StatusCode); Assert.Equal(code, error.Code); Assert.Equal(status is 422 or 503 || code == "created_result_deleted" ? null : "name", error.Field);
        Assert.Null(error.LatestCategory); Assert.Null(error.LatestOrder); Assert.DoesNotContain("サーバー本文", error.Message); Assert.Single(f.Paths); Assert.NotNull(f.Store.Current);
    }

    [Fact]
    public async Task NormalForbiddenReportsDenialWithoutPrivateContext()
    {
        using var f = new Fixture(_ => ForbiddenProblemResponse.Create());
        var error = await Assert.ThrowsAsync<CategoryRequestException>(() => f.Api.UpdateCategoryAsync(Ledger, Row, new("未保存")));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Equal("forbidden", error.Code);
        Assert.Null(error.Field);
        Assert.Single(f.Paths);
    }

    [Theory]
    [InlineData(403)] [InlineData(404)] [InlineData(429)]
    public async Task KnownErrorResponsesRemainTypedWithoutAuthenticationLoss(int status)
    {
        using var f = new Fixture(_ => LedgerClientTests.IndividualFailure((HttpStatusCode)status));
        var error = await Assert.ThrowsAsync<CategoryRequestException>(() => f.Api.ListCategoriesAsync(Ledger));
        Assert.Equal((HttpStatusCode)status, error.StatusCode); Assert.Single(f.Paths); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("blank")] [InlineData("long")] [InlineData("emoji")] [InlineData("income")]
    [InlineData("tax")] [InlineData("taxCase")] [InlineData("emptyPatch")] [InlineData("patchTax")] [InlineData("patchIncome")] [InlineData("period")] [InlineData("mergedPeriod")]
    [InlineData("ledger")] [InlineData("row")] [InlineData("rowRevision")] [InlineData("orderRevision")] [InlineData("duplicateIds")] [InlineData("emptyId")]
    public async Task InvalidInputNeverSendsHttp(string kind)
    {
        using var f = new Fixture(_ => throw new InvalidOperationException("送信不可"));
        var error = await Assert.ThrowsAsync<CategoryInputException>(async () => {
            switch (kind)
            {
                case "blank": await f.Api.CreateCategoryAsync(Ledger, new(new("　\t", IncomeExpenseKind.Income, "Standard"))); break;
                case "long": await f.Api.CreateCategoryAsync(Ledger, new(new(new string('あ', 101), IncomeExpenseKind.Income, "Standard"))); break;
                case "emoji": await f.Api.CreateCategoryAsync(Ledger, new(new(string.Concat(Enumerable.Repeat("😀", 51)), IncomeExpenseKind.Income, "Standard"))); break;
                case "income": await f.Api.CreateCategoryAsync(Ledger, new(new("科目", (IncomeExpenseKind)(-1), "Standard"))); break;
                case "tax": await f.Api.CreateCategoryAsync(Ledger, new(new("科目", IncomeExpenseKind.Income, "Other"))); break;
                case "taxCase": await f.Api.CreateCategoryAsync(Ledger, new(new("科目", IncomeExpenseKind.Income, "standard"))); break;
                case "emptyPatch": await f.Api.UpdateCategoryAsync(Ledger, Row, new()); break;
                case "patchTax": await f.Api.UpdateCategoryAsync(Ledger, Row, new(taxCategoryCode: "Other")); break;
                case "patchIncome": await f.Api.UpdateCategoryAsync(Ledger, Row,new(incomeExpense:(IncomeExpenseKind)(-1))); break;
                case "period": await f.Api.CreateCategoryAsync(Ledger, new(new("科目",IncomeExpenseKind.Income,"Standard",new(2026,10,1),new(2026,9,30)))); break;
                case "mergedPeriod": await f.Api.UpdateCategoryAsync(Ledger, Row,new(validTo:new(new DateOnly(2026,3,31)))); break;
                case "ledger": await f.Api.ListCategoriesAsync(Guid.Empty); break;
                case "row": await f.Api.DeleteCategoryAsync(Ledger, Row with { CategoryId = Guid.Empty }); break;
                case "rowRevision": await f.Api.UpdateCategoryAsync(Ledger, Row with { Revision = Guid.Empty }, new("変更")); break;
                case "orderRevision": await f.Api.SaveCategoryOrderAsync(Ledger, Guid.Empty, []); break;
                case "duplicateIds": await f.Api.SaveCategoryOrderAsync(Ledger, State.OrderRevision, [Row.CategoryId, Row.CategoryId]); break;
                default: await f.Api.SaveCategoryOrderAsync(Ledger, State.OrderRevision, [Guid.Empty]); break;
            }
        });
        Assert.False(string.IsNullOrEmpty(error.Field)); Assert.Empty(f.Paths);
    }

    [Fact]
    public void Utf16NameBoundaryIsAllowedWithoutTruncation()
    {
        Assert.Equal(100, new CategoryInput(" " + new string('あ', 100) + " ", IncomeExpenseKind.Income, "Standard").Name.Length);
        Assert.Equal(100, new CategoryChanges(string.Concat(Enumerable.Repeat("😀", 50))).Name!.Length);
    }

    [Theory]
    [InlineData(null,null)] [InlineData("2026-04-01",null)] [InlineData(null,"2026-09-30")]
    [InlineData("2026-04-01","2026-04-01")]
    public async Task DateDefaultsUnboundedAndSingleDayPeriodsRoundTrip(string? from,string? to)
    {
        var start=from is null?(DateOnly?)null:DateOnly.ParseExact(from,"yyyy-MM-dd");
        var end=to is null?(DateOnly?)null:DateOnly.ParseExact(to,"yyyy-MM-dd");
        using var f=new Fixture(request=>{
            var body=Body(request); Assert.Equal(from,body.GetProperty("validFrom").GetString()); Assert.Equal(to,body.GetProperty("validTo").GetString());
            return Json(State with{Categories=[Row with{ValidFrom=start,ValidTo=end}]});
        });
        var result=await f.Api.CreateCategoryAsync(Ledger, new(new("科目",IncomeExpenseKind.Income,"Exempt",start,end)));
        Assert.Equal(start,Assert.Single(result.Categories).ValidFrom); Assert.Equal(end,result.Categories[0].ValidTo);
        Assert.Single(f.Paths);
    }

    [Theory]
    [InlineData("missingRows")] [InlineData("nullRows")] [InlineData("rowsObject")] [InlineData("duplicateId")] [InlineData("nullRow")]
    [InlineData("id")] [InlineData("rowRevision")] [InlineData("orderRevision")] [InlineData("missingRevision")] [InlineData("role")] [InlineData("missingRole")]
    [InlineData("name")] [InlineData("longName")] [InlineData("income")] [InlineData("missingIncome")] [InlineData("tax")] [InlineData("missingTax")]
    [InlineData("numericIncome")] [InlineData("spacedIncome")] [InlineData("multipleIncome")] [InlineData("nullIncome")]
    [InlineData("date")] [InlineData("reversed")] [InlineData("missingDate")]
    [InlineData("json")] [InlineData("array")]
    public async Task MalformedResponseNeverBecomesUsableState(string kind)
    {
        var payload = JsonSerializer.SerializeToNode(State, BusinessResponseJson.Options)!; var rows = payload["categories"]!.AsArray();
        switch (kind)
        {
            case "missingRows": payload.AsObject().Remove("categories"); break;
            case "nullRows": payload["categories"] = null; break;
            case "rowsObject": payload["categories"] = new System.Text.Json.Nodes.JsonObject(); break;
            case "duplicateId": rows.Add(rows[0]!.DeepClone()); break;
            case "nullRow": rows[0] = null; break;
            case "id": rows[0]!["categoryId"] = "invalid"; break;
            case "rowRevision": rows[0]!["revision"] = Guid.Empty.ToString(); break;
            case "orderRevision": payload["orderRevision"] = Guid.Empty.ToString(); break;
            case "missingRevision": payload.AsObject().Remove("orderRevision"); break;
            case "role": payload["currentRole"] = "Owner"; break;
            case "missingRole": payload.AsObject().Remove("currentRole"); break;
            case "name": rows[0]!["name"] = " "; break;
            case "longName": rows[0]!["name"] = new string('あ', 101); break;
            case "income": rows[0]!["incomeExpense"] = "income"; break;
            case "numericIncome": rows[0]!["incomeExpense"] = "0"; break;
            case "spacedIncome": rows[0]!["incomeExpense"] = " Income "; break;
            case "multipleIncome": rows[0]!["incomeExpense"] = "Income, Expense"; break;
            case "nullIncome": rows[0]!["incomeExpense"] = null; break;
            case "missingIncome": rows[0]!.AsObject().Remove("incomeExpense"); break;
            case "tax": rows[0]!["taxCategoryCode"] = "Other"; break;
            case "missingTax": rows[0]!.AsObject().Remove("taxCategoryCode"); break;
            case "date": rows[0]!["validFrom"] = "2026/04/01"; break;
            case "reversed": rows[0]!["validFrom"] = "2026-04-01"; break;
            case "missingDate": rows[0]!.AsObject().Remove("validTo"); break;
        }
        using var f = new Fixture(_ => new(HttpStatusCode.OK) { Content = new StringContent(kind == "json" ? "{" : kind == "array" ? "[]" : payload.ToJsonString(), Encoding.UTF8, "application/json") });
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListCategoriesAsync(Ledger)); Assert.Single(f.Paths); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("missing")] [InlineData("null")] [InlineData("wrongId")] [InlineData("wrongShape")]
    [InlineData("rowForOrder")] [InlineData("badCollection")] [InlineData("emptyRevision")]
    public async Task MalformedOrMisdirectedLatestIsRejected(string kind)
    {
        object? latest = kind switch { "wrongId" => Row with { CategoryId = Guid.NewGuid() }, "wrongShape" => new { revision = Row.Revision },
            "rowForOrder" => Row, "emptyRevision" => Row with { Revision = Guid.Empty }, "badCollection" => State with { OrderRevision = Guid.Empty }, _ => null };
        using var f = new Fixture(_ => RecordRevisionResponse.Row(latest, variant: kind == "missing" ? "missing-latest" : ""));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, kind == "rowForOrder" ? "order" : "patch")); Assert.Single(f.Paths); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("invalid-row")]
    [InlineData("accepted")]
    public async Task InvalidCreateResponseDoesNotReplaceCategoryCache(string kind)
    {
        using var f = new Fixture(request => request.Method == HttpMethod.Get ? Json(State) : kind switch
        {
            "empty" => Json(State with { Categories = [] }),
            "invalid-row" => Json(State with { Categories = [Row, Expired with { Revision = Guid.Empty }] }),
            _ => Json(State, HttpStatusCode.Accepted)
        });
        var before = await f.Api.ListCategoriesAsync(Ledger);
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.CreateCategoryAsync(Ledger, Draft()));
        Assert.Same(before, f.Api.CachedCategories(Ledger));
        Assert.Equal(2, f.Paths.Count);
    }

    [Fact]
    public async Task EmptyCategoriesListIsStillValidOnGet()
    {
        using var f = new Fixture(_ => Json(State with { Categories = [] }));
        Assert.Empty((await f.Api.ListCategoriesAsync(Ledger)).Categories);
        Assert.Single(f.Paths);
    }

    [Fact]
    public async Task CreationAdoptsCurrentCategoryListIgnoringObsoleteTopLevelId()
    {
        var renamed = Row with { Name = "改名後" };
        using var f = new Fixture(_ => Json(new { categories = new[] { renamed, Expired }, State.CurrentRole, State.OrderRevision, categoryId = false }));
        var result = await f.Api.CreateCategoryAsync(Ledger, Draft());
        Assert.Equal(new[] { renamed, Expired }, result.Categories);
        Assert.Equal(State.OrderRevision, result.OrderRevision);
        Assert.Same(result, f.Api.CachedCategories(Ledger));
    }

    [Theory]
    [InlineData("{\"currentRole\":\"Owner\",\"myPersonId\":null}")]
    [InlineData("{\"currentRole\":null,\"myPersonId\":\"7c46bcc2-bd09-4a35-a458-7e83848c35d0\"}")]
    public async Task MalformedPermissionsNeverGrantCapabilities(string permissions)
    {
        using var f = new Fixture(_ => new(HttpStatusCode.Forbidden) { Content = new StringContent("{\"permissions\":" + permissions + "}", Encoding.UTF8, "application/json") });
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListCategoriesAsync(Ledger)); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("get")] [InlineData("create")] [InlineData("patch")] [InlineData("delete")] [InlineData("order")]
    public async Task AuthenticationRefreshKeepsEveryOperationBodyAndVersion(string operation)
    {
        var bodies = new List<string?>();
        using var f = new Fixture(request => {
            if (request.RequestUri!.AbsolutePath == "/connect/token") return Refreshed();
            bodies.Add(request.Content?.ReadAsStringAsync().GetAwaiter().GetResult());
            return request.Headers.Authorization!.Parameter == "old" ? new(HttpStatusCode.Unauthorized) : Json(State);
        });
        var draft = Draft(); await Act(f, operation, draft);
        Assert.Equal(2, bodies.Count); Assert.Equal(bodies[0], bodies[1]); Assert.Equal(3, f.Paths.Count); Assert.Equal("rotated", f.Store.Current!.RefreshToken);
    }

    [Fact]
    public async Task OrderCopiesCallerArrayBeforeWaitingForAuthenticationRefresh()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var f = new Fixture(async (request, token) => {
            if (request.RequestUri!.AbsolutePath == "/connect/token") { entered.SetResult(); await release.Task.WaitAsync(token); return Refreshed(); }
            Assert.Equal(new[] { Expired.CategoryId, Row.CategoryId }, Body(request).GetProperty("categoryIds").EnumerateArray().Select(p => p.GetGuid())); return Json(State);
        });
        f.Store.Current = new("old", "refresh", DateTimeOffset.UtcNow.AddSeconds(-1));
        var ids = new[] { Expired.CategoryId, Row.CategoryId }; var task = f.Api.SaveCategoryOrderAsync(Ledger, State.OrderRevision, ids);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); ids[0] = Guid.NewGuid(); release.SetResult(); await task;
        Assert.Equal(2, f.Paths.Count);
    }

    [Fact]
    public async Task RejectedLoginNeverParsesPrivateLatestAndExplicitSameAccountLoginCanReuseDraft()
    {
        var authenticated = false; var user = Guid.NewGuid(); var keys = new List<string>();
        var bodies = new List<string>();
        using var f = new Fixture(request => {
            if (request.RequestUri!.AbsolutePath == "/connect/token") return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
            if (request.RequestUri.AbsolutePath == "/auth/me") return Json(new { authUserId = user, displayName = "本人", expiresAtUtc = DateTimeOffset.UtcNow.AddDays(1), verifiedAtUtc = DateTimeOffset.UtcNow });
            keys.Add(request.Headers.GetValues("Idempotency-Key").Single());
            bodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return authenticated ? Json(State) : new(HttpStatusCode.Unauthorized) { Content = new StringContent("不正な非公開latest") };
        });
        var draft = Draft(); await Assert.ThrowsAsync<AuthenticationRejectedException>(() => f.Api.CreateCategoryAsync(Ledger, draft)); Assert.Null(f.Store.Current);
        authenticated = true;
        var login = await f.Session.BeginLoginAsync();
        var account = await f.Session.AcceptLoginAsync(login, new("new-login", "new-refresh", DateTimeOffset.UtcNow.AddMinutes(10)));
        Assert.Equal(user, account!.AuthUserId);
        await f.Api.CreateCategoryAsync(Ledger, draft); Assert.Equal(bodies[0], bodies[1]); Assert.All(keys, key => Assert.Equal($"\"{draft.RequestId:D}\"", key));
        Assert.All(bodies, body => Assert.DoesNotContain("requestId", body));
    }

    [Fact]
    public async Task ExternalAccountChangeStopsUnsavedOperationAndKeepsNewLogin()
    {
        using var f = new Fixture(_ => Json(State)); await f.Api.ListCategoriesAsync(Ledger);
        f.Store.Current = new("another", "another-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => f.Api.CreateCategoryAsync(Ledger, Draft())); Assert.Single(f.Paths); Assert.Equal("another", f.Store.Current.AccessToken);
    }

    [Fact]
    public async Task AccountChangeDuringRefreshDoesNotRetryOrOverwriteNewLogin()
    {
        PeopleClientTests.Store? store = null;
        using var f = new Fixture(request => {
            if (request.RequestUri!.AbsolutePath == "/connect/token")
            {
                store!.Current = new("another", "another-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
                return Refreshed();
            }
            return new(HttpStatusCode.Unauthorized);
        });
        store = f.Store;
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => f.Api.CreateCategoryAsync(Ledger, Draft()));
        Assert.Equal(2, f.Paths.Count); Assert.Equal("another", f.Store.Current!.AccessToken);
    }

    [Fact]
    public async Task PreCancelledOperationDoesNotSendOrClearAuthentication()
    {
        using var f = new Fixture(_ => Json(State)); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Api.ListCategoriesAsync(Ledger, cancellation.Token)); Assert.Empty(f.Paths); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("get")]
    [InlineData("create")]
    [InlineData("conflict")]
    public async Task LedgerSwitchRejectsPendingManagementResponseAndDoesNotNotify(string operation)
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var f = new Fixture((_, _) => pending.Task);
        var notifications = new List<Guid>();
        f.Api.MastersChanged += (_, ledger, _) => notifications.Add(ledger);

        Task request = operation switch
        {
            "get" => f.Api.ListCategoriesAsync(Ledger),
            "create" => f.Api.CreateCategoryAsync(Ledger, Draft()),
            _ => f.Api.SaveCategoryOrderAsync(Ledger, State.OrderRevision, [Row.CategoryId])
        };
        Assert.Single(f.Paths);
        f.Api.ClearLedgerMasters();
        pending.SetResult(operation switch
        {
            "conflict" => RecordRevisionResponse.Row(new { State.Categories, State.OrderRevision }),
            _ => Json(State)
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Null(f.Api.CachedCategories(Ledger));
        Assert.Empty(notifications);
        Assert.Single(f.Paths);
    }

    [Fact]
    public async Task RecoveryDoesNotOverwriteManagementChangesMadeBetweenItsReads()
    {
        var oldCategories = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var categoriesStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var payments = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newer = State with { OrderRevision = Guid.NewGuid() };
        using var f = new Fixture((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/people", StringComparison.Ordinal))
                return Task.FromResult(Json(new PeopleInfo([], null, LedgerRole.Admin, Guid.NewGuid())));
            if (path.EndsWith("/categories", StringComparison.Ordinal))
            {
                categoriesStarted.SetResult();
                return oldCategories.Task;
            }
            if (path.EndsWith("/categories/order", StringComparison.Ordinal))
                return Task.FromResult(Json(newer));
            if (path == "/tax-rates")
                return Task.FromResult(Json(new { rates = Array.Empty<object>() }));
            return payments.Task;
        });
        var token = TestContext.Current.CancellationToken;
        var recovery = f.Api.RefreshReceiptMastersAsync(Ledger, token);
        if (await Task.WhenAny(categoriesStarted.Task, recovery).WaitAsync(token) == recovery)
            await recovery;
        var management = f.Api.SaveCategoryOrderAsync(Ledger, State.OrderRevision, [Row.CategoryId], token);
        oldCategories.SetResult(Json(State));
        try
        {
            Assert.Equal(newer.OrderRevision, (await management.WaitAsync(token)).OrderRevision);
        }
        finally
        {
            payments.SetResult(Json(new PaymentMethodsInfo([], [], null, LedgerRole.Admin)));
        }

        await recovery;
        Assert.Equal(newer.OrderRevision, f.Api.CachedCategories(Ledger)?.OrderRevision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidatedConflictIsNotPublishedAndOnlyAChangedGenerationInvalidatesASuccess(bool conflict)
    {
        using var f = new Fixture(request => conflict && request.Method == HttpMethod.Put
            ? RecordRevisionResponse.Row(new { State.Categories, State.OrderRevision })
            : Json(State));
        var before = await f.Api.ListCategoriesAsync(Ledger);
        long? notification = null;
        f.Api.MastersChanged += (_, _, version) =>
        {
            notification = version;
            f.Api.ClearLedgerMasters();
        };

        if (conflict)
        {
            await Assert.ThrowsAsync<CategoryRequestException>(() =>
                f.Api.SaveCategoryOrderAsync(Ledger, State.OrderRevision, [Row.CategoryId]));
            Assert.Null(notification);
            Assert.Same(before, f.Api.CachedCategories(Ledger));
            return;
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            f.Api.SaveCategoryOrderAsync(Ledger, State.OrderRevision, [Row.CategoryId]));
        Assert.NotNull(notification);
        Assert.False(f.Api.IsMasterChangeCurrent(notification.Value));
        Assert.Null(f.Api.CachedCategories(Ledger));
    }

    [Theory]
    [InlineData("create", "duplicate_name", "valid", "name")]
    [InlineData("patch", "duplicate_name", "valid", "name")]
    [InlineData("create", "created_result_deleted", "valid", null)]
    [InlineData("delete", "referenced", "valid", null)]
    [InlineData("patch", "category_income_expense_conflict", "valid", "incomeExpense")]
    [InlineData("patch", "period_conflict", "valid", "validFrom")]
    [InlineData("patch", "period_conflict", "validTo", "validTo")]
    public async Task MasterConflictProblemIsTypedForItsOperation(string operation, string code, string variant, string? field)
    {
        using var f = new Fixture(_ => MasterConflictProblemResponse.Create(code, variant));
        var error = await Assert.ThrowsAsync<CategoryRequestException>(() => code switch
        {
            "category_income_expense_conflict" => f.Api.UpdateCategoryAsync(Ledger, Row, new(incomeExpense: IncomeExpenseKind.Income)),
            "period_conflict" => f.Api.UpdateCategoryAsync(Ledger, Row, new(validFrom: new(new DateOnly(2026, 5, 1)), validTo: new(new DateOnly(2026, 8, 1)))),
            _ => Act(f, operation)
        });
        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
        Assert.Equal(code, error.Code);
        Assert.Equal(field, error.Field);

        Assert.DoesNotContain("サーバー本文", error.Message);
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [MemberData(nameof(MasterConflictProblemResponse.InvalidCases), MemberType = typeof(MasterConflictProblemResponse))]
    public async Task InvalidMasterConflictProblemIsNotADefiniteRejection(string operation, string code, string variant, int status)
    {
        using var f = new Fixture(_ => MasterConflictProblemResponse.CreateAtStatus(code, variant, status));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, operation));
        var collectionPath = $"/ledgers/{Ledger:D}/categories";
        var expected = operation switch
        {
            "list" => (HttpMethod.Get, collectionPath),
            "create" => (HttpMethod.Post, collectionPath),
            "patch" => (HttpMethod.Patch, $"{collectionPath}/{Row.CategoryId:D}"),
            "delete" => (HttpMethod.Delete, $"{collectionPath}/{Row.CategoryId:D}"),
            "order" => (HttpMethod.Put, $"{collectionPath}/order"),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        Assert.Equal(expected, Assert.Single(f.Paths));
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(""","errors":{"name":["一","二"],"validFrom":["三"]},"将来":{"values":["𠮷"]}""", "name")]
    public async Task InputProblemAcceptsFieldlessAndValidatedExtendedErrors(string members, string? field)
    {
        using var f = new Fixture(_ => InputResponse(members, 400));
        var error = await Assert.ThrowsAsync<CategoryRequestException>(() => Act(f, "create"));
        Assert.Equal("invalid_input", error.Code);
        Assert.Equal(field, error.Field);
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("", 403)]
    [InlineData("", 404)]
    [InlineData("", 409)]
    [InlineData("", 422)]
    [InlineData("", 429)]
    [InlineData("", 503)]
    [InlineData(""","errors":{}""", 400)]
    [InlineData(""","errors":null""", 400)]
    [InlineData(""","errors":{"name":[]}""", 400)]
    [InlineData(""","errors":{"name":["一"],"other":[null]}""", 400)]
    [InlineData(""","errors":{"name":["一"],"name":["二"]}""", 400)]
    [InlineData(""","extension":{"text":"\uD800"}""", 400)]
    [InlineData(""","permissions":null""", 400)]
    [InlineData(""","field":"name" """, 400)]
    public async Task InvalidInputProblemIsNeverAConfirmedCreationRejection(string members, int status)
    {
        using var f = new Fixture(_ => InputResponse(members, status));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, "create"));
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(403, """{"code":"invalid_input","code":"forbidden"}""", "application/json")]
    [InlineData(404, """{"nested":{"value":1,"value":2}}""", "application/json")]
    [InlineData(429, """{"code":"invalid_input","code":"other"}""", "application/json")]
    [InlineData(403, "{", "application/json")]
    [InlineData(404, "{", "application/vnd.monetail+json")]
    [InlineData(429, "{", "Application/JSON")]
    [InlineData(403, """{"extension":{"name":"\uD800"}}""", "application/json")]
    [InlineData(404, """{"extension":{"\uD800":1}}""", "application/json")]
    [InlineData(429, """{"extension":["\uD800"]}""", "application/vnd.monetail+json")]
    public async Task MalformedDeclaredJsonIsNotABoundaryRejection(int status, string body, string media)
    {
        using var f = new Fixture(_ => new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, media) });
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, "create"));
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JsonRateLimitRequiresValidUtf8IncludingUnknownMembers(bool wrongCharset)
    {
        var bytes = """{"extension":"!"}"""u8.ToArray();
        if (!wrongCharset)
            bytes[Array.IndexOf(bytes, (byte)'!')] = 0xFF;
        using var f = new Fixture(_ =>
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new("application/json") { CharSet = wrongCharset ? "utf-16" : "utf-8" };
            return new(HttpStatusCode.TooManyRequests) { Content = content };
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, "create"));
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("<html>Too many requests</html>", "text/html")]
    [InlineData("", "application/json")]
    [InlineData("""{"extension":["𠮷"]}""", "application/json")]
    public async Task RateLimitStillAcceptsOrdinaryBoundaryResponses(string body, string media)
    {
        using var f = new Fixture(_ => new(HttpStatusCode.TooManyRequests) { Content = new StringContent(body, Encoding.UTF8, media) });
        var error = await Assert.ThrowsAsync<CategoryRequestException>(() => Act(f, "create"));
        Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode);
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    private static HttpResponseMessage InputResponse(string members, int status) => new((HttpStatusCode)status)
    {
        Content = new StringContent($$"""{"type":"{{InputProblemResponse.Type}}","title":"入力不正","detail":"修正してください。","status":400{{members}}}""",
            System.Text.Encoding.UTF8, "application/problem+json")
    };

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
        using var f = new Fixture(_ => RecordRevisionResponse.MasterOrder("categories", Row, null, variant, status));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Act(f, operation));
        Assert.Single(f.Paths);
        Assert.NotNull(f.Store.Current);
    }

    [Fact]
    public async Task OlderOrderConflictDoesNotOverwriteMoreRecentlyPublishedMasterResponse()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newer = State with { OrderRevision = Guid.NewGuid() };
        using var f = new Fixture((_, token) => pending.Task.WaitAsync(token));
        var saving = Act(f, "order");
        // 認証セッションはHTTPを直列化する。確定済みの新しい読取結果だけをキャッシュ境界に先に届ける。
        f.Api.Masters.UpdateCategories(f.Api.Masters.Capture(), Ledger, newer);
        pending.SetResult(RecordRevisionResponse.Row(new { State.Categories, State.OrderRevision }));
        await Assert.ThrowsAsync<CategoryRequestException>(() => saving);
        Assert.Equal(newer.OrderRevision, f.Api.CachedCategories(Ledger)!.OrderRevision);
        Assert.Single(f.Paths);
    }

    private static Task Act(Fixture f, string operation, CategoryCreationDraft? draft = null) => operation switch {
        "get" or "list" => f.Api.ListCategoriesAsync(Ledger), "create" => f.Api.CreateCategoryAsync(Ledger, draft ?? Draft()), "patch" => f.Api.UpdateCategoryAsync(Ledger, Row, new("未保存")),
        "delete" => f.Api.DeleteCategoryAsync(Ledger, Row), _ => f.Api.SaveCategoryOrderAsync(Ledger, State.OrderRevision, State.Categories.Select(r => r.CategoryId).ToArray())
    };
    private static JsonElement Body(HttpRequestMessage request) => JsonSerializer.Deserialize<JsonElement>(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(value, options: BusinessResponseJson.Options) };
    private static HttpResponseMessage Refreshed() => Json(new { access_token = "updated", refresh_token = "rotated", token_type = "Bearer", expires_in = 900 });
    private sealed class Fixture : IDisposable
    {
        private readonly HttpClient http;
        public PeopleClientTests.Store Store { get; } = new();
        public List<(HttpMethod, string)> Paths { get; } = [];
        public MonetailApiClient Api { get; }
        public ClientSession Session { get; }
        public Fixture(Func<HttpRequestMessage, HttpResponseMessage> respond) : this((request, _) => Task.FromResult(respond(request))) { }
        public Fixture(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            var endpoint = ApiEndpoint.Parse("https://synthetic-api.example");
            http = new(new Handler((request, token) => {
                Assert.Equal("https", request.RequestUri!.Scheme); if (request.RequestUri.AbsolutePath != "/connect/token") Assert.NotNull(request.Headers.Authorization);
                Paths.Add((request.Method, request.RequestUri.AbsolutePath)); return respond(request, token);
            }));
            Session = new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, Store); Api = new(Session, http);
        }
        public void Dispose() => http.Dispose();
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => respond(request, token);
    }
}
