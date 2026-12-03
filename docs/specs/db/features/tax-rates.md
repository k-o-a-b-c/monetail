# 共通税区分・税率履歴DB

[共通DB](../common.md) · [業務仕様](../../business/features/tax-rates.md) · [API仕様](../../api/features/tax-rates.md) · [業務DB実装台帳](../implementation/business.md)

全家計簿で共有し、ledger_idは持たない。

## tax_categories

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `code` | TEXT | 不可 | 税区分コード・PK |
| `name` | TEXT | 不可 | 表示名 |

- CHECK: `code IN ('Standard', 'ReducedFood', 'ReducedNewspaper', 'Exempt')`。

初期マスタは[業務仕様](../../business/features/tax-rates.md#税区分適用期間税率)で定義する税区分のコードと名称の4件。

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

全履歴同期CLIが書込権を確保したトランザクション内で最新状態と希望状態を照合し、[業務仕様](../../business/features/tax-rates.md#税区分適用期間税率)の期間重複禁止・隙間の許容を保証する。入力検証・操作条件は[税率履歴同期](../../../ledger-core-schema.md#税率履歴の全履歴同期clid4-cli実装済み)に従う。

税率のNULL許容とExemptの制約は列定義・CHECKに従う。NULL・課税0%・履歴行なしを[業務仕様](../../business/features/tax-rates.md)に従って区別して保存する。レシートには実税率のみ保存し、税区分や履歴行へのFKを持たない。履歴変更時に保存済みレシートを更新しない。

初期DBの履歴は0件。登録用データは[config/tax-history.json](../../../../config/tax-history.json)を正本とし、自動投入しない。同期では区分と開始日で照合し、同値ならID・版・保存値を維持する。終了日・率の変更時のみ版を更新する。新規行のIDと新規・実変更時の更新版は同期CLIがそれぞれUUID v4（C#の `Guid.NewGuid()`）で生成する。保存形式は[共通DB](../common.md#uuidの保存)に従う。同期の全差分を原子的に反映する。
