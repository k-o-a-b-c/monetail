namespace Monetail.Domain.Ledgers;

/// <summary>取得済みの家計簿ロールと人物対応で判定する。参加・対象の実在や情報の鮮度は呼出元が確認する。</summary>
public static class LedgerWriteRules
{
    public static bool CanStartPaymentRecord(LedgerRole? role, Guid? myPersonId) =>
        role == LedgerRole.Admin || role == LedgerRole.Editor && myPersonId.HasValue;

    public static bool CanWriteForPaymentOwner(LedgerRole? role, Guid? myPersonId, Guid ownerPersonId) =>
        role == LedgerRole.Admin || role == LedgerRole.Editor && myPersonId == ownerPersonId;

    public static bool CanRenamePerson(LedgerRole? role, Guid? myPersonId, Guid personId) =>
        role == LedgerRole.Admin || role is (LedgerRole.Editor or LedgerRole.Viewer) && myPersonId == personId;
}
