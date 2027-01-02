using System.Globalization;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Lists;

namespace Monetail.Windows.Presentation.Inspections;

public enum InspectionKind { Receipts, Balances }

public abstract record InspectionItem(string PaymentName)
{
    public abstract string DateText { get; }
}

public sealed record ReceiptInspectionItem(ReceiptInspectionRow Row, string Payment) : InspectionItem(Payment)
{
    public Guid ReceiptId => Row.ReceiptId;
    public override string DateText => Row.TransactionAt.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
    public string ShopName => Row.ShopName;
    public string ShopLocation => Row.ShopLocation ?? "";
    public string Memo => Row.Memo ?? "";
    public string AmountText => Row.TotalAmount.ToString("N0", CultureInfo.CurrentCulture);
    public string Reasons => !Row.HasUnassignedDetail ? "仮登録" :
        Row.IsProvisional ? "仮登録・対象人物0人" : "対象人物0人";
}

public sealed record BalanceInspectionItem(BalanceInspectionRow Row, string Payment) : InspectionItem(Payment)
{
    public DateOnly Date => Row.Date;
    public Guid PaymentMethodId => Row.PaymentMethodId;
    public override string DateText => Date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
    public string RecordedText => Row.Balance.ToString("N0", CultureInfo.CurrentCulture);
    public string EstimatedText => Row.EstimatedBalance.ToString("N0", CultureInfo.CurrentCulture);
    // 両方がInt64の範囲内でも差額は超え得る。表示用の差だけを拡張する。
    public string DifferenceText => ((Int128)Row.Balance - Row.EstimatedBalance)
        .ToString("+#,0;-#,0;0", CultureInfo.CurrentCulture);
}

/// <summary>表示中の点検一覧だけを取得する。主画面の検索条件・金額や編集状態は保持しない。</summary>
public sealed class InspectionViewModel(Guid ledgerId, MonetailApiClient api, InspectionKind kind = InspectionKind.Receipts)
    : CursorListViewModel<InspectionItem, (Guid, DateOnly)>
{
    public InspectionKind Kind { get; private set; } = kind;
    protected override bool HasQuery => true;
    protected override bool UsesViewport => false;
    public override string ErrorText => RecordReadError.Describe(Failure,
        Failure is ReportRequestException error ? error.StatusCode : (Failure as LedgerRequestException)?.StatusCode);

    public Task RefreshAsync(CancellationToken token = default)
    {
        ResetPages();
        return ReadAsync(false, token);
    }

    public Task SelectKindAsync(InspectionKind selected, CancellationToken token = default)
    {
        if (Kind == selected)
            return Task.CompletedTask;
        Kind = selected;
        OnPropertyChanged(nameof(Kind));
        return RefreshAsync(token);
    }

    public void MastersChanged()
    {
        if (api.LedgerPermissions(ledgerId)?.CurrentRole is not null)
            return;
        // 継続取得の途中であっても失権確認を妨げず、表示行とその続き位置は同時に消去する。
        ClearRows();
        NotifyState();
    }

    protected override (Guid, DateOnly) RowId(InspectionItem row) => row switch
    {
        ReceiptInspectionItem receipt => (receipt.ReceiptId, default),
        BalanceInspectionItem balance => (balance.PaymentMethodId, balance.Date),
        _ => throw new InvalidOperationException()
    };

    protected override async Task<CursorPage<InspectionItem>> LoadPageAsync(string? cursor, CancellationToken token)
    {
        if (api.LedgerPermissions(ledgerId) is null)
            await api.GetLedgerAsync(ledgerId, token);
        if (Kind == InspectionKind.Receipts)
        {
            var page = await api.GetReceiptInspectionAsync(ledgerId, cursor, token);
            return new(page.Rows.Select(r => new ReceiptInspectionItem(r, Name(r.PaymentMethodName, r.OwnerPersonId, r.OwnerName))), page.NextCursor);
        }
        var balances = await api.GetBalanceInspectionAsync(ledgerId, cursor, token);
        return new(balances.Rows.Select(r => new BalanceInspectionItem(r, Name(r.PaymentMethodName, r.OwnerPersonId, r.OwnerName))), balances.NextCursor);

        string Name(string method, Guid owner, string ownerName) => MonetailApiClient.FormatPaymentName(method,
            api.LedgerPermissions(ledgerId)?.MyPersonId == owner ? null : ownerName);
    }

    protected override ReadFailure ClassifyFailure(Exception error) => error is ReportRequestException request
        ? RecordReadError.ClassifyRequest(request.StatusCode, request.Code)
        : RecordReadError.Classify(error);
}
