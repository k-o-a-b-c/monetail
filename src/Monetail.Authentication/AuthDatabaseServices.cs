using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Monetail.Authentication;

public static class AuthDatabaseServices
{
    /// <summary>ホストが登録したScoped DbContextを認証ストアで共有する。</summary>
    public static void AddAuthenticationStores(this IServiceCollection services)
    {
        services.AddLogging();
        services.TryAddScoped<IUserStore<AuthUser>, AuthUserStore>();
        services.AddIdentityCore<AuthUser>(options =>
        {
            options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
        }).AddRoles<IdentityRole>().AddEntityFrameworkStores<AuthDbContext>();
        services.AddOpenIddict().AddCore(options => options.UseEntityFrameworkCore().UseDbContext<AuthDbContext>());
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<SessionService>();
        services.AddScoped<PasskeyReadQueries>();
        services.AddScoped<EnrollmentInvitationService>();
        // 招待の実装型を公開せず、同じスコープのストアとサービスを渡す。
        services.AddScoped(provider => new AdminProvisioningService(
            provider.GetRequiredService<AuthDbContext>(),
            provider.GetRequiredService<UserManager<AuthUser>>(),
            provider.GetRequiredService<RoleManager<IdentityRole>>(),
            provider.GetRequiredService<EnrollmentInvitationService>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<AdminProvisioningService>>()));
        services.AddScoped(provider => new AuthenticationRevocationService(
            provider.GetRequiredService<AuthDbContext>(),
            provider.GetRequiredService<SessionService>(),
            provider.GetRequiredService<EnrollmentInvitationService>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<AuthenticationRevocationService>>()));
    }
}
