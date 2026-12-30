using static Monetail.Api.Tests.AuthDatabaseFixture;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptWriteApiTests
{
    [Fact]
    public async Task ReplacingDetailsInTheSameCategoryKeepsItsGroupId()
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var original = await f.Get(id);
        var update = f.Update(original);
        Line(update).Remove("detailId");
        await f.Call("PUT", update, 204, "/" + id);
        var saved = await f.Get(id);
        Assert.Single(saved["groups"]!.AsArray());
        Assert.Single(Group(saved)["details"]!.AsArray());
        Assert.True(JsonNode.DeepEquals(Group(original)["groupId"], Group(saved)["groupId"]));
        Assert.NotEqual(Line(original)["detailId"]!.GetValue<string>(), Line(saved)["detailId"]!.GetValue<string>());
    }

    [Fact]
    public async Task ForbiddenReceiptDoesNotDisclosePermissionIdentifiers()
    {
        await using var f = await RecordApiFixture.Create(); f.Role("Editor", f.Other);
        var error = (await f.Call("POST", f.Input(), 403))!;
        ForbiddenAssertions.AssertBody(error);
    }

    [Theory]
    [InlineData("Admin", "GET", true, 200)] [InlineData("Editor", "GET", false, 200)] [InlineData("Viewer", "GET", false, 200)]
    [InlineData("Admin", "POST", false, 201)] [InlineData("Editor", "POST", true, 201)] [InlineData("Editor", "POST", false, 403)] [InlineData("Viewer", "POST", false, 403)]
    [InlineData("Admin", "PUT", false, 204)] [InlineData("Editor", "PUT", true, 204)] [InlineData("Editor", "PUT", false, 403)] [InlineData("Viewer", "PUT", false, 403)]
    [InlineData("Admin", "DELETE", false, 204)] [InlineData("Editor", "DELETE", true, 204)] [InlineData("Editor", "DELETE", false, 403)] [InlineData("Viewer", "DELETE", false, 403)]
    public async Task LedgerRolesAndOwnerMappingAreAuthoritative(string role, string method, bool mapped, int status)
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input()); var row = await f.Get(id);
        f.Role(role, mapped ? f.Owner : null); var before = f.Snapshot();
        var body = method == "POST" ? f.Input() : method == "PUT" ? f.Update(row) : new JsonObject { ["requestId"] = Guid.NewGuid().ToString("D"), ["revision"] = row["revision"]!.GetValue<string>() };
        await f.Call(method, method == "GET" ? null : body, status, method == "POST" ? "" : "/" + id);
        if (status == 403 || method == "GET") Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task WriteAuthorizationPrecedesBodyAndQueryValidation(string method)
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var path = method == "POST" ? f.Root : f.Root + "/" + id;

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
        await Check("{\"unknown\":true}", 403, query: "?unexpected=1");

        var unknownLedger = f.Root.Replace(D(f.Ledger), Guid.NewGuid().ToString("D"), StringComparison.Ordinal);
        path = method == "POST" ? unknownLedger : unknownLedger + "/" + id;
        await Check("{", 404);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task EditorMustOwnBothOldAndNewPaymentMethods(bool ownOld)
    {
        await using var f = await RecordApiFixture.Create(); var initial = f.Input();
        if (!ownOld) initial["paymentMethodId"] = D(f.OtherPayment);
        var id = await f.CreateReceipt(initial); var input = f.Update(await f.Get(id));
        input["paymentMethodId"] = D(ownOld ? f.OtherPayment : f.Payment); f.Role("Editor", f.Owner); var before = f.Snapshot();
        await f.Call("PUT", input, 403, "/" + id); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task RepeatedExistingChildIdsAreInputErrorsNotMissingResources(bool group)
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input()); var input = f.Update(await f.Get(id));
        if (group)
        {
            var copy = Group(input).DeepClone().AsObject(); copy["categoryId"] = D(f.OtherCategory); input["groups"]!.AsArray().Add(copy);
        }
        else Group(input)["details"]!.AsArray().Add(Line(input).DeepClone());
        var before = f.Snapshot(); var error = (await f.Call("PUT", input, 400, "/" + id))!;
        Assert.Equal(group ? "groups[1].groupId" : "groups[0].details[1].detailId", InvalidInputAssertions.ReadField(error)); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(false, 400, "invalid_input", "groups[0].categoryId")]
    [InlineData(true, 409, "revision_conflict", null)]
    public async Task ExistingGroupCannotChangeCategory(bool stale, int status, string code, string? field)
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var update = f.Update(await f.Get(id));
        Group(update)["categoryId"] = D(f.OtherCategory);
        if (stale)
            update["revision"] = Guid.NewGuid().ToString("D");
        var before = f.Snapshot();

        var error = (await f.Call("PUT", update, status, "/" + id))!;

        if (status == 400)
            Assert.Equal(field, InvalidInputAssertions.ReadField(error));
        else
        {
            RecordRevisionAssertions.Check(error);
            Assert.Equal("revision_conflict", code);
        }
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SnapshotUpdateMovesDetailsBeforeDeletingTheOldGroupAndKeepsTheirPeople(bool newDestination)
    {
        await using var f = await RecordApiFixture.Create(); var input = f.Input();
        var second = Group(input).DeepClone().AsObject();
        second["categoryId"] = D(f.OtherCategory);
        if (!newDestination)
            input["groups"]!.AsArray().Add(second);
        var id = await f.CreateReceipt(input);
        var old = await f.Get(id);
        var update = f.Update(old);
        var moving = Line(update).DeepClone();
        var groupB = newDestination ? second : Group(update, 1).DeepClone().AsObject();
        groupB["details"] = new JsonArray(moving); update["groups"] = new JsonArray(groupB);
        var masters = f.App.Database.Snapshot(["ledgers", "ledger_people", "ledger_payment_methods", "ledger_categories"]);
        await f.Call("PUT", update, 204, "/" + id); var result = await f.Get(id);
        Assert.Single(result["groups"]!.AsArray()); Assert.Equal(Line(old)["detailId"]!.GetValue<string>(), Line(result)["detailId"]!.GetValue<string>());
        Assert.NotEmpty(Line(old)["personIds"]!.AsArray());
        Assert.True(JsonNode.DeepEquals(Line(old)["personIds"], Line(result)["personIds"]));
        Assert.Equal(D(f.OtherCategory), Group(result)["categoryId"]!.GetValue<string>());
        if (!newDestination)
            Assert.Equal(Group(old, 1)["groupId"]!.GetValue<string>(), Group(result)["groupId"]!.GetValue<string>());
        Assert.Equal(masters, f.App.Database.Snapshot(["ledgers", "ledger_people", "ledger_payment_methods", "ledger_categories"]));
        update = f.Update(result); var extra = Line(update).DeepClone().AsObject(); extra.Remove("detailId"); extra["name"] = "追加明細";
        Group(update)["details"]!.AsArray().Add(extra); await f.Call("PUT", update, 204, "/" + id); result = await f.Get(id);
        Assert.Equal(2, Group(result)["details"]!.AsArray().Count); AssertD(Line(result, index: 1)["detailId"]!, '7');
    }

    [Theory]
    [InlineData("POST")] [InlineData("PUT")] [InlineData("DELETE")]
    public async Task ReplaysAreExactAndDifferentContentOrOperationConflicts(string method)
    {
        await using var f = await RecordApiFixture.Create(); var input = f.Input(); string id;
        if (method == "POST") id = await f.CreateReceipt(input);
        else
        {
            id = await f.CreateReceipt(input); var row = await f.Get(id);
            input = method == "PUT" ? f.Update(row) : new JsonObject { ["requestId"] = Guid.NewGuid().ToString("D"), ["revision"] = row["revision"]!.GetValue<string>() };
            if (method == "PUT") input["memo"] = "更新";
            await f.Call(method, input, 204, "/" + id);
        }
        var before = f.Snapshot(); await f.Call(method, input, method == "POST" ? 201 : 204, method == "POST" ? "" : "/" + id); Assert.Equal(before, f.Snapshot());
        var changed = input.DeepClone().AsObject();
        if (method == "DELETE") changed["revision"] = Guid.NewGuid().ToString("D"); else changed["shopName"] = "異なる要求";
        var conflict = await f.Call(method, changed, 422, method == "POST" ? "" : "/" + id); Assert.Equal(BusinessRequest.ConflictType, conflict!["type"]!.GetValue<string>());
        var create = f.Input(); create["requestId"] = input["requestId"]!.GetValue<string>();
        if (method != "POST") Assert.Equal(BusinessRequest.ConflictType, (await f.Call("POST", create, 422))!["type"]!.GetValue<string>());
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("Create", "POST", 201)]
    [InlineData("Update", "PUT", 204)]
    public async Task ReplaysStoredReceiptSuccessFromBeforeDomainEnums(string entry, string method, int status)
    {
        // 9999a2aの実HTTP・SQLiteで成功した要求と、その時点で保存された指紋。
        var baseline = JsonNode.Parse("""
            {
              "Ledger": "77417e69f26e4947bceca6ecc32fad57",
              "Id": "01a291d2-753d-7e5d-b42e-a8d18a858778",
              "Create": {
                "Body": {
                  "requestId": "035b5805-e36e-4ae2-ad3b-78cbef8b8586",
                  "transactionAt": "2026-11-10T12:34:56",
                  "shopName": "店舗",
                  "isProvisional": false,
                  "shopLocation": null,
                  "paymentMethodId": "f05f0ba4-9ce8-4e16-b468-1641317b7c55",
                  "taxInclusionMode": "Exclusive",
                  "taxRoundingMode": "HalfUp",
                  "recurrenceInterval": 2,
                  "recurrenceUnit": "Month",
                  "memo": null,
                  "groups": [
                    {
                      "categoryId": "20624ff2-31eb-4629-bfa0-df8783a8df71",
                      "memo": null,
                      "details": [
                        {
                          "displayOrder": 0,
                          "name": "明細",
                          "unitPrice": 100,
                          "quantity": 1,
                          "discountAmount": 0,
                          "discountRate": "0",
                          "taxRate": "10",
                          "expenseType": "Variable",
                          "occurrenceType": "Regular",
                          "memo": null,
                          "personIds": [
                            "3058739a-4c3e-4cf7-8f2a-fa4a009eeab1",
                            "76295ba7-dace-4bd5-aaaf-2e8397dbd799"
                          ]
                        }
                      ]
                    }
                  ]
                },
                "Hash": "024C58873E72C3EAF292F923024FF1DDB46F21BCE2625D11A44CFED098D60E53"
              },
              "Update": {
                "Body": {
                  "transactionAt": "2026-11-10T12:34:56",
                  "shopName": "店舗",
                  "isProvisional": false,
                  "shopLocation": null,
                  "paymentMethodId": "f05f0ba4-9ce8-4e16-b468-1641317b7c55",
                  "taxInclusionMode": "Inclusive",
                  "taxRoundingMode": "HalfUp",
                  "recurrenceInterval": 2,
                  "recurrenceUnit": "Month",
                  "memo": null,
                  "revision": "2eb0d526-320b-47bf-a335-42cf612a6168",
                  "groups": [
                    {
                      "groupId": "01a291d2-75a9-7b6f-89c3-0e956d6c1be9",
                      "categoryId": "20624ff2-31eb-4629-bfa0-df8783a8df71",
                      "memo": null,
                      "details": [
                        {
                          "detailId": "01a291d2-75e7-7a5e-a602-03d2fcbe303f",
                          "displayOrder": 0,
                          "name": "明細",
                          "unitPrice": 100,
                          "quantity": 1,
                          "discountAmount": 0,
                          "discountRate": "0",
                          "taxRate": "10",
                          "expenseType": "Fixed",
                          "occurrenceType": "Regular",
                          "memo": null,
                          "personIds": [
                            "76295ba7-dace-4bd5-aaaf-2e8397dbd799",
                            "3058739a-4c3e-4cf7-8f2a-fa4a009eeab1"
                          ]
                        }
                      ]
                    }
                  ],
                  "requestId": "c8f89d66-34a3-49b8-a705-227634e11122"
                },
                "Hash": "E8D06D8B7568E54883D5C1645AD95282F8F885B13F05D8D4686839D4666EE9F2"
              }
            }
            """)!;
        var body = baseline[entry]!["Body"]!.AsObject();
        var hash = baseline[entry]!["Hash"]!.GetValue<string>();
        var receipt = baseline["Id"]!.GetValue<string>();
        var ledger = baseline["Ledger"]!.GetValue<string>();
        var request = body["requestId"]!.GetValue<string>();
        var operation = entry == "Create" ? "receipt.create" : "receipt.update";
        await using var f = await RecordApiFixture.Create();
        f.App.Database.Execute($"""
            INSERT INTO ledgers(id, name, created_by_auth_user_id, created_at_utc, revision, people_order_revision, category_order_revision)
            SELECT '{DbUuid(ledger)}', name, created_by_auth_user_id, created_at_utc, revision, people_order_revision, category_order_revision
            FROM ledgers WHERE id='{DbUuid(f.Ledger)}';
            INSERT INTO ledger_members(ledger_id, auth_user_id, display_order, role, joined_at_utc, revision)
            SELECT '{DbUuid(ledger)}', auth_user_id, display_order, role, joined_at_utc, revision
            FROM ledger_members WHERE ledger_id='{DbUuid(f.Ledger)}';
            INSERT INTO operation_requests(request_id, operation_type, actor_auth_user_id, request_hash, result_id, created_at_utc)
            SELECT '{DbUuid(request)}', '{operation}', created_by_auth_user_id, X'{hash}', '{DbUuid(receipt)}', created_at_utc
            FROM ledgers WHERE id='{DbUuid(ledger)}';
            """);
        f.Ledger = ledger;
        // 保存済みの「Month」と大小文字だけ異なる要求も当時の成功結果を返す。
        body["recurrenceUnit"] = "mOnTh";
        var before = f.Snapshot();
        var suffix = method == "PUT" ? "/" + receipt : "";
        using var message = BusinessRequest.Create(method, f.Root + suffix, body);
        using var response = await f.Client.SendAsync(message);
        Assert.Equal(status, (int)response.StatusCode);
        if (method == "POST") Assert.EndsWith("/" + receipt, response.Headers.Location!.OriginalString);
        body["taxRoundingMode"] = "Floor";
        var conflict = (await f.Call(method, body, 422, suffix))!;
        Assert.Equal(BusinessRequest.ConflictType, conflict["type"]!.GetValue<string>());
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TypedConversionPreservesDecimalReplayAndValidationPriority()
    {
        await using var f = await RecordApiFixture.Create();
        var create = f.Input();
        Line(create)["discountRate"] = "1.0";
        var id = await f.CreateReceipt(create);
        var old = await f.Get(id);
        var before = f.Snapshot();
        Line(create)["discountRate"] = "+01.000";
        await f.Call("POST", create, 201);
        Assert.Equal(before, f.Snapshot());

        var update = f.Update(old);
        update["memo"] = "最新";
        await f.Call("PUT", update, 204, "/" + id);
        var latest = await f.Get(id);
        before = f.Snapshot();
        var stale = f.Update(old);
        Line(stale)["discountRate"] = "invalid";
        var formatError = (await f.Call("PUT", stale, 400, "/" + id))!;
        Assert.Equal("groups[0].details[0].discountRate", InvalidInputAssertions.ReadField(formatError));

        var invalid = f.Update(latest);
        Line(invalid)["discountRate"] = "101";
        Line(invalid)["quantity"] = 0;
        var error = (await f.Call("PUT", invalid, 400, "/" + id))!;
        Assert.Equal("groups[0].details[0].quantity", InvalidInputAssertions.ReadField(error));
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task ReplayAfterTargetDeletionReturnsPriorPostAndPutStatus()
    {
        await using var f = await RecordApiFixture.Create(); var create = f.Input(); var id = await f.CreateReceipt(create); var put = f.Update(await f.Get(id));
        put["memo"] = "更新"; await f.Call("PUT", put, 204, "/" + id); var latest = await f.Get(id);
        await f.Call("DELETE", new JsonObject { ["requestId"] = Guid.NewGuid().ToString("D"), ["revision"] = latest["revision"]!.GetValue<string>() }, 204, "/" + id);
        var before = f.Snapshot(); await f.Call("POST", create, 201); await f.Call("PUT", put, 204, "/" + id); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("Admin", 204)] [InlineData("Editor", 204)] [InlineData("Viewer", 403)] [InlineData("removed", 404)]
    public async Task DeleteReplayUsesCurrentRoleWithoutOldOwnerMapping(string role, int status)
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input()); var row = await f.Get(id);
        var request = new JsonObject { ["requestId"] = Guid.NewGuid().ToString("D"), ["revision"] = row["revision"]!.GetValue<string>() };
        await f.Call("DELETE", request, 204, "/" + id);
        if (role == "removed") f.App.Database.Execute("DELETE FROM ledger_members"); else f.Role(role);
        var before = f.Snapshot(); await f.Call("DELETE", request, status, "/" + id); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("PUT")] [InlineData("DELETE")]
    public async Task StaleRevisionOmitsLatestWithoutChangingData(string method)
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input()); var old = await f.Get(id);
        var first = f.Update(old); first["memo"] = "最新"; await f.Call("PUT", first, 204, "/" + id); var latest = await f.Get(id); var before = f.Snapshot();
        var stale = method == "PUT" ? f.Update(old) : new JsonObject { ["requestId"] = Guid.NewGuid().ToString("D"), ["revision"] = old["revision"]!.GetValue<string>() };
        var conflict = (await f.Call(method, stale, 409, "/" + id))!;
        RecordRevisionAssertions.Check(conflict); Assert.True(JsonNode.DeepEquals(latest, await f.Get(id)));
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task ConcurrentDistinctRequestsCannotOverwriteAStaleRevision()
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input()); var row = await f.Get(id);
        var a = f.Update(row); a["memo"] = "A"; var b = f.Update(row); b["memo"] = "B";
        var responses = await Task.WhenAll(f.Client.PutBusinessAsync(f.Root + "/" + id, a), f.Client.PutBusinessAsync(f.Root + "/" + id, b));
        try { Assert.Equal(new[] { 204, 409 }, responses.Select(r => (int)r.StatusCode).Order()); }
        finally { foreach (var response in responses) response.Dispose(); }
        Assert.Equal(1L, f.App.Database.Scalar("SELECT COUNT(*) FROM operation_requests WHERE operation_type='receipt.update'"));
    }

    [Fact]
    public async Task ConcurrentSameCreateRequestCommitsOnlyOneTree()
    {
        await using var f = await RecordApiFixture.Create(); var input = f.Input();
        var responses = await Task.WhenAll(f.Client.PostBusinessAsync(f.Root, input), f.Client.PostBusinessAsync(f.Root, input));
        try { Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode)); }
        finally { foreach (var response in responses) response.Dispose(); }
        Assert.Equal(1L, f.App.Database.Scalar("SELECT COUNT(*) FROM ledger_receipts"));
        Assert.Equal(1L, f.App.Database.Scalar("SELECT COUNT(*) FROM operation_requests WHERE operation_type='receipt.create'"));
    }

    [Theory]
    [InlineData("category")] [InlineData("payment")] [InlineData("person")] [InlineData("receipt")] [InlineData("group")] [InlineData("detail")]
    public async Task ForeignLedgerAndForeignReceiptIdentifiersAreNeverReparented(string kind)
    {
        await using var f = await RecordApiFixture.Create(); var first = await f.CreateReceipt(f.Input()); var second = await f.CreateReceipt(f.Input());
        var row = await f.Get(first); var other = await f.Get(second); var input = f.Update(row);
        if (kind == "group") Group(input)["groupId"] = Group(other)["groupId"]!.GetValue<string>();
        else if (kind == "detail") Line(input)["detailId"] = Line(other)["detailId"]!.GetValue<string>();
        else if (kind == "category") Group(input)["categoryId"] = Guid.NewGuid().ToString("D");
        else if (kind == "payment") input["paymentMethodId"] = Guid.NewGuid().ToString("D");
        else if (kind == "person") Line(input)["personIds"] = new JsonArray(Guid.NewGuid().ToString("D"));
        var before = f.Snapshot();
        var field = kind switch { "category" => "groups[0].categoryId", "payment" => "paymentMethodId", "person" => "groups[0].details[0].personIds[0]", _ => null };
        var error = await f.Call("PUT", input, field is null ? 404 : 400, "/" + (kind == "receipt" ? Guid.NewGuid().ToString("D") : first));
        if (field is not null) Assert.Equal(field, InvalidInputAssertions.ReadField(error));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("requestId")] [InlineData("revision")] [InlineData("nullableMissing")] [InlineData("extra")] [InlineData("nullChildId")]
    [InlineData("quantity")] [InlineData("fraction")] [InlineData("rateNumber")] [InlineData("rateUnknown")] [InlineData("date")]
    [InlineData("peopleDuplicate")] [InlineData("groupsEmpty")] [InlineData("detailsEmpty")] [InlineData("overflow")]
    public async Task InvalidInputNeverWritesOrAddsReplayRecords(string kind)
    {
        await using var f = await RecordApiFixture.Create(); var input = f.Input();
        switch (kind)
        {
            case "requestId": input.Remove("requestId"); break;
            case "revision": input["revision"] = Guid.NewGuid().ToString("D"); break;
            case "nullableMissing": input.Remove("shopLocation"); break;
            case "extra": input["totalAmount"] = 1; break;
            case "nullChildId": Line(input)["detailId"] = null; break;
            case "quantity": Line(input)["quantity"] = 0; break;
            case "fraction": Line(input)["quantity"] = 1.5; break;
            case "rateNumber": Line(input)["discountRate"] = 1; break;
            case "rateUnknown": Line(input)["taxRate"] = "8"; break;
            case "date": input["transactionAt"] = "2026-02-30T12:00:00"; break;
            case "peopleDuplicate": Line(input)["personIds"] = new JsonArray(D(f.Owner), D(f.Owner)); break;
            case "groupsEmpty": input["groups"] = new JsonArray(); break;
            case "detailsEmpty": Group(input)["details"] = new JsonArray(); break;
            default: Line(input)["unitPrice"] = int.MaxValue; break;
        }
        var before = f.Snapshot(); var error = (await f.Call("POST", input, 400))!;
        if (kind == "requestId")
        {
            Assert.NotNull(error["errors"]?["Idempotency-Key"]);
            Assert.Equal(before, f.Snapshot());
            return;
        }
        InvalidInputAssertions.ReadField(error);
        if (kind is "extra" or "revision")
            Assert.Null(InvalidInputAssertions.ReadField(error));
        else
            Assert.NotNull(InvalidInputAssertions.ReadField(error));
        Assert.False(error.ContainsKey("reason"));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("taxInclusionMode", "0", "taxInclusionMode")]
    [InlineData("taxRoundingMode", "half_up", "taxRoundingMode")]
    [InlineData("taxRoundingMode", " Floor ", "taxRoundingMode")]
    [InlineData("taxInclusionMode", "Inclusive, Exclusive", "taxInclusionMode")]
    [InlineData("taxInclusionMode", "undefined", "taxInclusionMode")]
    [InlineData("taxRoundingMode", null, "taxRoundingMode")]
    [InlineData("expenseType", "0", "groups[0].details[0].expenseType")]
    [InlineData("expenseType", " Fixed ", "groups[0].details[0].expenseType")]
    [InlineData("expenseType", "fixed", "groups[0].details[0].expenseType")]
    [InlineData("expenseType", "Fixed, Variable", "groups[0].details[0].expenseType")]
    public async Task NoncanonicalEnumJsonIsRejectedWithoutWrites(string property, string? value, string field)
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        var target = property == "expenseType" ? Line(input) : input;
        target[property] = value;
        var before = f.Snapshot();

        var error = (await f.Call("POST", input, 400))!;

        Assert.Equal(field, InvalidInputAssertions.ReadField(error));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("anonymous", 401)] [InlineData("csrf", 400)] [InlineData("origin", 403)] [InlineData("member", 404)]
    public async Task ExistingAuthenticationAndCsrfBoundariesAreMaintained(string kind, int status)
    {
        await using var f = await RecordApiFixture.Create(); using var anonymous = f.App.Client(); var client = kind == "anonymous" ? anonymous : f.Client;
        if (kind == "csrf") client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        if (kind == "origin") client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
        if (kind == "member") f.App.Database.Execute("DELETE FROM ledger_members");
        var before = f.Snapshot(); using var response = await client.PostBusinessAsync(f.Root, f.Input()); Assert.Equal(status, (int)response.StatusCode); Assert.Equal(before, f.Snapshot());
    }
}
