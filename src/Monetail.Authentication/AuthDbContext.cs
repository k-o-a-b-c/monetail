using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Monetail.Authentication.Accounts;

namespace Monetail.Authentication;

/// <summary>ホストのDbContextに認証の保存モデルを合成する。</summary>
public abstract class AuthDbContext(DbContextOptions options) : IdentityDbContext<AuthUser>(options)
{
    // SQLiteの日時TEXTはKindを保持しない。読取時だけUTCを設定し、保存値は変えない。
    private static readonly ValueConverter<DateTime, DateTime> UtcDateTime =
        new(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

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
            completion.Property(row => row.Id).HasColumnName("id");
            completion.Property(row => row.CompletedAtUtc).HasColumnName("completed_at_utc").HasConversion(UtcDateTime);
            completion.HasIndex(row => row.CompletedAtUtc);
        });
        builder.Entity<AuthUser>(user =>
        {
            user.Property(row => row.IsEnabled).HasColumnName("is_enabled").HasDefaultValue(false);
            user.Property(row => row.DisplayName).HasColumnName("display_name").HasMaxLength(AuthUser.DisplayNameMaxLength);
        });
        builder.Entity<EnrollmentCode>(code =>
        {
            code.ToTable("auth_enrollment_codes");
            code.HasKey(row => row.CodeHash);
            code.Property(row => row.CodeHash).HasColumnName("code_hash").IsRequired().ValueGeneratedNever();
            code.Property(row => row.AuthUserId).HasColumnName("auth_user_id").IsRequired();
            code.Property(row => row.Purpose).HasColumnName("purpose").IsRequired();
            code.Property(row => row.CreatedAtUtc).HasColumnName("created_at_utc").HasConversion(UtcDateTime);
            code.Property(row => row.ExpiresAtUtc).HasColumnName("expires_at_utc").HasConversion(UtcDateTime);
            code.Property(row => row.ConsumedAtUtc).HasColumnName("consumed_at_utc").HasConversion(UtcDateTime);
            code.Property(row => row.RevokedAtUtc).HasColumnName("revoked_at_utc").HasConversion(UtcDateTime);
            code.HasOne<AuthUser>().WithMany().HasForeignKey(row => row.AuthUserId)
                .OnDelete(DeleteBehavior.Restrict);
            code.HasIndex(row => row.AuthUserId).IsUnique()
                .HasFilter("\"consumed_at_utc\" IS NULL AND \"revoked_at_utc\" IS NULL");
        });
        builder.Entity<AuthSession>(session =>
        {
            session.ToTable("auth_sessions");
            session.HasKey(row => row.IdHash);
            session.Property(row => row.IdHash).HasColumnName("id_hash").IsRequired().ValueGeneratedNever();
            session.Property(row => row.AuthUserId).HasColumnName("auth_user_id").IsRequired();
            session.Property(row => row.CreatedAtUtc).HasColumnName("created_at_utc").HasConversion(UtcDateTime);
            session.Property(row => row.ExpiresAtUtc).HasColumnName("expires_at_utc").HasConversion(UtcDateTime);
            session.Property(row => row.VerifiedAtUtc).HasColumnName("verified_at_utc").HasConversion(UtcDateTime);
            session.Property(row => row.RevokedAtUtc).HasColumnName("revoked_at_utc").HasConversion(UtcDateTime);
            session.HasOne<AuthUser>().WithMany().HasForeignKey(row => row.AuthUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<AccountAdminNote>(note =>
        {
            note.ToTable("auth_account_admin_notes");
            note.HasKey(row => row.AuthUserId);
            note.Property(row => row.AuthUserId).HasColumnName("auth_user_id");
            note.Property(row => row.AdminNote).HasColumnName("admin_note").HasMaxLength(100);
            note.HasOne<AuthUser>().WithMany().HasForeignKey(row => row.AuthUserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<AccountCreationRequest>(request =>
        {
            request.ToTable("auth_account_creation_requests");
            request.HasKey(row => row.RequestId);
            request.Property(row => row.RequestId).HasColumnName("request_id").ValueGeneratedNever();
            request.Property(row => row.CreatedByAuthUserId).HasColumnName("created_by_auth_user_id");
            request.Property(row => row.AuthUserId).HasColumnName("auth_user_id");
            request.Property(row => row.CreatedAtUtc).HasColumnName("created_at_utc").HasConversion(UtcDateTime);
            request.HasOne<AuthUser>().WithMany().HasForeignKey(row => row.CreatedByAuthUserId).OnDelete(DeleteBehavior.Restrict);
            request.HasOne<AuthUser>().WithMany().HasForeignKey(row => row.AuthUserId).OnDelete(DeleteBehavior.Restrict);
            request.HasIndex(row => row.AuthUserId).IsUnique();
        });
    }
}
