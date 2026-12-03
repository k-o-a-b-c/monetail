# 科目DB

[共通DB](../common.md) · [業務仕様](../../business/features/categories.md) · [API仕様](../../api/features/categories.md) · [業務DB実装台帳](../implementation/business.md)

## ledger_categories

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `ledger_id` | TEXT | 不可 | 家計簿ID |
| `id` | TEXT | 不可 | 科目UUID |
| `name` | TEXT | 不可 | 正規化後の科目名 |
| `valid_from` | TEXT | 可 | 有効開始日 |
| `valid_to` | TEXT | 可 | 有効終了日 |
| `display_order` | INTEGER | 不可 | 家計簿内の順位（Int32） |
| `tax_category_code` | TEXT | 不可 | 初期税区分 |
| `income_expense` | TEXT | 不可 | 収支区分 |
| `revision` | TEXT | 不可 | 行更新版 |

- PK: `(ledger_id, id)`。
- FK: `ledger_id` → `ledgers(id)`、ON DELETE RESTRICT。
- FK: `tax_category_code` → `tax_categories(code)`、ON DELETE RESTRICT。
- UNIQUE: `(ledger_id, name)`。有効期間による部分索引にはしない。
- CHECK: `valid_from IS NULL OR valid_to IS NULL OR valid_from <= valid_to`。
- CHECK: `income_expense IN ('Income', 'Expense')`。
- 索引: `(ledger_id, display_order, id)`。

## 保存・削除時の整合性

参照元は家計簿IDを含む複合FK（RESTRICT）で保護する。使用済みフラグは保存しない。収支区分・有効期間の変更制限は[業務仕様](../../business/features/categories.md)に従いAPIが保証する。順位は[共通DB](../common.md#表示順管理)、順序版の保存先は[家計簿DB](ledgers.md#ledgers)を参照する。行版と順序版は独立する。名前・日付の入力形式はAPIが検証する。
