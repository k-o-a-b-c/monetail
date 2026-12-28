using Monetail.Domain.Transfers;

namespace Monetail.Domain.Balances;

/// <summary>同じ家計簿の保存済みデータから、指定した支払方法の日末残高を推算する。</summary>
public sealed class BalanceEstimateCalculator(long? initialBalance)
{
    public BalanceEstimateStatus Status { get; private set; } =
        initialBalance.HasValue ? BalanceEstimateStatus.Calculated : BalanceEstimateStatus.NoData;
    public long? Amount { get; private set; } = initialBalance;

    /// <summary>確定順に一件ずつ適用する。先にInt64へ拡張し、途中の超過を後続取引で相殺しない。</summary>
    public void Apply(int amount, bool subtract)
    {
        if (Status == BalanceEstimateStatus.Overflow)
            return;
        try
        {
            var current = Amount.GetValueOrDefault();
            Amount = subtract ? checked(current - amount) : checked(current + amount);
            Status = BalanceEstimateStatus.Calculated;
        }
        catch (OverflowException)
        {
            Status = BalanceEstimateStatus.Overflow;
            Amount = null;
        }
    }

    public static (BalanceEstimateStatus Status, long? Amount) Calculate(Guid paymentMethodId, DateOnly day,
        IEnumerable<RecordedBalance> balances, IEnumerable<ReceiptBalanceEntry> receipts, IEnumerable<TransferBalanceEntry> transfers)
    {
        var basis = balances
            .Where(row => row.PaymentMethodId == paymentMethodId && row.Day < day && row.Amount.HasValue)
            .MaxBy(row => row.Day);
        var estimate = new BalanceEstimateCalculator(basis?.Amount);

        bool InPeriod(DateTime at)
        {
            var date = DateOnly.FromDateTime(at);
            return date <= day && (basis is null || date > basis.Day);
        }

        var receiptDeltas = receipts
            .Where(row => row.PaymentMethodId == paymentMethodId && InPeriod(row.TransactionAt))
            .Select(row => (row.Id, row.TransactionAt, IsTransfer: false, Amount: row.TotalAmount, Subtract: true));
        var transferDeltas = transfers
            .Where(row => (row.Movement.FromPaymentMethodId == paymentMethodId || row.Movement.ToPaymentMethodId == paymentMethodId)
                && InPeriod(row.TransactionAt))
            .Select(row => (row.Id, row.TransactionAt, IsTransfer: true, row.Movement.Amount,
                Subtract: row.Movement.FromPaymentMethodId == paymentMethodId));

        // D形式のUUIDを同じ大文字・小文字で保存したときのBINARY順は、Guidの順序と同じ。
        foreach (var entry in receiptDeltas.Concat(transferDeltas)
            .OrderBy(row => row.TransactionAt).ThenBy(row => row.IsTransfer).ThenBy(row => row.Id))
        {
            estimate.Apply(entry.Amount, entry.Subtract);
            if (estimate.Status == BalanceEstimateStatus.Overflow)
                break;
        }

        return (estimate.Status, estimate.Amount);
    }
}

public enum BalanceEstimateStatus { Calculated, NoData, Overflow }

public sealed record RecordedBalance(Guid PaymentMethodId, DateOnly Day, long? Amount);
public sealed record ReceiptBalanceEntry(Guid Id, DateTime TransactionAt, Guid PaymentMethodId, int TotalAmount);
public sealed record TransferBalanceEntry(Guid Id, DateTime TransactionAt, TransferMovement Movement);
