using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Monetail.Domain.Balances;
using Monetail.Domain.Text;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Balances;

public sealed class BalanceEditorRow : ObservableObject
{
    private readonly BalanceEditorViewModel editor;
    internal BalanceInfo? Saved { get; }
    public Guid PaymentMethodId { get; }
    public string OwnerName { get; internal set; } = "";
    public string PaymentName { get; internal set; } = "";
    public bool HasValuation { get; internal set; }
    internal bool InPeriod { get; set; }
    internal bool Owned { get; set; }
    internal bool HasInput => balance.Length != 0 || valuation.Length != 0 || memo.Length != 0;
    public bool CanEdit => Owned && editor.CanEditInputs;
    public bool ShowValuation => HasValuation || valuation.Length != 0;

    private string balance, valuation, memo;
    private long? confirmedBalance;
    public string BalanceText { get => balance; set => Edit(ref balance, value, nameof(BalanceText)); }
    public string ValuationText { get => valuation; set => Edit(ref valuation, value, nameof(ValuationText)); }
    public string Memo { get => memo; set => Edit(ref memo, value, nameof(Memo)); }

    internal BalanceEditorRow(BalanceEditorViewModel editor, Guid payment, BalanceInfo? saved)
    {
        this.editor = editor;
        PaymentMethodId = payment;
        Saved = saved;
        balance = Format(saved?.Balance);
        valuation = Format(saved?.ValuationAmount);
        memo = saved?.Memo ?? "";
        confirmedBalance = saved?.Balance;
    }

    private static string Format(long? number) => number?.ToString("N0", CultureInfo.InvariantCulture) ?? "";
    private static bool Parse(string text, out long? number)
    {
        number = null;
        if (text.Length == 0) return true;
        // 自分で整形した3桁区切りだけを許可する。TryParse単独では「1,,2」も受理する。
        if (text.Contains('\0') || !long.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed)
            || text.Contains(',') && Format(parsed) != text) return false;
        number = parsed;
        return true;
    }

    private void Edit(ref string field, string? value, string property)
    {
        if (!CanEdit || !SetProperty(ref field, value ?? "", property)) return;
        if (property == nameof(BalanceText)) confirmedBalance = null;
        editor.RowChanged(this);
    }
    internal void Refresh() => OnPropertyChanged(string.Empty);
    public void BeginAmountEdit(bool valuation)
    {
        if (!CanEdit) return;
        ref var field = ref (valuation ? ref this.valuation : ref balance);
        if (Parse(field, out var amount) && field.Contains(','))
            SetProperty(ref field, amount?.ToString(CultureInfo.InvariantCulture) ?? "", valuation ? nameof(ValuationText) : nameof(BalanceText));
    }
    public void FormatAmounts()
    {
        if (!CanEdit) return;
        if (Parse(balance, out var amount))
        {
            confirmedBalance = amount;
            balance = Format(amount);
        }
        if (Parse(valuation, out var valued)) valuation = Format(valued);
        Refresh();
    }

    public string? BalanceError => Parse(balance, out _) ? null : "残高は64ビットの符号付き整数で入力してください。";
    public string? ValuationError => !Parse(valuation, out var amount) ? "評価額は64ビットの符号付き整数で入力してください。" :
        !BalanceRegistration.CanRecordValuation(HasValuation, amount) ? "この支払方法は評価額なしに設定されています。" : null;
    public string? MemoError => !SavedText.TryNormalize(memo, false, out var text) ? "メモは100文字以内で入力してください。" :
        Parse(balance, out var amount) && Parse(valuation, out var value) &&
        BalanceRegistration.Decide(Saved is not null, amount, value, text is not null) == BalanceRegistrationAction.RejectMemoOnly ? "メモだけでは登録できません。" : null;
    public string? PeriodError => editor.Date.HasValue && !InPeriod && (balance.Length != 0 || valuation.Length != 0)
        ? "登録日が支払方法または所有者の有効期間外です。" : null;
    internal bool Valid => BalanceError is null && ValuationError is null && MemoError is null && PeriodError is null;
    internal bool ContainsAmount => balance.Length != 0 || valuation.Length != 0;

    internal bool Changed(DateOnly date)
    {
        if (!Parse(balance, out var amount) || !Parse(valuation, out var value) || !SavedText.TryNormalize(memo, false, out var text)) return true;
        return Saved is null ? amount is not null || value is not null || text is not null :
            date != Saved.Date || amount != Saved.Balance || value != Saved.ValuationAmount || text != Saved.Memo;
    }
    internal BalanceWriteRow WriteRow(DateOnly date)
    {
        Parse(balance, out var amount);
        Parse(valuation, out var value);
        SavedText.TryNormalize(memo, false, out var text);
        return new(Saved?.BalanceId, date, PaymentMethodId, amount, value, text, Saved?.Revision);
    }

    internal BalanceEstimateInfo? Estimate { get; set; }
    private long? Calculated => Estimate?.Status == BalanceEstimateStatus.Calculated && editor.HasEstimates && editor.DateIsConfirmed ? Estimate.Amount : null;
    public string EstimateText => editor.EstimateFailed ? "取得失敗" : !editor.DateIsConfirmed ? "—" : editor.EstimateLoading ? "取得中" :
        Estimate?.Status == BalanceEstimateStatus.Overflow ? "範囲超過" : Calculated is long value ? Format(value) : "—";
    public bool CanApplyEstimate => CanEdit && InPeriod && Calculated.HasValue;
    public bool HasDifference => Calculated.HasValue && confirmedBalance.HasValue && confirmedBalance != Calculated && BalanceError is null;
    public void ApplyEstimate()
    {
        if (!CanApplyEstimate) return;
        BalanceText = Format(Calculated);
        confirmedBalance = Calculated;
        Refresh();
    }
}
