# レシート履歴候補・基本情報自動補完API

**レシート履歴候補検索・基本情報自動補完APIの外部契約の正本。**

## 1. 対象・関連契約

- 対象：保存済みレシートからの店名・所在地・品名候補の検索、および店名確定時のレシート基本情報の取得の2操作。全パスは `/ledgers/{ledgerId}` の下。
- 対象外：レシートの保存・削除、マスタの管理、画面での候補表示・補完値の適用。
- 関連契約：[レシートAPI](receipts.md)、[人物API](persons.md)、[科目API](categories.md)、[支払方法API](payment-methods.md)、[家計簿API](ledgers.md)、[レシートDB](../../db/features/receipts.md)、[候補入力・自動補完画面](../../winui/features/receipt-history.md)。
- 共通契約：[認証API](../README.md#auth-api)、[セッション保護](../auth/security.md)、[Windows認証](../../../architecture/windows-authentication.md)、[共通HTTP境界・回数制限](../common/http.md)、[Clientの再送・通信失敗](../common/retries.md#clientの再送通信失敗)。

## 2. エンドポイントと権限

| メソッド・パス | 動作 | 権限 | HTTP成功コード |
| --- | --- | --- | --- |
| `GET /ledgers/{ledgerId}/receipts/suggestions` | 履歴候補検索 | Admin・Editor・Viewer | 200 |
| `GET /ledgers/{ledgerId}/receipts/autofill` | 基本情報自動補完 | Admin・Editor・Viewer | 200 |

各要求で現在の認証と対象家計簿への参加を検証する。全体管理者であっても未参加の家計簿にはアクセスできない。履歴候補・税設定は参加者全員が参照可能。自動補完の所在地・支払方法は第5節の本人所有履歴に限定し、支払方法には書込ロールの制約も適用する。

<a id="3-値業務制約"></a>

## 3. 履歴候補・自動補完の値・業務制約

対象履歴・検索範囲・補完履歴の選定は[レシートの業務仕様](../../business/features/receipts.md#履歴候補自動補完)に従う。検索語・完全一致キー・候補応答は[検索用正規化の共通契約](../common/validation.md#検索用正規化)に従う。

## 4. リクエスト

UUID・JSON・クエリの共通形式は[共通入力・検証](../common/validation.md)に従う。

GETには要求本文を必要としない。パスとクエリのUUIDは[共通入力・検証](../common/validation.md#uuid)に従う。許可したクエリのみ各1値を受け付ける。両APIの `shopName`・`q` の文字数は[検索用正規化の共通契約](../common/validation.md#検索用正規化)に従う。

### 4.1 履歴候補検索

`kind` は検索する候補の種類を指定する必須クエリパラメータであり、次の3値のみを許容する。

| `kind` の値 | 検索範囲 | 追加の必須クエリ |
| --- | --- | --- |
| `shopName` | 家計簿内の全レシートの店名 | なし |
| `shopLocation` | 同じ店名のレシートの所在地 | `shopName` |
| `itemName` | 同じ店名・科目の明細の品名 | `shopName`・`categoryId` |

`kind` と表に定義された追加クエリ、および任意の `q` のみを許容する。不要なクエリを送信した場合は400 `invalid_input` とする。

`shopName` は空文字不可。`categoryId` はUUID。`q` はすべての種類で任意とし、省略・空文字なら絞り込みなし、指定時は部分一致で絞り込む。

### 4.2 基本情報自動補完

| クエリ | 必須 | 値・意味 |
| --- | --- | --- |
| `shopName` | 必須 | 確定店名（空文字不可） |

`shopName` のみを受け付ける。本人対応人物は現在の参加情報からAPIが特定する。

## 5. 成功応答・並び順

HTTP 200の成功応答はJSONオブジェクトを返す。[成功応答のJSON形式](../common/validation.md#jsonクエリ)に従う。UUIDの応答形式は[共通形式](../common/validation.md#uuid)に従う。

### 5.1 履歴候補検索

[履歴候補検索の共通契約](../common/validation.md#履歴候補検索)および[業務仕様](../../business/features/receipts.md#履歴候補自動補完)に従う。条件指定の `categoryId` がUUIDとして有効でも一致する履歴がなければ[対象・参照先・検索条件の不存在](../common/errors.md#対象参照先検索条件の不存在)に従って同じ0件応答とする。

### 5.2 基本情報自動補完

| 項目 | 型 | 内容 |
| --- | --- | --- |
| `shopLocation` | 文字列または`null` | 所在地。未入力は`null` |
| `paymentMethodId` | UUID文字列または`null` | 支払方法ID |
| `taxInclusionMode` | 文字列または`null` | `Inclusive`（税込）・`Exclusive`（税抜） |
| `taxRoundingMode` | 文字列または`null` | `Floor`（切り捨て）・`HalfUp`（四捨五入） |

[業務仕様](../../business/features/receipts.md#履歴候補自動補完)で選定した値を返す。所在地の値は[保存用フリーテキストの共通契約](../common/validation.md#保存用フリーテキストの共通契約)に従う（旧保存空文字の扱いを含む）。未設定の項目はJSONの `null` を返す。画面での適用は[候補入力・自動補完画面](../../winui/features/receipt-history.md)に従う。

## 6. 失敗応答

### エラー本文

本文形式・エラー箇所・HTTP境界での拒否は[共通エラー応答](../common/errors.md#業務エラー本文)に従う。

2操作とも共有参照枠を使用する。

### HTTP状態・エラーコード

エラー箇所の解釈は[共通のエラー箇所の指定](../common/errors.md#エラー箇所の指定)に従う。

| HTTP | typeの末尾識別子 | 条件 | エラー箇所 |
| --- | --- | --- | --- |
| 400 | `invalid_input` | `kind`不正、必須項目欠落、空の店名、不正UUID、未知・重複クエリ | 該当クエリ名 |
| 404 | `not_found` | 家計簿不存在・未参加 | 省略 |
| 503 | `store_unavailable` | [一時的な保存先競合](../common/errors.md#業務エラー本文) | （キーなし） |

内部例外・DBの詳細を応答に公開しない。

### 検証の優先順位

[共通の検証原則](../common/validation.md#共通の検証原則)の段階1・2を適用した後、下表の流れに従う。

矢印は共通の検証原則における優先順位を示す。

| 操作 | 検証・処理の流れ |
| --- | --- |
| 履歴候補GET | 家計簿参加 → `kind`・許可クエリ・重複・必須項目・店名／UUIDの検証 → 全対象履歴から候補検索・重複除去・並び替え・件数制限 → 応答 |
| 基本情報自動補完GET | 家計簿参加 → 許可クエリ・重複・必須項目・店名の検証 → 本人所有の最新同名店履歴から所在地・支払方法を取得し、支払方法の返却可否をロールで判定、全人物の最新同名店履歴から税設定を取得 → 応答 |


<a id="7-整合性再送"></a>

## 7. 整合性・認可

- 参照専用であり、レシートや更新日時を変更しない。検索・結合は対象家計簿に限定する。
- 取得前に参加を確認する。非参加なら404として補完値・候補を返さない。候補・自動補完の取得は[共通の読取整合性](../common/concurrency.md#読取整合性)に従う。自動補完は取得時に確認した参加情報・本人対応人物・ロールに基づき第5節の候補を取得する。候補は取得時点の値であり、レシート保存の権限・有効性は保存要求で検証する。
