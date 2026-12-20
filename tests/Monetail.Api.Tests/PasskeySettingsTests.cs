using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Authentication;
using Xunit;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Monetail.Api.Tests;

/// <summary>固定HTTPS設定と、プロキシの信頼境界を検証する。</summary>
public class PasskeySettingsTests
{
    [Fact]
    public void HostCanOnlyReadTheFixedOrigin()
    {
        var settingsType = typeof(PasskeySettings);
        var property = Assert.Single(settingsType.GetProperties());
        Assert.Equal(nameof(PasskeySettings.Origin), property.Name);
        Assert.False(property.CanWrite);
        Assert.Empty(settingsType.GetConstructors());

        var method = Assert.Single(settingsType
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsSpecialName));
        Assert.Equal(nameof(PasskeySettings.ReadOrigin), method.Name);
    }

    [Theory]
    [InlineData("Passkeys:Origin", "http://monetail.example.test")]
    [InlineData("Passkeys:Origin", "https://monetail.example.test/other")]
    [InlineData("Passkeys:Origin", "https://monetail.example.test?code=x")]
    [InlineData("Passkeys:RpId", "other.example.test")]
    [InlineData("Passkeys:DataProtectionKeysPath", "relative/keys")]
    [InlineData("Passkeys:TrustedProxies:0", "*")]
    public void IncompleteOrUnsafeSettingsAreRejected(string key, string value)
    {
        var values = Settings();
        values[key] = value;
        Assert.Throws<InvalidOperationException>(() => PasskeySettings.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build()));
    }

    [Theory]
    [InlineData(nameof(AuthApplication.Identifier), "")]
    [InlineData(nameof(AuthApplication.Identifier), "other app")]
    [InlineData(nameof(AuthApplication.Identifier), "アプリ")]
    [InlineData(nameof(AuthApplication.DataProtectionName), " ")]
    [InlineData(nameof(AuthApplication.SessionClaim), "")]
    [InlineData(nameof(AuthApplication.SessionClaim), ClaimTypes.NameIdentifier)]
    [InlineData(nameof(AuthApplication.SessionClaim), ClaimTypes.Name)]
    [InlineData(nameof(AuthApplication.SessionClaim), ClaimTypes.Role)]
    public void InvalidApplicationIdentityRejectsWebRegistration(string property, string value)
    {
        var application = new AuthApplication("別のアプリ", "OtherApp", "OtherApp.Auth", "otherapp:session", "otherapp-api");
        application = property switch
        {
            nameof(AuthApplication.Identifier) => application with { Identifier = value },
            nameof(AuthApplication.DataProtectionName) => application with { DataProtectionName = value },
            nameof(AuthApplication.SessionClaim) => application with { SessionClaim = value },
            _ => throw new ArgumentOutOfRangeException(nameof(property))
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(Settings()).Build();
        var services = new ServiceCollection();

        var error = Assert.Throws<InvalidOperationException>(() =>
            services.AddAuthenticationWeb(configuration, application, enableDesktopOAuth: false));

        Assert.Contains($"AuthApplication.{property}", error.Message);
        Assert.Empty(services);
    }

    [Theory]
    [InlineData(Claims.Subject)]
    [InlineData(Claims.JwtId)]
    [InlineData(Claims.Issuer)]
    [InlineData(Claims.Audience)]
    [InlineData(Claims.ExpiresAt)]
    [InlineData(Claims.IssuedAt)]
    [InlineData(Claims.NotBefore)]
    [InlineData(Claims.Confirmation)]
    [InlineData(Claims.ClientId)]
    [InlineData(Claims.Scope)]
    [InlineData(Claims.Private.TokenId)]
    [InlineData("OI_custom")]
    [InlineData("JTI")]
    public void OAuthManagedClaimsAreRejectedOnlyWithDesktopOAuth(string claim)
    {
        var application = new AuthApplication("別のアプリ", "OtherApp", "OtherApp.Auth", claim, "otherapp-api");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(Settings()).Build();
        var services = new ServiceCollection();

        var error = Assert.Throws<InvalidOperationException>(() => services.AddAuthenticationWeb(configuration, application));
        Assert.Contains("AuthApplication.SessionClaim", error.Message);
        Assert.Empty(services);

        services.AddAuthenticationWeb(configuration, application, enableDesktopOAuth: false);
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(AuthApplication) &&
            ReferenceEquals(descriptor.ImplementationInstance, application));
    }

    [Fact]
    public async Task ConfiguredStartupDoesNotMigrateDatabase()
    {
        using var database = new AuthDatabaseFixture();
        await database.InitializeAsync();
        var before = database.Snapshot(database.Tables());
        await using var configured = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseApiTestSettings(database);
        });
        using var configuredClient = configured.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://monetail.example.test") });
        using var page = await configuredClient.GetAsync("/auth/enroll");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(before, database.Snapshot(database.Tables()));
    }

    [Fact]
    public async Task MissingConfigurationRejectsStartup()
    {
        await using var factory = new WebApplicationFactory<Program>();
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("Passkeys:Origin", error.Message);
    }

    [Theory]
    [InlineData("Passkeys:Origin")]
    [InlineData("Passkeys:RpId")]
    [InlineData("Passkeys:DataProtectionKeysPath")]
    [InlineData("ConnectionStrings:Monetail")]
    [InlineData("DesktopOAuth:SigningCertificatePath")]
    [InlineData("DesktopOAuth:EncryptionCertificatePath")]
    public async Task MissingRequiredSettingRejectsStartupWithoutCreatingDatabase(string key)
    {
        using var database = new AuthDatabaseFixture(createFile: false);
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseApiTestSettings(database).UseSetting(key, ""));
        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.False(File.Exists(database.DatabasePath));
    }

    [Theory]
    [InlineData("signing")]
    [InlineData("encryption")]
    public async Task InvalidOAuthCertificateRejectsStartupWithoutChangingDatabase(string name)
    {
        using var database = new AuthDatabaseFixture(createFile: false);
        await database.InitializeAsync();
        var before = database.Snapshot(database.Tables());
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseApiTestSettings(database);
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(database.DatabasePath)!, name + ".pfx"), "invalid-test-certificate");
        });
        Assert.ThrowsAny<CryptographicException>(() => factory.CreateClient());
        Assert.Equal(before, database.Snapshot(database.Tables()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ForwardedHostAndHttpsAreAcceptedOnlyFromConfiguredProxy(bool trusted)
    {
        using var database = new AuthDatabaseFixture();
        await database.InitializeAsync();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseApiTestSettings(database);
            builder.UseSetting("Passkeys:TrustedProxies:0", "192.0.2.1");
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(new RemoteAddressStartupFilter(trusted)));
        });
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        client.DefaultRequestHeaders.Add("X-Forwarded-Host", "monetail.example.test");
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "192.0.2.100");
        using var response = await client.GetAsync("/auth/enroll");
        Assert.Equal(trusted ? HttpStatusCode.OK : HttpStatusCode.BadRequest, response.StatusCode);
        if (trusted)
        {
            client.DefaultRequestHeaders.Remove("X-Forwarded-Host");
            client.DefaultRequestHeaders.Add("X-Forwarded-Host", "other.example.test");
            using var wrongHost = await client.GetAsync("/auth/enroll");
            Assert.Equal(HttpStatusCode.BadRequest, wrongHost.StatusCode);
        }
    }

    /// <summary>実在の配備先を含まないテスト設定を作る。</summary>
    private static Dictionary<string, string?> Settings() => new()
    {
        ["Passkeys:Origin"] = "https://monetail.example.test",
        ["Passkeys:RpId"] = "monetail.example.test",
        ["Passkeys:DataProtectionKeysPath"] = Path.GetTempPath()
    };

    /// <summary>テスト接続の送信元を固定し、転送ヘッダーの信頼判定を通す。</summary>
    private sealed class RemoteAddressStartupFilter(bool trusted) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, continuation) =>
            {
                http.Connection.RemoteIpAddress = IPAddress.Parse(trusted ? "192.0.2.1" : "192.0.2.2");
                return continuation(http);
            });
            next(app);
        };
    }
}
