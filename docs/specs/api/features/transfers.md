# 振替API・業務契約

**振替の一覧・詳細取得・保存・削除APIの外部契約の正本。**

## 1. 対象・関連契約

- 対象：振替の参照・作成・更新・削除の5操作。全パスは `/ledgers/{ledgerId}` の下。
- 対象外：履歴候補・自動補完（[振替履歴API](transfer-history.md)）、マスタ管理、画面操作、残高API。
- 関連契約：[家計簿API](ledgers.md)、[人物API](persons.md)、[支払方法API](payment-methods.md)、[振替DB](../../../ledger-transfer-db.md)、[振替画面](../../../ledger-transfer-ui.md)。
- 共通契約：[認証API](../README.md#auth-api)、[セッション保護](../auth/security.md)、[Windows認証](../../../auth-windows-oauth.md)、[共通HTTP境界・回数制限](../common/http.md)、[共通再送](../common/retries.md)。

## 2. エンドポイントと権限

| メソッド・パス | 動作 | 権限 | HTTP成功コード |
| --- | --- | --- | --- |
| `GET /ledgers/{ledgerId}/transfers` | 一覧取得 | Admin・Editor・Viewer | 200 |
| `GET /ledgers/{ledgerId}/transfers/{transferId}` | 詳細取得 | Admin・Editor・Viewer | 200 |
| `POST /ledgers/{ledgerId}/transfers` | 作成（流用登録を含む） | Admin・Editor（下記） | 201 |
| `PUT /ledgers/{ledgerId}/transfers/{transferId}` | 更新 | Admin・Editor（下記） | 204 |
| `DELETE /ledgers/{ledgerId}/transfers/{transferId}` | 削除 | Admin・Editor（下記） | 204 |

各要求で現在の認証と対象家計簿への参加・操作権限を検証する。全体管理者の権限は家計簿Adminを代替しない。参加者は家計簿内の全振替を閲覧できる。新規書込要求ではAdminは家計簿内の全振替を書き込める。Editorは振替元・振替先の両方が本人対応人物の所有する支払方法の場合のみ書込可。PUTでは変更前と変更後の両側について検証する。本人対応がないEditorは新規書込不可。Adminは本人対応なしでも書込可。作成者で権限を判定しない。成功済み要求の再送は第7節に従う。

## 3. 振替の値・業務制約

振替は同一家計簿内の異なる支払方法間の資金移動。振替元の残高から金額を減算し、振替先に加算する。収入・支出には計上しない。

| 項目 | 契約 |
| --- | --- |
| ID・更新版 | 振替IDと更新版はAPIが[共通UUID契約](../common/validation.md#uuid)に従って生成。削除済みIDは再利用しない |
| 取引日時 | ローカル日時（[共通の日付・日時形式](../common/validation.md#日付日時)）。期間照合は日付部分を使用 |
| 振替名 | 必須値。[保存用フリーテキストの共通契約](../common/validation.md#保存用フリーテキストの共通契約)に従う |
| 振替元・振替先 | 両方必須、異なる支払方法ID。同一家計簿内に存在すること |
| 金額 | 1以上のInt32（最大2,147,483,647）のJSON整数 |
| メモ | 任意値。[保存用フリーテキストの共通契約](../common/validation.md#保存用フリーテキストの共通契約)に従う |

保存時、両支払方法とそれぞれの所有人物は同一家計簿に存在し、取引日が各有効期間内（両端含む、`null` の端は制限なし）であることを検証する。保存済みの値が未変更でも検証し、自動で代替値に変更しない。

## 4. リクエスト

POST・PUT・DELETEでは[Idempotency-Keyヘッダー](../common/retries.md#idempotency-keyヘッダー)を必須とする。

UUID・JSON・クエリの共通形式は[共通入力・検証](../common/validation.md)に従う。

パスの `ledgerId`・`transferId` はUUID。

GET・DELETEには要求本文を必要としない。POST・PUTはJSONオブジェクトを送る。

### 4.1 一覧GET

| クエリ | 必須 | 値・意味 |
| --- | --- | --- |
| `month` | 必須 | 年月（[共通の日付・日時形式](../common/validation.md#日付日時)）または `all` |
| `ownerPersonId` | 任意 | 振替元または振替先の支払方法の所有人物ID |
| `paymentMethodId` | 任意 | 振替元または振替先の支払方法ID |
| `q` | 任意 | 振替名の部分一致検索語。省略・空文字は絞り込みなし |
| `cursor` | 全期間の場合のみ任意 | APIが発行した不透明な継続位置 |

表に列挙したクエリのみを各1値で受け付ける。全検索条件をANDで適用する。人物条件と支払方法条件は独立に判定し、それぞれ異なる側に一致しても該当する。UUIDとして有効な人物・支払方法IDが存在しない、他家計簿に属する、または条件に一致する振替がない場合は0件とする。振替名の照合・検索語の文字数は[検索用正規化の共通契約](../common/validation.md#検索用正規化)に従う。

`cursor` の指定条件・検証は[共通ページング契約](../common/pagination.md)に従う。一覧GET・DELETE以外の操作にクエリは定義しない。

### 4.2 POST・PUT

| JSON項目 | 型 | POST | PUT |
| --- | --- | --- | --- |
| `revision` | UUID文字列 | — | 必須 |
| `transactionAt` | 日時文字列 | 必須 | 必須 |
| `name` | 文字列 | 必須 | 必須 |
| `fromPaymentMethodId` | UUID文字列 | 必須 | 必須 |
| `toPaymentMethodId` | UUID文字列 | 必須 | 必須 |
| `amount` | 整数 | 必須 | 必須 |
| `memo` | 文字列または`null` | 必須 | 必須 |

「—」は送信不可。`null`は表で明記した項目だけに許し、そのキーも必須とする。整数は[共通の数値形式](../common/validation.md#数値)のJSON整数に従う。入力表現の範囲と業務値の検証は第6節に従う。

### 4.3 DELETE

DELETEの要求クエリは次のとおり。本文は[共通入力・検証](../common/validation.md#jsonクエリ)に従い空とする。

| クエリ | 必須 | 値・意味 |
| --- | --- | --- |
| `revision` | 必須 | 対象行の更新版（UUID） |

[共通のDELETE要求契約](../common/validation.md#delete要求)に従う。

## 5. 成功応答・識別と並び順

UUIDの応答形式は[共通形式](../common/validation.md#uuid)に従う。[成功応答のJSON形式](../common/validation.md#jsonクエリ)に従う。旧保存空文字の扱いは[保存用フリーテキストの共通契約](../common/validation.md#保存用フリーテキストの共通契約)に従う。

### 5.1 一覧GET

| 項目 | 型 | 内容 |
| --- | --- | --- |
| `transfers` | オブジェクト配列 | 振替要約。月指定は該当全件、全期間は0〜100件 |
| `nextCursor` | 文字列または`null` | 後続取得用の不透明なカーソル。月指定または後続なしは`null` |

振替要約の項目：

| 項目 | 型 |
| --- | --- |
| `transferId` | UUID文字列 |
| `transactionAt` | 日時文字列 |
| `name` | 文字列 |
| `fromPaymentMethodId` | UUID文字列 |
| `toPaymentMethodId` | UUID文字列 |
| `amount` | Int32整数 |
| `memo` | 文字列または`null` |

全件に条件を適用し、取引日時降順・同日時は振替IDのBINARY降順で返す。月指定では件数を制限せず該当全件を返す。全期間では最大100件とし、カーソル指定時は直前ページの末尾より後方を取得する。全期間で後続が存在する場合のみ `nextCursor` を発行する。0件は `{"transfers":[],"nextCursor":null}`。

全期間のカーソルは[共通ページング契約](../common/pagination.md)に従い、家計簿・検索条件（`month=all`・所有人物ID・支払方法ID・検索語 `q`）に結び付ける。レシート用カーソルは使用できない。

### 5.2 詳細GET

一覧の振替要約7項目に `revision`（UUID文字列）を加えた8項目のJSONオブジェクトを直接返す。支払方法・所有人物の表示名はマスタを参照する。

### 5.3 書込

POSTは201 Created、本文なし。必須の `Location: /ledgers/{ledgerId}/transfers/{transferId}` ヘッダーで作成された振替の詳細URLを返す。PUT・DELETEは204 No Content、本文なし。更新版は次回の詳細GETで取得する。

## 6. 競合・失敗応答

### エラー本文

本文形式・エラー箇所・HTTP境界での拒否は[共通エラー応答](../common/errors.md#業務エラー本文)に従う。

版競合時の `latest`：更新版競合時の最新振替。

GETは共有参照枠、書込は共有書込枠を使用する。

### HTTP状態・エラーコード

表のエラー箇所は `invalid_input` では `errors` のキー、それ以外の問題種別では `field` を表す。

| HTTP | typeの末尾識別子 | 条件 | エラー箇所 |
| --- | --- | --- | --- |
| 400 | `invalid_input` | 文字エンコーディング不正、JSON構文・トップレベルのオブジェクト形式の不備、未知・重複JSONキー | 省略 |
| 400 | `invalid_input` | 個別項目の型・必須キー・値・入力制約の不備 | 該当項目名 |
| 400 | `invalid_input` | POST・PUTの新規要求の本文で指定した支払方法IDが同一家計簿に存在しない（他家計簿を含む） | `fromPaymentMethodId` または `toPaymentMethodId` |
| 400 | `invalid_input` | 未知・重複クエリ、DELETEの必須クエリ欠落・UUID不正、不正な検索条件、月指定でのcursor指定 | 該当クエリ名 |
| 400 | `invalid_cursor` | カーソル不正・改ざん・検証不能または家計簿・条件不一致 | `cursor` |
| 400 | `master_changed` | 下記のマスタ不整合 | 該当する支払方法ID項目名 |
| 403 | `forbidden` | 書込権限不足 | 省略 |
| 404 | `not_found` | 家計簿不存在・未参加、対象振替の不在（他家計簿を含む） | 省略 |
| 409 | `revision_conflict` | 更新版不一致 | 省略 |
| 422 | `request_conflict` | 要求IDの不一致再使用 | 省略 |
| 503 | `store_unavailable` | 保存先障害等 | （キーなし） |

内部例外・DBの詳細を応答に公開しない。同一支払方法の指定は `invalid_input`（`errors` のキーは `toPaymentMethodId`）。支払方法または所有人物の期間不整合は該当する `fromPaymentMethodId` または `toPaymentMethodId` を返す。

`master_changed` は[共通エラー契約](../common/errors.md#master_changedの成立条件)に従い、該当支払方法IDに関する現行マスタとの期間不整合を対象とする。画面でのマスタ再取得は[振替画面](../../../ledger-transfer-ui.md)に従う。

### 検証の優先順位

[共通の検証原則](../common/validation.md#共通の検証原則)に従う。全操作で段階1（受付時の認証を含む共通HTTP境界）を適用する。JSON本文を定義する操作では段階2のContent-Type検証後、下表の基本認可に続く入力検証でJSON本文の全階層の共通検証を行う。基本認可が不要な操作では該当段階を省略する。

矢印は共通の検証原則における優先順位を示す。書込・競合時の認可と整合性は[書込の原子性](../common/concurrency.md#原子性認可)に従う。

| 操作 | 検証・処理の流れ |
| --- | --- |
| 一覧GET | 家計簿参加 → 許可クエリ・重複・必須項目・年月／UUID・組み合わせの検証 → 全期間のカーソル検証 → 一覧取得 → 応答 |
| 詳細GET | 家計簿参加 → 未知・重複クエリの検証 → 対象の存在・詳細取得 → 応答 |
| POST | 家計簿参加・書込ロール → Idempotency-Keyヘッダー・未知・重複クエリ・必須項目・型・UUID・日時・整数の形式／表現可能性の検証、同一性の正規化 → 再送照合 → 新規要求のみ両支払方法の実在・所有者権限 → 全入力値・マスタ検証 → 作成 → 原子的な確定・応答 |
| PUT | 家計簿参加・書込ロール → Idempotency-Keyヘッダー・未知・重複クエリ・必須項目・型・UUID・日時・整数の形式／表現可能性の検証、同一性の正規化 → 再送照合 → 新規要求のみ対象の存在・旧／新の両支払方法の実在と所有者権限 → 入力だけで判定可能な値域・文字数・項目間の制約の検証 → 更新版の一致 → マスタ・DB依存制約の検証 → 更新または無変更 → 原子的な確定・応答 |
| DELETE | 家計簿参加・書込ロール → 未知・重複クエリ・Idempotency-Keyヘッダー・revisionの検証 → 再送照合 → 新規要求のみ対象の存在・両支払方法の所有者権限 → 更新版の一致 → 削除 → 原子的な確定・応答 |

整数入力はJSON整数としてInt64で解釈できることを版照合前に検証する。Int32の正値範囲・正規化後の文字数・必須値の空・元先同一等は成功再送の照合と新規要求の個別認可後、版照合前に検証する。有効期間等のDB依存制約は版照合後に検証する。版照合のないPOSTでは版照合段階を省略する。POST・PUTの新規要求の本文で指定した支払方法は入力参照先であり、不存在は[対象・参照先・検索条件の不存在](../common/errors.md#対象参照先検索条件の不存在)に従って400とする。成功済み同一要求は第7節の契約に従い新規要求の処理へ進まない。

### 更新版競合

PUT・DELETEの `revision` は対象振替の現行版と原子的に照合する。一致のみで判定する。409 `revision_conflict` の `latest` は詳細GETと同じ8項目。[更新版競合時の認可](../common/concurrency.md#原子性認可)に従う。画面での権限再取得・入力保持・競合処理は[振替画面](../../../ledger-transfer-ui.md)に従う。

## 7. 整合性・再送

### 原子性と認可

- 参照前に参加を確認し、対象家計簿に限定する。一覧・詳細の取得は[共通の読取整合性](../common/concurrency.md#読取整合性)に従う。
- 新規書込は第6節に従い、必要な参加・所有者権限・参照整合性・マスタ・版を同一書込トランザクション内で確認し、確定まで保証する。
- [書込の原子性](../common/concurrency.md#原子性認可)に従い、振替・監査情報・更新版・成功再送記録を原子的に確定する。
- 無変更PUTも通常の権限・版・入力検証を行う。業務入力6項目が同じなら204、更新版・監査情報・振替行を変更せず成功記録だけ残す。同値判定は日時・UUID値・金額、保存用フリーテキストの共通契約による正規化後の入力と保存値の比較（旧保存空文字の扱いを含む）を用いる。実変更時は新しいUUID v4の版と更新監査情報を発行する。作成監査情報は保持する。

### 書込の再送

- POST・PUT・DELETEの要求IDの生成・受理は[共通の要求ID・再送規則](../common/retries.md#要求の識別再送)に従う。共通再送記録は無期限保持し、操作者・操作種別（transfer.create／transfer.update／transfer.delete）・家計簿・対象振替・版・正規化した入力を照合する。JSONキー順・UUID表記差・保存用フリーテキストの共通契約による正規化後の同値表記の差は同じ内容として扱う。
- 成功済み同一要求は現在の認証・参加・AdminまたはEditorロールを確認して元の成功応答を返す。POSTは同じ振替IDのLocationを再現する。支払方法の所有人物・マスタ・対象行の存在・版を再検証せず、業務処理も再実行しない。異なる操作者・操作・内容での同一ID再使用は422。現在の未参加は404、Viewerは403。
- 結果不明時の再送・確定エラー修正後の新規操作は[共通の要求ID・再送規則](../common/retries.md#要求の識別再送)に従う。
