using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptWriteApiTests
{
    [Fact]
    public async Task PostAndDetailHaveExactShapeDIdentifiersAndNoMutationOnRead()
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input(); var id = await f.CreateReceipt(input); var before = f.Snapshot();
        var detail = await f.Get(id);
        Keys(detail, "receiptId", "transactionAt", "shopName", "isProvisional", "totalAmount", "shopLocation", "paymentMethodId", "taxInclusionMode", "taxRoundingMode", "recurrenceInterval", "recurrenceUnit", "memo", "revision", "groups");
        Assert.Equal("2026-11-10T12:34:56", detail["transactionAt"]!.GetValue<string>());
        Assert.Equal(110, detail["totalAmount"]!.GetValue<int>());
        foreach (var name in new[] { "shopLocation", "recurrenceInterval", "recurrenceUnit", "memo" }) Assert.Null(detail[name]);
        AssertD(detail["receiptId"]!, '7'); AssertD(detail["revision"]!, '4'); AssertD(detail["paymentMethodId"]!);
        var group = Group(detail); Keys(group, "groupId", "categoryId", "memo", "details"); AssertD(group["groupId"]!, '7');
        var line = Line(detail); Keys(line, "detailId", "displayOrder", "name", "unitPrice", "quantity", "discountAmount", "discountRate", "taxRate", "expenseType", "occurrenceType", "memo", "personIds");
        AssertD(line["detailId"]!, '7'); Assert.Null(group["memo"]); Assert.Null(line["memo"]);
        Assert.Equal(new[] { D(f.Owner), D(f.Other) }, line["personIds"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Equal(before, f.Snapshot());
        Assert.Equal(110L, f.App.Database.Scalar("SELECT total_amount FROM ledger_receipts"));
    }

    [Fact]
    public async Task ViewerReadsTheSameStoredTotalFromTheDetailAndListWithoutRecalculation()
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        // 明細の計算結果（110）とは異なる保存値で、取得時に再計算・書き戻ししないことを確認する。
        f.App.Database.Execute("UPDATE ledger_receipts SET total_amount = -42");
        f.Role("Viewer");
        var before = f.Snapshot();

        var detail = await f.Get(id);
        var list = await f.Call("GET", null, 200, "?month=2026-11");
        var summary = Assert.Single(list!["receipts"]!.AsArray());

        Assert.Equal(-42, detail["totalAmount"]!.GetValue<int>());
        Assert.Equal(-42, summary!["totalAmount"]!.GetValue<int>());
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProvisionalIsRequiredForBothReceiptWrites(bool update)
    {
        await using var f = await RecordApiFixture.Create();
        var id = update ? await f.CreateReceipt(f.Input()) : null;
        var input = id is null ? f.Input() : f.Update(await f.Get(id));
        var before = f.Snapshot();
        input.Remove("isProvisional");
        foreach (var value in new JsonNode?[] { "false", 0, new JsonObject(), null })
        {
            var problem = await f.Call(update ? "PUT" : "POST", input, 400, id is null ? "" : "/" + id);
            Assert.Equal("isProvisional", InvalidInputAssertions.ReadField(problem));
            input["isProvisional"] = value;
        }
        var nullProblem = await f.Call(update ? "PUT" : "POST", input, 400, id is null ? "" : "/" + id);
        Assert.Equal("isProvisional", InvalidInputAssertions.ReadField(nullProblem));
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task ProvisionalRoundTripsAndOnlyAChangedFlagAdvancesTheRevision()
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        input["isProvisional"] = true;
        var id = await f.CreateReceipt(input);
        Assert.Equal(id, await f.CreateReceipt(input));
        input["isProvisional"] = false;
        var conflict = (await f.Call("POST", input, 422))!;
        Assert.Equal(BusinessRequest.ConflictType, conflict["type"]!.GetValue<string>());

        var original = await f.Get(id);
        Assert.True(original["isProvisional"]!.GetValue<bool>());
        Assert.True(Assert.Single((await ListPage(f, "month=2026-11"))["receipts"]!.AsArray())!["isProvisional"]!.GetValue<bool>());
        var unchanged = f.Update(original);
        var before = f.BusinessSnapshot();
        await f.Call("PUT", unchanged, 204, "/" + id);
        await f.Call("PUT", unchanged, 204, "/" + id);
        Assert.Equal(before, f.BusinessSnapshot());
        unchanged["isProvisional"] = false;
        await f.Call("PUT", unchanged, 422, "/" + id);

        var change = f.Update(original);
        change["isProvisional"] = false;
        await f.Call("PUT", change, 204, "/" + id);
        var detail = await f.Get(id);
        Assert.False(detail["isProvisional"]!.GetValue<bool>());
        Assert.False(Assert.Single((await ListPage(f, "month=all"))["receipts"]!.AsArray())!["isProvisional"]!.GetValue<bool>());
        Assert.NotEqual(original["revision"]!.GetValue<string>(), detail["revision"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(original["groups"], detail["groups"]));
        Assert.Equal(110L, f.App.Database.Scalar("SELECT total_amount FROM ledger_receipts"));
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, true, true)]
    public async Task ReplaysSuccessFromBeforeTaxWireChange(bool update, bool provisional, bool inclusive, bool halfUp)
    {
        await using var f = await RecordApiFixture.Create();
        var create = f.Input();
        var inclusion = inclusive ? "Inclusive" : "Exclusive";
        var rounding = halfUp ? "HalfUp" : "Floor";
        create["taxInclusionMode"] = inclusion;
        create["taxRoundingMode"] = rounding;
        create["isProvisional"] = provisional;
        var id = await f.CreateReceipt(create);
        var saved = await f.Get(id);
        Assert.Equal(inclusion, saved["taxInclusionMode"]!.GetValue<string>());
        Assert.Equal(rounding, saved["taxRoundingMode"]!.GetValue<string>());
        var input = update ? f.Update(saved) : create;
        var key = Guid.NewGuid();
        // #537 時点の正常な要求の正規形。実装側の ReceiptPayload.Canonical は使用しない。
        static string N(string value) => Guid.Parse(value).ToString("N");
        static string? Id(JsonNode? value) => value is null ? null : N(value.GetValue<string>());
        var line = Line(input);
        var detail = JsonSerializer.Serialize(new
        {
            Id = Id(line["detailId"]), Name = "明細", DisplayOrder = 0, UnitPrice = 100, Quantity = 1, DiscountAmount = 0,
            DiscountRate = "0", TaxRate = "10", ExpenseType = "Variable", OccurrenceType = "Irregular", Memo = (string?)null,
            PersonIds = new[] { Guid.Parse(f.Owner), Guid.Parse(f.Other) }.Order().Select(person => person.ToString("N"))
        });
        var canonical = JsonSerializer.Serialize(new
        {
            TransactionAt = "2026-11-10T12:34:56", ShopName = "店舗", ShopLocation = (string?)null, PaymentMethodId = N(f.Payment),
            TaxInclusionMode = inclusive ? 0 : 1, TaxRoundingMode = halfUp ? "half_up" : "floor", RecurrenceInterval = (long?)null, RecurrenceUnit = (string?)null,
            Memo = (string?)null, Groups = new[] { new { Id = Id(Group(input)["groupId"]), CategoryId = N(f.Category), Memo = (string?)null, Details = new[] { detail } } }
        });
        string?[] parts = [N(f.Ledger), update ? N(id) : null, Id(input["revision"]), canonical];
        if (provisional)
            parts = [.. parts, "isProvisional:true"];
        var legacyHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)));
        var operation = update ? "receipt.update" : "receipt.create";
        f.App.Database.Execute($"""
            INSERT INTO operation_requests(request_id,operation_type,actor_auth_user_id,request_hash,result_id,created_at_utc)
            VALUES('{AuthDatabaseFixture.DbUuid(key)}','{operation}','{f.App.UserId}',X'{legacyHash}','{AuthDatabaseFixture.DbUuid(id)}','2026-11-10 00:00:00')
            """);
        input["requestId"] = key.ToString("D");
        input["taxInclusionMode"] = inclusion.ToUpperInvariant();
        input["taxRoundingMode"] = rounding.ToLowerInvariant();
        var before = f.Snapshot();
        if (update)
            await f.Call("PUT", input, 204, "/" + id);
        else
            Assert.Equal(id, await f.CreateReceipt(input));
        var method = update ? "PUT" : "POST";
        var suffix = update ? "/" + id : "";
        input["isProvisional"] = !provisional;
        await f.Call(method, input, 422, suffix);
        input["isProvisional"] = provisional;
        input["taxRoundingMode"] = halfUp ? "Floor" : "HalfUp";
        await f.Call(method, input, 422, suffix);
        input["taxRoundingMode"] = "half_up";
        await f.Call(method, input, 422, suffix);
        input["taxInclusionMode"] = inclusive ? 0 : 1;
        Assert.Equal("taxInclusionMode", InvalidInputAssertions.ReadField(await f.Call(method, input, 400, suffix)));
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task RecurrenceNameUsesDefinedSpellingAndDoesNotAdvanceAnUnchangedRevision()
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        input["recurrenceInterval"] = 2;
        input["recurrenceUnit"] = "mOnTh";
        Line(input)["occurrenceType"] = "Regular";
        var id = await f.CreateReceipt(input);
        var saved = await f.Get(id);
        Assert.Equal("Month", saved["recurrenceUnit"]!.GetValue<string>());

        var unchanged = f.Update(saved);
        unchanged["recurrenceUnit"] = "MONTH";
        var before = f.BusinessSnapshot();
        await f.Call("PUT", unchanged, 204, "/" + id);
        Assert.Equal(before, f.BusinessSnapshot());
        unchanged["recurrenceUnit"] = "Week";
        await f.Call("PUT", unchanged, 422, "/" + id);

        var invalid = f.Update(saved);
        invalid["revision"] = Guid.NewGuid().ToString("D");
        foreach (var name in new[] { " Month", "1", "Week,Month", "Invalid" })
        {
            invalid["recurrenceUnit"] = name;
            var problem = await f.Call("PUT", invalid, 400, "/" + id);
            Assert.Equal("recurrenceUnit", InvalidInputAssertions.ReadField(problem));
        }
        Assert.Equal(before, f.BusinessSnapshot());
    }

    [Fact]
    public async Task TaxNameValidationFollowsTargetAuthorizationAndPrecedesRevision()
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var input = f.Update(await f.Get(id));
        input["revision"] = Guid.NewGuid().ToString("D");
        input["taxRoundingMode"] = "half_up";
        var before = f.Snapshot();
        await f.Call("PUT", input, 404, "/" + Guid.NewGuid().ToString("D"));
        var problem = await f.Call("PUT", input, 400, "/" + id);
        Assert.Equal("taxRoundingMode", InvalidInputAssertions.ReadField(problem));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("groupId", "groups[0].groupId")]
    [InlineData("detailId", "groups[0].details[0].detailId")]
    [InlineData("personId", "groups[0].details[0].personIds[0]")]
    public async Task PutRequiresStandardJsonGuidAtNestedId(string key, string field)
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var input = f.Update(await f.Get(id));
        var before = f.Snapshot();
        foreach (var invalid in new JsonNode?[] { 42, null, Guid.Empty.ToString("D"), Guid.NewGuid().ToString("N") })
        {
            if (key == "personId")
                Line(input)["personIds"]!.AsArray()[0] = invalid;
            else
                (key == "groupId" ? Group(input) : Line(input))[key] = invalid;
            var problem = await f.Call("PUT", input, 400, "/" + id);
            Assert.Equal(field, InvalidInputAssertions.ReadField(problem));
            Assert.Equal(before, f.Snapshot());
        }
    }

    [Fact]
    public async Task PutMaintainsChildrenAndNoChangeLeavesRevisionAndAuditUntouched()
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input()); var original = await f.Get(id);
        var request = f.Update(original); Line(request)["unitPrice"] = 200;
        await f.Call("PUT", request, 204, "/" + id); var changed = await f.Get(id);
        Assert.Equal(Group(original)["groupId"]!.GetValue<string>(), Group(changed)["groupId"]!.GetValue<string>());
        Assert.Equal(Line(original)["detailId"]!.GetValue<string>(), Line(changed)["detailId"]!.GetValue<string>());
        Assert.NotEqual(original["revision"]!.GetValue<string>(), changed["revision"]!.GetValue<string>());
        f.App.Database.Execute("CREATE TRIGGER no_parent_update BEFORE UPDATE ON ledger_receipts BEGIN SELECT RAISE(ABORT,'unchanged_parent_update'); END");
        var before = f.BusinessSnapshot(); var unchanged = f.Update(changed);
        unchanged["taxInclusionMode"] = "EXCLUSIVE";
        unchanged["taxRoundingMode"] = "floor";
        Line(unchanged)["taxRate"] = "010.00"; Line(unchanged)["discountRate"] = "00.0";
        Line(unchanged)["personIds"] = new JsonArray(D(f.Other), D(f.Owner));
        await f.Call("PUT", unchanged, 204, "/" + id);
        Assert.Equal(before, f.BusinessSnapshot()); Assert.Equal(3L, f.App.Database.Scalar("SELECT COUNT(*) FROM operation_requests WHERE operation_type LIKE 'receipt.%'"));
    }

    [Fact]
    public async Task FixedLineDiscountSurvivesQuantityChangesAndParticipatesInReplayMatching()
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        Line(input)["unitPrice"] = 200;
        Line(input)["quantity"] = 3;
        Line(input)["discountAmount"] = 100;
        Line(input)["discountRate"] = "10";
        var id = await f.CreateReceipt(input);
        var original = await f.Get(id);
        Assert.Equal(100, Line(original)["discountAmount"]!.GetValue<int>());
        Assert.Equal(495L, f.App.Database.Scalar("SELECT total_amount FROM ledger_receipts"));
        Assert.Equal(100L, f.App.Database.Scalar("SELECT discount_amount FROM ledger_receipt_details"));

        var update = f.Update(original);
        Line(update)["quantity"] = 2;
        await f.Call("PUT", update, 204, "/" + id);
        var latest = await f.Get(id);
        Assert.Equal(100, Line(latest)["discountAmount"]!.GetValue<int>());
        Assert.Equal(297L, f.App.Database.Scalar("SELECT total_amount FROM ledger_receipts"));
        var snapshot = f.Snapshot();

        await f.Call("PUT", update, 204, "/" + id);
        Line(update)["discountAmount"] = 101;
        var replayConflict = (await f.Call("PUT", update, 422, "/" + id))!;
        Assert.Equal(BusinessRequest.ConflictType, replayConflict["type"]!.GetValue<string>());

        var revisionConflict = (await f.Call("PUT", f.Update(original), 409, "/" + id))!;
        RecordRevisionAssertions.Check(revisionConflict);
        Assert.True(JsonNode.DeepEquals(latest, await f.Get(id)));
        Assert.Equal(snapshot, f.Snapshot());
    }

    [Fact]
    public async Task CreateReceiptNormalizesNamesAndLocationBeforeReplay()
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        input["shopName"] = "  店\r\n舗  名 ";
        input["shopLocation"] = " \r\n ";
        Line(input)["name"] = " 品\u2028名  A ";

        var id = await f.CreateReceipt(input);
        var detail = await f.Get(id);
        Assert.Equal("店舗  名", detail["shopName"]!.GetValue<string>());
        Assert.Null(detail["shopLocation"]);
        Assert.Equal("品名  A", Line(detail)["name"]!.GetValue<string>());
        var before = f.Snapshot();

        input["shopName"] = "店舗  名";
        input["shopLocation"] = null;
        Line(input)["name"] = "品名  A";
        await f.Call("POST", input, 201);
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("shopName")]
    [InlineData("groups[0].details[0].name")]
    public async Task PutRejectsRequiredNameBlankAfterNormalizationBeforeRevision(string field)
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var update = f.Update(await f.Get(id));
        update["revision"] = Guid.NewGuid().ToString("D");
        if (field == "shopName")
            update["shopName"] = " \r\n ";
        else
            Line(update)["name"] = " \r\n ";
        var before = f.Snapshot();

        var error = (await f.Call("PUT", update, 400, "/" + id))!;
        Assert.Equal(field, InvalidInputAssertions.ReadField(error));
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task BlankMemosAreNullInStorageReadsAndPostReplay()
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        input["memo"] = " \r\n ";
        Group(input)["memo"] = "\u2028";
        Line(input)["memo"] = "\t\u0085 ";
        var id = await f.CreateReceipt(input);
        Assert.Equal(1L, f.App.Database.Scalar("SELECT COUNT(*) FROM ledger_receipts WHERE memo IS NULL"));
        Assert.Equal(1L, f.App.Database.Scalar("SELECT COUNT(*) FROM ledger_receipt_groups WHERE memo IS NULL"));
        Assert.Equal(1L, f.App.Database.Scalar("SELECT COUNT(*) FROM ledger_receipt_details WHERE memo IS NULL"));
        var detail = await f.Get(id);
        Assert.Null(detail["memo"]); Assert.Null(Group(detail)["memo"]); Assert.Null(Line(detail)["memo"]);
        var listing = (await f.Call("GET", null, 200, "?month=2026-11"))!;
        Assert.Null(listing["receipts"]![0]!["memo"]);
        var before = f.Snapshot();
        input["memo"] = null; Group(input)["memo"] = null; Line(input)["memo"] = null;
        await f.Call("POST", input, 201);
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task LegacyEmptyOptionalTextReadsAsNullAndDoesNotCauseAnUpdate()
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        f.App.Database.Execute("UPDATE ledger_receipts SET shop_location='', memo=''");
        f.App.Database.Execute("UPDATE ledger_receipt_groups SET memo=''");
        f.App.Database.Execute("UPDATE ledger_receipt_details SET memo=''");
        var beforeRead = f.Snapshot();
        var detail = await f.Get(id);
        Assert.True(detail.ContainsKey("shopLocation"));
        Assert.Null(detail["shopLocation"]);
        Assert.Null(detail["memo"]); Assert.Null(Group(detail)["memo"]); Assert.Null(Line(detail)["memo"]);
        var listing = (await f.Call("GET", null, 200, "?month=2026-11"))!;
        Assert.Null(listing["receipts"]![0]!["memo"]);
        var row = listing["receipts"]![0]!.AsObject();
        Assert.True(row.ContainsKey("shopLocation"));
        Assert.Null(row["shopLocation"]);
        Assert.Equal(beforeRead, f.Snapshot());
        f.App.Database.Execute("CREATE TRIGGER no_parent_update BEFORE UPDATE ON ledger_receipts BEGIN SELECT RAISE(ABORT,'unchanged_parent_update'); END");
        var before = f.BusinessSnapshot();
        var update = f.Update(detail); update["memo"] = ""; Group(update)["memo"] = ""; Line(update)["memo"] = "";
        await f.Call("PUT", update, 204, "/" + id);
        Assert.Equal(before, f.BusinessSnapshot());
    }

    [Fact]
    public async Task LegacyNonemptyLocationIsOnlyNormalizedByAnExplicitWrite()
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        const string legacy = "  東\n 京  ";
        f.App.Database.Execute("UPDATE ledger_receipts SET shop_location='  東' || char(10) || ' 京  '");
        var before = f.Snapshot();
        var detail = await f.Get(id);
        var listing = await f.Call("GET", null, 200, "?month=2026-11");
        Assert.Equal(legacy, detail["shopLocation"]!.GetValue<string>());
        Assert.Equal(legacy, listing!["receipts"]![0]!["shopLocation"]!.GetValue<string>());
        Assert.Equal(before, f.Snapshot());

        var update = f.Update(detail);
        await f.Call("PUT", update, 204, "/" + id);
        var refreshed = await f.Get(id);
        Assert.Equal("東 京", refreshed["shopLocation"]!.GetValue<string>());
        Assert.NotEqual(detail["revision"]!.GetValue<string>(), refreshed["revision"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(100, false, true)]
    [InlineData(101, false, false)]
    [InlineData(50, true, true)]
    [InlineData(51, true, false)]
    public async Task ParentMemoLimitCountsUtf16CodeUnits(int count, bool emoji, bool valid)
    {
        await using var f = await RecordApiFixture.Create();
        var memo = emoji ? string.Concat(Enumerable.Repeat("😀", count)) : new string('a', count);
        var input = f.Input(); input["memo"] = " " + memo + "\r\n";
        if (valid)
        {
            var id = await f.CreateReceipt(input);
            Assert.Equal(memo, (await f.Get(id))["memo"]!.GetValue<string>());
        }
        else
        {
            var before = f.Snapshot();
            var error = (await f.Call("POST", input, 400))!;
            Assert.Equal("memo", InvalidInputAssertions.ReadField(error));
            Assert.Equal(before, f.Snapshot());
        }
    }

    [Theory]
    [InlineData("2026-02-30T12:00:00")]
    [InlineData("2026-04-01T24:00:00")]
    [InlineData("0000-01-01T00:00:00")]
    [InlineData("2026-04-01 12:00:00")]
    [InlineData("2026-04-01T12:00:00Z")]
    [InlineData("2026-04-01T12:00:00.1")]
    [InlineData("2026-11-10T12:00")]
    [InlineData("2026-11-10T12:00:00+09:00")]
    [InlineData(null)]
    public async Task InvalidTransactionTimestampIsRejectedByPostAndPut(string? timestamp)
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        var id = await f.CreateReceipt(input);
        var update = f.Update(await f.Get(id));
        input["requestId"] = Guid.NewGuid().ToString("D");
        input["transactionAt"] = timestamp;
        update["transactionAt"] = timestamp;
        var before = f.Snapshot();

        var createError = (await f.Call("POST", input, 400))!;
        Assert.Equal("transactionAt", InvalidInputAssertions.ReadField(createError));
        Assert.Equal(before, f.Snapshot());
        var updateError = (await f.Call("PUT", update, 400, "/" + id))!;
        Assert.Equal("transactionAt", InvalidInputAssertions.ReadField(updateError));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("discountRate", "NaN")]
    [InlineData("discountRate", "")]
    [InlineData("discountRate", "1,0")]
    [InlineData("discountRate", "1e1")]
    [InlineData("discountRate", "0.00000000000000000000000000001")]
    [InlineData("discountRate", "1.00000000000000000000000000001")]
    [InlineData("discountRate", null)]
    [InlineData("taxRate", "Infinity")]
    [InlineData("taxRate", "NaN")]
    [InlineData("taxRate", "10x")]
    [InlineData("taxRate", "1e1")]
    [InlineData("taxRate", "79228162514264337593543950336")]
    [InlineData("taxRate", "0.00000000000000000000000000001")]
    public async Task InvalidDecimalWireValuesPrecedeIndividualOwnershipAndRevision(string field, string? value)
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var create = f.Input();
        var update = f.Update(await f.Get(id));
        update["revision"] = Guid.NewGuid().ToString("D");
        f.Role("Editor", f.Owner);
        var before = f.Snapshot();

        foreach (var input in new[] { create, update })
        {
            input["paymentMethodId"] = D(f.OtherPayment);
            Line(input)[field] = value;
        }
        var path = "groups[0].details[0]." + field;
        Assert.Equal(path, InvalidInputAssertions.ReadField(await f.Call("POST", create, 400)));
        Assert.Equal(path, InvalidInputAssertions.ReadField(await f.Call("PUT", update, 400, "/" + id)));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("0.5")]
    [InlineData("2147483648")]
    [InlineData("9223372036854775807")]
    [InlineData("\"not-an-integer\"")]
    [InlineData("[1]")]
    public async Task InvalidDetailOrderIsRejectedByPostAndPut(string value)
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        var id = await f.CreateReceipt(input);
        var update = f.Update(await f.Get(id));
        input["requestId"] = Guid.NewGuid().ToString("D");
        Line(input)["displayOrder"] = JsonNode.Parse(value);
        Line(update)["displayOrder"] = JsonNode.Parse(value);
        var before = f.Snapshot();

        var createError = (await f.Call("POST", input, 400))!;
        Assert.Equal("groups[0].details[0].displayOrder", InvalidInputAssertions.ReadField(createError));
        Assert.Equal(before, f.Snapshot());
        var updateError = (await f.Call("PUT", update, 400, "/" + id))!;
        Assert.Equal("groups[0].details[0].displayOrder", InvalidInputAssertions.ReadField(updateError));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("unitPrice", "2147483648")]
    [InlineData("displayOrder", "-1")]
    [InlineData("discountAmount", "2147483648")]
    [InlineData("discountRate", "\"101\"")]
    [InlineData("expenseType", "\"Unknown\"")]
    [InlineData("occurrenceType", "\"Unknown\"")]
    public async Task PutRejectsInputOnlyValuesBeforeCheckingRevision(string field, string raw)
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var update = f.Update(await f.Get(id));
        update["revision"] = Guid.NewGuid().ToString("D");
        Line(update)[field] = JsonNode.Parse(raw);
        var before = f.Snapshot();

        var error = (await f.Call("PUT", update, 400, "/" + id))!;

        Assert.Equal("groups[0].details[0]." + field, InvalidInputAssertions.ReadField(error));
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task PostRejectsInvalidQuantityBeforeCheckingAnAbsentCategory()
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        input["groups"]![0]!["categoryId"] = Guid.NewGuid().ToString("D");
        Line(input)["quantity"] = 0;
        var before = f.Snapshot();

        var error = (await f.Call("POST", input, 400))!;

        Assert.Equal("groups[0].details[0].quantity", InvalidInputAssertions.ReadField(error));
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task PutChecksRevisionBeforeTaxMasterValidation()
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var update = f.Update(await f.Get(id));
        update["revision"] = Guid.NewGuid().ToString("D");
        Line(update)["taxRate"] = "99";
        var before = f.Snapshot();

        var error = (await f.Call("PUT", update, 409, "/" + id))!;

        RecordRevisionAssertions.Check(error);
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PutChecksQuantityRangeAfterOwnershipAndBeforeRevision(bool ownsNewPayment)
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var update = f.Update(await f.Get(id));
        update["revision"] = Guid.NewGuid().ToString("D");
        Line(update)["quantity"] = (long)int.MaxValue + 1;
        if (!ownsNewPayment)
            update["paymentMethodId"] = D(f.OtherPayment);
        f.Role("Editor", f.Owner);
        var before = f.Snapshot();

        var error = await f.Call("PUT", update, ownsNewPayment ? 400 : 403, "/" + id);

        if (ownsNewPayment)
        {
            Assert.Equal("groups[0].details[0].quantity", InvalidInputAssertions.ReadField(error));
        }
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task PutRejectsOversizeParentMemoWithoutMutatingExistingReceipt()
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var before = f.Snapshot();
        var update = f.Update(await f.Get(id)); update["memo"] = new string('x', 101);
        var error = (await f.Call("PUT", update, 400, "/" + id))!;
        Assert.Equal("memo", InvalidInputAssertions.ReadField(error));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PutChecksNestedMemoLengthAfterOwnershipAndBeforeRevision(bool ownsNewPayment)
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var update = f.Update(await f.Get(id));
        update["revision"] = Guid.NewGuid().ToString("D");
        Line(update)["memo"] = "  " + new string('x', 101) + "\r\n ";
        if (!ownsNewPayment)
            update["paymentMethodId"] = D(f.OtherPayment);
        f.Role("Editor", f.Owner);
        var before = f.Snapshot();

        var error = await f.Call("PUT", update, ownsNewPayment ? 400 : 403, "/" + id);

        if (ownsNewPayment)
        {
            Assert.Equal("groups[0].details[0].memo", InvalidInputAssertions.ReadField(error));
        }
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("ledger_receipts")]
    [InlineData("ledger_receipt_groups")]
    [InlineData("ledger_receipt_details")]
    public async Task ReceiptReadsNormalizeLegacyEmptyMemosWithoutChangingRows(string table)
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        f.App.Database.Execute($"UPDATE {table} SET memo=''");
        var before = f.Snapshot();
        var detail = await f.Get(id);
        Assert.Null(detail["memo"]);
        Assert.Null(Group(detail)["memo"]);
        Assert.Null(Line(detail)["memo"]);
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task DeleteReplayUsesSuccessRecordWithoutRequiringDeletedResource()
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input()); var detail = await f.Get(id);
        var input = new JsonObject { ["requestId"] = Guid.NewGuid().ToString("D"), ["revision"] = detail["revision"]!.GetValue<string>() };
        await f.Call("DELETE", input, 204, "/" + id); var before = f.Snapshot();
        await f.Call("DELETE", input, 204, "/" + id); Assert.Equal(before, f.Snapshot());
        foreach (var table in new[] { "ledger_receipts", "ledger_receipt_groups", "ledger_receipt_details", "ledger_receipt_detail_people" })
            Assert.Equal(0L, f.App.Database.Scalar("SELECT COUNT(*) FROM " + table));
        await f.Call("GET", null, 404, "/" + id);
    }

    private static JsonObject Group(JsonObject root, int index = 0) => root["groups"]![index]!.AsObject();
    private static JsonObject Line(JsonObject root, int group = 0, int index = 0) => Group(root, group)["details"]![index]!.AsObject();
}
