# 振替DB

[共通DB](../common.md) · [振替の業務仕様](../../business/features/transfers.md) · [振替API](../../api/features/transfers.md) · [履歴API](../../api/features/transfer-history.md) · [業務DB実装台帳](../implementation/business.md)

## ledger_transfers

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `ledger_id` | TEXT | 不可 | 家計簿ID |
| `id` | TEXT | 不可 | 振替UUID（サーバー発行） |
| `transaction_at` | TEXT | 不可 | 取引日時（秒精度・時差変換なし） |
| `name` | TEXT | 不可 | 振替名（自由入力） |
| `from_payment_method_id` | TEXT | 不可 | 振替元の支払方法ID |
| `to_payment_method_id` | TEXT | 不可 | 振替先の支払方法ID |
| `amount` | INTEGER | 不可 | 金額（正のInt32） |
| `memo` | TEXT | 可 | メモ |
| `revision` | TEXT | 不可 | 行更新版 |
| `created_by_auth_user_id` | TEXT | 不可 | 作成者の認証アカウントID |
| `created_at_utc` | TEXT | 不可 | 作成UTC日時 |
| `updated_by_auth_user_id` | TEXT | 不可 | 最終更新者の認証アカウントID |
| `updated_at_utc` | TEXT | 不可 | 最終更新UTC日時 |

- PK: `(ledger_id, id)`。
- FK: `ledger_id` → `ledgers(id)`、ON DELETE RESTRICT。
- FK: `(ledger_id, from_payment_method_id)` → `ledger_payment_methods(ledger_id, id)`、ON DELETE RESTRICT。
- FK: `(ledger_id, to_payment_method_id)` → `ledger_payment_methods(ledger_id, id)`、ON DELETE RESTRICT。
- FK: `created_by_auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- FK: `updated_by_auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- CHECK: `from_payment_method_id <> to_payment_method_id`。
- CHECK: `typeof(amount) = 'integer' AND amount BETWEEN 1 AND 2147483647`。
- 索引: `(ledger_id, transaction_at, id)`。一覧の取引日時降順・同日時のID降順に使用する。

振替名のマスタ・一意制約は設けない。所有人物IDは重複保存せず、各支払方法の所有者を参照する。取引日による有効期間の照合はAPIが担当する。メモの未設定はNULLとし、文字列・日時の入力形式CHECKは設けない。

## 保存・削除時の整合性

- 版・監査情報は[共通DBの監査列](../common.md#取引残高支払メモの監査列)に従う。無変更PUTでは振替行を更新しない。
- 振替行・監査情報・更新版・成功再送記録を同じ書込トランザクションで確定する。更新・削除の版照合、無変更時の成功記録、認可と入力検証は振替APIおよび[共通DB](../common.md#更新版順序版の生成と照合)に従う。失敗時は全取消とする。
- 参照中の家計簿・支払方法・認証アカウントは物理削除できない。振替の削除でそれらの参照先を削除しない。
- 読取のみで保存値・監査情報・更新版を補正しない。
