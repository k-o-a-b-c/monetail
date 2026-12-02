# 新APIのDB仕様・実装台帳

新APIのSQLite物理設計の入口。外部API契約は[API仕様](../api/README.md)、画面は[文書INDEX](../../INDEX.md)、運用・初期化は[42](../../42-api-foundation.md)、実装の責務は[API構成](../../architecture-api.md)、検証記録は[テスト台帳](../../../tests/README.md)を正本とする。旧Windows版は[旧DB仕様](../../02-database.md)を参照する。

## DB仕様書の記載ルール

- 機能単位で分割し、同じ機能の親子・関連テーブルは原則として同一文書にまとめる。テーブルごとの過度な分割は行わない。
- 機能別DB仕様の基本構成は、機能名・共通DB仕様と関連API正本へのリンク、テーブル構成（複数表の関係が必要な場合）、テーブル別の定義、テーブル間の整合性、保存・更新・削除時のDB固有の規則の順とする。該当事項のない見出しは設けない。
- テーブル別の定義は物理テーブル名を見出しとし、列定義の表（列・SQLite型・NULL・用途）と、PK・FK（参照先の列・削除動作）・UNIQUE・CHECK・索引を必要な粒度で記載する。列名は物理名、NULLは「可」「不可」とし、DB DEFAULTは設定する場合のみ明記する。C#型・業務上の値域・許容値等は個別列で必要な場合に明記する。物理制約とアプリケーション側の保証を区別する。
- 共通DB仕様の型・格納形式・命名・版生成等はリンクで参照し、個別表固有の列・制約・例外は省略しない。同じ物理列の定義はその所属テーブルの正本だけに置く。別機能で使用する場合は当該定義を参照する（例: 人物行の支払方法順序版は人物DB仕様に定義し、支払方法DB仕様から参照する）。
- 確定した最終物理仕様だけを正本に記載する。実装差分・未決定事項は実装台帳に分離する。Identity/OpenIddictの標準表は標準モデルを参照し、アプリ独自の拡張・設定・保存要件を中心に記載する。
- 共通規則は[共通DB仕様](common.md)に集約する。JSON・HTTP・操作手順・CLI・実装クラス・検証履歴はそれぞれの正本を参照する。専用テーブルのない履歴候補・推算・集計等のためだけにDB文書を増やさない。
- DB設計・レビューは[DB設計Skill](../../../.agents/skills/monetail-db-design/SKILL.md)を参照する。承認済みのAPI契約とDB仕様の差分は推測で解消せず、必要に応じて利用者に確認する。
- 旧文書から移行した物理仕様は旧文書に重複記載せず、互換リンクを残す。未移行の物理仕様は下表の既存文書を参照する。

## 認証DB

| 対象 | 正本 | 実装台帳 |
| --- | --- | --- |
| アカウント・ロール・パスキー | [identity](auth/identity.md) | [認証DB](implementation/auth.md) |
| セッション | [sessions](auth/sessions.md) | 同上 |
| 招待登録・復旧用コード | [enrollment](auth/enrollment.md) | 同上 |
| OAuth標準ストア | [oauth](auth/oauth.md) | 同上 |
| 管理メモ・アカウント作成成功記録 | [accounts](auth/accounts.md) | 同上 |

## 業務DB

現時点では以下の既存文書が正本。機能単位で照合後に移行する。未移行のファイル名だけの空文書は作らない。

| 対象 | 現在の正本 | 移行先ファイル名（features/配下） |
| --- | --- | --- |
| 家計簿・アカウント別順序・最終選択 | [DB・モデル](../../ledger-core-schema.md) | ledgers.md |
| 人物・参加者 | [人物DB](../../ledger-person-db.md)、[DB・モデル](../../ledger-core-schema.md) | persons.md / members.md |
| 招待 | [招待DB](../../ledger-core-schema.md#ledger-invitations-storage) | invitations.md |
| 科目 | [DB・モデル](../../ledger-core-schema.md#category-master) | categories.md |
| 支払方法 | [DB・モデル](../../ledger-core-schema.md) | payment-methods.md |
| 共通税区分・税率履歴 | [共通税履歴](../../ledger-core-schema.md#shared-tax-history) | tax-rates.md |
| レシート | [レシートDB](../../ledger-receipt-schema.md) | receipts.md |
| 振替 | [振替DB](../../ledger-transfer-db.md) | transfers.md |
| 残高 | [残高DB](../../ledger-balance-db.md) | balances.md |
| 支払メモ | [支払メモDB](../../ledger-payment-memo-db.md) | payment-memos.md |
| 業務成功再送記録 | [再送DB](../../ledger-operation-retries.md) | operations.md |

業務DBの差分は[業務DB実装台帳](implementation/business.md)を参照する。業務DB全体の詳細照合は後続作業とし、外部契約の差分は[API実装台帳](../api/README.md)を参照する。
