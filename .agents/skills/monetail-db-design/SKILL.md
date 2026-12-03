---
name: monetail-db-design
description: "monetail新APIのSQLite/EF Core物理DB仕様整理、キー・制約・索引・永続化・初期化の設計、実装・レビュー、Codex向け指示用。旧Windows版には適用しない。"
---

# monetail DB設計・仕様整理・レビュー

## 適用範囲

[AGENTS.md](../../../AGENTS.md)・[karpathy-guidelines](../karpathy-guidelines/SKILL.md)に従う。[DB仕様の入口](../../../docs/specs/db/README.md)から対象の正本と[共通DB仕様](../../../docs/specs/db/common.md)を選ぶ。外部契約は[API設計Skill](../monetail-api-design/SKILL.md)、実行時の責務・DI・トランザクションの設計は[API内部設計Skill](../monetail-api-architecture/SKILL.md)、検証は[テスト台帳](../../../tests/README.md)に従う。旧Windows版のDBを変更しない。

## 設計基準

- EF Core・SQLite・Identity・OpenIddictの標準モデルと標準制約を優先する。標準の規約で十分なら明示設定・独自表・独自関数を追加しない。既存実装の独自制約も必要性を点検するが、確定済みの物理仕様やデータ整合性の変更には利用者の了承を得る。
- API表現・C#型・SQLite物理型／格納形式を区別する。SQLiteの型アフィニティ、NULL、比較、値域・精度・日付文字列、FKと削除動作の実効性を確認する。SQLiteが自動的に厳密な型や文字数を保証するとはみなさない。
- 主キー・外部キー・一意制約・CHECK・既定値・採番・NULLを、確定済み業務要件と整合させる。家計簿の分離、認証と業務の依存方向、所有者、監査情報、参照中の削除制限を確認する。
- 複合キー・索引・トリガーは必要な整合性・取得条件と結び付ける。EF Coreの規約による索引、PK/UNIQUEの既存索引との重複を避け、追加索引は実行計画・代表データで根拠を示す。不要な重複列・派生値・専用表を増やさない。確定済みの保存値（計算結果等）は維持する。
- DBが保証する制約とService/Handlerで保証する検証・原子性を区別する。再送記録、更新版、監査列の更新と業務データは対象操作の契約に従う。認証・業務の再送記録を混同しない。
- [初期化・運用](../../../docs/42-api-foundation.md#db初期化登録復旧コマンド)に従い、正式リリース前はMigrationの設計時実行環境だけ整備し、Migrationの生成・適用は行わない。空DBのinitialize-dbで現行モデルを作成し、既存DBの自動更新・破壊的なデータ整備を行わない。

## 仕様整理・検証手順

1. 対象DB・関連API正本・必要な業務仕様を選び、EFモデル、初期化・構造検証、現行クエリ、関連テストと照合する。旧版・実装済み・承認済み未実装・未決定を区別する。
2. [DB仕様の記載ルール](../../../docs/specs/db/README.md#db仕様書の記載ルール)に沿い、確定した物理仕様だけを整理する。未決定を推測で記載せず、矛盾・不足は根拠・影響・案を示して確認する。共通仕様、API、画面、運用、検証結果を重複管理しない。
3. 実装前に必要なデータ保護・整合性・照会性能・依存関係・標準機能での代替・テスト方針を示す。確定契約を満たす最も単純な構成を選ぶ。現行実装の置換を妨げない。
4. 実装後は本番相当SQLiteで生成スキーマ、PK・FK・CHECK・UNIQUE・索引・トリガー、非許容値、参照制限、並行書込・ロールバック・再送、初期化・構造検証を対象範囲で確認する。EFモデルだけで実DBの制約成立を断定しない。DB実装台帳は変化した差分だけ更新し、検証結果はテスト台帳を参照する。

## 公式参照資料

採用パッケージ・SQLiteの版で該当箇所を確認する。参照できない資料・実行できない検証は明示する。

- [SQLite: Datatypes](https://www.sqlite.org/datatype3.html)、[Foreign Key Support](https://www.sqlite.org/foreignkeys.html)、[PRAGMA](https://www.sqlite.org/pragma.html)
- [EF Core: SQLite provider limitations](https://learn.microsoft.com/en-us/ef/core/providers/sqlite/limitations)、[Indexes and check constraints](https://learn.microsoft.com/en-us/ef/core/modeling/indexes)、[Keys](https://learn.microsoft.com/en-us/ef/core/modeling/keys)、[Relationships](https://learn.microsoft.com/en-us/ef/core/modeling/relationships)
- [EF Core CLI tools](https://learn.microsoft.com/en-us/ef/core/cli/dotnet)、[Design-time DbContext creation](https://learn.microsoft.com/en-us/ef/core/cli/dbcontext-creation)、[Create and Drop APIs](https://learn.microsoft.com/en-us/ef/core/managing-schemas/ensure-created)、[Applying migrations](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying)
- Identity・OpenIddictの標準保存モデルは対象の[認証API設計資料](../monetail-api-design/SKILL.md)と採用版のモデル・実生成スキーマを確認する。
