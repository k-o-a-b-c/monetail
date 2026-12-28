using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Persistence;
using Monetail.Authentication;

namespace Monetail.Api.Features.Monetail.Balances;

internal static class LedgerBalanceModel
{
    internal static void Configure(ModelBuilder builder)
    {
        builder.Entity<LedgerBalance>(row =>
        {
            row.ToTable("ledger_balances", table =>
            {
                table.HasCheckConstraint("ck_ledger_balances_value", "balance IS NOT NULL OR valuation_amount IS NOT NULL");
                table.HasCheckConstraint("ck_ledger_balances_balance", "balance IS NULL OR typeof(balance) = 'integer'");
                table.HasCheckConstraint("ck_ledger_balances_valuation", "valuation_amount IS NULL OR typeof(valuation_amount) = 'integer'");
            });
            row.HasKey(b => new { b.LedgerId, b.Id });
            row.Property(b => b.LedgerId).HasColumnName("ledger_id");
            row.Property(b => b.Id).HasColumnName("id").ValueGeneratedNever();
            row.Property(b => b.Date).HasColumnName("date");
            row.Property(b => b.PaymentMethodId).HasColumnName("payment_method_id");
            row.Property(b => b.Balance).HasColumnName("balance");
            row.Property(b => b.ValuationAmount).HasColumnName("valuation_amount");
            row.Property(b => b.Memo).HasColumnName("memo").HasMaxLength(100);
            row.Property(b => b.Revision).HasColumnName("revision").IsConcurrencyToken();
            row.Property(b => b.CreatedByAuthUserId).HasColumnName("created_by_auth_user_id").IsRequired();
            row.Property(b => b.CreatedAtUtc).HasColumnName("created_at_utc").HasConversion(ApiDbContext.UtcDateTime);
            row.Property(b => b.UpdatedByAuthUserId).HasColumnName("updated_by_auth_user_id").IsRequired();
            row.Property(b => b.UpdatedAtUtc).HasColumnName("updated_at_utc").HasConversion(ApiDbContext.UtcDateTime);
            row.HasOne<Ledger>().WithMany().HasForeignKey(b => b.LedgerId).OnDelete(DeleteBehavior.Restrict);
            row.HasOne<LedgerPaymentMethod>().WithMany().HasForeignKey(b => new { b.LedgerId, b.PaymentMethodId }).OnDelete(DeleteBehavior.Restrict);
            row.HasOne<AuthUser>().WithMany().HasForeignKey(b => b.CreatedByAuthUserId).OnDelete(DeleteBehavior.Restrict);
            row.HasOne<AuthUser>().WithMany().HasForeignKey(b => b.UpdatedByAuthUserId).OnDelete(DeleteBehavior.Restrict);
            row.HasIndex(b => new { b.LedgerId, b.Date, b.PaymentMethodId }).IsUnique();
        });
    }
}
