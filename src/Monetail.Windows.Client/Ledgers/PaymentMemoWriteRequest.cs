using Monetail.Domain.Text;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Ledgers;

public sealed record PaymentMemoWriteRow(Guid PaymentMethodId, DateOnly? CheckDate, string? Memo, Guid? Revision);

/// <summary>再送は最初に送った変更行・配列順・要求IDで行う。</summary>
public sealed class PaymentMemoWriteRequest
{
    public Guid LedgerId { get; }
    public Guid RequestId { get; } = Guid.NewGuid();
    public int BodyByteCount => Body.Length;
    internal byte[] Body { get; }
    private readonly int rowCount;

    private PaymentMemoWriteRequest(Guid ledgerId, IReadOnlyList<PaymentMemoWriteRow> rows)
    {
        if (ledgerId == Guid.Empty)
            throw new ArgumentException("家計簿IDが不正です。", nameof(ledgerId));
        if (rows.Count == 0)
            throw new ArgumentException("変更行を指定してください。", nameof(rows));

        var changes = new PaymentMemoWriteRow[rows.Count];
        var ids = new HashSet<Guid>();
        for (var i = 0; i < changes.Length; i++)
        {
            var row = rows[i];
            if (row is null || row.PaymentMethodId == Guid.Empty || !ids.Add(row.PaymentMethodId) ||
                row.Revision == Guid.Empty || !SavedText.TryNormalize(row.Memo, false, out var memo))
                throw new ArgumentException($"paymentMemos[{i}] の入力を確認してください。", nameof(rows));
            changes[i] = row with { Memo = memo };
        }
        LedgerId = ledgerId;
        rowCount = changes.Length;
        Body = BusinessWriteSize.Serialize(new { paymentMemos = changes });
    }

    public static PaymentMemoWriteRequest Create(Guid ledgerId, IReadOnlyList<PaymentMemoWriteRow> rows) => new(ledgerId, rows);

    internal bool AcceptsConflict(string code, string field)
    {
        if (code != "revision_conflict")
            return false;
        // 未登録として送った行も、別の操作で登録済みなら版競合する。
        for (var i = 0; i < rowCount; i++)
            if (field == $"paymentMemos[{i}].revision")
                return true;
        return false;
    }
}
