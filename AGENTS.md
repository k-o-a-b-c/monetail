# monetail / 開発指示（Codex・ChatGPT）

## 技術・参照先

- 旧版: VB.NET / WinForms / .NET Framework 4.8 / SQLite。新版Windows: C# / .NET 11 / WinUI 3（Windows 11のみ・高DPI）。API: C# / ASP.NET Core / .NET 11（Windows版と独立ビルド）。詳細は[構成](docs/INDEX.md#新版のアーキテクチャ)。
- 識別子は英語、コメントは日本語。C#の型・プロパティはPascalCase、JSONはcamelCase、DB物理名は[共通DB仕様](docs/specs/db/common.md#命名規則)に従う。
- [.editorconfig](.editorconfig)に従い、独立した複数文を1行に詰めず、分岐・例外処理・複数文ラムダを適切に改行する。変更箇所だけ整形し、無関係な整形はテスト・差分を確認する別PRとする。段階的整形の完了まで全体書式検査をCI必須にしない。

## 仕様判断と承認（最優先）
- 確定済み・提案・未決定を区別し、確定事項は会話・正本の根拠を再利用する。制限、共有範囲、権限、失敗時の動作、保存・削除、互換性、操作、新しい値・用途は推測で決めない。未決定事項に依存する作業は利用者の回答まで止め、独立した承認済み作業は続けられる。
- 仕様の確定と実装（変更・コミット・push）には利用者の明示的な了承が必要。相談・時間経過・テスト成功は了承にならず、実装指示も未決定仕様の一任にはならない。未承認案をコード・テスト期待値・正本に取り込んだ場合は訂正し、修正方針の了承を得る。

## 調査・実装

- [docs/INDEX.md](docs/INDEX.md)から対象正本と台帳を選び、関連Skillと資料の該当箇所を読む。確認済みの仕様・旧版比較と、同一版・使用条件の公式資料は出典と適用範囲を共有して再利用する。新規の論点、条件変更、疑義、根拠不足がある箇所を再確認し、参照できない資料を明記する。履歴や大量ログは必要箇所に絞る。
- **標準機能・既定動作を優先**する。独自仕様・実装は業務、セキュリティ、データ整合性等の必要性がある場合に限る。既存の独自仕様も見直し、確定契約の変更には承認を得る。
- **既存コードの維持を前提としない**。再利用・削除・再構成・置換を比較し、確定要件を満たす最も単純で保守しやすい構造を選ぶ。無関係な変更・先回りの抽象化を避け、置換で不要になったコードは削除する。
- 確定した業務・API/DB・認証・画面等の契約を維持する。並列作業は独立部分に限定し、重要箇所は独立レビューする。
- **事前設計レビュー**は新機能、複数層の変更、大規模リファクタリング、および認証・認可・セキュリティ・データ整合性・共有契約・責務境界に影響する変更に必要。後者は規模を問わない。Codexが、維持する契約、責務・依存、再利用／置換、検証を差分に絞って示す。ChatGPTが仕様適合、責務・状態・依存、簡潔さと検証可能性を確認し、利用者の了承後に実装する。該当しない軽微な変更は事前設計レビューを省略できる。
- DB・認証・DIの変更前に実行時とテスト時の登録・EFモデル・初期設定を照合する。テスト用構成から本番を推測しない。[DB初期化・Migration](docs/deployment/api-operations.md#db初期化登録復旧コマンド)に従い、通常のリリース前開発ではMigrationの生成・適用を行わず設計時実行環境のみ整備する。
- `.env`を変更・コミットせず、秘密情報・実データもコミットしない。

## ChatGPT・Codexの作業分担

- ChatGPTは仕様整理・公式資料調査・設計／PRレビュー、Codexは実装・実行環境の調査と検証を担当する。実行検証を要しない文書作業は一方で完結できる。
- 基点／対象PR、範囲、正本・Skill、承認済み設計・調査根拠・完了条件を共有する。Codexはコード・採用版・実行環境との差分を確認し、新たな仕様判断や設計変更があれば相談する。同じ作業は既存PR・ブランチを使う。

## 適用するSkill

設計・実装・レビューでは[karpathy-guidelines](.agents/skills/karpathy-guidelines/SKILL.md)の4原則を適用する。仕様承認・既存テストは本書を優先する。

| 対象 | 必須Skill・正本 |
| --- | --- |
| WinUI | [Skillの適用範囲](.agents/skills/README.md#winuiの適用範囲)・[画面仕様](docs/specs/winui/README.md)・[入力仕様](docs/specs/winui/common/input.md) |
| Web | [Skillの適用範囲](.agents/skills/README.md#webの適用範囲)・[画面仕様](docs/specs/web/README.md) |
| API設計・仕様・実装・レビュー・Codex指示 | [monetail-api-design](.agents/skills/monetail-api-design/SKILL.md)・[API仕様](docs/specs/api/README.md) |
| API内部設計・実装・リファクタリング・構造レビュー・Codex指示 | 上記に加え[monetail-api-architecture](.agents/skills/monetail-api-architecture/SKILL.md)・[API構成](docs/architecture/api.md) |
| 新APIのDB仕様・設計・実装・レビュー・Codex指示 | [monetail-db-design](.agents/skills/monetail-db-design/SKILL.md)・[DB仕様](docs/specs/db/README.md) |

複数に該当する場合は併用する。上流Skillと補足資料は[原文を維持する](.agents/skills/README.md)。

## 文書の正本と履歴

- 正本は1か所とし、他文書から直接リンクする。重複・移管済みの案内専用文書は削除する。番号付き文書名は使わず、DEC等の判断識別子は維持する。
- 業務規則は[業務仕様](docs/specs/business/README.md#記載範囲記載ルール)へ機能単位で移行する。各層は固有の入出力・検証順序・保証・操作を記載し、移行済み業務規則を再定義しない。未移行の正本は維持する。
- 確定仕様だけを正本に置く。記載ルールは[API](docs/specs/api/README.md#1-api仕様書の記載範囲)・[DB](docs/specs/db/README.md#db仕様書の記載ルール)・[WinUI](docs/specs/winui/README.md#記載範囲と記述形式)・[Web](docs/specs/web/README.md#記載範囲と記述形式)に従う。提案、実装差分、経緯は正本から分離する。
- 実装・契約変更で差分や状態が変わる場合は同じPRで該当する[API](docs/specs/api/README.md#3-機能別の実装状況契約参照先)・[DB](docs/specs/db/README.md)・[WinUI画面](docs/specs/winui/screen-inventory.md)・[Web画面](docs/specs/web/screen-inventory.md)台帳を更新する。入口は変化した行だけ更新する。
- 文書の配置・優先順位は[INDEX](docs/INDEX.md)に従う。旧版・比較・履歴は記録時点の資料とし、[凍結履歴](docs/history/README.md#凍結済み原文)は元コミットを参照する。
- 途中経過の文書更新・コミットを増やさない。同じ指摘が続く場合だけ規約追加を提案する。

## 検証・共有・報告

- レビューは差分と影響範囲を対象とし、認証・認可・データ保全・共有契約に波及する全経路を確認する。検証の実行・再利用・記録は[テスト・CI](tests/README.md#検証結果の記録)に従う。
- 変更目的・責務ごとにコミットし、1ファイル1コミットや1PR1コミットを機械的な方針にしない。実装と関連検証の後にpushする。途中共有が必要な場合はDraft PRを使う。mainへのマージは利用者の明示依頼を待つ。
- 報告と引継ぎは[PRテンプレート](.github/pull_request_template.md)を参照し、必要な場合はブランチ・コミット・未完了事項・利用者の制約を添える。
