# 振替DB仕様（DB実装済み）

振替の**DB物理制約・トランザクション・更新版の保存**の正本。入力値・業務制約・HTTP応答・再送の外部契約は[振替API](specs/api/features/transfers.md)、実装差分は[API実装台帳](specs/api/README.md)を参照する。振替DBの確定範囲は実装済み。正式リリース前はMigrationを追加せず、`initialize-db`で新規DBの最新スキーマを作る。

参照：[入口・残課題](ledger-transfer.md)／[振替API](specs/api/features/transfers.md)／[振替履歴API](specs/api/features/transfer-history.md)／[WinUI画面](ledger-transfer-ui.md)／[既存レシートDB](ledger-receipt-schema.md)／[家計簿DBモデル](ledger-core-schema.md)。

## DB実装の範囲

`Features/Monetail/Transfers/LedgerTransfer`・`LedgerTransferModel`を`ApiDbContext`へ登録し、既存のモデル連動`initialize-db`が空の新規DBに13列・複合PK・5本のRESTRICT FK・下記4件のCHECK・一覧索引`ix_ledger_transfers_transaction`を作成する。既存EF規約のFK用索引を維持し、追加の検索索引・独自トリガー・Migrationは設けない。

通常起動や再初期化で既存DBを変更しない。振替表・索引がない旧構造は既存の構造検証で拒否するため、既存ファイルを保持して別の新規DBを準備する。[初期化手順](42-api-foundation.md#db初期化登録復旧コマンド)に従い、手動削除・自動修復で検査を回避しない。

DB工程はEFマッピング・物理制約・新規DB初期化まで。DBに追加のUUID/日時CHECKは設けていない。SQLite標準CHECKの文字列検証の限界は下記の確定仕様を維持する。APIの実装範囲は[API実装台帳](specs/api/README.md)、DBの検証範囲と結果は[tests/README.md](../tests/README.md#振替db確定範囲の実装)を参照する。

<a id="業務と入力値確定"></a>

## 物理列・キー・制約

- 振替の業務上の意味・所有者権限・入力制約は[振替API](specs/api/features/transfers.md)を参照する。

- **振替テーブル名は`ledger_transfers`とする**。レシートと同じ家計簿別の業務テーブルとし、未決定の物理列・制約・索引は[入口の残課題](ledger-transfer.md)で管理する。
- **家計簿参照は`FK(ledger_id) → ledgers(id)`とし、`ON DELETE RESTRICT`を指定する**（2026-11-15確定）。振替が存在する家計簿を物理削除できず、振替を連鎖削除しない。振替の複合主キー`(ledger_id, transfer_id)`は維持する。
- **振替一覧のキーセットページング用複合索引**は`ledger_transfers(ledger_id, transaction_at, transfer_id)`とする。同一家計簿の取引日時・振替IDによる降順走査にSQLiteの昇順B-tree逆走査を活用可能とする。外部契約は[振替API](specs/api/features/transfers.md#51-一覧get)を参照する。追加索引は下記の方針に従う。

- **`ledger_id`・`transfer_id`・`revision`のDB型はすべてSQLite `TEXT NOT NULL`**とする（2026-11-15確定）。`ledger_id`と`transfer_id`は複合主キーを構成し、`transfer_id`はサーバー発行UUID v7、`revision`はUUID v4。UUIDのDB表記は[共通DB仕様](specs/db/common.md#uuidの保存)に従う。

- **振替元・振替先の物理列名はそれぞれ`from_payment_method_id`、`to_payment_method_id`**とし、**どちらもSQLite `TEXT NOT NULL`**とする（2026-11-15確定）。保存時は両方必須で、未選択（NULL）のまま保存できない。両列は、それぞれ`ledger_id`を含む複合FKで`ledger_payment_methods(ledger_id, payment_method_id)`へ接続する。別家計簿の支払方法は参照不可。どちらかの側からでも振替に参照されている支払方法の物理削除は**`ON DELETE RESTRICT`**で禁止し、振替を連鎖削除しない。人物IDは振替行へ重複保存せず、支払方法の所有人物を参照する。
- **振替元と振替先の同一IDをDBでも禁止**するため、`ledger_transfers`に`CHECK (from_payment_method_id <> to_payment_method_id)`を設ける（2026-11-15確定）。両列の`NOT NULL`と組み合わせ、NULLと同一IDのいずれも保存させない。API側の同一ID検証も維持する。
- 振替名マスタは設けない。

- **`ledger_transfers`の保存型**：`amount`はSQLite `INTEGER NOT NULL`、`name`は`TEXT NOT NULL`、`memo`は`TEXT NULL`。入力値の検証は[振替API](specs/api/features/transfers.md#3-振替の値業務制約)を正本とする。**DBの文字列検証はSQLite標準CHECKによる基本検証に限定し、Unicode全体にわたる厳密な文字数・空白・改行の一致は保証しない**（2026-11-15 B案採用）。独自SQLite関数・全接続への関数登録は導入しない。
- **SQLite標準CHECKによる文字列の基本検証**（2026-11-15確定）：`name`は`CHECK (length(name) BETWEEN 1 AND 100 AND length(trim(name)) > 0)`とし、`memo`は`CHECK (memo IS NULL OR (length(memo) BETWEEN 1 AND 100 AND instr(memo, char(10)) = 0 AND instr(memo, char(13)) = 0))`とする。`name TEXT NOT NULL`、`memo TEXT NULL`を維持。SQLiteの`length(TEXT)`はUnicodeコードポイント単位、`trim()`は既定でASCIIスペースのみ、改行CHECKはCR/LFのみを検査する。したがってUTF-16コード単位数の上限やUnicodeの空白・改行に関する厳密な検証はAPIの値・業務制約に従う。**APIを介さない直接SQL書込には文字列仕様に反する値が入り得る**ことを運用上の制約として明記する。文字列検証のための独自DB関数を設けず、DBの制約をAPIと同等と表現しない。
- **既存の空文字データ**：メモの論理的なNULL正規化・読取・無変更比較・再送同一性は[振替API](specs/api/features/transfers.md)に従う。既存DB全体を読取時に自動更新しない。正式リリース前の既存DBは初期化・確認済みの明示的なデータ整備を別途実施し、保存済み振替ID・監査情報・更新版を黙って書き換えない。
- **振替金額のDB CHECK**（2026-11-15確定）：`CHECK (typeof(amount) = 'integer' AND amount BETWEEN 1 AND 2147483647)`を`ledger_transfers`に設ける。レシートのInt32型チェックと同じくSQLiteの`typeof()`と範囲判定を併用し、振替では正整数のみ許可する。`NOT NULL`も維持し、API側の同値域検証も併用する。Int64化は[未決定事項](ledger-transfer.md)の将来検討事項のまま。

- **取引日時`transaction_at`はSQLite `TEXT NOT NULL`、`yyyy-MM-ddTHH:mm:ss`（タイムゾーン・UTCオフセットなし、小数秒なし、秒精度）**とし、入力された日時を時差変換せず保存する（2026-11-15確定）。APIの日時表現は振替APIに従う。取引日を用いる月次集計・支払方法の有効期間などの判定は、この日時のカレンダー日付を基準とする。**作成・更新の監査日時は取引日時と分離し、UTCで記録**する。
- **監査情報はレシート親と同じ4列を`ledger_transfers`に設ける**（2026-11-15確定）。`created_by_auth_user_id`・`updated_by_auth_user_id`（いずれも`TEXT NOT NULL`、認証アカウントID）、`created_at_utc`・`updated_at_utc`（いずれも`TEXT NOT NULL`、UTC日時）をサーバーで記録する。新規登録時は作成者＝更新者、作成日時＝更新日時。通常の実変更時は作成側2列を保持し、更新者・更新日時を更新する。**両認証アカウントIDはそれぞれ`AspNetUsers(Id)`への`ON DELETE RESTRICT` FK**を設ける。無変更PUTではいずれの監査列も更新しない。

## 振替DB保存の原子性・更新版・索引（2026-11-15確定）

- **原子性**：POST（流用登録を含む）・PUT・DELETEは、振替本体の業務変更・`revision`／監査列の更新・`operation_requests`への成功再送記録を**同じSQLiteトランザクション**で確定する。バリデーション・権限照合・版照合・再送記録の作成を含む処理の途中で失敗した場合は**全体をロールバック**し、振替だけ保存／削除されて再送記録が残らない状態、または再送記録だけ残る状態を作らない。更新・削除の`revision`照合は保存処理と原子的に行い、競合時は変更を確定しない。
- **更新版・監査値の保存**：更新版の発行・無変更判定・再送の外部契約は[振替API第7節](specs/api/features/transfers.md#7-整合性再送)に従う。無変更PUTでは振替行へのUPDATEを行わず、成功再送記録のみを同一トランザクション内で保存する。更新・削除は現行`revision`との照合を原子的に行う。
- **索引の最小構成**：確定済みの`(ledger_id, transaction_at, transfer_id)`一覧キーセット用複合索引を基本とし、主キー・FK・一意制約の実現に必要な構造を除いて**先回りした追加索引は採用しない**。人物・振替元／先の検索、振替名候補・補完等に追加索引が必要かどうかは、実装時の`EXPLAIN QUERY PLAN`と代表的データ量での性能測定を根拠に判断する。必要性が確認されたものだけ、別途設計・検証して追加する。
- API実装状況は[API実装台帳](specs/api/README.md)を参照。**実運用DBでの検証は未実施**。
