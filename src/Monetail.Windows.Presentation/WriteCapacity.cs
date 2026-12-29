using Monetail.Windows.Client.Input;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation;

// 413で拒否された操作だけに適用する。サーバーの上限を推測せず、同じ量以上の再送を防ぐ。
internal sealed class WriteCapacity
{
    internal const string Reduce = "送信データ量が上限を超えています。入力を保持しています。容量を減らしてください。";
    internal const string FixedOrder = "送信データ量が上限を超えています。一覧に戻り、対象件数が減った後で並び順を変更してください。";
    internal const string Format = "通信形式に問題があります。";
    internal const string Unknown = "前回の保存結果は未確認です。元の要求を保持しています。";

    private int? rejectedBytes;
    public bool HasRejection => rejectedBytes.HasValue;
    public void Reject(int bytes) => rejectedBytes = bytes;
    public void Reset() => rejectedBytes = null;
    public bool Allows(int bytes) => rejectedBytes is not int limit || bytes < limit && bytes <= BusinessWriteSize.MaximumBytes;

    public bool AllowsMaster(string from, string to, Func<DateOnly?, DateOnly?, int> measure)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (!DateTimeInput.TryNormalizeDate(from, true, today, out var start) ||
            !DateTimeInput.TryNormalizeDate(to, true, today, out var end)) return false;
        try { return Allows(measure(start, end)); }
        catch (Exception error) when (error is PersonInputException or CategoryInputException or PaymentMethodInputException)
        {
            return false;
        }
    }
}
