# 参加者API

**参加者APIの外部契約の正本。**

## 1. 対象・関連契約

- 対象：家計簿の参加者一覧取得・役割と人物対応の更新・除外。全パスは `/ledgers/{ledgerId}` の下。
- 対象外：認証アカウント自体、人物マスタの操作、招待による参加、家計簿自体の操作。
- 関連契約：[参加者の業務仕様](../../business/features/members.md)、[家計簿API](ledgers.md)、[人物API](persons.md)、[参加者管理](../../winui/features/members.md)、[人物DB](../../db/features/persons.md)・[参加者DB](../../db/features/members.md)、[招待API](invitations.md)。
- 共通契約：[認証API](../README.md#auth-api)、[セッション保護](../auth/security.md)、[Windows認証](../../../architecture/windows-authentication.md)、[共通HTTP境界・回数制限](../common/http.md)、[共通再送](../common/retries.md)。

## 2. エンドポイントと権限

| メソッド・パス | 動作 | 権限 | HTTP成功コード |
| --- | --- | --- | --- |
| `GET /ledgers/{ledgerId}/members` | 参加者一覧を取得 | Admin | 200 |
| `PATCH /ledgers/{ledgerId}/members/{accountId}` | 役割・人物対応を更新 | Admin | 200 |
| `DELETE /ledgers/{ledgerId}/members/{accountId}` | 参加者を除外 | Admin | 200 |

- APIは各要求で認証・対象家計簿への現在の参加・Admin権限を検証する。全体管理者の権限は家計簿Adminの権限を代替しない。家計簿に参加しない全体管理者にもアクセスを認めない。
- 本人判定と本人操作の制限は[参加者の業務仕様](../../business/features/members.md)に従う。書込時の整合性は第7節に従う。

## 3. 参加者の値・業務制約

[参加者の業務仕様](../../business/features/members.md)に従う。

| 項目 | API契約 |
| --- | --- |
| `accountId` | 参加者の認証アカウントID |
| `displayName` | 登録済みアカウントの表示名（[認証仕様](../README.md#auth-api)） |
| `role` | `Admin`・`Editor`・`Viewer` のいずれか（[共通のJSON列挙値](../common/validation.md#json列挙値)） |
| `personId` | 同一家計簿の人物IDまたは`null` |

人物対応の変更は原子的に行う。新規参加（再参加を含む）では新しい `revision` を発行する。

## 4. リクエスト

UUID・JSON・クエリの共通形式は[共通入力・検証](../common/validation.md)に従う。

DELETE以外の操作にクエリパラメーターは定義しない。[共通の検証原則](../common/validation.md#共通の検証原則)に従う。

パスの `ledgerId`・`accountId` はUUID。

GET・DELETEには要求本文を必要としない。PATCHはJSONオブジェクトを送る。

| JSON項目 | 型 | PATCH |
| --- | --- | --- |
| `role` | 文字列 | 任意 |
| `personId` | UUID文字列または`null` | 任意 |
| `revision` | UUID文字列 | 必須 |

- 「任意」はキーの省略を許す。「—」は送信不可。`null`は表で明記した`personId`だけに許す。入力不備のエラーと検証の優先順位は第6節に従う。
- PATCHの省略項目は変更しない。`personId`の明示的な`null`は対応解除を表す。

DELETEの要求クエリは次のとおり。本文は[共通入力・検証](../common/validation.md#jsonクエリ)に従い空とする。

| クエリ | 必須 | 値・意味 |
| --- | --- | --- |
| `revision` | 必須 | 対象行の更新版（UUID） |

[共通のDELETE要求契約](../common/validation.md#delete要求)に従う。

## 5. 成功応答・識別と並び順

全3操作の成功応答は共通の参加者一覧JSONオブジェクトを返す。[成功応答のJSON形式](../common/validation.md#jsonクエリ)に従う。読み取りの整合性・再送時の応答は第7節に従う。

| トップレベル項目 | 型 | 内容 |
| --- | --- | --- |
| `members` | オブジェクト配列 | 対象家計簿の全参加者 |

| `members[]` の項目 | 型 | 内容 |
| --- | --- | --- |
| `accountId` | UUID文字列 | 参加者の認証アカウントID |
| `displayName` | 文字列 | 登録済みアカウントの表示名（[認証仕様](../README.md#auth-api)に従う） |
| `role` | 文字列 | 家計簿内の役割 |
| `personId` | UUID文字列または`null` | 対応する人物ID。未対応なら`null` |
| `revision` | UUID文字列 | 参加者単位の更新版 |

UUIDの応答形式は[共通形式](../common/validation.md#uuid)に従う。更新版は[共通の更新版契約](../common/concurrency.md#更新版)に従う。

配列順は次のとおり。

1. 操作者本人。
2. 本人以外の人物対応済み参加者を[人物マスタの共通順](persons.md#5-成功応答識別と並び順)で並べる（順位値が同じ場合は人物ID昇順）。
3. 本人以外の人物未対応参加者を参加日時昇順、同日時ならアカウントID昇順で並べる。

Clientは認証済みアカウントIDで本人を識別し、操作者の権限・本人対応は[家計簿API](ledgers.md)で管理する。対応人物名と選択候補は人物APIの全人物と参加者一覧を人物IDで照合して求める。画面操作は[参加者管理](../../winui/features/members.md)に従う。

## 6. 競合・失敗応答

### エラー本文

本文形式・エラー箇所・HTTP境界での拒否は[共通エラー応答](../common/errors.md#業務エラー本文)に従う。

版競合時の `latest`：更新版競合時の最新情報。形式は後述。

GETは共有参照枠、PATCH・DELETEは共有書込枠を使用する。

### HTTP状態・エラーコード

エラー箇所の解釈は[共通のエラー箇所の指定](../common/errors.md#エラー箇所の指定)に従う。

| HTTP | typeの末尾識別子 | 条件 | エラー箇所 |
| --- | --- | --- | --- |
| 400 | `invalid_input` | 文字エンコーディング不正、JSON形式・オブジェクト形式の不備、未知・重複キー | 省略 |
| 400 | `invalid_input` | 未知・重複クエリ、DELETEの必須クエリ欠落・UUID不正 | 該当クエリ名 |
| 400 | `invalid_input` | 個別項目の型・値・必須キーの欠落、空UUIDなどの不備 | 該当項目名 |
| 400 | `invalid_input` | PATCHで指定した人物が同一家計簿に存在しない（他家計簿の人物を含む） | `personId` |
| 403 | `forbidden` | Admin権限がない | 省略 |
| 403 | `self_role_change` | 本人の役割の実値変更 | 省略 |
| 403 | `self_exclusion` | 本人の除外 | 省略 |
| 404 | `not_found` | 家計簿不在・未参加、または権限確認後の対象参加者不在 | 省略 |
| 409 | `person_already_assigned` | 別の参加者に対応済みの人物を指定 | `personId` |
| 409 | `revision_conflict` | 更新版の不一致 | 省略 |
| 503 | `store_unavailable` | [一時的な保存先競合](../common/errors.md#業務エラー本文) | （キーなし） |

対象参加者と対応人物の不存在の区別は[対象・参照先・検索条件の不存在](../common/errors.md#対象参照先検索条件の不存在)に従う。家計簿の不存在と未参加を区別する情報、内部例外・DBの詳細を応答に公開しない。

### 検証の優先順位

[共通の検証原則](../common/validation.md#共通の検証原則)の段階1・2を適用した後、下表の流れに従う。

矢印は共通の検証原則における優先順位を示す。書込・競合時の認可と整合性は[書込の原子性](../common/concurrency.md#原子性認可)に従う。

| 操作 | 検証・処理の流れ |
| --- | --- |
| GET | 家計簿参加・Admin権限 → 未知・重複クエリの検証 → 参加者一覧取得 → 応答 |
| PATCH | 家計簿参加・Admin権限 → 未知・重複クエリの検証・必須の `revision` と指定された任意項目 `role`・`personId` の型／UUID形式（空UUIDの拒否を含む）・役割の許容値 → 対象参加者の存在 → 更新版の一致 → 本人の役割の実値変更禁止 → 対応人物の実在 → 重複対応 → 更新 → 原子的な確定・応答 |
| DELETE | 家計簿参加・Admin権限 → 本人の除外禁止 → 未知・重複クエリの検証・`revision` の必須・UUID形式の検証 → 対象参加者の存在 → 更新版の一致 → 除外・一覧順序版の更新 → 原子的な確定・応答 |

DELETEの本人除外禁止は認可条件であり、Admin権限確認後、クエリの許可名・重複、`revision` の必須・UUID形式、対象参加者の存在、版の一致より先に確認する。本人除外と `revision` の形式不備が重なる場合は403 `self_exclusion` とする。PATCHの本人役割変更禁止は役割の許容値の検証後とし、対応人物の実在・重複対応より先に確認する。

### 更新版競合

- PATCH・DELETEの `revision` は対象参加者の `revision` と原子的に照合する。
- 参加者単位の `revision` は役割・人物対応の実値変更時だけ更新する。
- PATCHの無変更判定・版の維持は[行属性のPATCHと無変更](../common/concurrency.md#行属性のpatchと無変更)に従う。
- 409 `revision_conflict` の `latest` は最新の対象参加者1件（第5節の `members[]` と同じ項目）を返す。

[更新版競合時の認可](../common/concurrency.md#原子性認可)に従う。

## 7. 整合性・再送

### 原子性と認可

- 書込2操作は[書込の原子性](../common/concurrency.md#原子性認可)に従う。
- 成功応答の参加者一覧は[共通の読取整合性](../common/concurrency.md#読取整合性)と[書込の原子性](../common/concurrency.md#原子性認可)に従い、書込時は変更後の状態を返す。
- GETでは取得前に当該操作に必要な参加・権限を確認する。取得障害時も参加者情報を返さない。
- 競合する人物割り当ては先に確定した対応を維持する。本人の役割変更・除外を禁止し、同一書込トランザクション内で操作者の家計簿参加・Admin権限を保証することで、操作者自身のAdmin参加を維持する。相互の降格・除外が競合した場合、先に確定した操作により後の操作者が未参加となれば404 `not_found`、Admin権限を失えば403 `forbidden` とし、両方を成立させない。最後のAdmin専用の人数確認・エラーは設けない。受付後の認証状態の変化は[共通HTTP境界](../common/http.md#共通http境界認可)に従い、CLIのアカウント停止・緊急復旧の契約は変更しない。
- 除外時は対象アカウントの家計簿一覧からの除外・順序版の更新を同じ書込トランザクションで確定する。残りの家計簿の相対順と最終選択の扱いは[家計簿API](ledgers.md)に従う。役割・人物対応の変更だけでは家計簿一覧の順序版を変更しない。
- 人物マスタの行版・順序版、家計簿編集版、既存業務記録、他家計簿の参加者を変更しない。
### 再送

- 書込の再送には第6節の更新版照合を適用する。PATCH・DELETEは専用の成功再送記録を作成せず、`Idempotency-Key`を要求しない。現在の認証・参加・Admin権限を確認した上で、対象参加者が既に除外され不在の場合は404 `not_found` とする。
