# 共通再送記録のDB仕様（operation_requests）

[← 人物API・DBの入口](ledger-person-api.md)

外部契約は[業務APIの共通再送契約](specs/api/common/retries.md)、実装状況は[API実装台帳](specs/api/README.md)を正本とする。

<a id="作成結果が不明な場合の再送管理api実装済み"></a>
[結果不明時の再送契約](specs/api/common/retries.md#要求の識別再送)

<a id="共通の再送管理表apidb実装済み"></a>

## 共通の再送管理表

[業務成功再送記録DB正本](specs/db/features/operations.md#operation_requests)を参照する。

<a id="再送記録の保持条件apidb実装済み"></a>
[保持条件](specs/api/common/retries.md#成功記録保持)

<a id="レシート書込の再送保証dec-259apiclient実装済みwinui未接続"></a>
<a id="レシート書込の再送保証dec-259263"></a>
[レシート書込の再送保証](specs/api/features/receipts.md#7-整合性再送)

<a id="振替postputdeleteの再送保証api実装済み"></a>
<a id="振替postputdeleteの再送保証"></a>
[振替書込の再送保証](specs/api/features/transfers.md#7-整合性再送)

<a id="残高一括書込の再送"></a>
[残高API](specs/api/features/balances.md#7-整合性再送)・[残高DB](specs/db/features/balances.md)

<a id="支払メモ一括書込の再送"></a>
[支払メモAPI](specs/api/features/payment-memos.md#7-整合性再送)・[支払メモDB](specs/db/features/payment-memos.md)
