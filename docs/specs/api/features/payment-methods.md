# 支払方法API

**支払方法APIの外部契約の正本。**

## 1. 対象・関連契約

- 対象：家計簿に属する支払方法の5操作。全パスは `/ledgers/{ledgerId}` の下。
- 対象外：人物・参加者の管理、レシート・振替・残高・支払メモの固有操作。
- 関連契約：[支払方法の業務仕様](../../business/features/payment-methods.md)、[支払方法DB](../../db/features/payment-methods.md)、[人物API](persons.md)、[レシートAPI](receipts.md)、[振替API](transfers.md)、[残高API](balances.md)、[支払メモAPI](payment-memos.md)。
- 共通契約：[認証API](../README.md#auth-api)、[セッション保護](../auth/security.md)、[Windows認証](../../../architecture/windows-authentication.md)、[共通HTTP境界・回数制限](../common/http.md)、[共通再送](../common/retries.md)。

## 2. エンドポイントと権限

| メソッド・パス | 動作 | 権限 | HTTP成功コード |
| --- | --- | --- | --- |
| `GET /ledgers/{ledgerId}/payment-methods` | 支払方法一覧を取得 | 現在の家計簿参加者（Admin・Editor・Viewer） | 200 |
| `POST /ledgers/{ledgerId}/payment-methods` | 支払方法1件を作成 | Adminは任意の同一家計簿人物、Editorは本人対応人物を所有者とする場合のみ | 初回201、同一の成功要求の再送200 |
| `PATCH /ledgers/{ledgerId}/payment-methods/{paymentMethodId}` | 名前・有効期間・評価額の登録可否を更新 | Adminは全所有者分、Editorは本人所有分のみ | 200 |
| `DELETE /ledgers/{ledgerId}/payment-methods/{paymentMethodId}` | 支払方法を削除 | Adminは全所有者分、Editorは本人所有分のみ | 200 |
| `PUT /ledgers/{ledgerId}/payment-methods/order` | 1人物の全支払方法の共通順を一括保存 | Adminは任意の同一家計簿人物、Editorは本人対応人物の所有分のみ | 200 |

- [共通HTTP境界・認可](../common/http.md#共通http境界認可)に従い、対象家計簿への参加と上表の操作権限を確認する。全体管理者の権限は家計簿Adminの権限を代替しない。書込時の整合性は第7節に従う。
- 本人判定と所有者への権限は[支払方法の業務仕様](../../business/features/payment-methods.md)に従う。
- 支払方法の管理権限と、レシートなどでの利用権限は別とし、各業務APIの契約に従う。

## 3. 支払方法の値・業務制約

[支払方法の業務仕様](../../business/features/payment-methods.md)および[マスタの共通業務制約](../common/validation.md#マスタの共通業務制約)に従う。期間検証・削除制限・個別属性の変更条件は業務仕様を参照する。

| 項目 | API契約 |
| --- | --- |
| `paymentMethodId` | APIが[共通UUID契約](../common/validation.md#uuid)に従って生成 |
| `name` | 必須。[保存用フリーテキストの共通契約](../common/validation.md#保存用フリーテキストの共通契約)に従う |
| `validFrom` / `validTo` | [マスタの共通業務制約](../common/validation.md#マスタの共通業務制約)の有効期間に従う |
| `ownerPersonId` | 所有者の人物ID。必須、作成後変更不可 |
| `hasValuation` | 評価額の登録可否を表す真偽値 |

集計・残高入力の仕様は[集計・分析](../../winui/features/payment-methods.md#評価額の設定dec-308310)・[残高画面](../../winui/features/balances.md)に従う。

## 4. リクエスト

作成POSTでは[Idempotency-Keyヘッダー](../common/retries.md#idempotency-keyヘッダー)を必須とする。

UUID・JSON・クエリの共通形式は[共通入力・検証](../common/validation.md)に従う。

DELETE以外の操作にクエリパラメーターは定義しない。[共通の検証原則](../common/validation.md#共通の検証原則)に従う。

パスの `ledgerId`・`paymentMethodId` はUUID。

GET・DELETEには要求本文を必要としない。POST・PATCH・PUTはJSONオブジェクトを送る。

| JSON項目 | 型 | POST | PATCH | 所有者別順PUT |
| --- | --- | --- | --- | --- |
| `ownerPersonId` | UUID文字列 | 必須 | — | 必須 |
| `name` | 文字列 | 必須 | 任意 | — |
| `validFrom` | 日付文字列または`null` | 任意 | 任意 | — |
| `validTo` | 日付文字列または`null` | 任意 | 任意 | — |
| `hasValuation` | 真偽値 | 任意 | 任意 | — |
| `revision` | UUID文字列 | — | 必須 | 必須 |
| `paymentMethodIds` | UUID文字列の配列 | — | — | 必須 |

- 「任意」はキーの省略を許す。「—」は送信不可。`null`は表で明記した日付項目だけに許す。入力不備のエラーと検証の優先順位は第6節に従う。
- POST・PATCHの日付項目の省略・null・期間検証は[マスタの共通業務制約](../common/validation.md#マスタの共通業務制約)に従う。
- POSTの省略された`hasValuation`は`false`と同じ。`hasValuation`はJSONの`true`/`false`のみ受け付け、`null`・数値・文字列は不正とする。
- 所有者別順PUTの `paymentMethodIds` は指定人物が所有する有効期間外を含む全支払方法IDを各1回、保存する順に並べる。他家計簿・他所有者・未知ID・重複・欠落を認めず、対象人物の支払方法0件の場合は空配列を指定する。複数人物を一括で並び替えたり所有者間で移動させたりしない。

DELETEの要求クエリは次のとおり。本文は[共通入力・検証](../common/validation.md#jsonクエリ)に従い空とする。

| クエリ | 必須 | 値・意味 |
| --- | --- | --- |
| `revision` | 必須 | 対象行の更新版（UUID） |

[共通のDELETE要求契約](../common/validation.md#delete要求)に従う。

## 5. 成功応答・識別と並び順

全5操作の成功応答は共通の支払方法一覧JSONオブジェクトを返す。[成功応答のJSON形式](../common/validation.md#jsonクエリ)に従う。読み取りの整合性・再送時の応答は第7節に従う。

| トップレベル項目 | 型 | 内容 |
| --- | --- | --- |
| `paymentMethods` | オブジェクト配列 | 有効期間外を含む全支払方法。0件なら空配列 |
| `ownerOrderRevisions` | オブジェクト配列 | 全人物の所有者別順序版。支払方法0件の人物も含む。人物0件なら空配列 |

| `paymentMethods[]` の項目 | 型 | 内容 |
| --- | --- | --- |
| `paymentMethodId` | UUID文字列 | 支払方法ID |
| `ownerPersonId` | UUID文字列 | 所有者人物ID |
| `name` | 文字列 | 保存済みの支払方法名 |
| `validFrom` | 日付文字列または`null` | 有効開始日 |
| `validTo` | 日付文字列または`null` | 有効終了日 |
| `hasValuation` | 真偽値 | 評価額の登録可否 |
| `revision` | UUID文字列 | 支払方法単位の更新版 |

| `ownerOrderRevisions[]` の項目 | 型 | 内容 |
| --- | --- | --- |
| `ownerPersonId` | UUID文字列 | 所有者人物ID |
| `orderRevision` | UUID文字列 | その人物の支払方法共通順の更新版 |

UUIDの応答形式は[共通形式](../common/validation.md#uuid)に従う。更新版は[共通の更新版契約](../common/concurrency.md#更新版)に従う。日付は第3節の形式に従う。

- `paymentMethods` は `ownerPersonId` の文字列昇順でまとめ、同一所有者内では支払方法の共通順で返す。共通順の判定は[DBの表示順管理](../../db/common.md#表示順管理)に従う。
- `ownerOrderRevisions` は `ownerPersonId` の文字列昇順で返す。人物作成時に所有者別順序版を初期化し、支払方法0件でも保持する。
- 新規支払方法は、対象所有者の有効期間外を含む全支払方法の共通順の末尾に追加する。
- 並び替えの成功後は要求のID配列順を保存順とし、削除時は残った支払方法の相対順を維持する。

## 6. 競合・失敗応答

### エラー本文

本文形式・エラー箇所・HTTP境界での拒否は[共通エラー応答](../common/errors.md#業務エラー本文)に従う。

版競合時の `latest`：更新版競合時の最新情報。形式は後述。

GETは共有参照枠、POST・PATCH・DELETE・PUTは共有書込枠を使用する。

### HTTP状態・エラーコード

エラー箇所の解釈は[共通のエラー箇所の指定](../common/errors.md#エラー箇所の指定)に従う。

| HTTP | typeの末尾識別子 | 条件 | エラー箇所 |
| --- | --- | --- | --- |
| 400 | `invalid_input` | 文字エンコーディング不正、JSON形式・オブジェクト形式の不備、未知・重複キー | 省略 |
| 400 | `invalid_input` | 未知・重複クエリ、DELETEの必須クエリ欠落・UUID不正 | 該当クエリ名 |
| 400 | `invalid_input` | 個別項目の型・値・必須キーの欠落、空UUID、存在しない日付などの不備 | 該当項目名 |
| 400 | `invalid_input` | POSTの新規要求で同一家計簿の所有者が存在しない | `ownerPersonId` |
| 400 | `invalid_input` | 開始日が終了日より後 | `validTo` |
| 400 | `invalid_input` | 所有者別順の配列・要素・全支払方法ID集合の不備 | `paymentMethodIds` |
| 400 | `invalid_input` | 新規支払方法を末尾に追加する際、[DBの表示順管理](../../db/common.md#表示順管理)で定める順位値の上限を超える | 省略 |
| 403 | `forbidden` | 操作に必要な権限がない | 省略 |
| 404 | `not_found` | 家計簿不在・未参加、または権限確認後の対象支払方法・PUT対象人物不在 | 省略 |
| 409 | `duplicate_name` | 同一所有者内の同名登録・更新 | `name` |
| 409 | `referenced` | 参照が残る支払方法の削除 | 省略 |
| 409 | `payment_method_valuation_conflict` | 非NULL評価額の保存済み記録がある支払方法の`true`→`false`変更 | `hasValuation` |
| 409 | `period_conflict` | PATCH適用後の有効期間外に期間検証対象の既存記録がある（第7節） | `validFrom` または `validTo` |
| 409 | `revision_conflict` | 更新版の不一致 | 省略 |
| 422 | `request_conflict` | 成功記録のある要求IDの再利用で、第7節の同一性条件を満たさない | 省略 |
| 409 | `created_result_deleted` | 第7節の同一作成要求の再送で、作成結果の支払方法が削除済み | 省略 |
| 503 | `store_unavailable` | [一時的な保存先競合](../common/errors.md#業務エラー本文) | （キーなし） |

期間競合時の `field` は[マスタの共通業務制約](../common/validation.md#マスタの共通業務制約)に従う。参照制約による削除拒否と保存先障害を区別し、内部例外・DBの詳細を応答に公開しない。

### 検証の優先順位

[共通の検証原則](../common/validation.md#共通の検証原則)の段階1・2を適用した後、下表の流れに従う。

矢印は共通の検証原則における優先順位を示す。書込・競合時の認可と整合性は[書込の原子性](../common/concurrency.md#原子性認可)に従う。

| 操作 | 検証・処理の流れ |
| --- | --- |
| GET | 家計簿参加 → 未知・重複クエリの検証 → 支払方法一覧・所有者別順序版の取得 → 応答 |
| POST | 家計簿参加・書込ロール → 未知・重複クエリの検証・全階層のJSON共通検証（必須項目・型・UUID・日付形式を含む） → 所有者に対する個別認可（Editorの本人対応の有無・一致を含む） → Idempotency-Keyヘッダー・名前／期間／評価額属性の残りの入力検証・正規化 → 再送照合（第7節） → 同一成功要求なら作成結果の存在、新規要求なら所有者の実在・同名・表示順上限を検証して作成 → 原子的な確定・応答 |
| PATCH | 家計簿参加・書込ロール → 未知・重複クエリの検証・必須項目・型・UUID・日付形式の検証 → 対象支払方法の存在・所有者に対する権限 → 名前・評価額属性・入力だけで判定可能な期間の検証 → 更新版の一致 → 現在値と合成した期間・同名・評価額属性の変更制限・既存参照との期間衝突の検証 → 更新 → 原子的な確定・応答 |
| DELETE | 家計簿参加・書込ロール → 未知・重複クエリの検証・`revision` の必須・UUID形式の検証 → 対象支払方法の存在・所有者に対する権限 → 更新版の一致 → 参照による削除制限 → 削除 → 原子的な確定・応答 |
| 所有者別順PUT | 家計簿参加・書込ロール → 未知・重複クエリの検証・`ownerPersonId`・`revision`・`paymentMethodIds` の型／形式・UUIDの検証（所有者権限の判定に必要な入力は先に確認可） → 所有者への権限・対象人物の存在・入力内のID重複の検証 → 所有者別順序版の一致 → 当該所有者の全支払方法ID集合の検証 → 順序保存 → 原子的な確定・応答 |

所有者IDは作成POSTでは入力参照先、所有者別順PUTでは操作対象を識別するIDであり、不存在時は[対象・参照先・検索条件の不存在](../common/errors.md#対象参照先検索条件の不存在)に従う。作成の同一成功要求では所有者の実在確認・同名判定・採番を繰り返さない。作成結果が削除済みなら、所有者が削除済みでも `created_result_deleted` とする。PATCHで評価額属性の変更制限と期間競合が同時に成立する場合は `payment_method_valuation_conflict` を優先する。

### 更新版競合

- 更新版・順序版の照合・一覧構成変更は[マスタと家計簿一覧の変更・並び順](../common/concurrency.md#マスタと家計簿一覧の変更並び順)に従う。所有者別順PUTは対象所有者の支払方法の `orderRevision` を照合する。
- 支払方法単位の `revision` は名前・期間・評価額の登録可否の実値変更時だけ更新する。[マスタと家計簿一覧の変更・並び順](../common/concurrency.md#マスタと家計簿一覧の変更並び順)に従う。
- PATCHの無変更判定・版の維持は[行属性のPATCHと無変更](../common/concurrency.md#行属性のpatchと無変更)に従う。
- `orderRevision` は対象所有者の支払方法の追加・削除・共通順の変更時に更新する。並び替えは支払方法の行版や属性を変えない。
- 所有者別順PUTの無変更判定・版の維持は[マスタと家計簿一覧の変更・並び順](../common/concurrency.md#マスタと家計簿一覧の変更並び順)に従う。
- 409 `revision_conflict` の `latest` は行版競合なら最新の支払方法1件（第5節の `paymentMethods[]` と同じ項目）、所有者別順PUTの版競合なら以下の3項目を返す。

| 所有者別順PUTの `latest` の項目 | 型 | 内容 |
| --- | --- | --- |
| `ownerPersonId` | UUID文字列 | 対象人物ID |
| `orderRevision` | UUID文字列 | 対象人物の支払方法の最新順序版 |
| `paymentMethods` | オブジェクト配列 | 対象人物の最新の全支払方法（第5節の `paymentMethods[]` と同じ項目）。第5節の並び順に従う。0件なら空配列。他所有者分は含めない |

[更新版競合時の認可](../common/concurrency.md#原子性認可)に従う。

## 7. 整合性・作成の再送

### 原子性と認可

- 書込4操作では[書込の原子性](../common/concurrency.md#原子性認可)に従い、支払方法・順序・更新版・作成成功記録の当該操作に伴う変更を原子的に確定する。
- 成功応答の支払方法一覧と所有者別順序版は[共通の読取整合性](../common/concurrency.md#読取整合性)と[書込の原子性](../common/concurrency.md#原子性認可)に従い、書込時は変更後の状態を返す。
- GETでは取得前に当該操作に必要な参加・権限を確認する。取得障害時も一覧・順序版を返さない。
- 変更された権限でも当該操作が許可される場合は拒否しない。
- PATCHと並行する業務記録の書込の期間整合性は[マスタの共通業務制約](../common/validation.md#マスタの共通業務制約)に従う。
- 評価額の登録可否を`true`から`false`に変更する場合も同一書込トランザクション内で最新の非NULL評価額記録を照合する。残高・評価額の登録・更新側も同一書込トランザクション内で対象日の有効期間と現在の評価額の登録可否を検証する。評価額の登録と評価額の登録可否を`false`にする変更が競合しても両方が不整合な状態で成功しない。
- 支払方法の操作は家計簿編集版、他家計簿、共通税率履歴を変更しない。人物・科目の行版・順序版、他所有者の支払方法の順序版、既存業務記録そのものを変更しない。

### 作成の再送

- [共通再送](../common/retries.md)に従い、支払方法作成は `payment_method.create` として扱う。
- 同一性は操作者・操作種類・家計簿・所有者ID・正規化後の名前・開始日・終了日・評価額の登録可否で判定する。同じUUIDの表記差、保存用フリーテキストの共通契約による正規化後の同値表記、日付の省略と`null`、`hasValuation`の省略と`false`の差は同一視する。
- 第6節の順序で現在の認証・家計簿参加・作成権限・JSON共通検証・所有者に対する権限・残りの入力を検証し、再送記録を照合する。所有者の実在確認は成功記録のない新規要求で行う。
- 同じ成功要求の再送では重複作成しない。元の作成支払方法が残っていれば、改名・期間変更・評価額の登録可否の変更・順序変更後でも、新規作成としての同名判定を行わず、現在の支払方法一覧・所有者別順序版を返す。支払方法・更新版・順序・成功記録は変更しない。
- 要求IDの不一致再使用は[共通の要求ID・再送規則](../common/retries.md#要求の識別再送)に従う。元の作成支払方法が削除されていれば、所有者の人物も削除されていた場合を含め、同じ要求で再作成せず `created_result_deleted` を返す。成功記録は[成功記録・保持](../common/retries.md#成功記録保持)に従う。
- 作成POSTの要求IDの生成・結果不明時の再送・確定エラー修正後の新規操作は[共通の要求ID・再送規則](../common/retries.md#要求の識別再送)に従う。

### 更新・並び順保存・削除の再送

- PATCH・DELETE・所有者別順PUTの再送には第6節の更新版照合を適用する。専用の成功再送記録を作成せず、`Idempotency-Key`を要求しない。
