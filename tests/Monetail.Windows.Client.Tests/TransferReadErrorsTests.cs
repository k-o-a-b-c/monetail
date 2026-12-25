using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class TransfersClientTests
{
    [Theory]
    [InlineData("list", "invalid_input")]
    [InlineData("detail", "invalid_cursor")]
    [InlineData("suggestions", "invalid_cursor")]
    public async Task LegacyInputCannotValidateReadResponses(string operation, string code)
    {
        using var f = new Fixture(_ => Json(new { code, field = "cursor" }, HttpStatusCode.BadRequest));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, operation));
        Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("first")]
    [InlineData("focus")]
    [InlineData("detail")]
    [InlineData("suggestions")]
    [InlineData("autofill")]
    public async Task CursorProblemRequiresAListRequestThatActuallySentACursor(string operation)
    {
        using var f = new Fixture(_ => CursorProblemResponse.Create());
        await Assert.ThrowsAsync<ApiConnectionException>(() => operation switch
        {
            "first" => f.Api.ListTransfersAsync(Ledger, new("all")),
            "focus" => f.Api.ListTransfersAsync(Ledger, new("all", focusTransferId: Transfer)),
            _ => Read(f, operation)
        });
        Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [MemberData(nameof(CursorProblemResponse.InvalidCases), MemberType = typeof(CursorProblemResponse))]
    public async Task MalformedOrWrongStatusCursorResponseIsNotAConfirmedCursorFailure(string variant, int status)
    {
        using var f = new Fixture(_ => CursorProblemResponse.Create(variant, status));
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListTransfersAsync(Ledger, new("all", cursor: "unchanged")));
        Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
    }

    [Fact]
    public async Task Empty503IsNotAConfirmedBusinessStoreFailure()
    {
        using var f = new Fixture(_ => new(HttpStatusCode.ServiceUnavailable));
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListTransfersAsync(Ledger, new("all")));
        Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(400, "invalid_cursor")] [InlineData(400, "invalid_input")] [InlineData(403, "forbidden")]
    [InlineData(404, "not_found")] [InlineData(429, "rate_limited")] [InlineData(503, "store_unavailable")]
    public async Task TransferBusinessErrorsRemainTypedAndNeverRequeryClearTokensOrExposeMessage(int status, string code)
    {
        using var f = new Fixture(_ => code == "invalid_cursor" ? CursorProblemResponse.Create() : code == "invalid_input" ? InputProblemResponse.Create("cursor") : status == 503 ? StoreProblemResponse.Create() : status == 404 ? LedgerClientTests.IndividualFailure(HttpStatusCode.NotFound) : Json(new { code, message = "非公開のSQLや接続情報", field = "cursor", latest = (object?)null, permissions = new { currentRole = "Viewer", myPersonId = Owner } }, (HttpStatusCode)status));
        var query = new TransferListQuery("all", cursor: "unchanged"); var error = await Assert.ThrowsAsync<TransferRequestException>(() => f.Api.ListTransfersAsync(Ledger, query));
        Assert.Equal((HttpStatusCode)status, error.StatusCode); Assert.Equal(code, error.Code); Assert.Equal(status is 503 or 404 ? null : "cursor", error.Field); Assert.DoesNotContain("SQL", error.Message); Assert.Equal("unchanged", query.Cursor);
        if (status == 403) Assert.Equal(new(LedgerRole.Viewer, Owner), error.Permissions); else Assert.Null(error.Permissions);
        Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(403)]
    public async Task TransferPermissionsMayExplicitlyIndicateNoMembership(int status)
    {
        using var f = new Fixture(_ => Json(new { code = "forbidden", field = (string?)null, message = "非公開", latest = (object?)null, permissions = new { currentRole = (string?)null, myPersonId = (Guid?)null } }, (HttpStatusCode)status));
        var error = await Assert.ThrowsAsync<TransferRequestException>(() => f.Api.GetTransferAsync(Ledger, Transfer)); Assert.Equal(new(null, null), error.Permissions); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("role")] [InlineData("idN")] [InlineData("missingRole")] [InlineData("roleNullId")] [InlineData("fieldType")]
    public async Task TransferMalformedErrorMetadataIsRejected(string kind)
    {
        var payload = System.Text.Json.JsonSerializer.SerializeToNode(new { code = "forbidden", message = "internal", field = (string?)null, latest = (object?)null, permissions = new { currentRole = "Viewer", myPersonId = Owner } }, Web)!;
        switch (kind) {
            case "role": payload["permissions"]!["currentRole"] = "Owner"; break;
            case "idN": payload["permissions"]!["myPersonId"] = Owner.ToString("N"); break;
            case "missingRole": payload["permissions"]!.AsObject().Remove("currentRole"); break;
            case "roleNullId": payload["permissions"]!["currentRole"] = null; break;
            default: payload["field"] = 1; break;
        }
        using var f = new Fixture(_ => Json(payload, HttpStatusCode.Forbidden)); await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListTransfersAsync(Ledger, new("all"))); Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(400)] [InlineData(403)] [InlineData(404)] [InlineData(429)]
    public async Task TransferErrorBodyStillRetainsKnownHttpStatus(int status)
    {
        using var f = new Fixture(_ => LedgerClientTests.IndividualFailure((HttpStatusCode)status)); var error = await Assert.ThrowsAsync<TransferRequestException>(() => f.Api.ListTransfersAsync(Ledger, new("all"))); Assert.Equal((HttpStatusCode)status, error.StatusCode); Assert.NotNull(f.Store.Current);
    }

    [Fact]
    public async Task TransferFocusNotFoundAndAutofillForbiddenDoNotFallbackOrEchoSpecifiedSource()
    {
        using var missing = new Fixture(_ => LedgerClientTests.IndividualFailure(HttpStatusCode.NotFound));
        var error = await Assert.ThrowsAsync<TransferRequestException>(() => missing.Api.ListTransfersAsync(Ledger, new("all", focusTransferId: Transfer))); Assert.Equal(HttpStatusCode.NotFound, error.StatusCode); Assert.Single(missing.Requests);
        using var forbidden = new Fixture(_ => Json(new { code = "forbidden", permissions = new { currentRole = "Viewer", myPersonId = (Guid?)null } }, HttpStatusCode.Forbidden));
        var denied = await Assert.ThrowsAsync<TransferRequestException>(() => forbidden.Api.GetTransferAutofillAsync(Ledger, new("振替", From))); Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode); Assert.Single(forbidden.Requests);
    }
}
