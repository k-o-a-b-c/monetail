using Monetail.Windows.Client.Transport;
using Monetail.Windows.Client.Receipts;
using Monetail.Domain.Text;
using Monetail.Domain.Transfers;

namespace Monetail.Windows.Client.Ledgers;

/// <summary>年月・人物・支払方法だけを共用し、店名/振替名の下書きと確定を混同しない。</summary>
public sealed class RecordSearchState(DateOnly today)
{
    public ReceiptSearchState Receipts { get; } = new(today);
    public string TransferText { get; set; } = "";
    public string AppliedTransferName { get; private set; } = "";
    public bool ApplySharedText(string text)
    {
        if (!Receipts.ApplyMonthText()) return false;
        Receipts.ShopText = text;
        Receipts.ApplyText();
        TransferText = AppliedTransferName = text;
        return true;
    }
    public void ApplySavedReceipt(ReceiptSnapshot saved, PaymentMethodsInfo methods)
    {
        Receipts.SelectMonth(DateOnly.FromDateTime(saved.TransactionAt));
        var owner = methods.PaymentMethods.FirstOrDefault(method => method.PaymentMethodId == saved.PaymentMethodId)?.OwnerPersonId;
        if (Receipts.OwnerPersonId != owner) Receipts.OwnerPersonId = null;
        if (Receipts.PaymentMethodId != saved.PaymentMethodId) Receipts.PaymentMethodId = null;
        ApplySharedText(SearchText.Contains(saved.ShopName, Receipts.AppliedShop) ? Receipts.AppliedShop : "");
    }
    public void ApplySavedTransfer(TransferSnapshot saved, PaymentMethodsInfo methods)
    {
        Receipts.SelectMonth(DateOnly.FromDateTime(saved.TransactionAt));
        var from = methods.PaymentMethods.FirstOrDefault(method => method.PaymentMethodId == saved.FromPaymentMethodId);
        var to = methods.PaymentMethods.FirstOrDefault(method => method.PaymentMethodId == saved.ToPaymentMethodId);
        var matches = TransferSearchFilter.Match((saved.FromPaymentMethodId, from?.OwnerPersonId), (saved.ToPaymentMethodId, to?.OwnerPersonId),
            Receipts.OwnerPersonId, Receipts.PaymentMethodId);
        if (!matches.OwnerMatches) Receipts.OwnerPersonId = null;
        if (!matches.PaymentMethodMatches) Receipts.PaymentMethodId = null;
        ApplySharedText(SearchText.Contains(saved.Name, AppliedTransferName) ? AppliedTransferName : "");
    }
    public BalanceListQuery BalanceQuery() => new(Receipts.AllPeriods ? "all" : Receipts.AppliedMonth, Receipts.OwnerPersonId, Receipts.PaymentMethodId);
    public TransferListQuery TransferQuery() => new(Receipts.AllPeriods ? "all" : Receipts.AppliedMonth, Receipts.OwnerPersonId, Receipts.PaymentMethodId, AppliedTransferName);
}
