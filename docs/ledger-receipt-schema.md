# レシートDBの物理設計（DBモデル・初期化実装済み）

更新: 2026-11-10。対象は**新APIのSQLite/EF Core**。旧VB/WinFormsの保存テーブルは変更しない。
本書は**承認済みの業務・保存要件**と、**実装前に確認する物理列・索引・制約の設計案**を区別する。表に示す列や索引のうち明示的に確定していない物理仕様は、設計候補のまま扱う（Codexが独断で採用しない）。採用状況は[実装ガイド](ledger-receipt-implementation.md#db実装の判断境界)を参照。
関連: [科目・税・権限](ledger-core-schema.md#category-receipt-handoff)、[計算・集計](12-calculation-contract.md)、[旧DB](02-database.md)、[既存の再送契約](ledger-operation-retries.md)。

**DBの実装状態：** 4表のEF Coreモデル、複合PK/FK、RESTRICT、科目グループのUNIQUE、行内CHECKと索引を実装済み。現行4表は新規DB作成・既存DB構造照合に含まれる。税設定・明細等の列挙型のTEXT統一（DEC-493）、入力形式CHECKの整理（DEC-497）、レシート内部のCASCADE化（DEC-498）とDEC-371の仮登録列追加は未実装であり、対応・検証は[DB実装台帳](specs/db/implementation/business.md)・[API実装台帳](specs/api/README.md)で管理する。既存DBの自動更新・Migration追加は行わない。APIの外部契約は[レシートAPI](specs/api/features/receipts.md)・[履歴API](specs/api/features/receipt-history.md)、APIの実装状況は[API実装台帳](specs/api/README.md)、画面の実装状況は[画面台帳](screen-inventory.md)を参照する。

取引日時・UTC監査日時の保存形式は[共通DB仕様](specs/db/common.md#日付時刻日時の保存)に従う。FKの削除動作は[共通DB仕様](specs/db/common.md#外部キーの削除動作)に従い、レシート内部の親子はCASCADE、それ以外はRESTRICTとする。必要なFK列索引はEFの規約と複合PK/索引の先頭列を利用する。一覧の必須索引は昇順B-treeの逆走査で日時・IDのBINARY降順を処理できることを実行計画で検証した。追加候補の支払方法・日時複合索引は今回追加していない。

## 1. 全体構造とキー

| テーブル | 粒度 | 主キー（確定） | 親 |
| --- | --- | --- | --- |
| `ledger_receipts` | レシート1件 | (`ledger_id`, `id`) | 家計簿・支払方法 |
| `ledger_receipt_groups` | 科目ごとのグループ | (`ledger_id`, `id`) | レシート・科目 |
| `ledger_receipt_details` | 購入・収支明細1行 | (`ledger_id`, `id`) | グループ |
| `ledger_receipt_detail_people` | 明細に対応する人物1人 | (`ledger_id`, `detail_id`, `person_id`) | 明細・人物 |

- **確定方針:** 家計簿をまたぐ参照は禁止。業務IDはサーバー発行の**UUID v7**、更新版はUUID v4。保存形式は[共通DB仕様](specs/db/common.md#uuidの保存)に従う。要求IDの発行・再送は[レシートAPI第7節](specs/api/features/receipts.md#書込の再送)に従う。IDの採番順を一覧表示順に流用しない。現在のマスタAPIはv7化前のため、業務ID全体の切り替えは既存データ・既存認証との整合性を別途確認する。
- **確定方針:** 既存マスタと同じく**`ledger_id`を含む複合PK**とし、レシート・グループ・明細の**ID単独にUNIQUE索引を追加しない**。UUID v7はサーバーが発行するが、DBで保証する一意性は各家計簿内の複合キー単位。これは既存の科目・人物・支払方法と同じ設計であり、家計簿をまたぐID単独の一意性をDB要件にしない。グループの「同じレシート内に同科目を重複させない」複合UNIQUE索引は別途設ける。
- 子テーブルには`ledger_id`を必ず持ち、すべてのFKは**同一家計簿内の複合FK**とする。参照中のマスタ・認証アカウントの削除はRESTRICT。**レシート内部の親子FKはCASCADE**とし、親の削除によりグループ・明細・対象人物の関連行を単一トランザクションで削除する。人物・科目・支払方法・家計簿・認証アカウント自体は削除しない。
- 新規レシートのヘッダーから明細・対象人物まで一括確定する。部分保存や親だけのコミットは行わない。

## 2. `ledger_receipts`（レシート親）

列名は旧版の `date` → `transaction_at`、`tax_type` → `tax_inclusion_mode`、`total` → `total_amount` に整理した。**これは新テーブルの列名であり、旧版の列名・値・計算処理は変更しない。** 列順はキー → 取引内容 → 税・周期・金額 → メモ → 更新版・監査情報の順。

| 列 | SQLite型・NULL | 内容 |
| --- | --- | --- |
| `ledger_id` | TEXT NOT NULL | 家計簿ID、PKの一部 |
| `id` | TEXT NOT NULL | UUID v7、PKの一部 |
| `transaction_at` | TEXT NOT NULL | **取引日時を時刻まで保持**。旧版のローカル日時をUTCへ読み替えず、日付部分を税率履歴・有効期間の照合に使う。日時TEXTは[共通DB仕様](specs/db/common.md#日付時刻日時の保存)に従う。APIの`transactionAt`は秒精度・タイムゾーンなしの確定契約に従う |
| `shop_name` | TEXT NOT NULL | 店名。マスタFKは設けず、自由入力。**上限100 UTF-16コード単位（DEC-211）** |
| `shop_location` | TEXT NULL | 店舗所在地。未入力は`NULL`で保存する。**上限100 UTF-16コード単位（DEC-211）** |
| `payment_method_id` | TEXT NOT NULL | `(ledger_id, payment_method_id)`で支払方法FK |
| `tax_inclusion_mode` | TEXT NOT NULL | `Inclusive` / `Exclusive` |
| `tax_rounding_mode` | TEXT NOT NULL | `Floor` / `HalfUp` |
| `is_provisional` | INTEGER NOT NULL | レシート単位の仮登録フラグ。0=false、1=true。業務上の意味は[レシートAPI](specs/api/features/receipts.md#3-レシートの値業務制約)に従う |
| `recurrence_interval` | INTEGER NULL | 周期間隔。設定時は整数、1〜2,147,483,647（Int32） |
| `recurrence_unit` | TEXT NULL | `Week` / `Month` / `Year` |
| `total_amount` | INTEGER NOT NULL（確定） | 保存時に計算した合計を必ず保持。符号付きInt32範囲内。旧版のNULL値は移行時に個別対応 |
| `memo` | TEXT NULL | レシート自由記述。旧`tag`相当。空欄は`null`、上限100 UTF-16コード単位 |
| `revision` | TEXT NOT NULL | レシート単位の楽観的更新版（UUID v4） |
| `created_by_auth_user_id` | TEXT NOT NULL | 作成した認証アカウントID |
| `created_at_utc` | TEXT NOT NULL | 作成UTC日時 |
| `updated_by_auth_user_id` | TEXT NOT NULL | 最終更新した認証アカウントID（新規時は作成者） |
| `updated_at_utc` | TEXT NOT NULL | 最終更新UTC日時（新規時は作成日時） |

**業務上必要な制約と検索用索引候補**

- `FK(ledger_id)→ledgers(id)`、`FK(ledger_id,payment_method_id)→ledger_payment_methods(ledger_id,id)`を設ける（いずれもRESTRICT）。**作成者・更新者の両IDはそれぞれ`AspNetUsers(Id)`へのRESTRICT FKを設定する（確定）**。レシート監査情報に参照されている認証アカウントは物理削除不可とし、無効化しても履歴と認証IDを残す。アカウント退会・削除機能は現時点で未実装であり、将来の退会仕様は別途検討する。
- `CHECK(is_provisional IN (0, 1))`。
- 税設定は[共通DB仕様](specs/db/common.md#列挙型の保存)に従い、`CHECK(tax_inclusion_mode IN ('Inclusive','Exclusive'))`、`CHECK(tax_rounding_mode IN ('Floor','HalfUp'))`を設ける。`total_amount`はNOT NULLかつ符号付きInt32範囲内。
- 周期は**両列NULL（初期値：なし）または両列非NULL**。非NULL時は`typeof(recurrence_interval) = 'integer'`かつ`recurrence_interval BETWEEN 1 AND 2147483647`、`recurrence_unit IN ('Week','Month','Year')`をDBで検証し、APIでも同じ値域を検証する。隔週は2+Week、3か月ごとは3+Month。曜日・営業日などの規則列は持たない。
- 周期がある場合、レシート内に`occurrence_type='Regular'`の明細が**1件以上必須**。周期なしでも定期明細を認める。これは行をまたぐためAPIの一括保存トランザクションで検証する。
- **一覧GETのキーセットページングに用いる索引**：`(ledger_id, transaction_at, id)`はDEC-231で参照する検索順序に合わせて整備する（時刻降順・IDのBINARY降順を検証）。**追加最適化の候補**：支払方法絞り込み用の`(ledger_id, payment_method_id, transaction_at, id)`は、検索の実行計画・計測で必要性を確認して採否を判断する。両者を無条件に「確定済み索引2本」と扱わない。日時TEXTは[共通DB仕様](specs/db/common.md#日付時刻日時の保存)に従い、字句順が時系列順と一致する。
- `revision`はレシート親のみ。明細・グループ単位の更新版は持たない。

## 3. `ledger_receipt_groups`（科目グループ）

**税率は明細単位で保持**し、グループは科目とメモのみを保持する。同じ科目内に異なる税率の明細を登録できる（DEC-155）。

| 列 | SQLite型・NULL | 内容 |
| --- | --- | --- |
| `ledger_id` | TEXT NOT NULL | 家計簿ID、PKの一部 |
| `id` | TEXT NOT NULL | UUID v7、PKの一部 |
| `receipt_id` | TEXT NOT NULL | 同一家計簿レシートへの複合FK（CASCADE） |
| `category_id` | TEXT NOT NULL | 同一家計簿科目へのFK。既存グループでは変更不可（[レシートAPI](specs/api/features/receipts.md)） |
| `memo` | TEXT NULL | グループ自由記述。空欄は`null`、上限100 UTF-16コード単位 |

- **同一レシート・同一科目のグループは1件**。率が異なってもグループを分割しない。
- 重複禁止は通常の複合UNIQUE索引1本。`category_id`はNOT NULLであり、税率がグループにないため、税率NULL用の部分UNIQUE索引は不要。

```sql
CREATE UNIQUE INDEX ux_ledger_receipt_groups_category
  ON ledger_receipt_groups(ledger_id, receipt_id, category_id);
```

- **グループの表示順列はなし**。科目の`display_order ASC, id ASC`に従う。グループ自体は税率で並べ替えない。
- 科目の`tax_category_code`は明細作成時の税率初期選択だけに用いる。グループに税区分・税率・課税対象フラグを持たせない。
- 使用済み科目の`income_expense`変更は拒否。名前・初期税区分など他の編集は可能。参照中の科目削除はRESTRICT。

## 4. `ledger_receipt_details`（明細）

旧版の `fee` → `unit_price`、`discount_fee` → `unit_discount_amount` に変更し、`display_order` を親キー直後に置く。実税率`tax_rate`は明細単位で保持する。旧Windows版の物理列・計算処理は変更しない。

| 列 | SQLite型・NULL | 内容 |
| --- | --- | --- |
| `ledger_id` | TEXT NOT NULL | 家計簿ID、PKの一部 |
| `id` | TEXT NOT NULL | UUID v7、PKの一部 |
| `group_id` | TEXT NOT NULL | 同一家計簿グループへの複合FK（CASCADE） |
| `display_order` | INTEGER NOT NULL | グループ内の並び順。`typeof()`で整数かつ0〜2,147,483,647（Int32）を検証 |
| `name` | TEXT NOT NULL | 明細名。空文字不可。**上限100 UTF-16コード単位（DEC-211）** |
| `unit_price` | INTEGER NOT NULL | 単価、符号付きInt32（旧版`fee`） |
| `quantity` | INTEGER NOT NULL | 数量、1以上・Int32上限以下 |
| `unit_discount_amount` | INTEGER NOT NULL | 1単位の値引額、符号付きInt32（旧版`discount_fee`） |
| `discount_rate` | TEXT NOT NULL | 率値引（%）、Decimal、0～100、小数可 |
| `tax_rate` | TEXT NULL | **実税率（%）、Decimal。NULL=非課税、数値0=課税0%** |
| `expense_type` | TEXT NOT NULL | `Fixed` / `Variable` / `Excluded` |
| `occurrence_type` | TEXT NOT NULL | `Regular` / `Irregular` / `Temporary` |
| `memo` | TEXT NULL | 明細自由記述。空欄は`null`、上限100 UTF-16コード単位 |

- 明細・レシート合計の計算は[計算契約](12-calculation-contract.md)、入力値の検証は[レシートAPI](specs/api/features/receipts.md)を正本とする。
- `discount_rate` と `tax_rate` は[共通DB仕様](specs/db/common.md#数値真偽値の保存)に従うDecimalのTEXT保存。非課税NULLと課税0%を区別する。APIの形式・同値判定は[レシートAPI](specs/api/features/receipts.md)に従う。
- 税率は明細ごとに保存し、同じグループに非課税・課税0%・複数税率を混在させられる。税率の候補・初期選択は[画面仕様](ledger-receipt-ui.md)（非課税科目は履歴なしでも非課税）、保存時の有効性検証は[レシートAPI](specs/api/features/receipts.md)に従う。
- 税込・税抜と端数方式はレシート単位に保持する。合計・参考額の計算規則は[計算契約](12-calculation-contract.md)に従う。
- 費用区分・発生区分・周期の業務制約は[レシートAPI](specs/api/features/receipts.md)、初期値は[画面仕様](ledger-receipt-ui.md)に従う。
- 明細は`display_order ASC, id ASC`で表示。順序は非負、同順序は許容しIDで安定ソートする。
- 名称・メモの文字数制約は[レシートAPI](specs/api/features/receipts.md)に従う。

レシート書込・読取の詳細なHTTP/JSON契約は[レシートAPI](ledger-receipt-api.md)、画面・履歴候補は[WinUI](ledger-receipt-ui.md)・[候補](ledger-receipt-suggestions.md)を参照。

<a id="メモの共通null正規化親科目グループ明細"></a>

### 所在地・メモのNULL正規化

- 所在地・親・グループ・明細のメモは任意値として[保存用フリーテキストの共通契約](ledger-core-api.md#保存用フリーテキストの共通契約)に従って保存する。入力・応答・同値判定の契約は[レシートAPI](specs/api/features/receipts.md)に従う。
- 親／グループ／明細の各`memo`は`TEXT NULL`とし、文字数・空文字・空白・改行の検証は[共通DB仕様](specs/db/common.md#check制約と入力検証)に従いAPIで行う。入力形式のCHECKは設けない。
- **旧データ**：読み取りだけでDBを自動更新しない。保存済み空文字の物理的な是正は既存DB確認後に別途明示的に実施する。正式リリース前はMigrationを追加せず、新規`initialize-db`に最新の制約を適用する。

## 5. `ledger_receipt_detail_people`（対象人物）


| 列 | SQLite型・NULL | 内容 |
| --- | --- | --- |
| `ledger_id` | TEXT NOT NULL | 家計簿ID、PKの一部 |
| `detail_id` | TEXT NOT NULL | 同一家計簿明細への複合FK（CASCADE）、PKの一部 |
| `person_id` | TEXT NOT NULL | 同一家計簿人物へのFK、PKの一部 |

- 明細に紐づく人物は**0人以上**。同じ人物の重複をPKで防ぐ。人物は家計簿の人物IDであり、認証ユーザーIDではない。
- 人別の金額按分は別の金額列で保持せず、既存の参考額計算を利用する。人数で割った端数の扱いは[計算仕様](12-calculation-contract.md)を維持する。
- 人物の削除は参照が残る間RESTRICT。作成/編集/削除は親レシートのトランザクションで実施する。

## 6. FK・保存・読取の原則

- 必須の複合FK：グループ→レシート、グループ→科目、明細→グループ、明細対象者→明細/人物、親→支払方法。いずれも`ledger_id`を含む。必要な親の`(ledger_id,id)`キーと子FK列索引を用意する。
- 基本的な`CHECK`：各列の列挙値、Int32範囲、数量正値、周期2列のNULL一致、表示順非負。Decimalの解析、**明細ごとの税率と取引日の適合性**、科目別費用区分、周期に対応する定期明細の有無、取引日に有効な科目・支払方法・人物などの条件はAPIの保存トランザクションで検証する。

- レシート削除は認可・更新版照合・再送契約に従って親を削除し、CASCADEにより子を削除する。PUTで既存明細を移動する場合は、移動先のグループを確定し、明細IDを維持したFKの変更をDBに反映してから不要な元グループを削除する。移動した明細と維持する対象人物の関連行は削除しない。これらと成功再送記録を同一トランザクションで確定し、失敗時は全取消。読込だけでは保存済み合計・税率・明細・履歴を補正しない。
- 同じ数値税率の課税**明細**は科目やグループが異なってもレシート全体で合算し税端数処理。非課税は別集計し課税0%と区別する。グループ/明細/人別の参考額が親合計と1円以上ずれる場合があることを保持する。

## 実装境界

- 本書はDB4表・FK・列・索引・CHECKの物理設計の参照先。**業務ルール・複合PK/FK・同一科目グループの一意性・保存条件は必須**であり、実装方法の細部（特に追加検索索引）は検証可能な設計判断と区別する。明示的に未承認の物理列・制約を確定扱いしない。最初のDB実装PRでは[工程別の判断境界](ledger-receipt-implementation.md#db実装の判断境界)を確認する。

- **正式リリース前**はEF Core Migrationを追加しない。`initialize-db`が現行EFモデルから**空の新規DBを最新スキーマで作成**する。既存DBを自動更新・変換しない。**正式リリース後**にMigrationを導入する方針。運用境界は[API DB初期化](42-api-foundation.md#db初期化登録復旧コマンド)を正本とする。
