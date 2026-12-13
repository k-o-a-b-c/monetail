using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class TransfersClientTests
{
    [Fact]
    public async Task TransferFocusPreservesOtherFiltersAndDoesNotAutomaticallyFetchNextPage()
    {
        using var f = new Fixture(request => {
            var query = Query(request); Assert.Equal(5, query.Count); Assert.Equal("2026-11", query["month"]); Assert.Equal(Owner.ToString("D"), query["ownerPersonId"]);
            Assert.Equal(From.ToString("D"), query["paymentMethodId"]); Assert.Equal("", query["q"]); Assert.Equal(Transfer.ToString("D"), query["focusTransferId"]); Assert.False(query.ContainsKey("cursor"));
            return Json(Page(cursor: "opaque-next"));
        });
        var result = await f.Api.ListTransfersAsync(Ledger, new("2026-11", Owner, From, "", focusTransferId: Transfer)); Assert.Equal("opaque-next", result.NextCursor); Assert.Single(f.Requests);
    }

    [Fact]
    public async Task TransferListRetainsOmittedAndEmptySearchAndCursorIndependently()
    {
        var count = 1; using var f = new Fixture(request => { var query = Query(request); Assert.Equal(count++, query.Count); return Json(Page([])); });
        await f.Api.ListTransfersAsync(Ledger, new("all")); await f.Api.ListTransfersAsync(Ledger, new("all", q: "")); await f.Api.ListTransfersAsync(Ledger, new("all", q: "", cursor: "")); Assert.Equal(3, f.Requests.Count);
    }

    [Fact]
    public async Task TransferListDoesNotApplySuggestionLengthCapOrNormalizeSearch()
    {
        var text = " ＡＢＣ&+/" + new string('あ', 1001);
        using var f = new Fixture(request => { Assert.Equal(text, Query(request)["q"]); return Json(Page([])); });
        await f.Api.ListTransfersAsync(Ledger, new("0001-01", q: text)); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(" ＡＴＭ&+/ ")]
    [InlineData(" ＡＴＭ&+/  ")]
    [InlineData(" ATM&+/ ")]
    public async Task TransferSuggestionsPreserveOriginalNamesOrderHasMoreAndQueryEncoding(string search)
    {
        var values = Enumerable.Range(0, 100).Select(i => i.ToString("000") + new string('名', 97)).Reverse().ToArray();
        using var f = new Fixture(request =>
        {
            Assert.EndsWith("/transfer-suggestions", request.RequestUri!.AbsolutePath);
            Assert.Equal("?q=" + Uri.EscapeDataString(search), request.RequestUri.Query);
            Assert.Equal(search, Query(request)["q"]);
            return Json(new { suggestions = values, hasMore = true });
        });
        var result = await f.Api.GetTransferSuggestionsAsync(Ledger, new(search)); Assert.Equal(values, result.Suggestions); Assert.True(result.HasMore); Assert.Single(f.Requests);
    }

    [Fact]
    public async Task TransferSuggestionsSendTrailingSpacesAndEscapedReservedCharactersToConfiguredHttpsOrigin()
    {
        const string search = " Ａ&+/?#@=% https://different.example/  ";
        const string escaped = "%20%EF%BC%A1%26%2B%2F%3F%23%40%3D%25%20https%3A%2F%2Fdifferent.example%2F%20%20";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=monetail-loopback", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var authority = $"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        var endpoint = ApiEndpoint.Parse($"https://{authority}");
        using var http = new HttpClient(new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (_, actual, _, _) => actual?.Thumbprint == certificate.Thumbprint
        });
        using var api = new MonetailApiClient(
            new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, new PeopleClientTests.Store
            {
                Current = new("synthetic-token", "synthetic-refresh", DateTimeOffset.UtcNow.AddMinutes(10))
            }), http);

        var receive = ReadSuggestionRequestAsync(listener, certificate, timeout.Token);
        var send = api.GetTransferSuggestionsAsync(Ledger, new(search), timeout.Token);
        await Task.WhenAll(receive, send);

        var request = await receive;
        Assert.Equal($"GET /ledgers/{Ledger:D}/transfer-suggestions?q={escaped} HTTP/1.1", request[0]);
        Assert.Contains($"Host: {authority}", request, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Authorization: Bearer synthetic-token", request);
        Assert.Empty((await send).Suggestions);
    }

    private static async Task<List<string>> ReadSuggestionRequestAsync(TcpListener listener, X509Certificate2 certificate, CancellationToken token)
    {
        using var connection = await listener.AcceptTcpClientAsync(token);
        await using var stream = new SslStream(connection.GetStream());
        await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, token);
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        var request = new List<string>();
        while (await reader.ReadLineAsync(token) is { Length: > 0 } line)
            request.Add(line);

        const string body = "{\"suggestions\":[],\"hasMore\":false}";
        var reply = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
        await stream.WriteAsync(reply, token);
        return request;
    }

    [Fact]
    public async Task TransferSuggestionsKeepOmittedAndEmptyQueryDifferent()
    {
        var count = 1; using var f = new Fixture(request => { var query = Query(request); if (count++ == 1) Assert.Empty(query); else Assert.Equal("", query["q"]); return Json(new { suggestions = new[] { "ABC", "abc", "ＡＢＣ" }, hasMore = false }); });
        Assert.Equal(new[] { "ABC", "abc", "ＡＢＣ" }, (await f.Api.GetTransferSuggestionsAsync(Ledger, new())).Suggestions); Assert.False((await f.Api.GetTransferSuggestionsAsync(Ledger, new(""))).HasMore); Assert.Equal(2, f.Requests.Count);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task TransferAutofillKeepsNameAndDateAndSpecifiedSourceWithoutApplyingAnything(bool specified, bool found)
    {
        var query = new TransferAutofillQuery(" ＡＴＭ&+/ ", new(2024, 2, 29), specified ? From : null);
        using var f = new Fixture(request => {
            Assert.EndsWith("/transfer-autofill", request.RequestUri!.AbsolutePath); var values = Query(request); Assert.Equal(specified ? 3 : 2, values.Count);
            Assert.Equal(query.Name, values["name"]); Assert.Equal("2024-02-29", values["transactionDate"]); if (specified) Assert.Equal(From.ToString("D"), values["fromPaymentMethodId"]);
            return Json(new { fromPaymentMethodId = found ? (Guid?)From : null, toPaymentMethodId = found ? (Guid?)To : null });
        });
        Assert.Equal(new(found ? From : null, found ? To : null), await f.Api.GetTransferAutofillAsync(Ledger, query)); Assert.Equal(" ＡＴＭ&+/ ", query.Name); Assert.Equal(specified ? (Guid?)From : null, query.FromPaymentMethodId); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("month")] [InlineData("monthRange")] [InlineData("monthCase")] [InlineData("monthMissing")]
    [InlineData("owner")] [InlineData("payment")] [InlineData("focus")] [InlineData("focusCursor")] [InlineData("focusEmptyCursor")]
    [InlineData("ledger")] [InlineData("transfer")] [InlineData("suggestionLength")] [InlineData("nameMissing")] [InlineData("nameEmpty")] [InlineData("nameLength")] [InlineData("from")]
    public async Task TransferInvalidInputsAreTypedAndNeverSendHttp(string kind)
    {
        using var f = new Fixture(_ => throw new InvalidOperationException());
        await Assert.ThrowsAsync<TransferInputException>(async () => {
            switch (kind) {
                case "month": await f.Api.ListTransfersAsync(Ledger, new("2026-1")); break;
                case "monthRange": await f.Api.ListTransfersAsync(Ledger, new("2026-13")); break;
                case "monthCase": await f.Api.ListTransfersAsync(Ledger, new("ALL")); break;
                case "monthMissing": await f.Api.ListTransfersAsync(Ledger, new(null!)); break;
                case "owner": await f.Api.ListTransfersAsync(Ledger, new("all", ownerPersonId: Guid.Empty)); break;
                case "payment": await f.Api.ListTransfersAsync(Ledger, new("all", paymentMethodId: Guid.Empty)); break;
                case "focus": await f.Api.ListTransfersAsync(Ledger, new("all", focusTransferId: Guid.Empty)); break;
                case "focusCursor": await f.Api.ListTransfersAsync(Ledger, new("all", cursor: "opaque", focusTransferId: Transfer)); break;
                case "focusEmptyCursor": await f.Api.ListTransfersAsync(Ledger, new("all", cursor: "", focusTransferId: Transfer)); break;
                case "ledger": await f.Api.ListTransfersAsync(Guid.Empty, new("all")); break;
                case "transfer": await f.Api.GetTransferAsync(Ledger, Guid.Empty); break;
                case "suggestionLength": await f.Api.GetTransferSuggestionsAsync(Ledger, new(new string('あ', 101))); break;
                case "nameMissing": await f.Api.GetTransferAutofillAsync(Ledger, new(null!, new(2026, 11, 10))); break;
                case "nameEmpty": await f.Api.GetTransferAutofillAsync(Ledger, new("", new(2026, 11, 10))); break;
                case "nameLength": await f.Api.GetTransferAutofillAsync(Ledger, new(new string('あ', 101), new(2026, 11, 10))); break;
                default: await f.Api.GetTransferAutofillAsync(Ledger, new("振替", new(2026, 11, 10), Guid.Empty)); break;
            }
        }); Assert.Empty(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Fact]
    public async Task TransferQueryUtf16BoundsAndFirstCalendarDayAreNotChanged()
    {
        var text = string.Concat(Enumerable.Repeat("😀", 50)); using var f = new Fixture(request => {
            if (request.RequestUri!.AbsolutePath.EndsWith("transfer-suggestions", StringComparison.Ordinal)) { Assert.Equal(text, Query(request)["q"]); return Json(new { suggestions = Array.Empty<string>(), hasMore = false }); }
            Assert.Equal(text, Query(request)["name"]); Assert.Equal("0001-01-01", Query(request)["transactionDate"]); return Json(new { fromPaymentMethodId = (Guid?)null, toPaymentMethodId = (Guid?)null });
        });
        await f.Api.GetTransferSuggestionsAsync(Ledger, new(text)); await f.Api.GetTransferAutofillAsync(Ledger, new(text, DateOnly.MinValue));
        Assert.Throws<TransferInputException>(() => new TransferSuggestionQuery(text + "a")); Assert.Throws<TransferInputException>(() => new TransferAutofillQuery(text + "a", DateOnly.MinValue)); Assert.Equal(2, f.Requests.Count);
    }
}
