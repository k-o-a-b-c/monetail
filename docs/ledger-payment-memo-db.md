# 支払メモDB仕様

物理列・制約・索引・保存の正本。外部契約は[支払メモAPI](specs/api/features/payment-memos.md)、状態は[API実装台帳](specs/api/README.md)。

## 物理列・キー・制約

テーブル `ledger_payment_memos` は9列。

| 列 | SQLite型 | NULL許容 | 内容 |
| --- | --- | --- | --- |
| ledger_id | TEXT | 不可 | 家計簿ID |
| payment_method_id | TEXT | 不可 | 支払方法ID |
| check_date | TEXT | 可 | YYYY-MM-DD |
| memo | TEXT | 可 | 正規化済み任意メモ |
| revision | TEXT | 不可 | UUID v4 |
| created_by_auth_user_id | TEXT | 不可 | 作成者 |
| created_at_utc | TEXT | 不可 | 作成UTC日時 |
| updated_by_auth_user_id | TEXT | 不可 | 更新者 |
| updated_at_utc | TEXT | 不可 | 更新UTC日時 |

- PK (ledger_id, payment_method_id)。UUIDは小文字N形式、日付はDateOnlyの固定桁ISO形式。文字列照合はBINARY。
- FK ledger_id → ledgers(id)、(ledger_id, payment_method_id) → ledger_payment_methods(ledger_id, payment_method_id)、作成者・更新者 → AspNetUsers(Id)。すべてON DELETE RESTRICT。連鎖削除なし。
- CHECK (check_date IS NOT NULL OR memo IS NOT NULL)。日付・文字列の厳密な検証はAPI契約に従う。独自DB関数は導入しない。
- 推算残高、所有人物、表示順は保存しない。人物・支払方法の有効期間は保存制限にしない。

## 原子性・更新版・再送

認可・存在・版・業務制約を同一書込トランザクション内で照合し、全件成功または全件ロールバックとする。新規は作成者＝更新者、作成日時＝更新日時。実変更時は版と更新監査を変更し、無変更時は保持する。削除後の再登録は新しい版・監査情報を設定する。

共通 `operation_requests` を使用し、成功要求につき1行、operation_type=payment_memo.batch、result_id=家計簿ID、request_hashは対象家計簿と正規化した要求内容（全配列要素・配列順を含む）のSHA-256照合値。応答本文・専用再送表・履歴表は設けない。保存・再送・一覧応答は[支払メモAPI第7節](specs/api/features/payment-memos.md#7-整合性再送)・[共通再送](ledger-operation-retries.md)に従う。

## 索引・初期化

PK・FKに必要な索引を基本とし、先回りした追加索引を設けない。正式リリース前は最新EFモデルと新規 `initialize-db` で作成し、Migration追加・既存DBの自動更新は行わない。[DB初期化](42-api-foundation.md#db初期化登録復旧コマンド)に従う。
