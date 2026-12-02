# 共通再送記録のDB仕様（operation_requests）

[← 人物API・DBの入口](ledger-person-api.md)

外部契約は[業務APIの共通再送契約](specs/api/common/retries.md)、実装状況は[API実装台帳](specs/api/README.md)を正本とする。

<a id="作成結果が不明な場合の再送管理api実装済み"></a>
[結果不明時の再送契約](specs/api/common/retries.md#要求の識別再送)

<a id="共通の再送管理表apidb実装済み"></a>

## 共通の再送管理表

共通の要求記録表`operation_requests`を使う。6列の物理保存項目は以下のとおり。

| 列名 | 型 | 用途 |
| --- | --- | --- |
| `request_id` | TEXT（UUID・主キー） | クライアントが対象操作ごとに発行し、同じ操作の再送では同じ値を送る。人物そのもののUUIDとは別 |
| `operation_type` | TEXT | `ledger.create`・`person.create`等で処理の種類を区別する |
| `actor_auth_user_id` | TEXT | サーバーが検証済みログイン情報から設定し、誰の要求かを照合する |
| `request_hash` | BLOB NOT NULL | 正規化した要求内容から作るSHA-256の照合値。処理の対象範囲と、各機能の契約に従って正規化した名前・期間等を含め、同じ要求IDで別内容が送られたことを識別する |
| `result_id` | TEXT | 作成結果または更新・削除対象のID。残高・支払メモ一括書込では家計簿IDを保持する。各機能が現在の権限で結果を判断する |
| `created_at_utc` | TEXT（UTC日時） | 要求のUTC記録日時。自動削除の期限には使わない |

- 要求IDを主キーにして同じIDの別行を作らない。照合対象に家計簿等の範囲を含め、正規化した要求のSHA-256照合値を[共通DB仕様](specs/db/common.md#ハッシュの保存)の形式で保持する。機能別の入力列や応答本文を追加しない。
- 成功時のみ業務データと同一トランザクションで記録し、独立した「処理中」「失敗」等の状態列を設けない。同時再送はトランザクションと要求IDの主キーで整合させる。
- `result_id` は処理履歴として保持し、対象の削除を止めるFKを設けない。記録は無期限保持する。認証側から家計簿側への依存は作らない。
- 操作種類は個別APIの再送契約に従う。残高・支払メモの一括書込は家計簿IDを結果IDに保持し、個別ID・応答本文の専用表を設けない。

<a id="再送記録の保持条件apidb実装済み"></a>
[保持条件](specs/api/common/retries.md#成功記録保持)

<a id="レシート書込の再送保証dec-259apiclient実装済みwinui未接続"></a>
<a id="レシート書込の再送保証dec-259263"></a>
[レシート書込の再送保証](specs/api/features/receipts.md#7-整合性再送)

<a id="振替postputdeleteの再送保証api実装済み"></a>
<a id="振替postputdeleteの再送保証"></a>
[振替書込の再送保証](specs/api/features/transfers.md#7-整合性再送)

<a id="残高一括書込の再送"></a>
[残高API](specs/api/features/balances.md#7-整合性再送)・[残高DB](ledger-balance-db.md)

<a id="支払メモ一括書込の再送"></a>
[支払メモAPI](specs/api/features/payment-memos.md#7-整合性再送)・[支払メモDB](ledger-payment-memo-db.md)
