using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Authentication;
using Xunit;

namespace Monetail.Api.Tests;

/// <summary>登録モードの既定値・入力検証・通常API起動時の構成固定を検証する。</summary>
public sealed class RegistrationSettingsTests
{
    [Fact]
    public void MissingSettingDefaultsToInvitationOnly()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        Assert.Equal(RegistrationMode.InvitationOnly, RegistrationSettings.Read(config).Mode);
    }

    [Theory]
    [InlineData("InvitationOnly", false)]
    [InlineData("Public", true)]
    public void ExplicitModesAreRecognized(string value, bool publicRegistration)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Registration:Mode"] = value }).Build();
        var expected = publicRegistration ? RegistrationMode.Public : RegistrationMode.InvitationOnly;
        Assert.Equal(expected, RegistrationSettings.Read(config).Mode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("public")]
    [InlineData("Public ")]
    [InlineData("Unrestricted")]
    [InlineData("0")]
    public void InvalidModesAreRejected(string value)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Registration:Mode"] = value }).Build();
        var error = Assert.Throws<InvalidOperationException>(() => RegistrationSettings.Read(config));
        Assert.Contains("Registration:Mode", error.Message);
    }

    [Fact]
    public async Task StartupWithoutModeUsesInvitationOnlyAndKeepsDatabaseUnchanged()
    {
        using var database = new AuthDatabaseFixture(createFile: false);
        await database.InitializeAsync();
        var before = database.Snapshot(database.Tables());
        await using var factory = NewFactory(database);
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://monetail.example.test") });
        using var response = await client.GetAsync("/auth/enroll");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(RegistrationMode.InvitationOnly,
            factory.Services.GetRequiredService<RegistrationSettings>().Mode);
        client.DefaultRequestHeaders.Add("Origin", LoginTestApp.Origin);
        using var selfRegistration = await client.PostAsJsonAsync("/auth/self-registration/options", new { displayName = "new" });
        Assert.Equal(HttpStatusCode.Forbidden, selfRegistration.StatusCode);
        Assert.Equal(before, database.Snapshot(database.Tables()));
    }

    [Theory]
    [InlineData("InvitationOnly", false)]
    [InlineData("Public", true)]
    public async Task StartupRegistersExplicitModeWithoutChangingExistingEnrollment(string value, bool publicRegistration)
    {
        using var database = new AuthDatabaseFixture(createFile: false);
        await database.InitializeAsync();
        var before = database.Snapshot(database.Tables());
        await using var factory = NewFactory(database, value);
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://monetail.example.test") });
        using var response = await client.GetAsync("/auth/enroll");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var expected = publicRegistration ? RegistrationMode.Public : RegistrationMode.InvitationOnly;
        Assert.Equal(expected, factory.Services.GetRequiredService<RegistrationSettings>().Mode);
        Assert.Equal(before, database.Snapshot(database.Tables()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Public ")]
    public async Task InvalidModeStopsApiBeforeOpeningDatabase(string value)
    {
        using var database = new AuthDatabaseFixture(createFile: false);
        await using var factory = NewFactory(database, value);
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("Registration:Mode", error.Message);
        Assert.False(File.Exists(database.DatabasePath));
    }

    private static WebApplicationFactory<Program> NewFactory(AuthDatabaseFixture database, string? mode = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseApiTestSettings(database);
            if (mode is not null) builder.UseSetting("Registration:Mode", mode);
        });
}
