namespace Monetail.Domain.Balances;

public enum BalanceRegistrationAction { Save, Delete, NoOperation, RejectMemoOnly }

/// <summary>入力だけで残高・評価額の保存意図を決める。メモは正規化済みの有無を受け取る。</summary>
public static class BalanceRegistration
{
    public static BalanceRegistrationAction Decide(bool hasExisting, long? balance, long? valuation, bool hasMemo)
    {
        if (balance.HasValue || valuation.HasValue)
            return BalanceRegistrationAction.Save;
        if (hasMemo)
            return BalanceRegistrationAction.RejectMemoOnly;
        return hasExisting ? BalanceRegistrationAction.Delete : BalanceRegistrationAction.NoOperation;
    }

    /// <summary>保存する行について、取得済みの支払方法属性で評価額を登録できるか判定する。</summary>
    public static bool CanRecordValuation(bool allowsValuation, long? valuation) =>
        allowsValuation || valuation is null;
}
