# 人物DB

[共通DB](../common.md) · [人物API](../../api/features/persons.md) · [参加者DB](members.md) · [家計簿DB](ledgers.md) · [業務DB実装台帳](../implementation/business.md)

## ledger_people

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `ledger_id` | TEXT | 不可 | 所属家計簿ID |
| `id` | TEXT | 不可 | サーバー生成の人物UUID |
| `name` | TEXT | 不可 | 正規化後の人物名 |
| `valid_from` | TEXT | 可 | 有効開始日 |
| `valid_to` | TEXT | 可 | 有効終了日 |
| `display_order` | INTEGER | 不可 | 家計簿内の人物順位（Int32） |
| `revision` | TEXT | 不可 | 人物属性の更新版 |
| `payment_order_revision` | TEXT | 不可 | 所有者別支払方法一覧の構成・順序版 |

- PK: (ledger_id, id)。
- FK: ledger_id → ledgers(id)、ON DELETE RESTRICT。
- UNIQUE: (ledger_id, name)。[共通DB](../common.md#文字列の照合順序)に従う。
- CHECK: 両日が非NULLならvalid_from ≦ valid_to。display_orderは非負のInt32。
- 索引: (ledger_id, display_order)。追加・削減の判断は[共通DB](../common.md#索引の構成)に従う。

## 保存・削除時の整合性

人物行に認証IDは保存しない。[参加者DB](members.md)で対応を管理する。人物を参照する参加者・支払方法・明細対象者等の参照元は、家計簿IDを含む複合FK（RESTRICT）で保護する。参照が残る場合は人物を削除せず、対応を自動解除しない。

人物一覧の順序版は[ledgers](ledgers.md#ledgers)に保持する。順位は[表示順管理](../common.md#表示順管理)に従う。payment_order_revisionは人物作成時に独立したUUID v4を初期化し、支払方法が0件でも保持する。人物属性の更新版・人物一覧の順序版と独立させる。各版の照合・更新条件は[共通DB](../common.md#更新版順序版の生成と照合)と[人物API](../../api/features/persons.md)・[支払方法API](../../api/features/payment-methods.md)に従い、人物属性の編集に支払方法順序版の一致を一律要求しない。
