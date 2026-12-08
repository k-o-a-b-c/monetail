# monetail / 開発指示（Codex・ChatGPT）

## 技術・参照先

- 旧版: VB.NET / WinForms / .NET Framework 4.8 / SQLite。新版Windows: C# / .NET 11 / WinUI 3（Windows 11のみ・高DPI）。API: C# / ASP.NET Core / .NET 11（Windows版と独立ビルド）。詳細は[構成](docs/INDEX.md#新版のアーキテクチャ)。
- 識別子は英語、コメントは日本語。C#の型・プロパティはPascalCase、JSONはcamelCase、DB物理名は[共通DB仕様](docs/specs/db/common.md#命名規則)に従う。
- [.editorconfig](.editorconfig)に従い、独立した複数文を1行に詰めず、分岐・例外処理・複数文ラムダを適切に改行する。変更箇所だけ整形し、無関係な整形はテスト・差分を確認する別PRとする。段階的整形の完了まで全体書式検査をCI必須にしない。

## 仕様判断と承認（最優先）
- 実装前に振る舞いを「確定済み・提案・未決定」に分類する。確定事項は会話・正本で確認し、再質問しない。
- 「どう？」「この案は？」等の相談は実装承認ではない。提案のコード変更・コミット・pushには利用者の明示的了承が必要。「進めて」「実装して」も未決定仕様の一任とはみなさない。
- 回数・時間・件数の制限、共有範囲、権限、失敗時の動作、保存・削除条件、互換性、操作変更、新しい値・別枠の追加や既存値の新用途を推測で決めない。不明点は通常の文章で確認し、回答まで依存する作業を止めて別作業にも進まない。時間経過や自分の賛意は了承扱いしない。
- 未承認案をコード・テスト期待値・正本に確定事項として取り込まない。混入したら未確認と訂正し、修正方針の了承を得る。重要な差分では制限・エラー分岐・保存条件の承認根拠を確認する。テスト成功は仕様承認の代わりにならない。

## 調査・実装

- [docs/INDEX.md](docs/INDEX.md)から対象正本と実装台帳を選ぶ。関連Skillを必ず参照し、検索・差分で必要な箇所だけ読む。確認済みの文書・同一版と使用条件の公式根拠を再利用し、変更・疑義・根拠不足の場合は再確認する。履歴・大量ログの全取得を避け、参照不能な資料・未実施の検証を明示する。
- **標準機能・既定動作を優先**する。独自仕様・実装は業務、セキュリティ、データ整合性等の必要性がある場合に限る。既存の独自仕様も見直し、確定契約の変更には承認を得る。
- **既存コードの維持を前提としない**。再利用・削除・再構成・置換を比較し、確定要件を満たす最も単純で保守しやすい構造を選ぶ。無関係な変更・先回りの抽象化を避け、置換で不要になったコードは削除する。
- 業務・API/DB・認証・セキュリティ・整合性・入力・画面遷移・401復帰等の確定契約を維持する。Codex指示では再設計・置換を許容する。並列作業は独立部分に限定して範囲・成果物を分け、重要箇所は独立レビューする。
- **実装前の設計レビュー**：新機能、複数層の変更、責務再編、大規模リファクタリングではCodexが責務・主要クラスと依存・再利用/置換・維持契約・検証方針を提示する。ChatGPTが仕様適合、責務混在、状態重複、循環依存、過剰な抽象化・クラス分割、テスト容易性、保守性を確認し、利用者了承後に実装する。軽微な変更は省略可。
- DB・認証・DIの変更前に実行時とテスト時の登録・EFモデル・初期設定を照合する。テスト用構成から本番を推測しない。[DB初期化・Migration](docs/deployment/api-operations.md#db初期化登録復旧コマンド)に従い、通常のリリース前開発ではMigrationの生成・適用を行わず設計時実行環境のみ整備する。
- `.env`を変更・コミットせず、秘密情報・実データもコミットしない。

## ChatGPT・Codexの作業分担

- ChatGPTは仕様整理・公式資料の調査・未決定事項の相談・Codex指示・設計/PRレビューを優先する。文書だけの変更や実行検証不要の軽微な変更は、可能ならChatGPTで完結する。
- Codexはコード変更・ビルド・テスト・実行時の調査を担当する。指示には基点/対象PR、変更範囲、参照正本・Skill、確定契約、完了条件を絞って示す。仕様全文や共通規約を指示に転記しない。
- 設計レビューが必要な作業は前節の手順に従う。確定事項・調査根拠は共有し、Codexは関連コード・採用版・実行環境で必要な確認を行う。軽微な承認済み修正は設計提示を繰り返さない。
- Codexの検証は関連テストを先に行い、全件検証は必須CIの結果を利用する。ローカル全件実行は原因調査・CIでは不足する検証など必要な場合に限る。ChatGPTのPRレビューは差分・関連契約・CI結果を確認し、同じ調査やテストを根拠なく繰り返さない。
- 同じ作業の修正は既存PR・ブランチを継続利用する。別チャットへ会話全文や大量ログを転記しない。役割分担を理由に必須の確認や利用者承認を省略しない。

## 適用するSkill

設計・実装・レビューでは[karpathy-guidelines](.agents/skills/karpathy-guidelines/SKILL.md)の4原則を適用する。仕様承認・既存テストは本書を優先する。

| 対象 | 必須Skill・正本 |
| --- | --- |
| WinUI画面構成・遷移・寿命・MVVM・レビュー | [monetail-winui-architecture](.agents/skills/monetail-winui-architecture/SKILL.md)・[画面仕様](docs/specs/winui/README.md)・[入力仕様](docs/specs/winui/common/input.md) |
| XAML・コントロール選定 | [winui-design](.agents/skills/winui-design/SKILL.md) |
| 業務UI | [windows-lob-xaml](.agents/skills/windows-lob-xaml/SKILL.md) |
| WinUIコードレビュー | [winui-code-review](.agents/skills/winui-code-review/SKILL.md) |
| Web画面設計・仕様整理・実装・レビュー | [monetail-web-design](.agents/skills/monetail-web-design/SKILL.md)・[modern-web-guidance](.agents/skills/modern-web-guidance/SKILL.md)・[Web画面仕様](docs/specs/web/README.md) |
| API設計・仕様・実装・レビュー・Codex指示 | [monetail-api-design](.agents/skills/monetail-api-design/SKILL.md)・[API仕様](docs/specs/api/README.md) |
| API内部設計・実装・リファクタリング・構造レビュー・Codex指示 | 上記に加え[monetail-api-architecture](.agents/skills/monetail-api-architecture/SKILL.md)・[API構成](docs/architecture/api.md) |
| 新APIのDB仕様・設計・実装・レビュー・Codex指示 | [monetail-db-design](.agents/skills/monetail-db-design/SKILL.md)・[DB仕様](docs/specs/db/README.md) |

- 複数に該当する場合は併用する。WinUIのその他のSkill・補足資料・レビュー範囲は[適用範囲](.agents/skills/README.md#winuiの適用範囲)に従う。無関係なSkillは読まない。
- 旧版に対応する新WinUI機能は着手前に旧版Designer・イベント、新版正本・現行実装を[画面契約の確認](.agents/skills/monetail-winui-architecture/SKILL.md#画面契約の確認)に従い照合する。PRでもXAML属性・イベント・テスト期待値を照合し、意図した差分・承認根拠・未確認事項を記録する。CI成功だけで互換・承認を証明しない。
- APIの規範標準・公式指針・OWASPはAPI設計Skill、内部の機能別構成・責務分離は内部設計Skill、実DBの整合性はDB設計Skillに従う。標準違反・脆弱性・確定契約との不整合は解決案を示し承認を得る。外部資料だけを根拠に契約を無断変更しない。

## 文書の正本と履歴

- 正本は1か所とし、他文書から直接リンクする。重複・移管済みの案内専用文書は削除する。番号付き文書名は使わず、DEC等の判断識別子は維持する。
- 業務規則は[業務仕様](docs/specs/business/README.md#記載範囲記載ルール)へ機能単位で移行する。各層は固有の入出力・検証順序・保証・操作を記載し、移行済み業務規則を再定義しない。未移行の正本は維持する。
- 確定仕様だけを正本に置く。記載ルールは[API](docs/specs/api/README.md#1-api仕様書の記載範囲)・[DB](docs/specs/db/README.md#db仕様書の記載ルール)・[WinUI](docs/specs/winui/README.md#記載範囲と記述形式)・[Web](docs/specs/web/README.md#記載範囲と記述形式)に従う。提案、実装差分、経緯は正本から分離する。
- 実装・契約変更で差分や状態が変わる場合は同じPRで該当する[API](docs/specs/api/README.md#3-機能別の実装状況契約参照先)・[DB](docs/specs/db/README.md)・[WinUI画面](docs/specs/winui/screen-inventory.md)・[Web画面](docs/specs/web/screen-inventory.md)台帳を更新する。入口は変化した行だけ更新する。
- 文書の配置・優先順位は[INDEX](docs/INDEX.md)に従う。旧版・比較・履歴は記録時点の資料とし、[凍結履歴](docs/history/README.md#凍結済み原文)は元コミットを参照する。
- [テスト・CI](tests/README.md)には検証方針・実行方法の変更だけを反映し、実行結果はPR・CIで管理する。途中経過の文書更新・コミット・再確認を増やさない。同じ指摘が続く場合だけ本書への規約追加を提案する。

## 検証・共有・報告

- 基点の関連テスト・成功済みCIを確認し、変更後は[テスト・CI](tests/README.md)に従い影響範囲と必須検証を実施する。全件の重複実行を避け、大きな変更は最小成立ケースから、多数の失敗は代表的な根本原因から調べる。
- レビューは変更差分と影響範囲を基本とし、認証・データ保全・共有契約に波及する全経路と必要な回帰検証を省略しない。未導入・未実施・未検証を成功扱いしない。
- CIは原則45〜60秒ごとに状態だけ確認し、失敗箇所のログだけ読む。待機中は文書・PR説明を確認し、ログの対象・結果を追跡できるよう上書きを避ける。
- コミットは独立した変更目的・責務・レビュー単位で分け、同じ目的の複数ファイルはまとめる。1ファイル1コミットや1PR1コミットを機械的な方針にしない。不要な分割・集約を避ける。
- 承認済み設計確定時と実装・必要テスト完了時にpushする。長い作業はDraft PRで共有し、mainへのマージは利用者の明示依頼を待つ。
- 報告は変更概要・検証結果・未解決事項に限定し、引継ぎはブランチ・コミット・PR・検証参照・未完了事項・利用者の制約に絞る。
