using Monetail.Domain.Transfers;

namespace Monetail.Domain.Balances;

/// <summary>同じ家計簿の保存済みデータから、指定した支払方法の日末残高を推算する。</summary>
public static class BalanceEstimateCalculator
{
    public static (BalanceEstimateStatus Status, long? Amount) Calculate(Guid paymentMethodId, DateOnly day,
        IEnumerable<RecordedBalance> balances, IEnumerable<ReceiptBalanceEntry> receipts, IEnumerable<TransferBalanceEntry> transfers)
    {
        var basis = balances
            .Where(row => row.PaymentMethodId == paymentMethodId && row.Day < day && row.Amount.HasValue)
            .MaxBy(row => row.Day);
        var balance = basis?.Amount ?? 0;
        var hasData = basis is not null;

        bool InPeriod(DateTime at)
        {
            var date = DateOnly.FromDateTime(at);
            return date <= day && (basis is null || date > basis.Day);
        }

        var receiptDeltas = receipts
            .Where(row => row.PaymentMethodId == paymentMethodId && InPeriod(row.TransactionAt))
            .Select(row => (row.Id, row.TransactionAt, IsTransfer: false, Delta: -(long)row.TotalAmount));
        var transferDeltas = transfers
            .Where(row => (row.Movement.FromPaymentMethodId == paymentMethodId || row.Movement.ToPaymentMethodId == paymentMethodId)
                && InPeriod(row.TransactionAt))
            .Select(row => (row.Id, row.TransactionAt, IsTransfer: true, Delta: (long)(row.Movement.FromPaymentMethodId == paymentMethodId
                ? row.Movement.FromBalanceDelta : row.Movement.ToBalanceDelta)));

        // D形式のUUIDを同じ大文字・小文字で保存したときのBINARY順は、Guidの順序と同じ。
        foreach (var entry in receiptDeltas.Concat(transferDeltas)
            .OrderBy(row => row.TransactionAt).ThenBy(row => row.IsTransfer).ThenBy(row => row.Id))
        {
            try
            {
                balance = checked(balance + entry.Delta);
            }
            catch (OverflowException)
            {
                return (BalanceEstimateStatus.Overflow, null);
            }
            hasData = true;
        }

        return hasData ? (BalanceEstimateStatus.Calculated, balance) : (BalanceEstimateStatus.NoData, null);
    }
}

public enum BalanceEstimateStatus { Calculated, NoData, Overflow }

public sealed record RecordedBalance(Guid PaymentMethodId, DateOnly Day, long? Amount);
public sealed record ReceiptBalanceEntry(Guid Id, DateTime TransactionAt, Guid PaymentMethodId, int TotalAmount);
public sealed record TransferBalanceEntry(Guid Id, DateTime TransactionAt, TransferMovement Movement);
