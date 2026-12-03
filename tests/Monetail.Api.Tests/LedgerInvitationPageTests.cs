using System.Net;
using Xunit;
namespace Monetail.Api.Tests;
public sealed class LedgerInvitationPageTests
{
    [Theory]
    [InlineData("/ledger-invitation")]
    [InlineData("/ledger-invitation.js")]
    public async Task PageIsAnonymousButMaintainsFixedHttpsAndSecurityHeaders(string path)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store",response.Headers.CacheControl!.ToString());
        Assert.Contains("no-referrer",response.Headers.GetValues("Referrer-Policy"));
        Assert.Contains("frame-ancestors 'none'",string.Join("",response.Headers.GetValues("Content-Security-Policy")));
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
