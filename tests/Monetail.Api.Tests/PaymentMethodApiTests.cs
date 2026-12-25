using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;
public sealed partial class PaymentMethodApiTests
{
    [Fact]
    public async Task CrudReplayAndIndependentVersions()
    {
        await using var f = await Fixture.Create();
        var original = await f.Call("GET"); var version = f.OwnerVersion(); var otherVersion = f.OwnerVersion(f.Other);
        var personRevision = f.App.Database.Scalar($"SELECT revision FROM ledger_people WHERE id='{DbUuid(f.Owner)}'");
        var request = Guid.NewGuid();
        var created = await f.Call("POST",new { requestId=request, ownerPersonId=f.Owner, name="  現\v金  ", validFrom="2000-01-01", validTo="2001-01-01" },201);
        Assert.Equal(2, original.GetProperty("ownerOrderRevisions").GetArrayLength());
        var row = created.GetProperty("paymentMethods")[0]; Assert.Equal("現金",row.GetProperty("name").GetString());
        Assert.NotEqual(version,f.OwnerVersion()); Assert.Equal(otherVersion,f.OwnerVersion(f.Other));
        version=f.OwnerVersion();
        var replay=await f.Call("POST",new {requestId=request,ownerPersonId=f.Owner,name="現金",validFrom="2000-01-01",validTo="2001-01-01"});
        Assert.False(created.TryGetProperty("paymentMethodId", out _));
        Assert.Equal(DbUuid(PaymentId(row)), f.App.Database.Scalar($"SELECT result_id FROM operation_requests WHERE request_id='{DbUuid(request)}'"));
        Assert.Equal(created.GetRawText(), replay.GetRawText());
        Assert.Equal(created.GetRawText(), (await f.Call("GET")).GetRawText());
        Assert.Equal(version, f.OwnerVersion());
        var path="/"+row.GetProperty("paymentMethodId").GetString(); var revision=row.GetProperty("revision").GetString();
        var unchanged=await f.Call("PATCH",new {revision,name=" 現\f金 "},suffix:path);
        Assert.Equal(revision,unchanged.GetProperty("paymentMethods")[0].GetProperty("revision").GetString());
        var updated = await f.Call("PATCH", new { revision, name = "改名", validTo = (string?)null }, suffix: path);
        var changed=updated.GetProperty("paymentMethods")[0]; Assert.NotEqual(revision,changed.GetProperty("revision").GetString());
        Assert.Equal("2000-01-01",changed.GetProperty("validFrom").GetString()); Assert.Equal(JsonValueKind.Null,changed.GetProperty("validTo").ValueKind);
        Assert.Equal(version,f.OwnerVersion()); Assert.Equal(personRevision,f.App.Database.Scalar($"SELECT revision FROM ledger_people WHERE id='{DbUuid(f.Owner)}'"));
        var second = await f.Payment("追加");
        await Order(f, [PaymentId(second), PaymentId(row)]);
        var current = await f.Call("GET");
        var before = f.Snapshot();
        var currentReplay = await f.Call("POST", new { requestId = request, ownerPersonId = f.Owner, name = "現金", validFrom = "2000-01-01", validTo = "2001-01-01" });
        Assert.Equal("改名", currentReplay.GetProperty("paymentMethods")[1].GetProperty("name").GetString());
        Assert.Equal(current.GetRawText(), currentReplay.GetRawText());
        Assert.Equal(before, f.Snapshot());
        version = f.OwnerVersion();
        await f.Call("PATCH",new {revision,name="古い版"},409,path);
        await f.Call("DELETE",new {revision},409,path);
        await f.Call("DELETE",new {revision=changed.GetProperty("revision").GetString()},suffix:path);
        Assert.NotEqual(version,f.OwnerVersion()); Assert.Equal(otherVersion,f.OwnerVersion(f.Other));
        var removed=await f.Call("POST",new {requestId=request,ownerPersonId=f.Owner,name="現金",validFrom="2000-01-01",validTo="2001-01-01"},409);
        MasterConflictAssertions.AssertBody(removed, "created_result_deleted");
    }
    [Fact]
    public async Task LegacyNHashReplaysAfterWireFormatChangeWithoutWriting()
    {
        await using var f = await Fixture.Create();
        var original = Guid.NewGuid();
        var legacyKey = Guid.NewGuid();
        var first = await f.Call("POST", new { requestId = original, ownerPersonId = f.Owner, name = "Cash" }, 201);
        // 以前の操作記録を、新コードのHash関数を介さず構成する。
        var oldPayload = JsonSerializer.SerializeToUtf8Bytes(new string?[] {
            Guid.Parse(f.Ledger).ToString("N"), Guid.Parse(f.Owner).ToString("N"), "Cash", null, null
        });
        var oldHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(oldPayload));
        f.App.Database.Execute($"""
            INSERT INTO operation_requests(request_id, operation_type, actor_auth_user_id, request_hash, result_id, created_at_utc)
            SELECT '{DbUuid(legacyKey)}', operation_type, actor_auth_user_id, X'{oldHash}', result_id, created_at_utc
            FROM operation_requests WHERE request_id='{DbUuid(original)}'
            """);
        var before = f.Snapshot();
        var replay = await f.Call("POST", new { requestId = legacyKey, ownerPersonId = f.Owner.ToUpperInvariant(), name = "Cash" });
        Assert.Equal(first.GetRawText(), replay.GetRawText());
        var mismatch = await f.Call("POST", new { requestId = legacyKey, ownerPersonId = f.Other, name = "Cash" }, 422);
        Assert.Equal(BusinessRequest.ConflictType, mismatch.GetProperty("type").GetString());
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("Admin",409,"created_result_deleted")]
    [InlineData("Viewer",403,"forbidden")]
    [InlineData("Editor",403,"forbidden")]
    [InlineData("removed",404,"not_found")]
    public async Task ReplayAfterPaymentAndOwnerDeletionStillChecksCurrentAccess(string role,int status,string code)
    {
        await using var f=await Fixture.Create();
        var input=new {requestId=Guid.NewGuid(),ownerPersonId=f.Owner,name="現金"};
        var created=await f.Call("POST",input,201);
        var payment=created.GetProperty("paymentMethods")[0];
        await f.Call("DELETE",new {revision=Revision(payment)},suffix:Path(payment));
        var people=await Send(f.Client,"GET",$"/ledgers/{f.Ledger}/people");
        var owner=people.GetProperty("people").EnumerateArray().Single(p=>p.GetProperty("personId").GetString()==f.Owner);
        await Send(f.Client,"DELETE",$"/ledgers/{f.Ledger}/people/{f.Owner}",new {revision=Revision(owner)});
        if(role=="removed") f.App.Database.Execute("DELETE FROM ledger_members");
        else f.Role(role,false);
        var before=f.Snapshot();
        var replay=await f.Call("POST",input,status);
        if (role == "Admin") MasterConflictAssertions.AssertBody(replay, code);
        else if (status == 404) NotFoundAssertions.AssertBody(replay);
        else ForbiddenAssertions.AssertBody(replay);
        if(role=="Admin")
        {
            var conflict=await f.Call("POST",new {input.requestId,input.ownerPersonId,name="別の内容"},422);
            Assert.Equal(BusinessRequest.ConflictType,conflict.GetProperty("type").GetString());
            var missingOwner=await f.Call("POST",new {requestId=Guid.NewGuid(),input.ownerPersonId,input.name},400);
            InvalidInputAssertions.ReadField(missingOwner);
        }
        Assert.Equal(before,f.Snapshot());
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task ApiOwnerUuidOrderIsIndependentOfPersonCommonOrderAndMyPerson(bool mapped)
    {
        await using var f=await Fixture.Create();
        var people=await Send(f.Client,"POST",$"/ledgers/{f.Ledger}/people",new {requestId=Guid.NewGuid(),name="子"},201);
        var third=people.GetProperty("people")[2].GetProperty("personId").GetString();
        // 人物共通順は3→1→2、本人は2。APIのUUID順1→2→3とすべて異なる。
        var firstId="00000000-0000-4000-8000-000000000001";
        var myId="00000000-0000-4000-8000-000000000002";
        var lastId="00000000-0000-4000-8000-000000000003";
        f.App.Database.Execute($"UPDATE ledger_people SET id='{DbUuid(lastId)}' WHERE id='{DbUuid(f.Owner)}'; UPDATE ledger_people SET id='{DbUuid(firstId)}' WHERE id='{DbUuid(f.Other)}'; UPDATE ledger_people SET id='{DbUuid(myId)}' WHERE id='{DbUuid(third)}'");
        f.Owner=lastId; f.Other=firstId;
        await f.Payment("先"); await f.Payment("後");
        foreach(var owner in new[]{firstId,myId})
            await f.Call("POST",new {requestId=Guid.NewGuid(),ownerPersonId=owner,name="現金"},201);
        f.Role("Viewer",false);
        if(mapped) f.App.Database.Execute($"UPDATE ledger_members SET person_id='{DbUuid(myId)}' WHERE ledger_id='{DbUuid(f.Ledger)}'");
        var before=f.Snapshot();
        var result=await f.Call("GET");
        Assert.Equal(mapped?myId:null,result.GetProperty("myPersonId").GetString());
        var ownerVersions = result.GetProperty("ownerOrderRevisions").EnumerateArray().ToArray();
        Assert.Equal(new[] { firstId, myId, lastId }, ownerVersions.Select(p => p.GetProperty("ownerPersonId").GetString()));
        Assert.All(ownerVersions, row => Assert.False(row.TryGetProperty("personId", out _)));
        var rows=result.GetProperty("paymentMethods").EnumerateArray().ToArray();
        Assert.Equal(new[]{firstId,myId,lastId,lastId},rows.Select(p=>p.GetProperty("ownerPersonId").GetString()));
        Assert.Equal(new[]{"先","後"},rows.Where(p=>p.GetProperty("ownerPersonId").GetString()==lastId).Select(p=>p.GetProperty("name").GetString()));
        Assert.Equal(new[] { 0, 1 }, rows.Where(p => p.GetProperty("ownerPersonId").GetString() == lastId).Select(f.StoredOrder));
        Assert.Equal(before,f.Snapshot());
    }
    [Theory]
    [InlineData("Viewer",false,403)] [InlineData("Editor",false,403)] [InlineData("Editor",true,201)] [InlineData("Admin",false,201)]
    public async Task WriterPermissions(string role,bool own,int expected)
    {
        await using var f=await Fixture.Create(); f.Role(role,own);
        await f.Call("POST",new {requestId=Guid.NewGuid(),ownerPersonId=f.Owner,name="カード"},expected);
    }
    [Fact]
    public async Task CreateChecksJsonShapeBeforeOwnerPermissionAndHeaderAfterPermission()
    {
        await using var f = await Fixture.Create();
        f.Role("Editor", true);
        var before = f.Snapshot();
        foreach (var (input, status) in new (object Input, int Status)[]
        {
            (new { ownerPersonId = f.Other, name = 1 }, 400),
            (new { ownerPersonId = f.Other, name = "カード", validFrom = "2026-02-30" }, 400),
            (new { ownerPersonId = f.Other, name = "カード" }, 403)
        })
        {
            using var response = await f.Client.PostAsJsonAsync(f.Root, input);
            Assert.Equal(status, (int)response.StatusCode);
            if (status == 403) await ForbiddenAssertions.AssertResponseAsync(response);
            Assert.Equal(before, f.Snapshot());
        }
    }

    [Theory]
    [InlineData("PATCH")] [InlineData("DELETE")]
    public async Task EditorCannotChangeOtherOwners(string method)
    {
        await using var f=await Fixture.Create(); var row=await f.Payment(); f.Role("Editor",false); var before=f.Snapshot();
        var stale = Guid.NewGuid();
        object input = method == "PATCH" ? new { revision = stale, name = "変更" } : new { revision = stale };
        var denied = await f.Call(method, input, 403, Path(row));
        ForbiddenAssertions.AssertBody(denied);
        var missing = await f.Call(method, input, 404, "/" + Guid.NewGuid().ToString("N"));
        NotFoundAssertions.AssertBody(missing);
        Assert.Equal(before,f.Snapshot());
    }
    [Theory]
    [InlineData("empty")] [InlineData("long")] [InlineData("emoji")] [InlineData("date")] [InlineData("period")] [InlineData("missingOwner")] [InlineData("unknown")]
    public async Task InvalidCreateDoesNotWrite(string kind)
    {
        await using var f=await Fixture.Create(); var before=f.Snapshot();
        object input=kind switch {
            "empty"=>new {requestId=Guid.NewGuid(),ownerPersonId=f.Owner,name="　 "},
            "long"=>new {requestId=Guid.NewGuid(),ownerPersonId=f.Owner,name=new string('あ',101)},
            "emoji"=>new {requestId=Guid.NewGuid(),ownerPersonId=f.Owner,name=string.Concat(Enumerable.Repeat("😀",51))},
            "date"=>new {requestId=Guid.NewGuid(),ownerPersonId=f.Owner,name="カード",validFrom="2026-02-30"},
            "period"=>new {requestId=Guid.NewGuid(),ownerPersonId=f.Owner,name="カード",validFrom="2026-10-01",validTo="2026-09-30"},
            "missingOwner"=>new {requestId=Guid.NewGuid(),name="カード"},
            _=>new {requestId=Guid.NewGuid(),ownerPersonId=f.Owner,name="カード",displayOrder=1}};
        await f.Call("POST",input,400);Assert.Equal(before,f.Snapshot());
    }
    [Fact]
    public async Task NamesAreExactWithinOwnerAndForeignOwnerIsRejected()
    {
        await using var f=await Fixture.Create();
        foreach(var name in new[]{"A","a",new string('あ',100),string.Concat(Enumerable.Repeat("😀",50))}) await f.Payment(name);
        var before = f.Snapshot();
        var duplicate=await f.Call("POST",new {requestId=Guid.NewGuid(),ownerPersonId=f.Owner,name=" A "},409);
        MasterConflictAssertions.AssertBody(duplicate, "duplicate_name");
        Assert.Equal(before, f.Snapshot());
        await f.Call("POST",new {requestId=Guid.NewGuid(),ownerPersonId=f.Other,name="A"},201);
        var otherLedger=(await Send(f.Client,"POST","/ledgers",new {requestId=Guid.NewGuid(),name="別"},201)).GetProperty("ledgerId").GetString();
        var outsider=(await Send(f.Client,"POST",$"/ledgers/{otherLedger}/people",new {requestId=Guid.NewGuid(),name="他人"},201)).GetProperty("people")[0].GetProperty("personId").GetString();
        await f.Call("POST",new {requestId=Guid.NewGuid(),ownerPersonId=outsider,name="不可"},400);
    }
    [Fact]
    public async Task RevisionOnlyPatchKeepsAllDataAndEnforcesVersionAndAccess()
    {
        await using var f = await Fixture.Create();
        var row = await f.Payment();
        var input = new { revision = Revision(row) };
        var before = f.Snapshot();

        var unchanged = await f.Call("PATCH", input, suffix: Path(row));
        Assert.Equal(Revision(row), Revision(unchanged.GetProperty("paymentMethods")[0]));
        Assert.Equal(before, f.Snapshot());

        await f.Call("PATCH", new { revision = Guid.NewGuid() }, 409, Path(row));
        await f.Call("PATCH", input, 404, "/" + Guid.NewGuid().ToString("N"));
        Assert.Equal(before, f.Snapshot());

        f.Role("Viewer", true);
        var unauthorized = f.Snapshot();
        await f.Call("PATCH", input, 403, Path(row));
        Assert.Equal(unauthorized, f.Snapshot());
    }

    [Theory]
    [InlineData("ownerPersonId")] [InlineData("displayOrder")] [InlineData("name")] [InlineData("date")]
    public async Task PatchRejectsInvalidFields(string kind)
    {
        await using var f=await Fixture.Create();var row=await f.Payment();var before=f.Snapshot();
        object input=kind switch {"ownerPersonId"=>new {revision=Revision(row),ownerPersonId=f.Other},"displayOrder"=>new {revision=Revision(row),displayOrder=3},
        "name"=>new {revision=Revision(row),name=(string?)null},_=>new {revision=Revision(row),validTo="2026/01/01"}};
        await f.Call("PATCH",input,400,Path(row));Assert.Equal(before,f.Snapshot());
    }
    [Fact]
    public async Task EditingCannotTransferOwnershipAndNormalEditsKeepOwner()
    {
        await using var fixture = await Fixture.Create();
        var row = await fixture.Payment();
        var snapshot = fixture.Snapshot();
        var rejected = await fixture.Call("PATCH",
            new { revision = Revision(row), ownerPersonId = fixture.Other, name = "変更" }, 400, Path(row));
        InvalidInputAssertions.ReadField(rejected);
        Assert.Equal(snapshot, fixture.Snapshot());

        var updated = await fixture.Call("PATCH",
            new { revision = Revision(row), name = "変更" }, suffix: Path(row));
        var payment = updated.GetProperty("paymentMethods")[0];
        Assert.Equal(fixture.Owner, payment.GetProperty("ownerPersonId").GetString());
        Assert.Equal("変更", payment.GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("PATCH")] [InlineData("DELETE")]
    public async Task CompetingChangesOnlyOneOldRevisionSucceeds(string method)
    {
        await using var f=await Fixture.Create();var row=await f.Payment();var route=f.Root+Path(row);
        var requests=Enumerable.Range(0,2).Select(i=>f.Client.SendAsync(BusinessRequest.Create(method, route, method == "PATCH" ? new { revision = Revision(row), name = "変更" + i } : (object)new { revision = Revision(row) }))).ToArray();
        var results=await Task.WhenAll(requests);
        Assert.Single(results,r=>r.StatusCode==HttpStatusCode.OK); Assert.Single(results,r=>r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound);
        foreach(var r in results)r.Dispose();
    }
    [Fact]
    public async Task ConcurrentReplayCreatesOneAndDifferentPayloadConflicts()
    {
        await using var f=await Fixture.Create();var input=new {requestId=Guid.NewGuid(),ownerPersonId=f.Owner,name="カード"};
        var results=await Task.WhenAll(f.Client.PostBusinessAsync(f.Root,input),f.Client.PostBusinessAsync(f.Root,input));
        Assert.Single(results,r=>r.StatusCode==HttpStatusCode.Created);Assert.Single(results,r=>r.StatusCode==HttpStatusCode.OK);
        foreach(var r in results)r.Dispose();
        Assert.Equal(1L,f.App.Database.Scalar("SELECT COUNT(*) FROM ledger_payment_methods"));
        await f.Call("POST",new {input.requestId,input.ownerPersonId,name="別"},422);
    }
    [Fact]
    public async Task ConcurrentSameNameCreatesOneAndReturnsStandardConflict()
    {
        await using var f = await Fixture.Create();
        var results = await Task.WhenAll(
            f.Client.PostBusinessAsync(f.Root, new { requestId = Guid.NewGuid(), ownerPersonId = f.Owner, name = "カード" }),
            f.Client.PostBusinessAsync(f.Root, new { requestId = Guid.NewGuid(), ownerPersonId = f.Owner, name = "カード" }));
        try
        {
            Assert.Single(results, response => response.StatusCode == HttpStatusCode.Created);
            var duplicate = Assert.Single(results, response => response.StatusCode == HttpStatusCode.Conflict);
            await MasterConflictAssertions.AssertResponseAsync(duplicate, "duplicate_name");
            Assert.Equal(1L, f.App.Database.Scalar("SELECT COUNT(*) FROM ledger_payment_methods"));
            Assert.Equal(1L, f.App.Database.Scalar("SELECT COUNT(*) FROM operation_requests WHERE operation_type='payment_method.create'"));
        }
        finally
        {
            foreach (var response in results) response.Dispose();
        }
    }

    [Theory]
    [InlineData("insert")] [InlineData("record")] [InlineData("permission")] [InlineData("orderVersion")]
    public async Task CreationFailureRollsBackOrderPaymentAndReplayRecord(string failure)
    {
        await using var f=await Fixture.Create();
        var sql=failure switch {
        "insert"=>"CREATE TRIGGER fail BEFORE INSERT ON ledger_payment_methods BEGIN SELECT RAISE(ABORT,'synthetic'); END",
        "record"=>"CREATE TRIGGER fail BEFORE INSERT ON operation_requests BEGIN SELECT RAISE(ABORT,'synthetic'); END",
        "permission"=>"CREATE TRIGGER fail AFTER INSERT ON ledger_payment_methods BEGIN UPDATE ledger_members SET role='Viewer'; END",
        _=>"CREATE TRIGGER fail BEFORE UPDATE OF payment_order_revision ON ledger_people BEGIN SELECT RAISE(IGNORE); END"};
        f.App.Database.Execute(sql);var before=f.Snapshot();
        await f.Call("POST",new {requestId=Guid.NewGuid(),ownerPersonId=f.Owner,name="カード"},failure == "permission" ? 403 : 503);
        Assert.Equal(before,f.Snapshot());
    }
    [Theory]
    [InlineData("PATCH")] [InlineData("DELETE")]
    public async Task ConditionalRowWriteFailureDoesNotApplyChanges(string method)
    {
        await using var f=await Fixture.Create();var row=await f.Payment();
        f.App.Database.Execute($"CREATE TRIGGER fail BEFORE {(method=="PATCH"?"UPDATE":"DELETE")} ON ledger_payment_methods BEGIN SELECT RAISE(IGNORE); END");var before=f.Snapshot();
        await f.Call(method,method=="PATCH"?new {revision=Revision(row),name="変更"}:(object)new {revision=Revision(row)},409,Path(row));Assert.Equal(before,f.Snapshot());
    }
    [Fact]
    public async Task RestrictReferenceBlocksDeleteAndOrderVersionRemainsUnchanged()
    {
        await using var f=await Fixture.Create();var row=await f.Payment();var id=row.GetProperty("paymentMethodId").GetString();
        // テスト専用の参照表で将来の業務FKを再現。本番モデルには業務表を追加しない。
        f.App.Database.Execute($"CREATE TABLE test_payment_reference(ledger_id TEXT NOT NULL,payment_method_id TEXT NOT NULL,FOREIGN KEY(ledger_id,payment_method_id) REFERENCES ledger_payment_methods(ledger_id,id) ON DELETE RESTRICT); INSERT INTO test_payment_reference VALUES('{DbUuid(f.Ledger)}','{DbUuid(id)}')");
        var before=f.Snapshot();var result=await f.Call("DELETE",new {revision=Revision(row)},409,Path(row));
        MasterConflictAssertions.AssertBody(result, "referenced");Assert.Equal(before,f.Snapshot());
    }
    [Theory]
    [InlineData("PATCH","owner")] [InlineData("DELETE","owner")]
    [InlineData("PATCH","role")] [InlineData("DELETE","role")]
    [InlineData("PATCH","session")] [InlineData("DELETE","session")]
    public async Task FinalAuthorizationRecheckRollsBackChanges(string method,string change)
    {
        await using var f=await Fixture.Create();var row=await f.Payment();f.Role("Editor",true);
        var mutation=change switch {"owner"=>$"UPDATE ledger_members SET person_id='{DbUuid(f.Other)}'", "role"=>"UPDATE ledger_members SET role='Viewer'",_=>"UPDATE auth_sessions SET revoked_at_utc=created_at_utc"};
        f.App.Database.Execute($"CREATE TRIGGER change_actor AFTER {(method=="PATCH"?"UPDATE":"DELETE")} ON ledger_payment_methods BEGIN {mutation}; END");var before=f.Snapshot();
        await f.Call(method,method=="PATCH"?new {revision=Revision(row),name="未保存"}:(object)new {revision=Revision(row)},change=="session"?401:403,Path(row));
        Assert.Equal(before,f.Snapshot());
    }
    [Theory]
    [InlineData("POST")]
    [InlineData("DELETE")]
    public async Task OrderVersionWriteFailureLeavesCompositionAndReplayUnchanged(string method)
    {
        await using var f = await Fixture.Create();
        var row = await f.Payment();
        f.App.Database.Execute("CREATE TRIGGER stop_order BEFORE UPDATE OF payment_order_revision ON ledger_people BEGIN SELECT RAISE(IGNORE); END");
        var before = f.Snapshot();
        var request = new { requestId = Guid.NewGuid(), ownerPersonId = f.Owner, name = "電子マネー" };
        var result = method == "POST"
            ? await f.Call(method, request, 503)
            : await f.Call(method, new { revision = Revision(row) }, 503, Path(row));
        StoreProblemAssertions.AssertBody(result);
        Assert.Equal(before, f.Snapshot());
        if (method == "POST")
        {
            f.App.Database.Execute("DROP TRIGGER stop_order");
            await f.Call("POST", request, 201);
        }
    }
    [Fact]
    public async Task DuplicatePatchDoesNotChangeRowOrOrderAndAppendKeepsGaps()
    {
        await using var f=await Fixture.Create();var first=await f.Payment();var second=await f.Payment("カード");var before=f.Snapshot();
        var duplicate=await f.Call("PATCH",new {revision=Revision(second),name=" 現金 "},409,Path(second));
        MasterConflictAssertions.AssertBody(duplicate, "duplicate_name");Assert.Equal(before,f.Snapshot());
        await f.Call("DELETE", new { revision = Revision(first) }, suffix: Path(first));
        var next = await f.Payment("新規");
        Assert.Equal(2, f.StoredOrder(next));
    }
    [Theory]
    [InlineData("Viewer")] [InlineData("Editor")]
    public async Task ReadsIncludeAllOwnersEvenWithoutOwnPerson(string role)
    {
        await using var f=await Fixture.Create();await f.Payment();f.Role(role,false);
        var result=await f.Call("GET");Assert.Equal(role,result.GetProperty("currentRole").GetString());Assert.Equal(JsonValueKind.Null,result.GetProperty("myPersonId").ValueKind);
        Assert.Equal(2,result.GetProperty("ownerOrderRevisions").GetArrayLength());Assert.Single(result.GetProperty("paymentMethods").EnumerateArray());
    }
    [Theory]
    [InlineData("anonymous",401)] [InlineData("csrf",400)] [InlineData("origin",403)] [InlineData("notMember",404)]
    public async Task AuthenticationAndBoundaryRejectWithoutWrites(string kind,int status)
    {
        await using var f=await Fixture.Create();
        using var anonymous=f.App.Client();var client=kind=="anonymous"?anonymous:f.Client;
        if(kind=="csrf")client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        if (kind == "origin") client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
        if(kind=="notMember")f.App.Database.Execute("DELETE FROM ledger_members");var before=f.Snapshot();
        using var response=await client.PostBusinessAsync(f.Root,new {requestId=Guid.NewGuid(),ownerPersonId=f.Owner,name="不可"});
        Assert.Equal((HttpStatusCode)status,response.StatusCode);Assert.Equal(before,f.Snapshot());
    }
    private static string Revision(JsonElement row)=>row.GetProperty("revision").GetString()!;
    private static string Path(JsonElement row)=>"/"+row.GetProperty("paymentMethodId").GetString();
    private static async Task<JsonElement> Send(HttpClient client,string method,string path,object? input=null,int status=200)
    {
        using var request = BusinessRequest.Create(method, path, input);
        using var response=await client.SendAsync(request);Assert.Equal((HttpStatusCode)status,response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        MasterOrderAssertions.AssertWireContract(path, response.IsSuccessStatusCode, result);
        MasterConflictAssertions.AssertMediaIfMasterConflict(response, result);
        if (status == 404) NotFoundAssertions.AssertResponse(response, result);
        if (status == 403) ForbiddenAssertions.AssertResponse(response, result);
        return result;
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public LoginTestApp App=null!;public HttpClient Client=null!;public string Ledger="",Owner="",Other="";
        public string Root=>$"/ledgers/{Ledger}/payment-methods";
        public static async Task<Fixture> Create()
        {
            var f=new Fixture{App=await LoginTestApp.CreateAsync()};f.Client=f.App.Client();await f.App.LoginAsync(f.Client);await LoginTestApp.CsrfAsync(f.Client);
            f.Ledger=(await Send(f.Client,"POST","/ledgers",new {requestId=Guid.NewGuid(),name="家計簿"},201)).GetProperty("ledgerId").GetString()!;
            f.Owner=(await Send(f.Client,"POST",$"/ledgers/{f.Ledger}/people",new {requestId=Guid.NewGuid(),name="父"},201)).GetProperty("people")[0].GetProperty("personId").GetString()!;
            f.Other=(await Send(f.Client,"POST",$"/ledgers/{f.Ledger}/people",new {requestId=Guid.NewGuid(),name="母"},201)).GetProperty("people")[1].GetProperty("personId").GetString()!;
            return f;
        }
        public Task<JsonElement> Call(string method,object? input=null,int status=200,string suffix="")=>Send(Client,method,Root+suffix,input,status);
        public async Task<JsonElement> Payment(string name = "現金", string? owner = null)
        {
            var ownerPersonId = owner ?? Owner;
            var result = await Call("POST", new { requestId = Guid.NewGuid(), ownerPersonId, name }, 201);
            return result.GetProperty("paymentMethods").EnumerateArray().Single(row =>
                row.GetProperty("ownerPersonId").GetString() == ownerPersonId && row.GetProperty("name").GetString() == name);
        }
        public int StoredOrder(JsonElement row) => checked((int)Assert.IsType<long>(
            App.Database.Scalar($"SELECT display_order FROM ledger_payment_methods WHERE ledger_id='{DbUuid(Ledger)}' AND id='{DbUuid(PaymentId(row))}'")));
        public string OwnerVersion(string? owner=null)=>Guid.Parse((string)App.Database.Scalar($"SELECT payment_order_revision FROM ledger_people WHERE id='{DbUuid(owner??Owner)}'")!).ToString("D");
        public string Snapshot()=>App.Database.Snapshot(App.Database.Tables());
        public void Role(string role,bool own)=>App.Database.Execute($"UPDATE ledger_members SET role='{role}',person_id={(own?$"'{DbUuid(Owner)}'":"NULL")} WHERE ledger_id='{DbUuid(Ledger)}' AND auth_user_id='{App.UserId}'");
        public async ValueTask DisposeAsync(){Client.Dispose();await App.DisposeAsync();}
    }
}
