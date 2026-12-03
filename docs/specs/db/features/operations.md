# 業務成功再送記録DB

[共通DB](../common.md) · [業務API共通再送契約](../../api/common/retries.md) · [業務DB実装台帳](../implementation/business.md)

## operation_requests

業務APIの再送対象操作の成功記録を保持する。[認証・アカウント管理の再送記録](../auth/accounts.md)とは分離する。

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `request_id` | TEXT | 不可 | Client発行の要求UUID・PK |
| `operation_type` | TEXT | 不可 | 操作種別 |
| `actor_auth_user_id` | TEXT | 不可 | 操作者の認証アカウントID |
| `request_hash` | BLOB | 不可 | 正規化済み要求のSHA-256照合値（32バイト） |
| `result_id` | TEXT | 不可 | 作成結果・更新削除対象等のID |
| `created_at_utc` | TEXT | 不可 | 成功記録UTC日時 |

- FK: `actor_auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- 索引: PK・FKに必要な索引のみ。

`result_id` にはFKを設定せず、処理対象の削除を妨げない。同一要求IDの別行を作らない。

ハッシュの保存・比較は[共通DB](../common.md#ハッシュの保存)に従う。対象範囲（家計簿等）・各機能の契約に従って正規化した入力を照合値に含める。操作者と操作種別も照合する。操作種別、正規化、再送対象と応答は共通再送契約および個別APIを参照する。

## 保存・保持時の整合性

- 成功記録の確定・保持期間・再送時の動作は[共通再送契約](../../api/common/retries.md#成功記録保持)および個別APIに従う。同時再送は書込トランザクションと要求IDのPKで整合させる。成功済み同一要求の再送で成功記録を書き換えない。
- 独立した処理中・失敗状態列や応答本文・機能別入力列は設けない。
- 残高・支払メモの一括書込（`balance.batch` / `payment_memo.batch`）では `result_id` に家計簿IDを保存し、個別ID・応答本文を保持する専用表を設けない。
