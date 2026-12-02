# 残高API・業務契約

**残高の一覧・日付指定取得・一括書込の外部契約の正本。**

## 1. 対象・関連契約

- 登録残高・評価額・支払方法別メモを対象とする。推算は[推算残高API](balance-estimates.md)、集計・分析と[支払メモ](payment-memos.md)は別契約。
- 共通契約：[認証API](../README.md#auth-api)、[セッション保護](../auth/security.md)、[Windows認証](../../../auth-windows-oauth.md)、[共通HTTP境界・認可・回数制限](../common/http.md)、[共通入力・検証](../common/validation.md)、[共通再送](../common/retries.md)。
- 関連：[残高DB](../../db/features/balances.md)、[残高画面](../../../ledger-balance-ui.md)、[支払方法API](payment-methods.md)、[人物API](persons.md)。

## 2. エンドポイントと権限

| メソッド・パス | 動作 | 権限 | HTTP成功コード |
| --- | --- | --- | --- |
| `GET /ledgers/{ledgerId}/balances` | 一覧または日付指定取得 | Admin・Editor・Viewer | 200 |
| `PATCH /ledgers/{ledgerId}/balances` | 複数レコードの一括登録・更新・削除 | Admin・Editor（下記） | 204 |

全参加者は当該家計簿の全残高を参照できる。新規書込ではAdminは全支払方法、Editorは本人対応人物が所有する支払方法のみ操作できる。更新は変更前後の所有者権限、削除は保存済み支払方法の所有者権限を検証する。本人対応のないEditorは新規書込不可。Adminは本人対応なしでも書込可。作成者による制限はなく、全体管理者は家計簿の参加・権限を迂回できない。成功済み要求の再送は第7節に従う。

## 3. 残高の値・業務制約

| 項目 | 契約 |
| --- | --- |
| 識別子・更新版 | 残高IDと更新版はAPIが[共通UUID契約](../common/validation.md#uuid)に従って生成。削除済みIDは再利用しない |
| 登録日 | 暦日（[共通の日付・日時形式](../common/validation.md#日付日時)）、当日の日末残高 |
| 支払方法 | 同一家計簿に実在し、登録日は支払方法・所有人物双方の有効期間内（両端包含、null端は無制限） |
| 残高・評価額 | 独立した符号付きInt64の円金額。0とnullを区別。少なくとも一方が非nullの行だけ保存 |
| 評価額 | `hasValuation=true` の支払方法のみ非nullを許可。評価額・残高は相互に転記・代用しない |
| メモ | 任意値。保存用フリーテキストの共通契約に従う。両金額nullの場合、正規化後もメモが非nullなら拒否 |
| 一意性 | 同一家計簿・同一登録日・同一支払方法につき最大1件 |

金額のJSON表現は[共通の数値形式](../common/validation.md#数値)のInt64金額文字列またはJSON nullとする。

登録日・支払方法は変更可能で、残高IDを維持する。通常の更新では変更前後の操作権限と変更後の有効期間・評価額属性を検証する。削除では有効期間・評価額属性を再検証しない。マスタ側の期間変更・削除・評価額属性変更による参照保護は[支払方法API](payment-methods.md)・[人物API](persons.md)に従う。登録日単位の入力・確認は[残高画面](../../../ledger-balance-ui.md)の責務。

## 4. リクエスト

PATCHでは[Idempotency-Keyヘッダー](../common/retries.md#idempotency-keyヘッダー)を必須とする。

UUID・JSON・クエリの共通形式は[共通入力・検証](../common/validation.md)に従う。

パスの `ledgerId` はUUID。

GETには要求本文を必要としない。PATCHはJSONオブジェクトを送る。

### 4.1 GET

| クエリ | 必須 | 値・意味 |
| --- | --- | --- |
| `month` | 一覧時必須 | 年月（[共通の日付・日時形式](../common/validation.md#日付日時)）または `all` |
| `ownerPersonId` | 一覧時任意 | 支払方法の所有人物ID |
| `paymentMethodId` | 一覧時任意 | 支払方法ID |
| `cursor` | 全期間の場合のみ任意 | APIが発行した不透明な継続位置 |
| `date` | 日付指定取得時必須 | 第3節の日付形式 |

表に列挙したクエリのみを各1値で受け付ける。`date` が指定された場合は日付指定取得とし、`month`・`ownerPersonId`・`paymentMethodId`・`cursor` を併用できない。`date` が省略された場合は一覧取得とし、`month` を必須とする。一覧の全検索条件はANDで適用する。UUIDとして有効でも不存在・他家計簿の人物／支払方法IDは一致なしとして扱う。

`cursor` の指定条件・検証は[共通ページング契約](../common/pagination.md)に従う。

### 4.2 PATCH

| トップレベルのJSON項目 | 型 | 必須 |
| --- | --- | --- |
| `balances` | オブジェクト配列 | 必須 |

配列は1件以上。件数の独自上限は設けず、共通本文64 KiB上限を適用する。クエリは定義しない。

各要素は次の7項目すべてを必須キーとして送る。省略とnullを区別する。

| `balances[]` のJSON項目 | 型 |
| --- | --- |
| `balanceId` | UUID文字列または`null` |
| `date` | 日付文字列 |
| `paymentMethodId` | UUID文字列 |
| `balance` | Int64金額文字列または`null` |
| `valuationAmount` | Int64金額文字列または`null` |
| `memo` | 文字列または`null` |
| `revision` | UUID文字列または`null` |

| balanceId | revision | 金額 | 操作 |
| --- | --- | --- | --- |
| null | null | 一方以上非null | 新規登録 |
| null | null | 両方null | 無変更（行を作成しない） |
| あり | 一致 | 一方以上非null | 更新 |
| あり | 一致 | 両方null | 削除 |
| あり | 不一致 | 任意 | 409 revision_conflict |
| あり | null | 任意 | 400 invalid_input |
| null | あり | 任意 | 400 invalid_input |
| 不存在ID | あり | 任意 | 404（認可に従う） |

両金額nullのときは正規化後のmemoもnullでなければならない。削除はbalanceId・revision・保存済み支払方法で判定し、dateとpaymentMethodIdは形式だけ検証する（送信値との一致や送信されたマスタの実在は要求しない）。ID・更新版・両金額がすべてnullの行では、必須キー・型・日付・UUID等の入力形式と新規書込に必要な基本権限（Admin、または本人対応人物のあるEditor）を検証するが、支払方法の実在・個別所有者権限・有効期間・評価額属性は検証しない。正規化後のメモがnullなら無操作行として扱い、行を作成・変更・削除しない。非nullなら業務値検証で400 `invalid_input`（`errors` のキーは `balances[i].memo`）とする。同一の非null残高IDの複数指定は400。配列に含まれない行は変更しない。

## 5. 成功応答・識別と並び順

UUIDの応答形式は[共通形式](../common/validation.md#uuid)に従う。[成功応答のJSON形式](../common/validation.md#jsonクエリ)に従う。

### 5.1 一覧・日付指定GET

HTTP 200の成功応答のトップレベル項目は次のとおり。

| 項目 | 型 | 内容 |
| --- | --- | --- |
| `balances` | オブジェクト配列 | 残高レコード。月指定は条件一致全件、全期間は最大100登録日分の条件一致全件、日付指定は指定日の全件 |
| `nextCursor` | 文字列または`null` | 後続取得用の不透明なカーソル。月指定・日付指定・後続なしは`null` |

| `balances[]` の項目 | 型 | 内容 |
| --- | --- | --- |
| `balanceId` | UUID文字列 | 残高ID |
| `date` | 日付文字列 | 登録日 |
| `paymentMethodId` | UUID文字列 | 支払方法ID |
| `balance` | Int64金額文字列または`null` | 残高。未登録は`null` |
| `valuationAmount` | Int64金額文字列または`null` | 評価額。未登録は`null` |
| `memo` | 文字列または`null` | メモ。未入力は`null` |
| `revision` | UUID文字列 | 残高レコードの更新版 |

日付・金額の形式は第3節に従う。支払方法名・人物名はマスタから解決する。

- 全期間は条件に一致する**異なる登録日を最大100日分**選び、その日付の条件一致レコードをすべて返す。日付をページ間で分割しない。登録日降順、同日はbalanceIdのBINARY降順。月指定・カーソルは[共通ページング](../common/pagination.md)に従う。
- cursorは[共通ページング契約](../common/pagination.md)に従う。前ページの最終登録日より前を取得し、家計簿・month=all・所有人物ID・支払方法IDに結び付ける。他機能のcursorは使用不可。
- 日付指定は所有者・支払方法で絞らず指定日の全件。同日は上記の順序。ページングなし。月指定・日付指定・後続なしはnextCursor=null。該当なしは `{"balances":[],"nextCursor":null}`。
### 5.2 書込

PATCHは204 No Content、本文なし。成功済み同一要求の再送も同じ応答とする。新規ID・更新版は次回GETで取得する。

## 6. 競合・失敗応答

### エラー本文

本文形式・エラー箇所・HTTP境界での拒否は[共通エラー応答](../common/errors.md#業務エラー本文)に従う。

版競合時の `latest`：更新版競合時の最新残高レコード（第5節と同じ7項目）。

GETは共有参照枠、PATCHは共有書込枠を使用する。

### HTTP状態・エラーコード

エラー箇所の解釈は[共通のエラー箇所の指定](../common/errors.md#エラー箇所の指定)に従う。

| HTTP | typeの末尾識別子 | 条件 | エラー箇所 |
| --- | --- | --- | --- |
| 400 | `invalid_input` | 文字エンコーディング不正、JSON構文・トップレベルのオブジェクト形式の不備、全階層の未知・重複JSONキー | 省略 |
| 400 | `invalid_input` | 個別項目の型・値・必須キー・配列／要素の構造・入力制約の不備（未知・重複キーを除く）、同一家計簿に存在しない指定マスタID（他家計簿を含む） | 該当項目パス |
| 400 | `invalid_input` | 未知・重複クエリ、年月・日付・UUID等の不正 | 該当クエリ名 |
| 400 | `invalid_input` | `date` と `month` の両方が省略された | `month` |
| 400 | `invalid_input` | 日付指定時の他クエリ併用、月指定時のcursor指定 | 併用不可のクエリ名（複数ある場合は1件以上） |
| 400 | `invalid_input` | `balanceId` 非nullかつ `revision` がnull | `balances[i].revision` |
| 400 | `invalid_input` | `balanceId` がnullかつ `revision` 非null | `balances[i].balanceId` |
| 400 | `invalid_input` | 配列の件数が0 | `balances` |
| 400 | `invalid_input` | 同一の非null残高IDの重複 | 重複要素の `balances[i].balanceId` |
| 400 | `invalid_input` | 両金額がnullで正規化後のメモが非null | `balances[i].memo` |
| 400 | `invalid_cursor` | 全期間のcursor不正・改ざん・条件不一致等 | `cursor` |
| 403 | `forbidden` | 書込ロール／所有者権限不足 | 省略 |
| 404 | `not_found` | 家計簿不存在・非参加・対象ID不存在（他家計簿含む） | 省略 |
| 409 | `revision_conflict` | 現行版不一致 | `balances[i].revision` |
| 409 | `duplicate_balance` | 追加・更新時点で日付と支払方法が重複 | `balances[i]` |
| 422 | `request_conflict` | 要求IDの不一致再使用 | 省略 |
| 503 | `store_unavailable` | 保存先障害等 | （キーなし） |

内部例外・DBの詳細を応答に公開しない。登録・更新時の支払方法・所有人物の有効期間不整合は400 `invalid_input`（`errors` のキーは `balances[i].paymentMethodId`）、評価額の登録不可は400 `invalid_input`（`errors` のキーは `balances[i].valuationAmount`）とする。

未知・重複JSONキーの検証段階とエラー箇所の扱いは[JSON・クエリ](../common/validation.md#jsonクエリ)に従う。

### 検証の優先順位

[共通の検証原則](../common/validation.md#共通の検証原則)の段階1・2を適用した後、下表の流れに従う。

矢印は共通の検証原則における優先順位を示す。

| 操作 | 検証・処理の流れ |
| --- | --- |
| 一覧GET | 家計簿参加 → 許可クエリ・重複・必須項目・年月／UUID・組み合わせの検証 → 全期間のカーソル検証 → 一覧取得 → 応答 |
| 日付指定GET | 家計簿参加 → 許可クエリ・重複・必須項目・日付／組み合わせの検証 → 指定日全件取得 → 応答 |
| PATCH | 家計簿参加・書込ロール → Idempotency-Keyヘッダー・未知・重複クエリ・全要素の必須キー／型／構造／UUID・日付・金額文字列の形式／表現可能性・IDと版の組み合わせの検証、同一性の正規化 → 再送照合 → 新規要求のみ本人対応のないEditorの拒否・全対象の存在・個別認可 → 入力だけで判定可能なメモ・配列件数・ID重複等の検証 → 全対象の更新版一致 → DB依存の参照・有効期間・評価額属性等の検証 → 配列順に適用し各操作時点の一意性確認 → 原子的確定・応答 |

金額文字列の形式・Int64としての表現可能性は[共通の数値形式](../common/validation.md#数値)に従い段階4で検証する。`balanceId` と `revision` のnull／非nullの組み合わせは操作対象と操作種別を解釈するために必要なので、段階4で検証する。本人対応のないEditorは、成功済み同一要求の再送を除き、新規要求に無操作行しか含まれない場合も段階6で403 `forbidden` とする。メモの両金額null時の制約・正規化後の長さ・配列件数・残高ID重複等は成功再送の照合と新規要求の個別認可後、版照合前に検証する。有効期間・評価額属性等のDB依存制約は版照合後に検証する。残高IDは操作対象、登録内容に用いる支払方法IDは入力参照先として[対象・参照先・検索条件の不存在](../common/errors.md#対象参照先検索条件の不存在)に従う。個別操作の認可に必要な支払方法の実在は認可段階で確認する。配列全体の対象存在・操作権限の確認後に更新版を照合する。成功済み同一要求は第7節に従い新規要求の処理へ進まない。

### 更新版競合

`revision` は対象残高レコードの現行版と原子的に照合する。一致のみで判定する。[更新版競合時の認可](../common/concurrency.md#原子性認可)に従う。

## 7. 整合性・再送

- GETは[共通の読取整合性](../common/concurrency.md#読取整合性)に従い、一覧の対象日選定・後続有無の判定・対象レコードの取得を同じスナップショットで行う。
- 認可・存在・更新版・マスタ整合性と書込、監査情報、成功再送記録を同一書込トランザクションで保証する。全件成功または全件ロールバック。配列の先頭から順に処理し、各追加・更新の時点で一意性を検証する。最終状態だけで一意性を判定せず、入れ替えの特別処理は行わない。
- 無変更更新も権限・版・入力検証を行い、正規化後の業務値と保存値が同じなら更新版・監査情報を維持する。全要素が無変更更新または無操作行で業務データの変更がない場合も、要求全体が正常なら204を返し、成功再送記録を確定する。実変更時は新UUID v4版・更新監査情報を発行し、作成監査情報を保持する。新規は第3節の識別子を生成する。
- 要求IDの生成・受理は[共通の要求ID・再送規則](../common/retries.md#要求の識別再送)に従う。成功記録の保持は[共通契約](../common/retries.md#成功記録保持)に従い、操作者・操作種別 balance.batch・家計簿・正規化後の全要素と配列順を照合する。JSONキー順・UUID表記差・Int64金額文字列の整数値としての同値表記差・保存用フリーテキスト正規化後の同値表記差は同一視する。
- 成功済み同一要求は現在の認証・参加・AdminまたはEditorロールを確認して204を返す。本人対応人物の有無は成功再送の条件としない。対象・版・マスタ・所有者を再検証せず書込を再実行しない。異なる操作者・操作・内容で同じIDを再使用した場合は422 request_conflict。現在の未参加は404、Viewerは403。
- 確定前の失敗・確定後の通信断は[書込の原子性](../common/concurrency.md#原子性認可)に従う。結果不明時の再送（配列順も維持）・確定エラー修正後の新規操作は[共通の要求ID・再送規則](../common/retries.md#要求の識別再送)に従う。
