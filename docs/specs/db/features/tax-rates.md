# 共通税区分・税率履歴DB

[共通DB](../common.md) · [API仕様](../../api/features/tax-rates.md) · [業務DB実装台帳](../implementation/business.md)

全家計簿で共有し、ledger_idは持たない。

## tax_categories

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `code` | TEXT | 不可 | 税区分コード・PK |
| `name` | TEXT | 不可 | 表示名 |

- CHECK: `code IN ('Standard', 'ReducedFood', 'ReducedNewspaper', 'Exempt')`。

初期マスタはStandard（標準）、ReducedFood（食品軽減）、ReducedNewspaper（新聞軽減）、Exempt（非課税）の4件。

## tax_rate_history

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `id` | TEXT | 不可 | 履歴UUID・PK |
| `tax_category_code` | TEXT | 不可 | 税区分コード |
| `valid_from` | TEXT | 不可 | 適用開始日（当日を含む） |
| `valid_to` | TEXT | 可 | 適用終了日（当日を含む） |
| `rate` | TEXT | 可 | Decimal百分率（8は8%） |
| `revision` | TEXT | 不可 | 行更新版 |

- FK: `tax_category_code` → `tax_categories(code)`、ON DELETE RESTRICT。
- CHECK: `valid_to IS NULL OR valid_from <= valid_to`。
- CHECK: `tax_category_code <> 'Exempt' OR rate IS NULL`。
- 索引: `(tax_category_code, valid_from, valid_to)`（非一意）。履歴IDのPK以外にUNIQUE制約は設けない。

## 保存・削除時の整合性

同一区分の期間重複は禁止し、隙間は許容する。全履歴同期CLIが書込権を確保したトランザクション内で最新状態と希望状態を検証する。日付形式・実在日・Decimalの入力検証はCLIが担当する。

全区分でrate=NULLを許容する。NULLと課税0%、履歴行なしはそれぞれ区別する。レシートには実税率のみ保存し、税区分や履歴行へのFKを持たない。履歴変更で保存済みレシートを変更しない。

初期DBの履歴は0件。登録用データは[config/tax-history.json](../../../../config/tax-history.json)を正本とし、自動投入しない。同期では区分と開始日で照合し、同値ならID・版・保存値を維持する。終了日・率の変更時のみ版を更新する。新規行のIDと新規・実変更時の更新版は同期CLIがそれぞれUUID v4（C#の `Guid.NewGuid()`）で生成する。保存形式は[共通DB](../common.md#uuidの保存)に従う。削除許可を含む全差分を原子的に反映する。CLIの操作契約は[税率履歴同期](../../../ledger-core-schema.md#税率履歴の全履歴同期clid4-cli実装済み)を参照する。
