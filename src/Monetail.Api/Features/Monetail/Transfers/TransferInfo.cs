using System.Globalization;

namespace Monetail.Api.Features.Monetail.Transfers;

/// <summary>詳細GETの8項目。監査列やマスタ名称を公開しない。</summary>
public sealed record TransferInfo(string TransferId, string TransactionAt, string Name,
    string FromPaymentMethodId, string ToPaymentMethodId, int Amount, string? Memo, string Revision)
{
    internal static TransferInfo From(LedgerTransfer row) =>
        new(row.Id.ToString("D"), row.TransactionAt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
            row.Name, row.FromPaymentMethodId.ToString("D"), row.ToPaymentMethodId.ToString("D"), row.Amount,
            row.Memo == "" ? null : row.Memo, row.Revision.ToString("D"));
}
