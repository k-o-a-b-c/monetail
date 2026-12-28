using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Persistence;
using Monetail.Authentication;

namespace Monetail.Api.Features.Monetail.PaymentMemos;

internal static class LedgerPaymentMemoModel
{
    internal static void Configure(ModelBuilder builder)
    {
        builder.Entity<LedgerPaymentMemo>(row =>
        {
            row.ToTable("ledger_payment_memos", table =>
                table.HasCheckConstraint("ck_ledger_payment_memos_value", "check_date IS NOT NULL OR memo IS NOT NULL"));
            row.HasKey(m => new { m.LedgerId, m.PaymentMethodId });
            row.Property(m => m.LedgerId).HasColumnName("ledger_id");
            row.Property(m => m.PaymentMethodId).HasColumnName("payment_method_id");
            row.Property(m => m.CheckDate).HasColumnName("check_date");
            row.Property(m => m.Memo).HasColumnName("memo").HasMaxLength(100);
            row.Property(m => m.Revision).HasColumnName("revision").IsConcurrencyToken();
            row.Property(m => m.CreatedByAuthUserId).HasColumnName("created_by_auth_user_id").IsRequired();
            row.Property(m => m.CreatedAtUtc).HasColumnName("created_at_utc").HasConversion(ApiDbContext.UtcDateTime);
            row.Property(m => m.UpdatedByAuthUserId).HasColumnName("updated_by_auth_user_id").IsRequired();
            row.Property(m => m.UpdatedAtUtc).HasColumnName("updated_at_utc").HasConversion(ApiDbContext.UtcDateTime);
            row.HasOne<Ledger>().WithMany().HasForeignKey(m => m.LedgerId).OnDelete(DeleteBehavior.Restrict);
            row.HasOne<LedgerPaymentMethod>().WithMany().HasForeignKey(m => new { m.LedgerId, m.PaymentMethodId }).OnDelete(DeleteBehavior.Restrict);
            row.HasOne<AuthUser>().WithMany().HasForeignKey(m => m.CreatedByAuthUserId).OnDelete(DeleteBehavior.Restrict);
            row.HasOne<AuthUser>().WithMany().HasForeignKey(m => m.UpdatedByAuthUserId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
