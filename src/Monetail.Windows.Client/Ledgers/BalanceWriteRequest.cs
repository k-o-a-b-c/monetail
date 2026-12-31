using System.Globalization;
using Monetail.Domain.Balances;
using Monetail.Domain.Text;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Ledgers;

public sealed record BalanceWriteRow(Guid? BalanceId, DateOnly Date, Guid PaymentMethodId, long? Balance,
    long? ValuationAmount, string? Memo, Guid? Revision);

/// <summary>明示再送では要求ID・変更行の順序・正規化後の本文を作り直さない。</summary>
public sealed class BalanceWriteRequest
{
    public Guid RequestId { get; } = Guid.NewGuid();
    public Guid LedgerId { get; }
    public int BodyByteCount => Body.Length;
    internal byte[] Body { get; }
    private readonly BalanceWriteRow[] rows;

    private BalanceWriteRequest(Guid ledgerId, IReadOnlyList<BalanceWriteRow> input)
    {
        if (ledgerId == Guid.Empty) throw new ArgumentException("家計簿IDが不正です。", nameof(ledgerId));
        if (input.Count == 0) throw new ArgumentException("変更行を指定してください。", nameof(input));
        LedgerId = ledgerId;
        rows = new BalanceWriteRow[input.Count];
        var ids = new HashSet<Guid>();
        for (var i = 0; i < rows.Length; i++)
        {
            var row = input[i];
            if (row is null || row.PaymentMethodId == Guid.Empty || row.BalanceId == Guid.Empty || row.Revision == Guid.Empty ||
                row.BalanceId.HasValue != row.Revision.HasValue || row.BalanceId is { } id && !ids.Add(id) ||
                !SavedText.TryNormalize(row.Memo, false, out var memo) ||
                BalanceRegistration.Decide(row.BalanceId.HasValue, row.Balance, row.ValuationAmount, memo is not null) == BalanceRegistrationAction.RejectMemoOnly)
                throw new ArgumentException($"balances[{i}] の入力を確認してください。", nameof(input));
            rows[i] = row with { Memo = memo };
        }
        Body = BusinessWriteSize.Serialize(new { balances = rows.Select(row => new
        {
            row.BalanceId, row.Date, row.PaymentMethodId, Balance = row.Balance?.ToString(CultureInfo.InvariantCulture),
            ValuationAmount = row.ValuationAmount?.ToString(CultureInfo.InvariantCulture), row.Memo, row.Revision
        }) });
    }

    public static BalanceWriteRequest Create(Guid ledgerId, IReadOnlyList<BalanceWriteRow> rows) => new(ledgerId, rows);

    // 実際に送った行と元の登録残高だけを比較する。入力中の評価額・メモや再送後の画面には依存しない。
    public IReadOnlyList<Guid> ChangedEstimateMethods(IReadOnlyList<BalanceInfo> original, DateOnly target)
    {
        var saved = original.ToDictionary(row => row.PaymentMethodId);
        var changed = new List<Guid>();
        foreach (var row in rows)
        {
            saved.TryGetValue(row.PaymentMethodId, out var before);
            if (before?.Balance == row.Balance && (row.Balance is null || before?.Date == row.Date))
                continue;
            // 対象日と同日の登録残高はその日の推算の起点にならない。
            if (before is { Balance: not null } && before.Date < target || row.Balance.HasValue && row.Date < target)
                changed.Add(row.PaymentMethodId);
        }
        return changed;
    }

    // 通知に使う行位置は、現在の画面ではなく実際に送った変更行と照合する。
    internal bool AcceptsConflict(string code, string field)
    {
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (code == "revision_conflict" && row.Revision.HasValue && field == $"balances[{i}].revision" ||
                code == "duplicate_balance" && (row.Balance.HasValue || row.ValuationAmount.HasValue) && field == $"balances[{i}]")
                return true;
        }
        return false;
    }
}
