using Xunit;

namespace Monetail.Api.Tests;

public sealed partial class PaymentMethodApiTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValuationUsesNormalizedCreateValueAndLatestRowOnReplay(bool enabled)
    {
        await using var f = await Fixture.Create();
        var requestId = Guid.NewGuid();
        var omitted = new { requestId, ownerPersonId = f.Owner, name = "口座" };
        var explicitValue = new { omitted.requestId, omitted.ownerPersonId, omitted.name, hasValuation = enabled };
        var created = await f.Call("POST", enabled ? (object)explicitValue : omitted, 201);
        var row = created.GetProperty("paymentMethods")[0];
        Assert.Equal(enabled, row.GetProperty("hasValuation").GetBoolean());
        var order = f.OwnerVersion();
        var path = Path(row);

        // 省略および同値PATCHは行版も順序版も変更しない。
        var before = f.Snapshot();
        await f.Call("PATCH", new { revision = Revision(row) }, suffix: path);
        await f.Call("PATCH", new { revision = Revision(row), hasValuation = enabled }, suffix: path);
        Assert.Equal(before, f.Snapshot());

        // 評価額記録のない支払方法は両方向へ切り替えられる。
        var updated = await f.Call("PATCH", new { revision = Revision(row), hasValuation = !enabled }, suffix: path);
        var changed = updated.GetProperty("paymentMethods")[0];
        Assert.Equal(!enabled, changed.GetProperty("hasValuation").GetBoolean());
        Assert.NotEqual(Revision(row), Revision(changed));
        Assert.Equal(order, f.OwnerVersion());

        before = f.Snapshot();
        var stale = await f.Call("PATCH", new { revision = Revision(row), hasValuation = enabled }, 409, path);
        RecordRevisionAssertions.Check(stale);
        var replay = await f.Call("POST", explicitValue);
        Assert.Equal(updated.GetRawText(), replay.GetRawText());
        var conflict = await f.Call("POST", new { omitted.requestId, omitted.ownerPersonId, omitted.name, hasValuation = !enabled }, 422);
        Assert.Equal(BusinessRequest.ConflictType, conflict.GetProperty("type").GetString());
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    [InlineData(1)]
    public async Task InvalidValuationTypePrecedesOwnerCheckButNotWriterCheck(object? invalid)
    {
        await using var f = await Fixture.Create();
        var row = await f.Payment(owner: f.Other);
        var create = new { requestId = Guid.NewGuid(), ownerPersonId = f.Other, name = "別口座", hasValuation = invalid };
        var patch = new { revision = Revision(row), hasValuation = invalid };
        f.Role("Editor", true);
        var before = f.Snapshot();
        Assert.Equal("hasValuation", InvalidInputAssertions.ReadField(await f.Call("POST", create, 400)));
        Assert.Equal("hasValuation", InvalidInputAssertions.ReadField(await f.Call("PATCH", patch, 400, Path(row))));
        await f.Call("PATCH", new { revision = Revision(row), hasValuation = true }, 403, Path(row));
        Assert.Equal(before, f.Snapshot());

        f.Role("Viewer", true);
        before = f.Snapshot();
        await f.Call("POST", create, 403);
        await f.Call("PATCH", patch, 403, Path(row));
        Assert.Equal(before, f.Snapshot());
    }
}
