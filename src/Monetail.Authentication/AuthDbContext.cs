using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication.Accounts;

namespace Monetail.Authentication;

/// <summary>ホストのDbContextに認証の保存モデルを合成する。</summary>
public abstract class AuthDbContext(DbContextOptions options) : IdentityDbContext<AuthUser>(options)
{
    public DbSet<EnrollmentCode> EnrollmentCodes => Set<EnrollmentCode>();
    public DbSet<AuthSession> Sessions => Set<AuthSession>();
    internal DbSet<SelfRegistrationCompletion> SelfRegistrationCompletions => Set<SelfRegistrationCompletion>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.UseOpenIddict();
        builder.Entity<SelfRegistrationCompletion>(completion =>
        {
            completion.ToTable("auth_self_registration_completions");
            completion.HasKey(row => row.Id);
            completion.HasIndex(row => row.CompletedAtUtc);
        });
        builder.Entity<AuthUser>().Property(user => user.IsEnabled).HasDefaultValue(false);
        builder.Entity<AuthUser>().Property(user => user.DisplayName).HasMaxLength(AuthUser.DisplayNameMaxLength);
        builder.Entity<EnrollmentCode>(code =>
        {
            code.ToTable("auth_enrollment_codes");
            code.HasKey(row => row.CodeHash);
            code.Property(row => row.CodeHash).IsRequired().ValueGeneratedNever();
            code.Property(row => row.AuthUserId).IsRequired();
            code.Property(row => row.Purpose).IsRequired();
            code.HasOne<AuthUser>().WithMany().HasForeignKey(row => row.AuthUserId)
                .OnDelete(DeleteBehavior.Restrict);
            code.HasIndex(row => row.AuthUserId).IsUnique()
                .HasFilter("\"ConsumedAtUtc\" IS NULL AND \"RevokedAtUtc\" IS NULL");
        });
        builder.Entity<AuthSession>(session =>
        {
            session.ToTable("auth_sessions");
            session.HasKey(row => row.IdHash);
            session.Property(row => row.IdHash).IsRequired().ValueGeneratedNever();
            session.Property(row => row.AuthUserId).IsRequired();
            session.HasOne<AuthUser>().WithMany().HasForeignKey(row => row.AuthUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<AccountAdminNote>(note =>
        {
            note.ToTable("auth_account_admin_notes");
            note.HasKey(row => row.AuthUserId);
            note.Property(row => row.AdminNote).HasMaxLength(100);
            note.HasOne<AuthUser>().WithMany().HasForeignKey(row => row.AuthUserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<AccountCreationRequest>(request =>
        {
            request.ToTable("auth_account_creation_requests");
            request.HasKey(row => row.RequestId);
            request.Property(row => row.RequestId).ValueGeneratedNever();
            request.HasOne<AuthUser>().WithMany().HasForeignKey(row => row.CreatedByAuthUserId).OnDelete(DeleteBehavior.Restrict);
            request.HasOne<AuthUser>().WithMany().HasForeignKey(row => row.AuthUserId).OnDelete(DeleteBehavior.Restrict);
            request.HasIndex(row => row.AuthUserId).IsUnique();
        });
    }
}
