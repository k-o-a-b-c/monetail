# 支払メモDB

[共通DB](../common.md) · [支払メモの業務仕様](../../business/features/payment-memos.md) · [支払メモAPI](../../api/features/payment-memos.md) · [推算残高API](../../api/features/balance-estimates.md) · [業務DB実装台帳](../implementation/business.md)

## ledger_payment_memos

支払方法ごとの最新の確認日・メモを保持する。独立した支払メモID、変更履歴、推算残高、所有人物、表示順は保存しない。

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `ledger_id` | TEXT | 不可 | 家計簿ID |
| `payment_method_id` | TEXT | 不可 | 支払方法ID |
| `check_date` | TEXT | 可 | 確認日 |
| `memo` | TEXT | 可 | 正規化済みメモ |
| `revision` | TEXT | 不可 | 行更新版 |
| `created_by_auth_user_id` | TEXT | 不可 | 作成者の認証アカウントID |
| `created_at_utc` | TEXT | 不可 | 作成UTC日時 |
| `updated_by_auth_user_id` | TEXT | 不可 | 最終更新者の認証アカウントID |
| `updated_at_utc` | TEXT | 不可 | 最終更新UTC日時 |

- PK: `(ledger_id, payment_method_id)`。
- FK: `ledger_id` → `ledgers(id)`、ON DELETE RESTRICT。
- FK: `(ledger_id, payment_method_id)` → `ledger_payment_methods(ledger_id, id)`、ON DELETE RESTRICT。
- FK: `created_by_auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- FK: `updated_by_auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- CHECK: `check_date IS NOT NULL OR memo IS NOT NULL`。
- 索引: PK・FKに必要な構成を基本とし、[共通DB](../common.md#索引の構成)に従う。先回りした追加索引は設けない。

確認日・メモの入力条件は[支払メモAPI](../../api/features/payment-memos.md)に従う。人物・支払方法の有効期間によるDB制約は設けず、期間変更で支払メモを自動削除しない。

## 保存・削除時の整合性

- 認可・存在・版・業務制約の照合、全行の変更、成功再送記録、成功応答の一覧取得を同じ書込トランザクションで整合させる。確定前の失敗は全変更をロールバックする。
- 確認日・正規化後のメモが両方NULLなら既存行を削除し、未登録なら行を作らない。指定された支払メモと当該要求の成功再送記録以外の保存データ・版・順序を変更しない。
- 版・監査情報は[共通DBの監査列](../common.md#取引残高支払メモの監査列)に従う。
- 一括書込の成功記録は[業務成功再送記録DB](operations.md#保存保持時の整合性)、照合・再送応答は支払メモAPIに従う。
- 参照中の家計簿・支払方法・認証アカウントは物理削除できない。支払メモの削除で参照先を削除しない。

## 読取

取得範囲は[支払メモAPI](../../api/features/payment-memos.md)、取得時の整合性は[共通の読取整合性](../../api/common/concurrency.md#読取整合性)に従う。読取に伴う書込・成功再送記録作成は行わない。
