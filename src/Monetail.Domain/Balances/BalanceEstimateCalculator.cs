namespace Monetail.Domain.Balances;

/// <summary>1つの支払方法の基準残高に、確定順の取引金額を適用する。</summary>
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
}

public enum BalanceEstimateStatus { Calculated, NoData, Overflow }
