# 残高DB仕様

残高の物理列・制約・索引・保存の正本。外部契約は[残高API](specs/api/features/balances.md)・[推算残高API](specs/api/features/balance-estimates.md)、状態は[API実装台帳](specs/api/README.md)。

## 物理列・キー・制約

テーブル `ledger_balances` は12列。残高レコード単位の表とし、登録日の親表・全体メモ・所有人物の重複列は設けない。

| 列 | SQLite型 | NULL許容 | 内容 |
| --- | --- | --- | --- |
| ledger_id | TEXT | 不可 | 家計簿ID |
| balance_id | TEXT | 不可 | UUID v7 |
| date | TEXT | 不可 | YYYY-MM-DD |
| payment_method_id | TEXT | 不可 | 支払方法ID |
| balance | INTEGER | 可 | Int64 |
| valuation_amount | INTEGER | 可 | Int64 |
| memo | TEXT | 可 | 正規化済み任意メモ |
| revision | TEXT | 不可 | UUID v4 |
| created_by_auth_user_id | TEXT | 不可 | 作成者 |
| created_at_utc | TEXT | 不可 | 作成UTC日時 |
| updated_by_auth_user_id | TEXT | 不可 | 更新者 |
| updated_at_utc | TEXT | 不可 | 更新UTC日時 |

- PK (ledger_id, balance_id)。UNIQUE (ledger_id, date, payment_method_id)。UUIDは[共通DB仕様](specs/db/common.md#uuidの保存)に従い、日付はDateOnlyの固定桁ISO形式。文字列照合はBINARY。
- FK ledger_id → ledgers(id)、(ledger_id, payment_method_id) → ledger_payment_methods(ledger_id, payment_method_id)、作成者・更新者 → AspNetUsers(Id)。すべてON DELETE RESTRICT。連鎖削除なし。
- CHECK (balance IS NOT NULL OR valuation_amount IS NOT NULL)、CHECK (balance IS NULL OR typeof(balance) = 'integer')、CHECK (valuation_amount IS NULL OR typeof(valuation_amount) = 'integer')。SQLite INTEGERのInt64値域を用いる。日付・メモの厳密な検証はAPI契約に従い、独自DB関数は導入しない。
- 支払方法のhas_valuationおよび人物・支払方法の期間と保存済み残高との相互整合性は[支払方法API](specs/api/features/payment-methods.md)・[人物API](specs/api/features/persons.md)・[残高API](specs/api/features/balances.md)に従う。

## 原子性・更新版・再送

同じ書込トランザクション内で認可・更新版・参照・業務制約を照合し、配列順に変更する。各追加・更新時のUNIQUE制約を有効に保ち、途中失敗は全変更と成功再送記録をロールバック。実変更のみ版・更新監査情報を変更する。新規作成時は作成者＝更新者、作成日時＝更新日時。無変更時は監査情報・版を維持する。

共通 `operation_requests` を使い、1成功要求につき1行、operation_type=balance.batch、result_id=家計簿ID、request_hashは正規化した要求全体（配列順を含む）のSHA-256照合値。個々の残高IDや応答本文を別表に保存しない。保持・再送は[共通再送](ledger-operation-retries.md)および残高API第7節に従う。

推算の基準残高・取引・対象マスタは同一読取スナップショットで取得する。具体的な読取／書込方式はAPI契約を満たし、実装検証で決める。

## 索引・初期化

PK・UNIQUE・FKに必要な索引を基本とし、日付単位一覧はUNIQUE索引の家計簿・日付を活用する。支払方法別の基準残高検索等の追加索引は代表データでの実行計画・性能確認を根拠に判断する。先回りした追加索引は設けない。

正式リリース前は最新EFモデルと新規 `initialize-db` で作成し、Migration追加・既存DBの自動更新・旧版データからの属性推定は行わない。[DB初期化](42-api-foundation.md#db初期化登録復旧コマンド)に従う。
