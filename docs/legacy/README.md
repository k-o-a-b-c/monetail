# 旧Windows版の資料

VB.NET／WinForms版の動作を調べるための資料。新版の仕様正本は[文書の入口](../INDEX.md#新版の仕様)、引継ぎは[新旧比較とデータ引継ぎ](../migration/feature-comparison.md)を参照する。

| 調べる内容 | 参照先 |
| --- | --- |
| 操作と画面の構成 | [操作ガイド](user-guide.md)・[アーキテクチャ](architecture.md) |
| 入力制約・金額の表示 | [入力検証・金額表示](input.md) |
| 会計・税・値引・個人配分・残高・為替 | [計算契約](calculation-contract.md) |
| 物理DB、SQL読込・保存、設定と健全性 | [DB定義](database.md)・[データフロー](data-flow.md)・[DB接続設定](database-startup-settings.md)・[DB健全性確認](db-audit.md) |
| 旧版のDDL・更新SQL | [元DDL](database/schema/monetail_schema.sql)・[税端数の追加](database/migrations/20261017_01_shop_tax_rounding.sql)・[更新版の追加](database/migrations/20261019_01_revision_tokens.sql) |
| 再現・検証 | [手動確認手順](../../tests/legacy-manual-checks.md)・[読込性能計測](receipt-read-performance.md)・[過去の改修判断・検証記録](../history/README.md#旧windows版の調査改修検証) |

旧版の更新SQLは旧Windows版DBを同じアプリで使い続けるためのもの。旧版から新版への切替には[旧DBの引継ぎ](../migration/legacy-database.md)を参照する。
