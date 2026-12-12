using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Monetail.Authentication;

public static class AuthDatabaseServices
{
    /// <summary>ホストが登録したScoped DbContextを認証ストアで共有する。</summary>
    public static void AddAuthenticationStores(this IServiceCollection services)
    {
        services.AddLogging();
        services.AddIdentityCore<AuthUser>(options =>
        {
            options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
        }).AddRoles<IdentityRole>().AddEntityFrameworkStores<AuthDbContext>();
        services.AddOpenIddict().AddCore(options => options.UseEntityFrameworkCore().UseDbContext<AuthDbContext>());
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<SessionService>();
        services.AddScoped<EnrollmentInvitationService>();
        services.AddScoped<AdminProvisioningService>();
        services.AddScoped<AuthenticationRevocationService>();
    }
}
