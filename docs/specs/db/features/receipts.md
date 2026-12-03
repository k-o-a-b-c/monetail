# レシートDB

[共通DB](../common.md) · [レシートAPI](../../api/features/receipts.md) · [履歴API](../../api/features/receipt-history.md) · [業務仕様・計算](../../business/features/receipts.md) · [業務DB実装台帳](../implementation/business.md)

## 全体構造

レシート・科目グループ・明細・明細対象人物の4表で保存する。レシート・グループ・明細のIDはサーバー生成のUUIDとし、ID・更新版の生成版は[共通UUID契約](../../api/common/validation.md#uuid)に従う。各表のPKにledger_idを含め、ID単独のUNIQUEは設けない。業務参照は同一家計簿内の複合FKで保証する。以下に示す親子FK以外はRESTRICTとする。

## ledger_receipts

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `ledger_id` | TEXT | 不可 | 家計簿ID |
| `id` | TEXT | 不可 | レシートUUID |
| `transaction_at` | TEXT | 不可 | 取引日時（秒精度・時差変換なし） |
| `shop_name` | TEXT | 不可 | 店名（自由入力） |
| `shop_location` | TEXT | 可 | 店舗所在地 |
| `payment_method_id` | TEXT | 不可 | 支払方法ID |
| `tax_inclusion_mode` | TEXT | 不可 | 税込・税抜 |
| `tax_rounding_mode` | TEXT | 不可 | 税端数方式 |
| `is_provisional` | INTEGER | 不可 | 仮登録フラグ |
| `recurrence_interval` | INTEGER | 可 | 周期間隔（Int32） |
| `recurrence_unit` | TEXT | 可 | 周期単位 |
| `total_amount` | INTEGER | 不可 | 保存時に計算した合計（Int32） |
| `memo` | TEXT | 可 | レシートメモ |
| `revision` | TEXT | 不可 | レシート全体の更新版 |
| `created_by_auth_user_id` | TEXT | 不可 | 作成者の認証アカウントID |
| `created_at_utc` | TEXT | 不可 | 作成UTC日時 |
| `updated_by_auth_user_id` | TEXT | 不可 | 最終更新者の認証アカウントID |
| `updated_at_utc` | TEXT | 不可 | 最終更新UTC日時 |

- PK: `(ledger_id, id)`。
- FK: `ledger_id` → `ledgers(id)`、ON DELETE RESTRICT。
- FK: `(ledger_id, payment_method_id)` → `ledger_payment_methods(ledger_id, id)`、ON DELETE RESTRICT。
- FK: `created_by_auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- FK: `updated_by_auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- CHECK: `tax_inclusion_mode IN ('Inclusive', 'Exclusive')`。
- CHECK: `tax_rounding_mode IN ('Floor', 'HalfUp')`。
- CHECK: `is_provisional IN (0, 1)`。
- CHECK: `typeof(total_amount) = 'integer' AND total_amount BETWEEN -2147483648 AND 2147483647`。
- CHECK: `(recurrence_interval IS NULL AND recurrence_unit IS NULL) OR (recurrence_interval IS NOT NULL AND recurrence_unit IS NOT NULL AND typeof(recurrence_interval) = 'integer' AND recurrence_interval BETWEEN 1 AND 2147483647 AND recurrence_unit IN ('Week', 'Month', 'Year'))`。
- 索引: `(ledger_id, transaction_at, id)`。一覧の取引日時降順・同日時のID降順に使用する。

店舗マスタへのFKは設けない。周期設定の明細との相互整合性は[レシートAPI](../../api/features/receipts.md)の一括保存時に検証する。

## ledger_receipt_groups

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `ledger_id` | TEXT | 不可 | 家計簿ID |
| `id` | TEXT | 不可 | グループUUID |
| `receipt_id` | TEXT | 不可 | 親レシートID |
| `category_id` | TEXT | 不可 | 科目ID |
| `memo` | TEXT | 可 | グループメモ |

- PK: `(ledger_id, id)`。
- FK: `(ledger_id, receipt_id)` → `ledger_receipts(ledger_id, id)`、ON DELETE CASCADE。
- FK: `(ledger_id, category_id)` → `ledger_categories(ledger_id, id)`、ON DELETE RESTRICT。
- UNIQUE: `(ledger_id, receipt_id, category_id)`。

同一レシートの科目の重複はUNIQUEで防ぐ。グループに税区分・税率・課税対象フラグ・独自の表示順は保持しない。[レシート内の順序](../../business/features/receipts.md#レシート内の順序)と既存グループの科目変更制限は業務仕様に従う。明細移動の保存方法は下記の整合性に従う。

## ledger_receipt_details

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `ledger_id` | TEXT | 不可 | 家計簿ID |
| `id` | TEXT | 不可 | 明細UUID |
| `name` | TEXT | 不可 | 明細名 |
| `display_order` | INTEGER | 不可 | グループ内の順位（Int32） |
| `group_id` | TEXT | 不可 | 親グループID |
| `unit_price` | INTEGER | 不可 | 単価（Int32） |
| `quantity` | INTEGER | 不可 | 数量（Int32） |
| `discount_amount` | INTEGER | 不可 | 明細全体の金額値引額（Int32） |
| `discount_rate` | TEXT | 不可 | 率値引（Decimal百分率、0〜100） |
| `tax_rate` | TEXT | 可 | 実税率（Decimal百分率） |
| `expense_type` | TEXT | 不可 | 費用区分 |
| `occurrence_type` | TEXT | 不可 | 発生区分 |
| `memo` | TEXT | 可 | 明細メモ |

- PK: `(ledger_id, id)`。
- FK: `(ledger_id, group_id)` → `ledger_receipt_groups(ledger_id, id)`、ON DELETE CASCADE。
- CHECK: `typeof(quantity) = 'integer' AND quantity BETWEEN 1 AND 2147483647`。
- CHECK: `typeof(unit_price) = 'integer' AND unit_price BETWEEN -2147483648 AND 2147483647`。
- CHECK: `typeof(discount_amount) = 'integer' AND discount_amount BETWEEN -2147483648 AND 2147483647`。
- CHECK: `expense_type IN ('Fixed', 'Variable', 'Excluded')`。
- CHECK: `occurrence_type IN ('Regular', 'Irregular', 'Temporary')`。
- 索引: `(ledger_id, group_id, display_order, id)`。順位昇順・同順位のID昇順に使用し、同順位を許容する。

税率は明細の実税率のみを保存し、非課税NULLと課税0%を区別する。税区分・税率履歴へのFKは持たない。率値引・実税率のDecimal解析と許容値、科目と費用区分の整合性、取引日に有効な税率・マスタの検証はAPIが担当する。

## ledger_receipt_detail_people

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `ledger_id` | TEXT | 不可 | 家計簿ID |
| `detail_id` | TEXT | 不可 | 明細ID |
| `person_id` | TEXT | 不可 | 対象人物ID |

- PK: `(ledger_id, detail_id, person_id)`。
- FK: `(ledger_id, detail_id)` → `ledger_receipt_details(ledger_id, id)`、ON DELETE CASCADE。
- FK: `(ledger_id, person_id)` → `ledger_people(ledger_id, id)`、ON DELETE RESTRICT。

対象人物は0人以上。重複はPKで防ぐ。人別按分額は保存せず、計算契約に従う。

## 保存・削除時の整合性

- 親・グループ・明細・対象人物・成功再送記録は当該書込の契約に従い、同一トランザクションで確定する。グループ・明細・対象人物の個別更新版は持たない。親の版・監査情報は[共通DBの監査列](../common.md#取引残高支払メモの監査列)とレシートAPIに従う。
- 削除時は認可・版照合を経て親を削除し、内部の子だけをCASCADEで削除する。参照先のマスタ・認証アカウントは維持する。
- PUTの既存明細移動では移動先を作成または確定し、明細IDを維持してFK変更をDBに反映した後に不要な元グループを削除する。維持対象人物の関連行を失わない。全変更は原子的に確定する。
- 所在地・各階層のメモは任意項目とし、未設定はNULLとする。文字列・日付・日時の入力形式CHECKは設けず、[共通DB](../common.md#check制約と入力検証)とAPIの入力検証に従う。
- 読取だけで保存済み合計・税率・明細・履歴を補正しない。合計・参考額・按分の計算は[レシートの業務仕様](../../business/features/receipts.md#5-計算集計)を参照する。
- FK索引と追加の性能索引の採否は[共通DBの索引構成](../common.md#索引の構成)に従う。
