---
name: monetail-db-design
description: "monetail新APIのSQLite/EF Core物理DB仕様整理、キー・制約・索引・永続化・初期化の設計、実装・レビュー、Codex向け指示用。旧Windows版には適用しない。"
---

# monetail DB設計・仕様整理・レビュー

## 適用範囲

[AGENTS.md](../../../AGENTS.md)・[karpathy-guidelines](../karpathy-guidelines/SKILL.md)に従う。[DB仕様の入口](../../../docs/specs/db/README.md)から対象の正本と[共通DB仕様](../../../docs/specs/db/common.md)を選ぶ。外部契約は[API設計Skill](../monetail-api-design/SKILL.md)、実行時の責務・DI・トランザクションの設計は[API内部設計Skill](../monetail-api-architecture/SKILL.md)、検証は[テスト台帳](../../../tests/README.md)に従う。旧Windows版のDBを変更しない。

## 設計基準

- EF Core・SQLite・Identity・OpenIddictの標準モデル・制約を優先し、不要な明示設定・独自表・独自関数を追加しない。既存の独自制約も[AGENTS.md](../../../AGENTS.md)の標準化・仕様承認ルールに従い見直す。
- API表現・C#型・SQLite物理型／格納形式を区別する。SQLiteの型アフィニティ、NULL、比較、値域・精度・日付文字列、FKと削除動作の実効性を確認する。SQLiteが自動的に厳密な型や文字数を保証するとはみなさない。
- 主キー・外部キー・一意制約・CHECK・既定値・採番・NULLを、確定済み業務要件と整合させる。家計簿の分離、認証と業務の依存方向、所有者、監査情報、参照中の削除制限を確認する。
- 複合キー・索引・トリガーは必要な整合性・取得条件と結び付ける。EF Coreの規約による索引、PK/UNIQUEの既存索引との重複を避け、追加索引は実行計画・代表データで根拠を示す。不要な重複列・派生値・専用表を増やさない。確定済みの保存値（計算結果等）は維持する。
- DBが保証する制約とService/Handlerで保証する検証・原子性を区別する。再送記録、更新版、監査列の更新と業務データは対象操作の契約に従う。認証・業務の再送記録を混同しない。
- DB初期化・Migrationの運用境界は[初期化・運用](../../../docs/deployment/api-operations.md#db初期化登録復旧コマンド)に従う。既存DBの自動更新・破壊的なデータ整備を行わない。

## 仕様整理・検証手順

1. 対象DB・関連API正本・必要な業務仕様を選び、EFモデル、初期化・構造検証、現行クエリ、関連テストと照合する。旧版・実装済み・承認済み未実装・未決定を区別する。
2. [DB仕様の記載ルール](../../../docs/specs/db/README.md#db仕様書の記載ルール)に従い、確定した物理仕様と実装台帳を分ける。未移行の仕様は入口の参照先を正本とし、矛盾・不足・未決定はAGENTS.mdに従い確認する。
3. AGENTS.mdの実装前設計に従い、DB固有のデータ保護・整合性・照会性能・標準機能での代替を確認する。
4. 実装後は本番相当SQLiteで生成スキーマ、PK・FK・CHECK・UNIQUE・索引・トリガー、非許容値、参照制限、並行書込・ロールバック・再送、初期化・構造検証を対象範囲で確認する。EFモデルだけで実DBの制約成立を断定しない。DB実装台帳の更新は[AGENTS.md](../../../AGENTS.md#文書の正本と履歴)、検証結果の記録は[テスト・CI](../../../tests/README.md#検証結果の記録)に従う。

## 公式参照資料

[公式資料の参照方針](../monetail-api-design/SKILL.md#2-外部資料の採用方針)に従い、採用パッケージ・SQLiteの版で該当箇所を確認する。

- [SQLite: Datatypes](https://www.sqlite.org/datatype3.html)、[Foreign Key Support](https://www.sqlite.org/foreignkeys.html)、[PRAGMA](https://www.sqlite.org/pragma.html)
- [EF Core: SQLite provider limitations](https://learn.microsoft.com/en-us/ef/core/providers/sqlite/limitations)、[Indexes and check constraints](https://learn.microsoft.com/en-us/ef/core/modeling/indexes)、[Keys](https://learn.microsoft.com/en-us/ef/core/modeling/keys)、[Relationships](https://learn.microsoft.com/en-us/ef/core/modeling/relationships)
- [EF Core CLI tools](https://learn.microsoft.com/en-us/ef/core/cli/dotnet)、[Design-time DbContext creation](https://learn.microsoft.com/en-us/ef/core/cli/dbcontext-creation)、[Create and Drop APIs](https://learn.microsoft.com/en-us/ef/core/managing-schemas/ensure-created)、[Applying migrations](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying)
- Identity・OpenIddictの標準保存モデルは対象の[認証API設計資料](../monetail-api-design/SKILL.md)と採用版のモデル・実生成スキーマを確認する。
