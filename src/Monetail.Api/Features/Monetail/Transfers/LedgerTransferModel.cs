using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Persistence;

namespace Monetail.Api.Features.Monetail.Transfers;

/// <summary>確定済みの13列・家計簿分離・参照保護・SQLite基本CHECK・一覧索引だけを構成する。</summary>
public static class LedgerTransferModel
{

    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<LedgerTransfer>(transfer =>
        {
            transfer.ToTable("ledger_transfers", table =>
            {
                table.HasCheckConstraint("ck_ledger_transfers_payment_methods", "from_payment_method_id <> to_payment_method_id");
                table.HasCheckConstraint("ck_ledger_transfers_amount", "typeof(amount) = 'integer' AND amount BETWEEN 1 AND 2147483647");
            });
            transfer.HasKey(row => new { row.LedgerId, row.Id });
            transfer.Property(row => row.LedgerId).HasColumnName("ledger_id");
            transfer.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
            transfer.Property(row => row.TransactionAt).HasColumnName("transaction_at");
            transfer.Property(row => row.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            transfer.Property(row => row.FromPaymentMethodId).HasColumnName("from_payment_method_id").IsRequired();
            transfer.Property(row => row.ToPaymentMethodId).HasColumnName("to_payment_method_id").IsRequired();
            transfer.Property(row => row.Amount).HasColumnName("amount");
            transfer.Property(row => row.Memo).HasColumnName("memo").HasMaxLength(100);
            transfer.Property(row => row.Revision).HasColumnName("revision").IsRequired().IsConcurrencyToken();
            transfer.Property(row => row.CreatedByAuthUserId).HasColumnName("created_by_auth_user_id").IsRequired();
            transfer.Property(row => row.CreatedAtUtc).HasColumnName("created_at_utc").HasConversion(ApiDbContext.UtcDateTime);
            transfer.Property(row => row.UpdatedByAuthUserId).HasColumnName("updated_by_auth_user_id").IsRequired();
            transfer.Property(row => row.UpdatedAtUtc).HasColumnName("updated_at_utc").HasConversion(ApiDbContext.UtcDateTime);
            transfer.HasOne<Ledger>().WithMany().HasForeignKey(row => row.LedgerId).OnDelete(DeleteBehavior.Restrict);
            transfer.HasOne<LedgerPaymentMethod>().WithMany().HasForeignKey(row => new { row.LedgerId, row.FromPaymentMethodId }).OnDelete(DeleteBehavior.Restrict);
            transfer.HasOne<LedgerPaymentMethod>().WithMany().HasForeignKey(row => new { row.LedgerId, row.ToPaymentMethodId }).OnDelete(DeleteBehavior.Restrict);
            transfer.HasOne<AuthUser>().WithMany().HasForeignKey(row => row.CreatedByAuthUserId).OnDelete(DeleteBehavior.Restrict);
            transfer.HasOne<AuthUser>().WithMany().HasForeignKey(row => row.UpdatedByAuthUserId).OnDelete(DeleteBehavior.Restrict);
            transfer.HasIndex(row => new { row.LedgerId, row.TransactionAt, row.Id }).HasDatabaseName("ix_ledger_transfers_transaction");
        });
    }
}
