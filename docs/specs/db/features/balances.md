# 残高DB

[共通DB](../common.md) · [残高・推算残高の業務仕様](../../business/features/balances.md) · [残高API](../../api/features/balances.md) · [推算残高API](../../api/features/balance-estimates.md) · [業務DB実装台帳](../implementation/business.md)

## ledger_balances

残高レコード単位の表とし、登録日の親表・全体メモ・所有人物の重複列は設けない。

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `ledger_id` | TEXT | 不可 | 家計簿ID |
| `id` | TEXT | 不可 | 残高UUID（サーバー発行） |
| `date` | TEXT | 不可 | 登録日 |
| `payment_method_id` | TEXT | 不可 | 支払方法ID |
| `balance` | INTEGER | 可 | 残高（符号付きInt64） |
| `valuation_amount` | INTEGER | 可 | 評価額（符号付きInt64） |
| `memo` | TEXT | 可 | 正規化済みメモ |
| `revision` | TEXT | 不可 | 行更新版 |
| `created_by_auth_user_id` | TEXT | 不可 | 作成者の認証アカウントID |
| `created_at_utc` | TEXT | 不可 | 作成UTC日時 |
| `updated_by_auth_user_id` | TEXT | 不可 | 最終更新者の認証アカウントID |
| `updated_at_utc` | TEXT | 不可 | 最終更新UTC日時 |

- PK: `(ledger_id, id)`。
- FK: `ledger_id` → `ledgers(id)`、ON DELETE RESTRICT。
- FK: `(ledger_id, payment_method_id)` → `ledger_payment_methods(ledger_id, id)`、ON DELETE RESTRICT。
- FK: `created_by_auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- FK: `updated_by_auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- UNIQUE: `(ledger_id, date, payment_method_id)`。
- CHECK: `balance IS NOT NULL OR valuation_amount IS NOT NULL`。
- CHECK: `balance IS NULL OR typeof(balance) = 'integer'`。
- CHECK: `valuation_amount IS NULL OR typeof(valuation_amount) = 'integer'`。
- 索引: PK・UNIQUE・FKに必要な構成を基本とし、日付単位一覧はUNIQUE索引の家計簿・日付を活用する。

残高・評価額は独立して保存し、0とNULLを区別する。評価額属性および人物・支払方法の有効期間との相互整合性は[支払方法API](../../api/features/payment-methods.md)・[人物API](../../api/features/persons.md)・残高APIに従いAPIが保証する。日付とメモの入力形式はAPIで検証する。

## 保存・削除時の整合性

- 同じ書込トランザクション内で認可・更新版・参照・業務制約を照合し、要求配列順に変更する。各追加・更新時のUNIQUE制約を有効に保ち、途中失敗は全変更と成功再送記録をロールバックする。
- 版・監査情報は[共通DBの監査列](../common.md#取引残高支払メモの監査列)に従う。
- 一括書込の成功記録は[業務成功再送記録DB](operations.md#保存保持時の整合性)、照合・再送応答は残高APIに従う。
- 参照中の家計簿・支払方法・認証アカウントは物理削除できない。残高の削除で参照先を削除しない。

## 読取・推算

残高一覧の対象日選定とレコード取得、および推算に使用する基準残高・取引・対象マスタは、それぞれ同じ読取スナップショットから取得する。推算結果を保持する専用テーブルは設けず、読取によって保存値を変更しない。計算・取得範囲は[業務仕様](../../business/features/balances.md#5-計算集計)と推算残高APIに従う。
