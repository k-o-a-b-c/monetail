using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Ledgers;

namespace Monetail.Api.Persistence;

/// <summary>API全体の現在の保存モデルを管理する。</summary>
public sealed class ApiDbContext(DbContextOptions<ApiDbContext> options)
    : AuthDbContext(options)
{
    /// <summary>API専用のSQLite接続を構成する。</summary>
    public static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseSqlite(connectionString);

    /// <summary>ホストの業務モデルとOAuthクライアントの初期値を設定する。</summary>
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        DesktopOAuthModel.Configure(builder);
        LedgerModel.Configure(builder);
        LedgerCategoryModel.Configure(builder);
        Monetail.Api.Features.Monetail.Receipts.LedgerReceiptModel.Configure(builder);
        Monetail.Api.Features.Monetail.Transfers.LedgerTransferModel.Configure(builder);
        Monetail.Api.Features.Monetail.Taxes.TaxModel.Configure(builder);
    }
}
