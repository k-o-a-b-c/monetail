using System.Net;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class LedgerClientTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteSendsOnlySelectedIdAndRowRevisionAndAdoptsRemainingMembership(bool current)
    {
        var opened = First with { Role = LedgerRole.Admin };
        var target = current ? opened : Second with { Role = LedgerRole.Admin };
        LedgerInfo[] remaining = current ? [] : [opened with { Role = LedgerRole.Viewer }];
        using var f = new Fixture(request =>
        {
            Assert.Equal($"?revision={target.Revision:D}", request.RequestUri!.Query);
            Assert.Null(request.Content);
            Assert.False(request.Headers.Contains("Idempotency-Key"));
            Assert.Equal("zstd, identity", request.Headers.AcceptEncoding.ToString());
            return Json(new LedgerList(remaining, OrderRevision));
        });
        f.Api.Masters.Activate(f.Api.Masters.Capture(), opened, default);

        var result = await f.Api.DeleteLedgerAsync(target);

        Assert.Equal((HttpMethod.Delete, $"/ledgers/{target.LedgerId:D}"), Assert.Single(f.Requests));
        Assert.Equal(remaining, result.Ledgers);
        Assert.Equal(OrderRevision, result.OrderRevision);
        Assert.Equal(current ? new PeoplePermissions(null, null) : new(LedgerRole.Viewer, opened.MyPersonId),
            f.Api.LedgerPermissions(opened.LedgerId));
    }

    [Theory]
    [InlineData("still-present")]
    [InlineData("duplicate")]
    [InlineData("media")]
    [InlineData("status")]
    [InlineData("old-latest")]
    [InlineData("wrong-code")]
    [InlineData("invalid-unicode")]
    [InlineData("reference-field")]
    [InlineData("500")]
    public async Task AbnormalDeleteDoesNotDeclareSuccessOrRemovePermissions(string defect)
    {
        var opened = First with { Role = LedgerRole.Admin };
        using var f = new Fixture(_ => defect switch
        {
            "still-present" => Json(new LedgerList([opened], OrderRevision)),
            "duplicate" => Json(new LedgerList([Second, Second], OrderRevision)),
            "media" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") },
            "status" => new HttpResponseMessage(HttpStatusCode.NoContent),
            "old-latest" => RecordRevisionResponse.Create(variant: "null-latest"),
            "wrong-code" => MasterConflictProblemResponse.Create("duplicate_name"),
            "invalid-unicode" => MasterConflictProblemResponse.Create("referenced", "unicode"),
            "reference-field" => MasterConflictProblemResponse.Create("referenced", "extraField"),
            _ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        });
        f.Api.Masters.Activate(f.Api.Masters.Capture(), opened, default);

        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.DeleteLedgerAsync(opened));

        Assert.Equal(new PeoplePermissions(LedgerRole.Admin, opened.MyPersonId), f.Api.LedgerPermissions(opened.LedgerId));
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("revision", 409)]
    [InlineData("referenced", 409)]
    [InlineData("forbidden", 403)]
    [InlineData("not-found", 404)]
    [InlineData("429", 429)]
    [InlineData("storage", 503)]
    public async Task DeleteSeparatesConfirmedOperationErrorsWithoutAutomaticRetry(string failure, int status)
    {
        using var f = new Fixture(_ => failure switch
        {
            "revision" => RecordRevisionResponse.Create(),
            "referenced" => MasterConflictProblemResponse.Create("referenced"),
            "forbidden" => ForbiddenProblemResponse.Create(),
            "not-found" => IndividualFailure(HttpStatusCode.NotFound),
            "storage" => StoreProblemResponse.Create(),
            _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        });
        if (failure == "revision")
            await Assert.ThrowsAsync<LedgerRevisionConflictException>(() => f.Api.DeleteLedgerAsync(First));
        else
        {
            var ex = await Assert.ThrowsAsync<LedgerRequestException>(() => f.Api.DeleteLedgerAsync(First));
            Assert.Equal((HttpStatusCode)status, ex.StatusCode);
        }
        Assert.Single(f.Requests);
    }
}
