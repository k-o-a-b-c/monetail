# 支払メモAPI

**支払方法別の確認日・メモの全件取得と変更分一括書込の外部契約の正本。**

## 1. 対象・関連契約

- 対象は支払方法ごとの最新の確認日・メモ。全パスは `/ledgers/{ledgerId}` の下。登録残高・評価額・推算は[残高API](balances.md)・[推算残高API](balance-estimates.md)に従う。
- 共通契約：[認証API](../README.md#auth-api)、[セッション保護](../auth/security.md)、[Windows認証](../../../architecture/windows-authentication.md)、[共通HTTP境界・認可・回数制限](../common/http.md)、[共通入力・検証](../common/validation.md)、[共通再送](../common/retries.md)。
- 関連：[支払メモDB](../../db/features/payment-memos.md)、[支払メモ画面](../../winui/features/payment-memos.md)、[支払方法API](payment-methods.md)、[人物API](persons.md)、[家計簿API](ledgers.md)。

## 2. エンドポイントと権限

| メソッド・パス | 動作 | 権限 | HTTP成功コード |
| --- | --- | --- | --- |
| `GET /ledgers/{ledgerId}/payment-memos` | 保存済み支払メモ全件取得 | Admin・Editor・Viewer | 200 |
| `PATCH /ledgers/{ledgerId}/payment-memos` | 変更分の一括登録・更新・削除 | Admin・Editor（下記） | 200 |

参照・新規書込の権限は[支払メモの業務仕様](../../business/features/payment-memos.md#3-権限)に従う。各要求で現在の認証・参加・操作権限を確認する。成功済み要求の再送は第7節に従う。

## 3. 支払メモの値・業務制約

[支払メモの業務仕様](../../business/features/payment-memos.md)に従う。

| 項目 | API契約 |
| --- | --- |
| `paymentMethodId` | 支払方法ID（UUID） |
| `checkDate` | 暦日（[共通の日付・日時形式](../common/validation.md#日付日時)）またはnull |
| `memo` | 文字列またはnull。[保存用フリーテキストの共通契約](../common/validation.md#保存用フリーテキストの共通契約)に従う |
| `revision` | [共通UUID契約](../common/validation.md#uuid)に従い、保存内容の実変更時に新しい値を発行する |

## 4. リクエスト

PATCHでは[Idempotency-Keyヘッダー](../common/retries.md#idempotency-keyヘッダー)を必須とする。

UUID・JSON・クエリの共通形式は[共通入力・検証](../common/validation.md)に従う。

パスの `ledgerId` はUUID。

GETに本文は不要。GET・PATCHともクエリは定義しない。PATCHはJSONオブジェクトを送る。

| トップレベル項目 | 型 | 必須 |
| --- | --- | --- |
| `paymentMemos` | オブジェクト配列 | 必須 |

配列の件数下限・重複指定・変更対象は[支払メモの業務仕様](../../business/features/payment-memos.md#5-データ整合性)に従う。独自件数上限は設けず、共通本文64 KiB上限を適用する。IDの重複はUUID値で判定する。

各要素は次の4項目をすべて必須キーとする。省略とnullを区別する。

| `paymentMemos[]` の項目 | 型 |
| --- | --- |
| `paymentMethodId` | UUID文字列 |
| `checkDate` | 日付文字列または`null` |
| `memo` | 文字列または`null` |
| `revision` | UUID文字列または`null` |

| 保存済み行 | revision | 確認日・正規化後メモ | 操作 |
| --- | --- | --- | --- |
| なし | null | 一方以上非null | 新規登録 |
| なし | null | 両方null | 無変更（行を作らない） |
| あり | 一致 | 一方以上非null | 更新（値が同じなら無変更） |
| あり | 一致 | 両方null | 削除 |
| あり | nullまたは不一致 | 任意 | 409 revision_conflict |
| なし | 非null | 任意 | 409 revision_conflict |

無変更・削除を含め、全指定支払方法の実在・個別権限・版を検証する。既存行の削除後の再登録では新しい版を発行する。

## 5. 成功応答・並び順

GET・PATCHとも200 OKで共通の一覧JSONオブジェクトを返す。PATCHは書込後の一覧、成功済み同一要求の再送は現在の一覧を返す。[成功応答のJSON形式](../common/validation.md#jsonクエリ)に従う。UUIDの応答形式は[共通形式](../common/validation.md#uuid)に従う。

| トップレベル項目 | 型 | 内容 |
| --- | --- | --- |
| `paymentMemos` | オブジェクト配列 | 当該家計簿の保存済み支払メモ全件。0件なら空配列 |

| `paymentMemos[]` の項目 | 型 |
| --- | --- |
| `paymentMethodId` | UUID文字列 |
| `checkDate` | 日付文字列または`null` |
| `memo` | 文字列または`null` |
| `revision` | UUID文字列 |

日付・メモの形式は第3節に従う。有効期間による絞り込み、ページング、配列順の保証は設けない。未登録行は返さない。該当なしは `{"paymentMemos":[]}`。表示名・順序はマスタから解決する。

## 6. 競合・失敗応答

### エラー本文

本文形式・エラー箇所・HTTP境界での拒否は[共通エラー応答](../common/errors.md#業務エラー本文)に従う。

版競合時の `latest`：版競合の最新行（第5節の4項目）、対象行がなければnull。

GETは共有参照枠、PATCHは共有書込枠を使用する。

### HTTP状態・エラーコード

エラー箇所の解釈は[共通のエラー箇所の指定](../common/errors.md#エラー箇所の指定)に従う。

| HTTP | typeの末尾識別子 | 条件 | エラー箇所 |
| --- | --- | --- | --- |
| 400 | `invalid_input` | 文字エンコーディング不正、JSON構文・トップレベルのオブジェクト形式の不備、全階層の未知・重複JSONキー | 省略 |
| 400 | `invalid_input` | 必須キー・型・値・構造の不備、未知・重複クエリ | 該当項目パスまたはクエリ名 |
| 400 | `invalid_input` | 空配列 | `paymentMemos` |
| 400 | `invalid_input` | 同一支払方法IDの重複 | 重複要素の `paymentMemos[i].paymentMethodId` |
| 403 | `forbidden` | 書込ロール・個別権限不足 | 省略 |
| 404 | `not_found` | 家計簿不存在・非参加・対象支払方法不存在（他家計簿含む） | 省略 |
| 409 | `revision_conflict` | 第4節の版競合 | `paymentMemos[i].revision` |
| 422 | `request_conflict` | 要求IDの不一致再使用 | 省略 |
| 503 | `store_unavailable` | [一時的な保存先競合](../common/errors.md#業務エラー本文) | （キーなし） |

支払方法IDは支払メモの操作対象を識別するIDであり、対象支払方法と未登録のメモ行は区別する。[対象・参照先・検索条件の不存在](../common/errors.md#対象参照先検索条件の不存在)に従う。内部例外・DB詳細は公開しない。[更新版競合時の認可](../common/concurrency.md#原子性認可)に従う。

### 検証の優先順位

[共通の検証原則](../common/validation.md#共通の検証原則)の段階1・2を適用した後、下表の流れに従う。

矢印は共通の検証原則における優先順位を示す。

| 操作 | 検証・処理の流れ |
| --- | --- |
| GET | 家計簿参加 → 未知・重複クエリの検証 → 全件取得 → 応答 |
| PATCH | 家計簿参加・書込ロール → Idempotency-Keyヘッダー・全要素の必須キー／型／構造／UUID・日付形式・実在日・クエリの検証、同一性の正規化 → 再送照合 → 新規要求のみ本人対応のないEditorの拒否・全対象の存在と個別認可 → 入力だけで判定可能な業務値・配列制約（正規化後メモの長さ・件数・重複）の検証 → 全対象の版照合 → 原子的書込・一覧応答 |

未知・重複JSONキーの検証段階とエラー箇所の扱いは[JSON・クエリ](../common/validation.md#jsonクエリ)に従う。全対象の存在・認可を確認してから版を照合し、成功済み同一要求は第7節に従う。

## 7. 整合性・再送

- GETは参加確認後、当該家計簿の全件を[共通の読取整合性](../common/concurrency.md#読取整合性)に従って取得する。GETは参照のみで成功再送記録を作成しない。
- 認可・存在・版・業務制約の照合、全行の変更、監査情報、成功再送記録、成功応答の一覧取得を同じ書込トランザクションで整合させる。確定前に1件でも失敗すれば全変更をロールバックする。
- 正規化後の入力と実際の保存値を比較し、実変更時だけ新しい版・更新監査情報を設定する。作成監査情報は更新で変更しない。無変更更新は版・監査を維持する。新規要求が正常なら実変更なしでも成功再送記録を確定する。
- 支払メモの書込は指定された支払メモと当該要求の成功再送記録だけを変更する。家計簿・人物・科目・支払方法等のマスタの値・更新版・表示順・順序版、レシート・振替・残高（評価額を含む）の保存データ・更新版、他家計簿のデータは変更しない。
- 要求IDの生成・受理は[共通の要求ID・再送規則](../common/retries.md#要求の識別再送)に従う。成功記録は[共通の成功記録・保持](../common/retries.md#成功記録保持)に従う。操作者・操作種別・家計簿・正規化後の全要素と配列順を照合する。JSONキー順・UUID表記差・共通フリーテキストの正規化後の同値表記は同一視する。
- 成功済み同一要求は現在の認証・参加・AdminまたはEditorロールを確認し、同一トランザクションで取得した現在の全件一覧を200で返す。本人対応の有無・対象の現在の存在・個別所有者権限・版を再検証せず、業務データ・版・成功記録を変更しない。現在未参加は404、Viewerは403。不一致再使用・成功記録がない要求の扱いは[共通の要求ID・再送規則](../common/retries.md#要求の識別再送)に従う。
- 確定前の失敗・確定後の通信断は[書込の原子性](../common/concurrency.md#原子性認可)に従う。結果不明時の再送（配列順も維持）・確定エラー修正後の新規操作は[共通の要求ID・再送規則](../common/retries.md#要求の識別再送)に従う。
