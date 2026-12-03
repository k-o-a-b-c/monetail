# 旧Windows版の資料

ここではVB.NET／WinForms版の実装と挙動を扱う。新版の仕様は[文書の入口](../INDEX.md#新版の仕様)、差分・引継ぎは[新旧比較](../migration/feature-comparison.md)を参照する。旧版の操作、既知の課題、未実装項目は旧版の記録として読む。

| 調べる内容 | 参照先 |
| --- | --- |
| 操作・画面・処理構成 | [操作ガイド](user-guide.md)・[機能一覧](features.md)・[アーキテクチャ](architecture.md) |
| DB・保存・バックアップ | [DB定義](database.md)・[データフロー](data-flow.md)・[DB接続設定](database-startup-settings.md)・[DB健全性確認](db-audit.md) |
| 旧版のDDL・更新SQL | [元DDL](database/schema/monetail_schema.sql)・[税端数の追加](database/migrations/20261017_01_shop_tax_rounding.sql)・[更新版の追加](database/migrations/20261019_01_revision_tokens.sql) |
| 計算・入力・集計 | [計算の説明](calculations.md)・[計算契約](calculation-contract.md)・[用語](glossary.md) |
| 検証・課題・要望 | [回帰テスト](test-cases.md)・[手動確認](../../tests/legacy-manual-checks.md)・[課題](issues.md)・[改修要件](requested-enhancements.md) |

旧版の更新SQLは同じ旧Windows版DBの構造更新用。旧版から新版への引継ぎ手順は[旧DBの引継ぎ](../migration/legacy-database.md)に従う。
