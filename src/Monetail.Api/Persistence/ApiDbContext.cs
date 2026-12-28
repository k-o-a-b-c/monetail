using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Ledgers;

namespace Monetail.Api.Persistence;

/// <summary>API全体の現在の保存モデルを管理する。</summary>
public sealed class ApiDbContext(DbContextOptions<ApiDbContext> options)
    : AuthDbContext(options)
{
    // SQLiteの日時TEXTはKindを保持しない。読取時だけUTCを設定し、保存値は変えない。
    internal static readonly ValueConverter<DateTime, DateTime> UtcDateTime =
        new(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

    /// <summary>API専用のSQLite接続を構成する。</summary>
    public static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseSqlite(connectionString);

    /// <summary>ホストの業務モデルとOAuthクライアントの初期値を設定する。</summary>
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        DesktopOAuthModel.Configure(builder);
        LedgerModel.Configure(builder);
        Monetail.Api.Features.Monetail.Balances.LedgerBalanceModel.Configure(builder);
        Monetail.Api.Features.Monetail.PaymentMemos.LedgerPaymentMemoModel.Configure(builder);
        LedgerCategoryModel.Configure(builder);
        Monetail.Api.Features.Monetail.Receipts.LedgerReceiptModel.Configure(builder);
        Monetail.Api.Features.Monetail.Transfers.LedgerTransferModel.Configure(builder);
        Monetail.Api.Features.Monetail.Taxes.TaxModel.Configure(builder);
    }
}
