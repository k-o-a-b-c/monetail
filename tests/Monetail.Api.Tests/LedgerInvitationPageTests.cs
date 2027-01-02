using System.Net;
using Xunit;
namespace Monetail.Api.Tests;
public sealed class LedgerInvitationPageTests
{
    [Theory]
    [InlineData("/ledger-invitation", "text/html")]
    [InlineData("/ledger-invitation.js", "text/javascript")]
    [InlineData("/records", "text/html")]
    [InlineData("/records/ledgers", "text/html")]
    [InlineData("/records/ledgers/new", "text/html")]
    [InlineData("/receipts/new", "text/html")]
    [InlineData("/receipts/detail", "text/html")]
    [InlineData("/business-http.js", "text/javascript")]
    [InlineData("/records/home.js", "text/javascript")]
    [InlineData("/receipt-new.js", "text/javascript")]
    [InlineData("/transfers/new", "text/html")]
    [InlineData("/transfers/detail", "text/html")]
    [InlineData("/transfer-editor.js", "text/javascript")]
    [InlineData("/transfer-form-fields.js", "text/javascript")]
    [InlineData("/receipt-form-fields.js", "text/javascript")]
    public async Task PageIsAnonymousButMaintainsFixedHttpsAndSecurityHeaders(string path, string mediaType)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(mediaType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        Assert.Contains("nosniff", response.Headers.GetValues("X-Content-Type-Options"));
        Assert.Contains("no-referrer", response.Headers.GetValues("Referrer-Policy"));
        Assert.Contains("frame-ancestors 'none'", string.Join("", response.Headers.GetValues("Content-Security-Policy")));
        using var invalid = await client.GetAsync("http://monetail.example.test"+path);
        Assert.Equal(HttpStatusCode.BadRequest,invalid.StatusCode);
    }

    [Fact]
    public async Task AuthScriptReceivesTheConfiguredInvitationReturnPath()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        using var response = await client.GetAsync("/auth/passkey-client.js");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("const additionalReturnPath = \"/ledger-invitation\";", await response.Content.ReadAsStringAsync());
    }
}
