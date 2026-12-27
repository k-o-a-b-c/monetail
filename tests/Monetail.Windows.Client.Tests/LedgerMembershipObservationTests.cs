using System.Net;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class LedgerClientTests
{
    public static TheoryData<string, bool> MembershipSnapshots()
    {
        var cases = new TheoryData<string, bool>();
        foreach (var operation in new[] { "get", "order", "rename-other", "create-201", "create-replay" })
        {
            cases.Add(operation, false);
            cases.Add(operation, true);
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(MembershipSnapshots))]
    public async Task AllValidatedMembershipSnapshotsUpdateOnlyTheOpenedLedgerBeforeTheyReturn(string operation, bool removed)
    {
        var opened = First with { Role = LedgerRole.Admin };
        var downgraded = opened with { Role = LedgerRole.Editor, MyPersonId = Guid.NewGuid() };
        var other = Second with { Role = LedgerRole.Admin, Name = "別の家計簿" };
        var latest = new LedgerList(removed ? [other] : [other, downgraded], OrderRevision);
        var denied = new PeoplePermissions(null, null);
        using var f = new Fixture(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/open"))
                return Json(opened);
            if (request.RequestUri.AbsolutePath.EndsWith("/people"))
                return Json(new PeopleInfo([], null, LedgerRole.Admin, Guid.NewGuid()));
            var response = Json(latest);
            if (operation == "create-201")
            {
                response.StatusCode = HttpStatusCode.Created;
                response.Headers.Location = new($"/ledgers/{other.LedgerId:D}", UriKind.Relative);
            }
            return response;
        });
        await f.Api.OpenLedgerAsync(opened.LedgerId);
        var people = await f.Api.GetPeopleAsync(opened.LedgerId);
        Assert.NotNull(f.Api.AdminAccessVersion(opened.LedgerId));
        var received = operation switch
        {
            "order" => await f.Api.SaveLedgerOrderAsync(Guid.NewGuid(), latest.Ledgers.Select(row => row.LedgerId).ToArray()),
            "rename-other" => await f.Api.RenameLedgerAsync(other with { Name = "元の名前", Revision = Guid.NewGuid() }, other.Name),
            "get" => await f.Api.ListLedgersAsync(),
            _ => await f.Api.CreateLedgerAsync(new(other.Name), replay: operation == "create-replay")
        };

        Assert.Equal(latest.Ledgers, received.Ledgers);
        Assert.Equal(removed ? denied : new(downgraded.Role, downgraded.MyPersonId), f.Api.LedgerPermissions(opened.LedgerId));
        Assert.Null(f.Api.AdminAccessVersion(opened.LedgerId));
        Assert.Null(f.Api.LedgerPermissions(other.LedgerId));
        if (removed)
            Assert.Null(f.Api.CachedPeople(opened.LedgerId));
        else
            Assert.Same(people, f.Api.CachedPeople(opened.LedgerId));
        Assert.Equal(3, f.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrderConflictLeavesMembershipUntouchedUntilTheExplicitListRead(bool removed)
    {
        var opened = First with { Role = LedgerRole.Admin };
        var downgraded = opened with { Role = LedgerRole.Editor, MyPersonId = Guid.NewGuid() };
        var latest = new LedgerList(removed ? [Second] : [Second, downgraded], OrderRevision);
        using var fixture = new Fixture(request => request.RequestUri!.AbsolutePath switch
        {
            "/ledgers/order" => RecordRevisionResponse.Create(),
            "/ledgers" => Json(latest),
            _ => Json(opened)
        });
        await fixture.Api.OpenLedgerAsync(opened.LedgerId);
        var adminAccess = fixture.Api.AdminAccessVersion(opened.LedgerId);
        Assert.NotNull(adminAccess);

        await Assert.ThrowsAsync<LedgerRevisionConflictException>(() =>
            fixture.Api.SaveLedgerOrderAsync(Guid.NewGuid(), [opened.LedgerId]));

        Assert.Equal(new PeoplePermissions(opened.Role, opened.MyPersonId), fixture.Api.LedgerPermissions(opened.LedgerId));
        Assert.Equal(adminAccess, fixture.Api.AdminAccessVersion(opened.LedgerId));
        Assert.Equal(2, fixture.Requests.Count);

        var fresh = await fixture.Api.ListLedgersAsync();

        Assert.Equal(latest.Ledgers, fresh.Ledgers);
        Assert.Equal(removed ? new PeoplePermissions(null, null) : new(downgraded.Role, downgraded.MyPersonId),
            fixture.Api.LedgerPermissions(opened.LedgerId));
        Assert.Null(fixture.Api.AdminAccessVersion(opened.LedgerId));
        Assert.Equal((HttpMethod.Get, "/ledgers"), fixture.Requests[^1]);
        Assert.Equal(3, fixture.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedMembershipReadsDoNotChangeOpenedLedgerOrRetryTheRequest(bool problem)
    {
        var opened = First with { Role = LedgerRole.Admin };
        var downgraded = opened with { Role = LedgerRole.Viewer };
        var reads = 0;
        using var fixture = new Fixture(request => request.RequestUri!.AbsolutePath switch
        {
            var path when path.EndsWith("/open", StringComparison.Ordinal) => Json(opened),
            var path when path.EndsWith("/people", StringComparison.Ordinal) =>
                Json(new PeopleInfo([], null, LedgerRole.Admin, Guid.NewGuid())),
            "/ledgers" => ++reads switch
            {
                1 when problem => new(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("""{"type":"about:blank","status":500,"title":"Internal Server Error"}""",
                        System.Text.Encoding.UTF8, "application/problem+json")
                },
                1 => new(HttpStatusCode.InternalServerError),
                2 => StoreProblemResponse.Create(),
                _ => Json(new LedgerList([downgraded], OrderRevision))
            },
            _ => throw new InvalidOperationException("予期しない要求")
        });
        await fixture.Api.OpenLedgerAsync(opened.LedgerId);
        var people = await fixture.Api.GetPeopleAsync(opened.LedgerId);
        var adminVersion = fixture.Api.AdminAccessVersion(opened.LedgerId);
        Assert.NotNull(adminVersion);
        var session = fixture.Store.Current;

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var error = await Record.ExceptionAsync(() => fixture.Api.ListLedgersAsync());
            if (attempt == 1)
                Assert.IsType<ApiConnectionException>(error);
            else
                Assert.Equal(HttpStatusCode.ServiceUnavailable, Assert.IsType<LedgerRequestException>(error).StatusCode);
            Assert.Equal(attempt, reads);
            Assert.Same(session, fixture.Store.Current);
            Assert.Same(people, fixture.Api.CachedPeople(opened.LedgerId));
            Assert.Equal(adminVersion, fixture.Api.AdminAccessVersion(opened.LedgerId));
            Assert.Equal(opened.Role, fixture.Api.LedgerPermissions(opened.LedgerId)?.CurrentRole);
        }

        var latest = await fixture.Api.ListLedgersAsync();
        Assert.Equal(downgraded, Assert.Single(latest.Ledgers));
        Assert.Null(fixture.Api.AdminAccessVersion(opened.LedgerId));
        Assert.Equal(3, reads);
        Assert.Equal(5, fixture.Requests.Count);
    }

    [Theory]
    [InlineData("row-revision")]
    [InlineData("unchanged-revision")]
    [InlineData("order-sequence")]
    [InlineData("legacy-order-conflict")]
    [InlineData("creation-location")]
    public async Task UnverifiedListCannotClearPermissionsEvenWhenOpenedIdIsMissing(string defect)
    {
        var opened = First with { Role = LedgerRole.Admin };
        var other = Second with { Role = LedgerRole.Admin };
        var latest = new LedgerList([other], OrderRevision);
        using var f = new Fixture(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/open"))
                return Json(opened);
            if (defect == "legacy-order-conflict")
                return RecordRevisionResponse.Create(variant: "latest");
            var response = Json(latest);
            if (defect == "creation-location")
            {
                response.StatusCode = HttpStatusCode.Created;
                response.Headers.Location = new($"/ledgers/{Guid.NewGuid():D}", UriKind.Relative);
            }
            return response;
        });
        await f.Api.OpenLedgerAsync(opened.LedgerId);
        var initial = f.Api.AdminAccessVersion(opened.LedgerId);
        Assert.NotNull(initial);

        await Assert.ThrowsAsync<ApiConnectionException>(() => defect switch
        {
            "row-revision" => f.Api.RenameLedgerAsync(other with { Name = "旧名" }, other.Name),
            "unchanged-revision" => f.Api.RenameLedgerAsync(other with { Revision = Guid.NewGuid() }, other.Name),
            "creation-location" => f.Api.CreateLedgerAsync(new(other.Name)),
            _ => f.Api.SaveLedgerOrderAsync(OrderRevision, [opened.LedgerId])
        });

        Assert.Equal(initial, f.Api.AdminAccessVersion(opened.LedgerId));
        Assert.Null(f.Api.LedgerPermissions(other.LedgerId));
        Assert.Equal(2, f.Requests.Count);
    }

    [Theory]
    [InlineData(403, true)]
    [InlineData(403, false)]
    [InlineData(404, true)]
    [InlineData(404, false)]
    public async Task RenameDenialBlocksOnlyTheActiveTargetUntilAConfirmedPermissionRead(int status, bool same)
    {
        var opened = First with { Role = LedgerRole.Admin };
        var target = same ? opened : Second with { Role = LedgerRole.Admin };
        var recovered = false;
        using var f = new Fixture(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/open"))
                return Json(opened);
            if (request.Method == HttpMethod.Patch)
                return status == 403 ? ForbiddenProblemResponse.Create() : IndividualFailure(HttpStatusCode.NotFound);
            return recovered ? Json(target) : InvalidNotFound("wrongStatus");
        });
        await f.Api.OpenLedgerAsync(opened.LedgerId);
        var initial = f.Api.AdminAccessVersion(opened.LedgerId);
        Assert.NotNull(initial);

        var error = await Assert.ThrowsAsync<LedgerRequestException>(() => f.Api.RenameLedgerAsync(target, "新名"));
        Assert.Equal(status, (int)error.StatusCode);
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ReadLedgerManagementTargetAsync(target.LedgerId, opened.LedgerId));
        if (same)
        {
            Assert.Null(f.Api.LedgerPermissions(opened.LedgerId));
            Assert.Null(f.Api.AdminAccessVersion(opened.LedgerId));
        }
        else
            Assert.Equal(initial, f.Api.AdminAccessVersion(opened.LedgerId));

        recovered = true;
        Assert.Equal(target, await f.Api.ReadLedgerManagementTargetAsync(target.LedgerId, opened.LedgerId));
        Assert.NotNull(f.Api.AdminAccessVersion(opened.LedgerId));
        Assert.Equal(same, initial != f.Api.AdminAccessVersion(opened.LedgerId));
        Assert.Equal(4, f.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PermissionRetryRequiresAnEntireValidIndividualGetBeforeRestoringAdmin(bool badExtension)
    {
        var opened = First with { Role = LedgerRole.Admin };
        using var f = new Fixture(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/open"))
                return Json(opened);
            if (request.Method == HttpMethod.Patch)
                return ForbiddenProblemResponse.Create();
            var json = System.Text.Json.JsonSerializer.Serialize(opened, BusinessResponseJson.Options);
            var content = badExtension
                ? new StringContent(json[..^1] + ",\"extra\":\"\\uD800\"}", System.Text.Encoding.UTF8, "application/json")
                : new StringContent(json, System.Text.Encoding.UTF8, "text/html");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        await f.Api.OpenLedgerAsync(opened.LedgerId);
        await Assert.ThrowsAsync<LedgerRequestException>(() => f.Api.RenameLedgerAsync(opened, "新名"));

        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.GetLedgerAsync(opened.LedgerId));
        Assert.Null(f.Api.LedgerPermissions(opened.LedgerId));
        Assert.Null(f.Api.AdminAccessVersion(opened.LedgerId));
        Assert.Equal(3, f.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateIndividualReadOrOpenCannotActivateAnIdAfterANewerMembershipSnapshot(bool open)
    {
        var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var f = new Fixture(_ => reply.Task);
        var stale = First with { Role = LedgerRole.Admin };
        var pending = open ? f.Api.OpenLedgerAsync(stale.LedgerId) : f.Api.GetLedgerAsync(stale.LedgerId);
        Assert.Single(f.Requests);
        var cache = f.Api.Masters;
        var newer = cache.CaptureMembershipList(out var opened);
        cache.ApplyMembershipList(newer, opened, new LedgerList([], OrderRevision), default);
        reply.SetResult(Json(stale));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Null(f.Api.LedgerPermissions(stale.LedgerId));
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("session", false)]
    [InlineData("session", true)]
    [InlineData("close", false)]
    [InlineData("close", true)]
    [InlineData("new-permissions", false)]
    [InlineData("new-permissions", true)]
    public async Task LateMembershipSnapshotCannotUndoASubsequentChange(string change, bool conflict)
    {
        var opened = First with { Role = LedgerRole.Admin };
        var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath.EndsWith("/open") ? Task.FromResult(Json(opened)) : reply.Task);
        await f.Api.OpenLedgerAsync(opened.LedgerId);
        var pending = conflict ? f.Api.SaveLedgerOrderAsync(Guid.NewGuid(), [opened.LedgerId]) : f.Api.ListLedgersAsync();
        Assert.Equal(2, f.Requests.Count);
        if (change == "session")
            f.Api.Dispose();
        else if (change == "close")
            f.Api.ClearLedgerMasters();
        else
            f.Api.Masters.ConfirmPermissions(f.Api.Masters.Capture(), opened.LedgerId, new(LedgerRole.Viewer, null), default);
        var stale = new LedgerList([opened], OrderRevision);
        reply.SetResult(conflict ? RecordRevisionResponse.Create() : Json(stale));

        if (change == "session")
            await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => pending);
        else
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Null(f.Api.AdminAccessVersion(opened.LedgerId));
    }
}
