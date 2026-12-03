# 新APIのDB仕様・実装台帳

新APIのSQLite物理設計の入口。外部API契約は[API仕様](../api/README.md)、画面は[文書INDEX](../../INDEX.md)、運用・初期化・Migrationは[API起動・運用](../../deployment/api-operations.md#db初期化登録復旧コマンド)、実装の責務は[API構成](../../architecture/api.md)、検証記録は[テスト台帳](../../../tests/README.md)を正本とする。旧Windows版は[旧DB仕様](../../legacy/database.md)を参照する。

## 業務モデルの設計方針

新版は旧版の基本機能を維持しつつ、業務モデルとDB構造を一から設計する。レシート・振替・残高・支払メモ・マスタ・集計の操作・記録内容・計算結果を整理し、必要な表・列・型・NULL許容・関連・制約・索引を選ぶ。旧版の表名・列名・Seq／Code・列の存在をそのまま新版の要件としない。

構造の再設計と機能変更は分け、旧版と異なる操作・計算・保存内容を採用する場合は[開発規約](../../../AGENTS.md)に従い事前に確認する。既存データの引継ぎ・保存時合計の保持は[旧DB引継ぎ](../../migration/legacy-database.md#新規利用と既存dbの境界)、実装の命名は[構成](../../architecture/winui.md#新版windows版の構成)を参照する。

## DB仕様書の記載ルール

- 対象・関連仕様、テーブルと関係、物理列（列名、SQLite型、NULL許容、用途）、PK・FK・UNIQUE・CHECK・索引（該当するもののみ）、保存・削除時のDB整合性を必要な粒度で記載する。
- 列の記載順は、主キー → 同種テーブルの共通基本属性 → テーブル固有の業務属性・参照ID → 行更新版・順序版 → 監査列を基本とする。人物・科目・支払方法等の共通マスタ属性は `name`、`valid_from`、`valid_to`、`display_order` の順にまとめ、存在する列だけ記載する。取引日時や発行・期限・消費・失効等の業務上のまとまりは保ち、監査列は作成者・作成日時・更新者・更新日時の順とする。標準ライブラリのモデルは対象外とする。これは文書の記載順であり、実DBの物理列順やEF Coreの列順設定を強制せず、複合キー・索引内の列順も変更しない。
- 独自列のNULL許容は列定義に可・不可で明記する。DB DEFAULTは設定する列だけ用途欄または本文に明記し、既定値専用の列は必須としない。C#の初期値は固有の保存条件がある場合だけ記載し、APIの省略時の値はAPI正本を参照する。共通規則は[既定値と初期値](common.md#既定値と初期値)に従う。
- DB正本には物理設計、保存・削除・読取の整合性、DBとアプリケーションの保証範囲を記載する。APIの入力許容条件・検索や応答の仕様、画面や利用者の操作手順、CLIの入力検証・操作条件は、それぞれの正本を参照し、DB制約や保存上の保証に必要な範囲を超えて複製しない。
- 確定した最終物理仕様だけを正本に記載する。実装差分・未決定事項は実装台帳に分離する。Identity/OpenIddictの標準表は標準モデルを参照し、アプリ独自の拡張・設定・保存要件を中心に記載する。
- 共通規則は[共通DB仕様](common.md)に集約する。API生成UUIDのバージョンは[共通UUID契約](../api/common/validation.md#uuid)を正本とし、DB仕様で重複定義しない。JSON・HTTP・操作手順・CLI・実装クラス・検証履歴はそれぞれの正本を参照する。共通の監査列・排他制御・トリガー方針は各機能で繰り返さず、機能固有の保存条件・制約を記載する。単一列PKは用途欄に「・PK」、複合PKは制約一覧に記載する。制約一覧はPK・FK・UNIQUE・CHECK・索引の順とし、該当する項目だけを箇条書きにする。FKは参照元・参照先・ON DELETEの動作を明記し、CHECKの条件はSQL式で示す。複数条件の記載単位はDDLでの制約の分割・結合を指定しない。索引の共通規則は[共通DB](common.md#索引の構成)に従い、個別仕様には固有の列構成・用途・条件を記載する。列の用途では認証アカウントID、行更新版、順序版、UTC日時等の用語を用い、対象固有の意味を添える。専用テーブルのない履歴候補・推算・集計等のためだけにDB文書を増やさない。
- DB設計・レビューは[DB設計Skill](../../../.agents/skills/monetail-db-design/SKILL.md)を参照する。承認済みのAPI契約とDB仕様の差分は推測で解消せず、必要に応じて利用者に確認する。
- 旧文書から移行した物理仕様は重複記載しない。固有内容のない案内文書は参照を正本へ更新して削除し、必要な互換リンクのみ残す。

## 認証DB

| 対象 | 正本 | 実装台帳 |
| --- | --- | --- |
| アカウント・ロール・パスキー | [identity](auth/identity.md) | [認証DB](implementation/auth.md) |
| セッション | [sessions](auth/sessions.md) | 同上 |
| 招待登録・復旧用コード | [enrollment](auth/enrollment.md) | 同上 |
| OAuth標準ストア | [oauth](auth/oauth.md) | 同上 |
| 管理メモ・アカウント作成成功記録 | [accounts](auth/accounts.md) | 同上 |

## 業務DB

機能単位の物理仕様は以下の12正本を参照する。旧文書は必要な互換リンクのみ残す。

| 対象 | 正本 |
| --- | --- |
| 家計簿・アカウント別順序・最終選択 | [ledgers](features/ledgers.md) |
| 人物 | [persons](features/persons.md) |
| 参加者 | [members](features/members.md) |
| 招待 | [invitations](features/invitations.md) |
| 科目 | [categories](features/categories.md) |
| 支払方法 | [payment-methods](features/payment-methods.md) |
| 共通税区分・税率履歴 | [tax-rates](features/tax-rates.md) |
| レシート | [receipts](features/receipts.md) |
| 振替 | [transfers](features/transfers.md) |
| 残高 | [balances](features/balances.md) |
| 支払メモ | [payment-memos](features/payment-memos.md) |
| 業務成功再送記録 | [operations](features/operations.md) |

業務DBの差分は[業務DB実装台帳](implementation/business.md)、認証・業務共通のMigration先行整備は[設計時実行環境の実装差分](implementation/auth.md#migrationの設計時実行環境認証業務共通)を参照する。実生成スキーマ・実行検証の状況は実装台帳に記載し、外部契約の差分は[API実装台帳](../api/README.md)を参照する。
