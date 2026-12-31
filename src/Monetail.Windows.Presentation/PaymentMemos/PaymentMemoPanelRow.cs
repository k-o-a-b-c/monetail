using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Monetail.Domain.Balances;
using Monetail.Domain.Text;
using Monetail.Windows.Client.Input;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.PaymentMemos;

public sealed class PaymentMemoPanelRow : ObservableObject
{
    private readonly PaymentMemoPanelViewModel panel;
    internal PaymentMemoInfo? Saved { get; }
    public Guid PaymentMethodId { get; }
    private string dateText, memo;
    private DateOnly? confirmed;
    private bool dateInvalid;
    internal bool Owned, InPeriod, Missing, Ended;
    internal string Name = "";
    public string PaymentName => InPeriod || Missing ? Name : Name + "（期間外）";
    public bool CanEdit => Owned && !Ended && panel.Editable;
    public string? DeniedReason => !IsDirty || Owned && !Ended ? null : Missing ? "支払方法が削除されています。" : "この変更を保存する権限がありません。";
    public bool CanDiscard => DeniedReason is not null && panel.AllowDiscard;
    internal PaymentMemoPanelRow(PaymentMemoPanelViewModel panel, Guid id, PaymentMemoInfo? saved)
    {
        this.panel = panel;
        PaymentMethodId = id;
        Saved = saved;
        confirmed = saved?.CheckDate;
        dateText = DateTimeInput.FormatDate(confirmed);
        memo = saved?.Memo ?? "";
    }
    public string DateText
    {
        get => dateText;
        set
        {
            if (!CanEdit || !SetProperty(ref dateText, value ?? "")) return;
            dateInvalid = false;
            panel.InputChanged(this);
        }
    }
    public string Memo
    {
        get => memo;
        set { if (CanEdit && SetProperty(ref memo, value ?? "")) panel.InputChanged(this); }
    }
    public void CommitDate()
    {
        if (!CanEdit) return;
        dateInvalid = !ParseDate(out var value);
        if (!dateInvalid)
        {
            confirmed = value;
            dateText = DateTimeInput.FormatDate(value);
        }
        panel.InputChanged(this);
    }
    public void SetToday()
    {
        if (!CanEdit) return;
        dateText = DateTimeInput.FormatDate(panel.Today);
        CommitDate();
    }
    public void Discard()
    {
        if (!CanDiscard) return;
        confirmed = Saved?.CheckDate;
        dateText = DateTimeInput.FormatDate(confirmed);
        memo = Saved?.Memo ?? "";
        dateInvalid = Ended = false;
        panel.RowDiscarded();
    }
    private bool ParseDate(out DateOnly? value) => DateTimeInput.TryNormalizeDate(dateText, true, panel.Today, out value);
    public string? DateError => dateInvalid ? "確認日を正しく入力してください。" : null;
    public string? MemoError => SavedText.TryNormalize(memo, false, out _) ? null : "メモは100文字以内で入力してください。";
    public bool IsUnchecked => confirmed != panel.Today;
    public bool IsDirty => !ParseDate(out var date) || date != Saved?.CheckDate ||
        !SavedText.TryNormalize(memo, false, out var normalized) || normalized != Saved?.Memo;
    internal bool CanWrite => Owned && !Ended && ParseDate(out _) && MemoError is null;
    internal PaymentMemoWriteRow ToWrite()
    {
        ParseDate(out var date);
        SavedText.TryNormalize(memo, false, out var text);
        return new(PaymentMethodId, date, text, Saved?.Revision);
    }
    internal BalanceEstimateInfo? Estimate;
    public string EstimateText => !InPeriod ? "" : panel.EstimatesLoading ? "取得中" : panel.EstimateError is not null ? "取得失敗" :
        Estimate?.Status == BalanceEstimateStatus.Overflow ? "範囲超過" : Estimate?.Amount?.ToString("N0", CultureInfo.InvariantCulture) ?? "—";
    internal void Refresh() => OnPropertyChanged(string.Empty);
}
