# 科目API・業務契約

**科目APIの外部契約の正本。**

## 1. 対象・関連契約

- 対象：家計簿に属する科目の5操作。全パスは `/ledgers/{ledgerId}` の下。
- 対象外：共通税区分・税率履歴の取得、レシートの入力・保存・計算。
- 関連契約：[科目DB](../../../ledger-core-schema.md#category-master)、[共通税区分・税率履歴API](tax-rates.md)、[レシートAPI](receipts.md)、[科目とレシートの接続](../../../ledger-core-schema.md#category-receipt-handoff)。
- 共通契約：[認証API](../README.md#auth-api)、[セッション保護](../auth/security.md)、[Windows認証](../../../auth-windows-oauth.md)、[共通HTTP境界・回数制限](../common/http.md)、[共通再送](../common/retries.md)。

## 2. エンドポイントと権限

| メソッド・パス | 動作 | 権限 | HTTP成功コード |
| --- | --- | --- | --- |
| `GET /ledgers/{ledgerId}/categories` | 科目一覧を取得 | 現在の家計簿参加者（Admin・Editor・Viewer） | 200 |
| `POST /ledgers/{ledgerId}/categories` | 科目1件を作成 | Admin | 初回201、同一の成功要求の再送200 |
| `PATCH /ledgers/{ledgerId}/categories/{categoryId}` | 名前・有効期間・収支区分・初期税区分を更新 | Admin | 200 |
| `DELETE /ledgers/{ledgerId}/categories/{categoryId}` | 科目を削除 | Admin | 200 |
| `PUT /ledgers/{ledgerId}/categories/order` | 全科目の共通順を一括保存 | Admin | 200 |

- [共通HTTP境界・認可](../common/http.md#共通http境界認可)に従い、対象家計簿への参加と上表の操作権限を確認する。全体管理者の権限は家計簿Adminの権限を代替しない。書込時の整合性は第7節に従う。

## 3. 科目の値・業務制約

| 項目 | 契約 |
| --- | --- |
| `categoryId` | APIが[共通UUID契約](../common/validation.md#uuid)に従って生成。名前・順序・期間から独立し、編集しても変わらない |
| `name` | 必須。[保存用フリーテキストの共通契約](../common/validation.md#保存用フリーテキストの共通契約)に従う |
| 同名判定 | 同一家計簿内の別科目（収支区分で分けない）を対象に[マスタの共通業務制約](../common/validation.md#マスタの共通業務制約)に従う |
| `validFrom` / `validTo` | [マスタの共通業務制約](../common/validation.md#マスタの共通業務制約)の有効期間に従う |
| `incomeExpense` | `Income`（収入）または `Expense`（支出）（[共通のJSON列挙値](../common/validation.md#json列挙値)）。レシートグループから参照されている科目では実値の変更を禁止する |
| `taxCategoryCode` | [共通税区分・税率履歴API第3節](tax-rates.md#3-税区分税率履歴の値業務制約)の税区分コードのいずれかと完全一致する。新規明細の税率初期選択に使用する |
| 有効期間の意味 | [マスタの共通業務制約](../common/validation.md#マスタの共通業務制約)に従う |
| 既存データとの整合 | 以下の期間検証対象について[マスタの共通業務制約](../common/validation.md#マスタの共通業務制約)に従う |
| 削除 | [マスタの共通業務制約](../common/validation.md#マスタの共通業務制約)に従う |

対象家計簿における期間検証の参照元・基準日は次のとおり。

| 業務 | 対象科目 | 基準日 |
| --- | --- | --- |
| レシート | レシートグループの科目 | レシートの取引日 |

操作日・登録処理時刻では判定しない。

- 過去の表示・集計では科目IDから現在の名前を参照する。
- 使用済み科目とは、同一家計簿の保存済みレシートグループに当該科目の参照が1件以上ある科目をいう。収支区分を同じ値で指定すること、名前・初期税区分を変更することは許可する。
- 科目別の収支分類は科目の収支区分を使用し、実際の収入・支出の金額符号とは独立する。レシート側の詳細は第1節の関連契約に従う。

## 4. リクエスト

作成POSTでは[Idempotency-Keyヘッダー](../common/retries.md#idempotency-keyヘッダー)を必須とする。

UUID・JSON・クエリの共通形式は[共通入力・検証](../common/validation.md)に従う。

DELETE以外の操作にクエリパラメーターは定義しない。[共通の検証原則](../common/validation.md#共通の検証原則)に従う。

パスの `ledgerId`・`categoryId` はUUID。

GET・DELETEには要求本文を必要としない。POST・PATCH・PUTはJSONオブジェクトを送る。

| JSON項目 | 型 | POST | PATCH | 共通順PUT |
| --- | --- | --- | --- | --- |
| `name` | 文字列 | 必須 | 任意 | — |
| `validFrom` | 日付文字列または`null` | 任意 | 任意 | — |
| `validTo` | 日付文字列または`null` | 任意 | 任意 | — |
| `incomeExpense` | 文字列 | 必須 | 任意 | — |
| `taxCategoryCode` | 文字列 | 必須 | 任意 | — |
| `revision` | UUID文字列 | — | 必須 | 必須 |
| `categoryIds` | UUID文字列の配列 | — | — | 必須 |

- 「任意」はキーの省略を許す。「—」は送信不可。`null`は表で明記した日付項目だけに許す。入力不備のエラーと検証の優先順位は第6節に従う。
- POST・PATCHの日付項目の省略・null・期間検証は[マスタの共通業務制約](../common/validation.md#マスタの共通業務制約)に従う。
- 共通順PUTの `categoryIds` は有効期間外・収入・支出を含む当該家計簿の全科目IDを各1回、保存する順に並べる。他家計簿の科目ID・未知ID・重複・欠落を認めず、科目0件の場合は空配列を指定する。

DELETEの要求クエリは次のとおり。本文は[共通入力・検証](../common/validation.md#jsonクエリ)に従い空とする。

| クエリ | 必須 | 値・意味 |
| --- | --- | --- |
| `revision` | 必須 | 対象行の更新版（UUID） |

[共通のDELETE要求契約](../common/validation.md#delete要求)に従う。

## 5. 成功応答・識別と並び順

全5操作の成功応答は共通の科目一覧JSONオブジェクトを返す。[成功応答のJSON形式](../common/validation.md#jsonクエリ)に従う。読み取りの整合性・再送時の応答は第7節に従う。

| トップレベル項目 | 型 | 内容 |
| --- | --- | --- |
| `categories` | オブジェクト配列 | 有効期間外を含む全科目。0件なら空配列 |
| `orderRevision` | UUID文字列 | 共通順全体の更新版。科目0件でも返す |

| `categories[]` の項目 | 型 | 内容 |
| --- | --- | --- |
| `categoryId` | UUID文字列 | 科目ID |
| `name` | 文字列 | 保存済みの科目名 |
| `validFrom` | 日付文字列または`null` | 有効開始日 |
| `validTo` | 日付文字列または`null` | 有効終了日 |
| `incomeExpense` | 文字列 | 収支区分 |
| `taxCategoryCode` | 文字列 | 初期税区分 |
| `revision` | UUID文字列 | 科目単位の更新版 |

UUIDの応答形式は[共通形式](../common/validation.md#uuid)に従う。更新版は[共通の更新版契約](../common/concurrency.md#更新版)に従う。日付は第3節の形式に従う。

- `categories` は収入・支出を分けず、科目の共通順で返す。共通順の判定は[DBの表示順管理](../../../ledger-core-schema.md#master-order-storage)に従う。
- 新規科目は、有効期間外を含む全科目の共通順の末尾に追加する。
- 並び替えの成功後は要求のID配列順を保存順とし、削除時は残った科目の相対順を維持する。

## 6. 競合・失敗応答

### エラー本文

本文形式・エラー箇所・HTTP境界での拒否は[共通エラー応答](../common/errors.md#業務エラー本文)に従う。

版競合時の `latest`：更新版競合時の最新情報。形式は後述。

GETは共有参照枠、POST・PATCH・DELETE・PUTは共有書込枠を使用する。

### HTTP状態・エラーコード

表のエラー箇所は `invalid_input` では `errors` のキー、それ以外の問題種別では `field` を表す。

| HTTP | typeの末尾識別子 | 条件 | エラー箇所 |
| --- | --- | --- | --- |
| 400 | `invalid_input` | 文字エンコーディング不正、JSON形式・オブジェクト形式の不備、未知・重複キー | 省略 |
| 400 | `invalid_input` | 未知・重複クエリ、DELETEの必須クエリ欠落・UUID不正 | 該当クエリ名 |
| 400 | `invalid_input` | 個別項目の型・値・必須キーの欠落、空UUID、存在しない日付などの不備 | 該当項目名 |
| 400 | `invalid_input` | 開始日が終了日より後 | `validTo` |
| 400 | `invalid_input` | 共通順の配列・要素・全科目ID集合の不備 | `categoryIds` |
| 400 | `invalid_input` | 新規科目を末尾に追加する際、[DBの表示順管理](../../../ledger-core-schema.md#master-order-storage)で定める順位値の上限を超える | 省略 |
| 403 | `forbidden` | 操作に必要な権限がない | 省略 |
| 404 | `not_found` | 家計簿不在・未参加、または権限確認後の対象科目不在 | 省略 |
| 409 | `duplicate_name` | 同名科目の登録・更新 | `name` |
| 409 | `referenced` | 参照が残る科目の削除 | 省略 |
| 409 | `category_income_expense_conflict` | 使用済み科目の収支区分の実値変更 | `incomeExpense` |
| 409 | `period_conflict` | PATCH適用後の有効期間外に期間検証対象の既存記録がある（第7節） | `validFrom` または `validTo` |
| 409 | `revision_conflict` | 更新版の不一致 | 省略 |
| 422 | `request_conflict` | 成功記録のある要求IDの再利用で、第7節の同一性条件を満たさない | 省略 |
| 409 | `created_result_deleted` | 第7節の同一作成要求の再送で、作成結果の科目が削除済み | 省略 |
| 503 | `store_unavailable` | 業務処理の保存先障害等 | （キーなし） |

期間競合時の `field` は[マスタの共通業務制約](../common/validation.md#マスタの共通業務制約)に従う。参照制約による削除拒否と保存先障害を区別し、内部例外・DBの詳細を応答に公開しない。

### 検証の優先順位

[共通の検証原則](../common/validation.md#共通の検証原則)に従う。全操作で段階1（受付時の認証を含む共通HTTP境界）を適用する。JSON本文を定義する操作では段階2のContent-Type検証後、下表の基本認可に続く入力検証でJSON本文の全階層の共通検証を行う。基本認可が不要な操作では該当段階を省略する。

矢印は共通の検証原則における優先順位を示す。書込・競合時の認可と整合性は[書込の原子性](../common/concurrency.md#原子性認可)に従う。

| 操作 | 検証・処理の流れ |
| --- | --- |
| GET | 家計簿参加 → 未知・重複クエリの検証 → 科目一覧・順序版の取得 → 応答 |
| POST | 家計簿参加・Admin権限 → Idempotency-Keyヘッダー・未知・重複クエリの検証・必須項目・型・UUID・日付形式の検証・名前／期間／収支区分／初期税区分の入力検証・正規化 → 再送照合（第7節） → 同一成功要求なら作成結果の存在、新規要求なら同名・表示順上限を検証して作成 → 原子的な確定・応答 |
| PATCH | 家計簿参加・Admin権限 → 未知・重複クエリの検証・必須項目・型・UUID・日付形式・名前・収支区分・初期税区分・入力だけで判定可能な期間の検証 → 対象科目の存在 → 更新版の一致 → 現在値と合成した期間・同名・使用済み科目の収支変更制限・既存参照との期間衝突の検証 → 更新 → 原子的な確定・応答 |
| DELETE | 家計簿参加・Admin権限 → 未知・重複クエリの検証・`revision` の必須・UUID形式の検証 → 対象科目の存在 → 更新版の一致 → 参照による削除制限 → 削除 → 原子的な確定・応答 |
| 共通順PUT | 家計簿参加・Admin権限 → 未知・重複クエリの検証・`revision`・`categoryIds` の型／形式・UUID・入力内の重複の検証 → 順序版の一致 → 全科目ID集合の検証 → 順序保存 → 原子的な確定・応答 |

作成の同一成功要求では新規作成の同名判定・採番を行わず、作成結果が削除済みなら `created_result_deleted` とする。PATCHで使用済み科目の収支区分の変更制限と期間競合が同時に成立する場合は `category_income_expense_conflict` を優先する。

### 更新版競合

- 更新版・順序版の照合・一覧構成変更は[マスタと家計簿一覧の変更・並び順](../common/concurrency.md#マスタと家計簿一覧の変更並び順)に従う。共通順PUTは共通順全体の `orderRevision` を照合する。
- 科目単位の `revision` は名前・期間・収支区分・初期税区分の実値変更時だけ更新する。[マスタと家計簿一覧の変更・並び順](../common/concurrency.md#マスタと家計簿一覧の変更並び順)に従う。
- PATCHの無変更判定・版の維持は[行属性のPATCHと無変更](../common/concurrency.md#行属性のpatchと無変更)に従う。
- `orderRevision` は科目の追加・削除・共通順の変更時に更新する。並び替えは科目の行版や属性を変えない。
- 共通順PUTの無変更判定・版の維持は[マスタと家計簿一覧の変更・並び順](../common/concurrency.md#マスタと家計簿一覧の変更並び順)に従う。
- 409 `revision_conflict` の `latest` は行版競合なら最新の科目1件（第5節の `categories[]` と同じ項目）、共通順PUTの版競合なら以下の2項目を返す。

| 共通順PUTの `latest` の項目 | 型 | 内容 |
| --- | --- | --- |
| `categories` | オブジェクト配列 | 最新の全科目（第5節の `categories[]` と同じ項目）。第5節の並び順に従う。0件なら空配列 |
| `orderRevision` | UUID文字列 | 共通順全体の最新順序版 |

[更新版競合時の認可](../common/concurrency.md#原子性認可)に従う。

## 7. 整合性・作成の再送

### 原子性と認可

- 書込4操作では[書込の原子性](../common/concurrency.md#原子性認可)に従い、科目・順序・更新版・作成成功記録の当該操作に伴う変更を原子的に確定する。
- 成功応答の科目一覧と共通順の更新版は[共通の読取整合性](../common/concurrency.md#読取整合性)と[書込の原子性](../common/concurrency.md#原子性認可)に従い、書込時は変更後の状態を返す。
- GETでは取得前に当該操作に必要な参加・権限を確認する。取得障害時も一覧・順序版を返さない。
- 変更された権限でも当該操作が許可される場合は拒否しない。
- PATCHと並行する業務記録の書込の期間整合性は[マスタの共通業務制約](../common/validation.md#マスタの共通業務制約)に従う。
- 収支区分を実値変更する場合も、同一書込トランザクション内で最新のレシートグループからの参照を照合する。収支区分の変更とレシートの登録・更新が競合しても、第3節の業務制約に反する状態で両方が成功しない。
- 科目の操作は家計簿編集版、他家計簿、共通税率履歴を変更しない。人物・支払方法の行版・順序版、既存業務記録そのものを変更しない。

### 作成の再送

- POST /categoriesでは、サーバー発行の科目IDとは別にClientが発行して `Idempotency-Key` ヘッダーに指定した要求IDで同一作成要求を識別する。[共通再送](../common/retries.md)に従い、科目作成は `category.create` として扱う。
- 同一性は操作者・操作種類・家計簿・正規化後の名前・開始日・終了日・収支区分・初期税区分で判定する。同じUUIDの表記差、保存用フリーテキストの共通契約による正規化後の同値表記、日付の省略と`null`の差は同一視する。
- 現在の認証・家計簿参加・作成権限を先に検証し、再送記録を照合する。
- 同じ成功要求の再送では重複作成しない。元の作成科目が残っていれば、改名・期間変更・収支区分・初期税区分の変更・順序変更後でも、新規作成としての同名判定を行わず、現在の科目一覧・順序版を返す。科目・更新版・順序・成功記録を変更しない。
- 要求IDの不一致再使用は[共通の要求ID・再送規則](../common/retries.md#要求の識別再送)に従う。元の作成科目が削除されていれば同じ要求で再作成せず `created_result_deleted` を返す。成功記録は[成功記録・保持](../common/retries.md#成功記録保持)に従う。
- 作成POSTの要求IDの生成・結果不明時の再送・確定エラー修正後の新規操作は[共通の要求ID・再送規則](../common/retries.md#要求の識別再送)に従う。

### 更新・並び順保存・削除の再送

- PATCH・DELETE・共通順PUTの再送には第6節の更新版照合を適用する。専用の成功再送記録を作成せず、`Idempotency-Key`を要求しない。
