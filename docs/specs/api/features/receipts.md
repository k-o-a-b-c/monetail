# レシートAPI・業務契約

**レシートの一覧・詳細取得・保存・削除APIの外部契約の正本。**

## 1. 対象・関連契約

- 対象：レシート全体の参照・作成・更新・削除の5操作。全パスは `/ledgers/{ledgerId}` の下。
- 対象外：履歴候補・基本情報自動補完（[履歴API](receipt-history.md)）、個別の科目グループ・明細の書込、マスタの管理、画面操作。
- 関連契約：[家計簿API](ledgers.md)、[人物API](persons.md)、[科目API](categories.md)、[支払方法API](payment-methods.md)、[共通税区分・税率履歴API](tax-rates.md)、[レシートDB](../../../ledger-receipt-schema.md)、[計算契約](../../../12-calculation-contract.md)、[レシート画面](../../../ledger-receipt-ui.md)。
- 共通契約：[認証API](../README.md#auth-api)、[セッション保護](../auth/security.md)、[Windows認証](../../../auth-windows-oauth.md)、[共通HTTP境界・回数制限](../common/http.md)、[共通再送](../common/retries.md)。

## 2. エンドポイントと権限

| メソッド・パス | 動作 | 権限 | HTTP成功コード |
| --- | --- | --- | --- |
| `GET /ledgers/{ledgerId}/receipts` | 一覧取得 | Admin・Editor・Viewer | 200 |
| `GET /ledgers/{ledgerId}/receipts/{receiptId}` | 詳細取得 | Admin・Editor・Viewer | 200 |
| `POST /ledgers/{ledgerId}/receipts` | 全体作成 | Admin・Editor（下記） | 201 |
| `PUT /ledgers/{ledgerId}/receipts/{receiptId}` | 全体更新 | Admin・Editor（下記） | 204 |
| `DELETE /ledgers/{ledgerId}/receipts/{receiptId}` | 全体削除 | Admin・Editor（下記） | 204 |

APIは各要求で認証・対象家計簿への現在の参加と操作権限を検証する。全体管理者の権限は家計簿Adminの権限を代替しない。家計簿に参加しない全体管理者にもアクセスを認めない。新規書込要求ではAdminは家計簿内の全レシートを書き込める。Editorは本人対応人物が所有する支払方法のレシートに限り書込可。PUTは変更前と変更後の両方の支払方法について検証する。作成者で権限を判定しない。成功済み要求の再送は第7節に従う。

## 3. レシートの値・業務制約

| 項目 | 契約 |
| --- | --- |
| ID・更新版 | レシート・グループ・明細IDと更新版はAPIが[共通UUID契約](../common/validation.md#uuid)に従って生成。削除済みIDは再利用しない |
| 取引日時 | ローカル日時（[共通の日付・日時形式](../common/validation.md#日付日時)）。税率・マスタ期間照合は日付部分を使用 |
| 店名・所在地・品名 | 店名・品名は必須値、所在地は任意値。[保存用フリーテキストの共通契約](../common/validation.md#保存用フリーテキストの共通契約)に従う |
| メモ | レシート・科目グループ・明細の各メモは任意値。[保存用フリーテキストの共通契約](../common/validation.md#保存用フリーテキストの共通契約)に従う |
| 税設定 | `taxInclusionMode` は文字列 `Inclusive`（税込）・`Exclusive`（税抜）、`taxRoundingMode` は文字列 `Floor`（切り捨て）・`HalfUp`（四捨五入）のいずれか（[共通のJSON列挙値](../common/validation.md#json列挙値)） |
| 仮登録 | レシート単位の `isProvisional` は真偽値。後から確認・修正するための目印で、仮登録でも通常登録と同じ権限・必須項目・入力検証・保存条件を適用し、残高・収支・各種集計に通常どおり含める。更新で設定・解除できる |
| 周期 | 間隔は1以上のInt32、単位は `Week`・`Month`・`Year`（[共通のJSON列挙値](../common/validation.md#json列挙値)）。両方設定または両方`null`。設定する場合は定期明細が1件以上必要 |
| 科目グループ | 1件以上、同一科目の重複不可。各グループに明細1件以上 |
| 明細順 | `displayOrder` は0以上のInt32。同順位を許容 |
| 単価・単位値引額 | 符号付きInt32 |
| 数量 | 1以上のInt32 |
| 率値引 | 正確にDecimalで表現できる0〜100の十進文字列 |
| 実税率 | 正確にDecimalで表現できる十進文字列または非課税の`null`。課税0%と非課税を区別する |
| 費用区分 | 支出科目は `Fixed`・`Variable`・`Excluded`、収入科目は `Excluded` のみ |
| 発生区分 | `Regular`・`Irregular`・`Temporary` |
| 対象人物 | 0人以上、人物IDの重複不可。集合として扱う |

JSON整数・Decimal文字列は[共通の数値形式](../common/validation.md#数値)に従う。率は百分率とし、`null`と課税0%は区別する。

保存時、支払方法とその所有人物、科目、対象人物は同一家計簿に存在し、取引日が各有効期間内（両端含む、`null`の端は制限なし）であることを検証する。全明細の税率は取引日に有効な全税区分の履歴から得た税率（同値重複除去）または非課税であることを検証する。保存済みの設定・税率が未変更でも例外は設けず、代替値への自動変更は行わない。費用区分も現在の科目で検証する。

合計は[計算契約](../../../12-calculation-contract.md)に従ってAPIが計算する。各最終額のInt32超過・Decimal演算のオーバーフローは保存拒否とし、途中額がInt32を超えることだけを理由には拒否しない。

## 4. リクエスト

POST・PUT・DELETEでは[Idempotency-Keyヘッダー](../common/retries.md#idempotency-keyヘッダー)を必須とする。

UUID・JSON・クエリの共通形式は[共通入力・検証](../common/validation.md)に従う。

パスの `ledgerId`・`receiptId` はUUID。

GET・DELETEには要求本文を必要としない。POST・PUTはJSONオブジェクトを送る。

### 4.1 一覧GET

| クエリ | 必須 | 値・意味 |
| --- | --- | --- |
| `month` | 必須 | 年月（[共通の日付・日時形式](../common/validation.md#日付日時)）または `all` |
| `ownerPersonId` | 任意 | 支払方法の所有人物ID |
| `paymentMethodId` | 任意 | 支払方法ID |
| `q` | 任意 | 店名の部分一致検索語。省略・空文字は絞り込みなし |
| `cursor` | 全期間の場合のみ任意 | APIが発行した不透明な継続位置 |

表に列挙したクエリのみを各1値で受け付ける。全検索条件をANDで適用する。所有人物・支払方法IDがUUIDとして有効でも一致するレシートがなければ0件とする。店名の照合・検索語の文字数は[検索用正規化の共通契約](../common/validation.md#検索用正規化)に従う。

`cursor` の指定条件・検証は[共通ページング契約](../common/pagination.md)に従う。一覧GET・DELETE以外の操作にクエリは定義しない。

### 4.2 POST・PUT

| トップレベルのJSON項目 | 型 | POST | PUT |
| --- | --- | --- | --- |
| `revision` | UUID文字列 | — | 必須 |
| `transactionAt` | 日時文字列 | 必須 | 必須 |
| `shopName` | 文字列 | 必須 | 必須 |
| `shopLocation` | 文字列または`null` | 必須 | 必須 |
| `paymentMethodId` | UUID文字列 | 必須 | 必須 |
| `taxInclusionMode` | 文字列 | 必須 | 必須 |
| `taxRoundingMode` | 文字列 | 必須 | 必須 |
| `isProvisional` | 真偽値 | 必須 | 必須 |
| `recurrenceInterval` | 整数または`null` | 必須 | 必須 |
| `recurrenceUnit` | 文字列または`null` | 必須 | 必須 |
| `memo` | 文字列または`null` | 必須 | 必須 |
| `groups` | オブジェクト配列 | 必須 | 必須 |

型欄の「真偽値」はJSONの `true` / `false` を指し、`null`・数値・文字列では代用できない。「整数」はJSON整数を指す。入力表現の範囲と保存値のInt32範囲の検証時期は第6節、保存可能な値は第3節に従う。

「—」は送信不可。`null`は表で明記した項目だけに許す。`null`を許す項目もキーを必須とする。入力不備のエラーと検証の優先順位は第6節に従う。POST・PUTは第5節の詳細と同じ基本情報・グループ・明細・対象人物の全体スナップショットを送る。

| `groups[]` のJSON項目 | 型 | POST | PUT |
| --- | --- | --- | --- |
| `groupId` | UUID文字列 | — | 既存のみ必須 |
| `categoryId` | UUID文字列 | 必須 | 必須 |
| `memo` | 文字列または`null` | 必須 | 必須 |
| `details` | オブジェクト配列 | 必須 | 必須 |

| `details[]` のJSON項目 | 型 | POST | PUT |
| --- | --- | --- | --- |
| `detailId` | UUID文字列 | — | 既存のみ必須 |
| `displayOrder` | 整数 | 必須 | 必須 |
| `name` | 文字列 | 必須 | 必須 |
| `unitPrice` | 整数 | 必須 | 必須 |
| `quantity` | 整数 | 必須 | 必須 |
| `unitDiscountAmount` | 整数 | 必須 | 必須 |
| `discountRate` | Decimal文字列 | 必須 | 必須 |
| `taxRate` | Decimal文字列または`null` | 必須 | 必須 |
| `expenseType` | 文字列 | 必須 | 必須 |
| `occurrenceType` | 文字列 | 必須 | 必須 |
| `memo` | 文字列または`null` | 必須 | 必須 |
| `personIds` | UUID文字列の配列 | 必須 | 必須 |

既存のみ必須とは、既存要素のIDを必ず指定し、新規要素はIDキーを省略することを指す。POSTの全要素は新規とする。第3節の値・業務制約を適用する。
- 送信された全体を正とする。既存のグループ・明細のIDを維持し、同一レシート内での明細のグループ移動もIDを維持する。既存 `groupId` に対応する `categoryId` は変更不可。同じ科目の既存グループを新IDで作り直さない。別の科目へ変更する場合は、変更先の既存グループを使用するか、未使用の科目なら `groupId` を省略して新規グループを作成し、明細は既存IDを維持して移動できる。不要となった元グループは送信から除く。送信されなかった既存要素と不要な人物関連付けは削除し、新規要素だけ採番する。既存子IDの重複・対象レシート外からの流用は認めない。

### 4.3 DELETE

DELETEの要求クエリは次のとおり。本文は[共通入力・検証](../common/validation.md#jsonクエリ)に従い空とする。

| クエリ | 必須 | 値・意味 |
| --- | --- | --- |
| `revision` | 必須 | 対象行の更新版（UUID） |

[共通のDELETE要求契約](../common/validation.md#delete要求)に従う。

## 5. 成功応答・識別と並び順

[成功応答のJSON形式](../common/validation.md#jsonクエリ)に従う。読み取りの整合性・再送時の応答は第7節に従う。

UUIDの応答形式は[共通形式](../common/validation.md#uuid)に従う。

### 5.1 一覧GET

HTTP 200の成功応答のトップレベル項目は次のとおり。

| 項目 | 型 | 内容 |
| --- | --- | --- |
| `receipts` | オブジェクト配列 | レシート要約。月指定は該当全件、全期間は0〜100件 |
| `nextCursor` | 文字列または`null` | 後続取得用の不透明なカーソル。月指定または後続なしは`null` |

| `receipts[]` の項目 | 型 | 内容 |
| --- | --- | --- |
| `receiptId` | UUID文字列 | レシートID |
| `transactionAt` | 日時文字列 | 取引日時 |
| `shopName` | 文字列 | 店名 |
| `shopLocation` | 文字列または`null` | 所在地。未入力は`null` |
| `paymentMethodId` | UUID文字列 | 支払方法ID |
| `isProvisional` | 真偽値 | 仮登録かどうか |
| `totalAmount` | Int32整数 | APIが計算し保存したレシート合計額 |
| `memo` | 文字列または`null` | メモ。未入力は`null` |

旧保存空文字の扱いは[保存用フリーテキストの共通契約](../common/validation.md#保存用フリーテキストの共通契約)に従う。

全件に条件を適用し、取引日時降順・同日時はIDのBINARY降順で返す。月指定では件数を制限せず該当全件を返す。全期間では最大100件とし、カーソル指定時は直前ページの末尾より後方を取得する。全期間で後続が存在する場合のみ `nextCursor` を発行する。0件は `{"receipts":[],"nextCursor":null}`。

全期間のカーソルは[共通ページング契約](../common/pagination.md)に従い、家計簿・検索条件（`month=all`・所有人物ID・支払方法ID・検索語 `q`）に結び付ける。

### 5.2 詳細GET

200応答はレシートオブジェクトを直接返す。

| 基本情報の項目 | 型 | 内容 |
| --- | --- | --- |
| `receiptId` | UUID文字列 | レシートID |
| `transactionAt` | 日時文字列 | 取引日時 |
| `shopName` | 文字列 | 店名 |
| `shopLocation` | 文字列または`null` | 所在地。未入力は`null` |
| `paymentMethodId` | UUID文字列 | 支払方法ID |
| `taxInclusionMode` | 文字列 | 税込／税抜区分 |
| `taxRoundingMode` | 文字列 | 税端数方式 |
| `isProvisional` | 真偽値 | 仮登録かどうか |
| `recurrenceInterval` | Int32整数または`null` | 周期の間隔。設定なしは`null` |
| `recurrenceUnit` | 文字列または`null` | 周期の単位。設定なしは`null` |
| `memo` | 文字列または`null` | メモ。未入力は`null` |
| `revision` | UUID文字列 | レシートの更新版 |
| `groups` | オブジェクト配列 | 科目グループ |

| `groups[]` の項目 | 型 | 内容 |
| --- | --- | --- |
| `groupId` | UUID文字列 | 科目グループID |
| `categoryId` | UUID文字列 | 科目ID |
| `memo` | 文字列または`null` | メモ。未入力は`null` |
| `details` | オブジェクト配列 | 明細 |

| `details[]` の項目 | 型 | 内容 |
| --- | --- | --- |
| `detailId` | UUID文字列 | 明細ID |
| `displayOrder` | Int32整数 | 明細の表示順値 |
| `name` | 文字列 | 品名 |
| `unitPrice` | Int32整数 | 単価 |
| `quantity` | Int32整数 | 数量 |
| `unitDiscountAmount` | Int32整数 | 単位値引額 |
| `discountRate` | Decimal文字列 | 率値引（百分率） |
| `taxRate` | Decimal文字列または`null` | 実税率（百分率）。非課税は`null` |
| `expenseType` | 文字列 | 費用区分 |
| `occurrenceType` | 文字列 | 発生区分 |
| `memo` | 文字列または`null` | メモ。未入力は`null` |
| `personIds` | UUID文字列の配列 | 対象人物IDの配列。0人なら空配列 |

グループは科目マスタ順（同順位は科目IDのBINARY昇順）、明細は表示順昇順（同順位は明細IDのBINARY昇順）。対象人物は人物マスタ順（同順位は人物IDのBINARY昇順）で返すが、集合として比較する。空配列は `[]`。旧保存空文字の扱いは一覧GETと同じ。

### 5.3 書込

POSTは201 Created・本文なし、作成した詳細リソースのURL（`/ledgers/{ledgerId}/receipts/{receiptId}`）を `Location` ヘッダーに返す。PUT・DELETEは204・本文なし。成功済み同一要求の再送でも同じ成功応答とする。

## 6. 競合・失敗応答

### エラー本文

本文形式・エラー箇所・HTTP境界での拒否は[共通エラー応答](../common/errors.md#業務エラー本文)に従う。

版競合時の `latest`：更新版競合時の最新レシート。形式は後述。

GETは共有参照枠、書込は共有書込枠を使用する。

### HTTP状態・エラーコード

表のエラー箇所は `invalid_input` では `errors` のキー、それ以外の問題種別では `field` を表す。

| HTTP | typeの末尾識別子 | 条件 | エラー箇所 |
| --- | --- | --- | --- |
| 400 | `invalid_input` | 文字エンコーディング不正、JSON構文・トップレベルのオブジェクト形式の不備、全階層の未知・重複JSONキー | 省略 |
| 400 | `invalid_input` | 個別項目の型・値・必須キー・配列／要素の構造・入力制約の不備（未知・重複キーを除く）、同一家計簿に存在しない指定マスタID（他家計簿を含む） | 該当項目パス |
| 400 | `invalid_input` | 未知・重複クエリ、DELETEの必須クエリ欠落・UUID不正、不正な検索条件、月指定でのcursor指定 | 該当クエリ名 |
| 400 | `invalid_cursor` | カーソルが不正・改ざん・検証不能または家計簿・条件不一致 | `cursor` |
| 400 | `master_changed` | 下記のマスタ不整合 | 該当項目パス |
| 403 | `forbidden` | 書込権限不足 | 省略 |
| 404 | `not_found` | 家計簿不存在・未参加、対象レシート・既存子IDの不在（他家計簿・別レシートを含む） | 省略 |
| 409 | `revision_conflict` | 更新版不一致 | 省略 |
| 422 | `request_conflict` | 要求IDの不一致再使用 | 省略 |
| 503 | `store_unavailable` | 保存先障害等 | （キーなし） |

内部例外・DBの詳細を応答に公開しない。

`master_changed` の成立条件は[共通エラー契約](../common/errors.md#master_changedの成立条件)に従う。対象の `field` は `paymentMethodId`（支払方法または所有人物の期間不整合）、`groups[i].categoryId`（科目の期間不整合）、`groups[i].details[j].expenseType`（科目との費用区分の不整合）、`groups[i].details[j].taxRate`（税率の不整合）、`groups[i].details[j].personIds[k]`（対象人物の期間不整合）とする。Clientの再取得対象は[マスタ不整合による保存拒否](../../../ledger-receipt-ui.md#マスタ不整合による保存拒否)に従う（DEC-376）。

未知・重複JSONキーの検証段階とエラー箇所の扱いは[JSON・クエリ](../common/validation.md#jsonクエリ)に従う。

`invalid_input` の `errors` のキーは0始まりの配列パス（例：`groups[0].details[2].personIds[0]`）。複数の入力エラーの扱いは共通の検証原則に従う。科目0件は`groups`、明細0件の科目は`groups[i].details`を返す。

操作対象・既存子ID・参照先マスタ・検索条件の不存在の区別は[対象・参照先・検索条件の不存在](../common/errors.md#対象参照先検索条件の不存在)に従う。PUTで既存子IDを指定した場合、対象レシート内にそのグループまたは明細が存在しなければ404 `not_found`（`field` 省略）とする。対象レシート内に存在する既存 `groupId` に対して保存済みと異なる `categoryId` を指定した場合は400 `invalid_input`（`errors` のキーは `groups[i].categoryId`）。同じ科目の既存グループに別の有効な既存 `groupId` を指定する、またはそのIDを省略する場合も400 `invalid_input`（`errors` のキーは `groups[i].groupId`）。これらの子ID・科目の業務制約は更新版照合後に検証する。別の既存グループに属する科目を既存 `groupId` に指定して両方の400条件に該当する場合は、`groups[i].categoryId` または `groups[i].groupId` の一方または両方を `errors` のキーとして返せばよく、優先順位は規定しない。他の複数不備も共通の検証原則に従う。

金額の範囲超過・Decimal演算のオーバーフローは400 `invalid_input` とし、明細単位の計算は `groups[i].details[j]`、科目グループ単位の計算は `groups[i]`、レシート全体の計算は `groups` を `errors` のキーとして返す。

### 検証の優先順位

[共通の検証原則](../common/validation.md#共通の検証原則)に従う。全操作で段階1（受付時の認証を含む共通HTTP境界）を適用する。JSON本文を定義する操作では段階2のContent-Type検証後、下表の基本認可に続く入力検証でJSON本文の全階層の共通検証を行う。基本認可が不要な操作では該当段階を省略する。

矢印は共通の検証原則における優先順位を示す。書込・競合時の認可と整合性は[書込の原子性](../common/concurrency.md#原子性認可)に従う。

| 操作 | 検証・処理の流れ |
| --- | --- |
| 一覧GET | 家計簿参加 → クエリの許可キー・重複・必須項目・年月／UUID・組み合わせの検証 → 全期間で指定されたカーソルの検証 → 一覧取得 → 応答 |
| 詳細GET | 家計簿参加 → 未知・重複クエリの検証 → 対象レシートの存在・詳細取得 → 応答 |
| POST | 家計簿参加・書込ロール → Idempotency-Keyヘッダー・未知・重複クエリ・必須項目・型・構造・UUID・日時・整数・Decimal文字列の形式／表現可能性の検証、同一性の正規化 → 再送照合（第7節） → 新規要求のみ支払方法の実在・所有者権限 → 全入力値・マスタ・子要素・金額の検証 → 作成 → 原子的な確定・応答 |
| PUT | 家計簿参加・書込ロール → Idempotency-Keyヘッダー・未知・重複クエリ・必須項目・型・構造・UUID・日時・整数・Decimal文字列の形式／表現可能性の検証、同一性の正規化 → 再送照合（第7節） → 新規要求のみ対象レシートの存在・旧／新支払方法の実在と所有者権限 → 入力だけで判定可能な値域・文字数・列挙値・配列・組み合わせの検証 → 更新版の一致 → マスタ・保存済み子ID・DBに依存する金額計算等の検証 → 更新または無変更 → 原子的な確定・応答 |
| DELETE | 家計簿参加・書込ロール → 未知・重複クエリの検証・Idempotency-Keyヘッダー・`revision` の検証 → 再送照合（第7節） → 新規要求のみ対象レシートの存在・支払方法の所有者権限 → 更新版の一致 → 削除 → 原子的な確定・応答 |

整数入力はJSON整数としてInt64で解釈できることを先に検証する。この入力表現の範囲を超える値、Decimal文字列の不正形式・丸めなしでDecimalに表現できない値は再送照合・版照合前に400 `invalid_input` とする。単価・数量・単位値引額・表示順・周期間隔等の保存値のInt32範囲、正値・非負・列挙値・率の許容範囲等は成功再送の照合と新規要求の個別認可後、版照合前に検証する。実税率の有効性・DBに依存する計算結果は版照合後に検証する。古い版と数量 `2147483648` が重なっても400とする。版照合のないPOSTでは版照合段階を省略する。

成功済み要求の再送は第7節に従い、上表の新規要求の処理へ進まない。新規POST・PUTの入力支払方法IDが存在しなければ400 `invalid_input`（`errors` のキーは `paymentMethodId`）。その他の業務制約は第3節・第4節に従う。

### 更新版競合

- PUT・DELETEの `revision` は対象レシートの `revision` と原子的に照合する。更新版は一致のみで判定する。実値の変更があるPUTでは新しいUUID v4の更新版を発行し、監査情報を更新する。
- 409 `revision_conflict` の `latest` は最新の対象レシート1件（第5節の詳細GETと同じ項目）を返す。
- [更新版競合時の認可](../common/concurrency.md#原子性認可)に従う。

画面での入力保持・権限再取得・競合処理は[画面仕様](../../../ledger-receipt-ui.md)に従う。

## 7. 整合性・再送

### 原子性と認可

- 参照は取得前に参加を確認し、家計簿で限定する。一覧GET・詳細GETは[共通の読取整合性](../common/concurrency.md#読取整合性)に従う。詳細GETでは親情報・更新版・科目グループ・明細・対象人物を同じスナップショットから取得する。
- 成功済み要求の再送を除く新規書込要求は、第6節の操作別検証順序に従う。必要な参加・所有者権限・マスタ・参照整合性を同一書込トランザクション内で確認し、確定まで保証する。
- [書込の原子性](../common/concurrency.md#原子性認可)に従い、全階層・合計・監査情報・更新版・成功再送記録を原子的に確定する。
- 無変更PUTも通常の権限・版・入力検証を行う。実質同一なら204、更新版・監査日時は変更せず成功記録だけ残す。同値判定はUUID値、Decimal数値、保存用フリーテキストの共通契約による正規化後の入力と保存値の比較（旧保存空文字の扱いを含む）、子要素と人物集合を用い、明細のdisplayOrder・所属グループとレシートの `isProvisional` は比較する。要求ID・版・監査情報は同値判定の対象外。
### 書込の再送

- POST・PUT・DELETEの要求IDの生成・受理は[共通の要求ID・再送規則](../common/retries.md#要求の識別再送)に従う。共通再送記録は無期限保持し、操作者・操作種別（receipt.create／receipt.update／receipt.delete）・家計簿・対象レシート・版・正規化した入力を照合する。JSONキー順、UUID表記差、同値Decimal表記、保存用フリーテキストの共通契約による正規化後の同値表記、グループ・明細配列順（displayOrderは比較）、人物ID配列順の差は同じ内容として扱う。POST・PUTの `isProvisional` は要求同一性の比較対象とする。
- 成功済み同一要求は現在の認証・参加・AdminまたはEditorロールを確認して第5節の元の成功応答を返す。支払方法の所有人物、マスタ、対象行の現在の有無、版は再検証せず、業務処理も再実行しない。異なる操作者・操作・内容での同一ID再使用は422。現在の未参加は404、Viewerは403。
- 結果不明時の再送・確定エラー修正後の新規操作は[共通の要求ID・再送規則](../common/retries.md#要求の識別再送)に従う。
