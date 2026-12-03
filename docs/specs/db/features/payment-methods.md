# 支払方法DB

[共通DB](../common.md) · [業務仕様](../../business/features/payment-methods.md) · [API仕様](../../api/features/payment-methods.md) · [業務DB実装台帳](../implementation/business.md)

## ledger_payment_methods

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `ledger_id` | TEXT | 不可 | 家計簿ID |
| `id` | TEXT | 不可 | 支払方法UUID |
| `name` | TEXT | 不可 | 正規化後の名称 |
| `valid_from` | TEXT | 可 | 有効開始日 |
| `valid_to` | TEXT | 可 | 有効終了日 |
| `display_order` | INTEGER | 不可 | 所有者内の順位（Int32） |
| `owner_person_id` | TEXT | 不可 | 所有者人物ID |
| `has_valuation` | INTEGER | 不可 | 評価額属性 |
| `revision` | TEXT | 不可 | 行更新版 |

- PK: `(ledger_id, id)`。
- FK: `ledger_id` → `ledgers(id)`、ON DELETE RESTRICT。
- FK: `(ledger_id, owner_person_id)` → `ledger_people(ledger_id, id)`、ON DELETE RESTRICT。
- UNIQUE: `(ledger_id, owner_person_id, name)`。
- CHECK: `valid_from IS NULL OR valid_to IS NULL OR valid_from <= valid_to`。
- CHECK: `has_valuation IN (0, 1)`。
- 索引: `(ledger_id, owner_person_id, display_order, id)`。

## 保存・削除時の整合性

所有者・有効期間・評価額属性の変更制限は[業務仕様](../../business/features/payment-methods.md)に従いAPIが保証する。参照元は家計簿IDを含む複合FK（RESTRICT）で保護する。評価額属性の省略時の初期値は[支払方法API](../../api/features/payment-methods.md)に従い、C#の作成処理で設定する。

順位は[共通DB](../common.md#表示順管理)、所有者別順序版は[人物DB](persons.md#ledger_people)を参照する。人物編集版・人物一覧順序版・支払方法行版とは独立する。
