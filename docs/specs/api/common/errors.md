# 業務APIの共通エラー応答

[API仕様の入口](../README.md)。各操作のエラー条件・固有コード・`latest` の具体的な形は機能別APIを正本とする。

## Problem Detailsの共通構造

認証・全体アカウント管理・業務APIのMonetail独自JSONエラーは[RFC 9457 Problem Details](https://www.rfc-editor.org/rfc/rfc9457.html)のJSONオブジェクトを `application/problem+json` で返す。HTTP境界の本文なし拒否・OAuth固有の応答は個別契約に従う。

| 項目 | 型 | 内容 |
| --- | --- | --- |
| `type` | 必須文字列 | 問題種別URI。具体値は各契約に従う |
| `title` | 必須文字列 | 問題種別の短い説明 |
| `status` | 必須整数 | 実際のHTTP状態と一致 |
| `detail` | 必須文字列 | 安全な利用者向けの説明。具体的な文言は実装側で管理し、Clientの処理分岐には使用しない |

入力エラーの項目を特定する場合はASP.NET Core標準の `HttpValidationProblemDetails` の `errors` 形式を使用する。項目名・パス・クエリ名・ヘッダー名等をキー、非nullの説明文字列の配列を値とするオブジェクトで、1項目以上・各項目1件以上の説明を返す。項目を特定しない入力不備は `errors` を省略して `detail` で説明できる。複数の入力エラーを返してよいが全件収集は不要。内部例外・DBの詳細を公開しない。認証固有の意味・条件は[認証共通契約](../auth/security.md#検証順序とエラー応答)に従う。

## 業務エラー本文

業務エラーは[Problem Detailsの共通構造](#problem-detailsの共通構造)に従う。個別エラー表の識別子（例：`invalid_input`）は `type` の末尾を表し、実際のURIは `https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#<識別子>` とする。URI全体を機械判定に用いる。各識別子は本書の固定アンカーに対応する。API・ClientはURIを識別子として使用し、通信中にGitHubへアクセスしない。配備先URLに依存させない。問題種別URIは文書の移動やリポジトリの移行だけを理由に変更しない。

| 項目 | 型 | 内容 |
| --- | --- | --- |
| `errors` | 共通構造のオブジェクト（条件付き） | `invalid_input` の項目別エラー。詳細は[エラー箇所の指定](#エラー箇所の指定)。それ以外の問題種別では省略 |
| `field` | 文字列（条件付き） | `invalid_input` 以外の問題種別で個別契約が特定する対象項目。該当しない場合は省略 |
| `latest` | オブジェクト（条件付き） | [家計簿の並び順PUT](../features/ledgers.md)の `revision_conflict` だけで必須。ほかの操作では省略し、`null` も返さない |

業務処理中の保存先・内部障害は次のように区別する。個別契約に該当すると確認した入力不備・競合等は、これらの障害に置き換えない。

- 503 `store_unavailable`：SQLiteが一時的なロック競合（`SQLITE_BUSY`・`SQLITE_LOCKED`）を返した場合に限る。
- 500：それ以外の保存先障害（例：読取専用・破損・必要なテーブルの欠落）、データ不整合や予期しない内部例外。業務APIが生成する応答は一般的なProblem Details（`type: "about:blank"`・`title: "Internal Server Error"`・`status: 500`）とする。`detail` で内部情報を公開せず、書込の成否も断定しない。独自の問題種別は設けない。HTTP境界・プロキシ等の500には本文を要求しない。

どちらにも `errors`・`field`・`latest` や権限情報を含めず、`Retry-After` は付与しない。ClientはRFC 9457 §3.2および[Clientの応答検証](validation.md#clientの応答検証)に従う。認証独自エラーは[認証共通契約](../auth/security.md#検証順序とエラー応答)に従う。

受付前の認証・認証ストア障害・クロスオリジンCSRF保護・CSRFトークン検証・本文上限・回数制限等の拒否、およびルーティング段階のエラーは[共通HTTP境界](http.md)に従い、上記の業務エラー本文を一律には要求しない。要求Content-Typeの欠落・未対応のメディアタイプによる415も上記の業務エラー本文を一律には要求しない。[JSON・クエリ](validation.md#jsonクエリ)に従う。要求圧縮の拒否は[HTTP本文の圧縮](http.md#http本文の圧縮)に従う。JSON業務エラー応答のContent-Type・文字コードは[JSON・クエリ](validation.md#jsonクエリ)に従う。Clientでの業務エラー本文の識別・不正応答の処理は[共通再送](retries.md#clientの再送通信失敗)に従う。内部例外・DBの詳細を公開しない。

## エラー箇所の指定

機能別仕様書のエラー表におけるエラー箇所は、`invalid_input` では `errors` のキー、それ以外の問題種別では `field` を表す。

- `invalid_input` は[共通構造](#problem-detailsの共通構造)の `errors` 形式を用い、項目を特定する場合は必須とする。項目を特定できない構文・文字コード・未知／重複JSONキー等は従来どおり箇所の特定を要求せず、`detail` で説明できる。`invalid_input` では `field` を使用しない。`errors` のキーは機能別契約の項目名・項目パス・クエリ名・ヘッダー名とする。全件収集は必須とせず、同一段階・同一問題種別のエラーを複数返してよい。個別の優先条件と認可・再送・版の順序は維持する。

- 項目を特定する場合は項目名・クエリ名とし、複数階層は0始まりの配列添字を含む項目パスを用いる（例：`balances[2].valuationAmount`）。未知・重複JSONキーでは階層を問わず項目の特定を要求しない（[入力・検証](validation.md#jsonクエリ)）。
- 並び順PUTのID配列・要素・全ID集合の不備は、機能別契約に定める配列名（`ledgerIds`・`personIds`・`categoryIds`・`paymentMethodIds`）を返す。一括PATCH等の行・項目を特定する不備は機能別契約に定める具体的な項目パスを返す。空配列など配列全体の不備は配列名を返す。個別エラー表で定めた値を維持する。
- `revision_conflict` の `field` は家計簿・人物・科目・支払方法・参加者・レシート・振替の単一操作（並び順PUTを含む）では省略。残高・支払メモの一括PATCHでは競合した要素の `balances[i].revision`・`paymentMemos[i].revision` とする。所属順の競合だけは、現在開いている家計簿の参加状態・役割を確認できるよう、本人の全所属と順序版を `latest` に返す。[原子性・認可](concurrency.md#原子性認可)は全操作で維持する。

## 共通エラーコード

以下のコードのHTTP状態と意味を共通契約とする。各操作で使用するコード、具体的な成立条件、`errors` のキー・`field`・`latest` の値は機能別APIに従う。すべての操作にすべてのコードを適用するわけではない。

| HTTP状態 | typeの末尾識別子 | 意味 |
| --- | --- | --- |
| 400 | <a name="invalid_input"></a>`invalid_input` | 要求形式・入力値・業務入力制約の不備 |
| 400 | <a name="invalid_cursor"></a>`invalid_cursor` | カーソル不正・改ざん・検証不能・検索条件等の不一致（[ページング](pagination.md)） |
| 400 | <a name="master_changed"></a>`master_changed` | レシート・振替の個別契約で定める保存済みの参照値と現行マスタとの不整合 |
| 403 | <a name="forbidden"></a>`forbidden` | 操作に必要な権限がない |
| 404 | <a name="not_found"></a>`not_found` | 家計簿不存在・未参加、または個別契約で定める対象不存在 |
| 409 | <a name="revision_conflict"></a>`revision_conflict` | 更新版の競合（[更新版・原子性](concurrency.md)） |
| 422 | <a name="request_conflict"></a>`request_conflict` | 成功記録がある要求IDの不一致再使用（[再送](retries.md)） |
| 409 | <a name="created_result_deleted"></a>`created_result_deleted` | 個別契約で定める同一作成要求の再送で、作成結果が削除済み |
| 409 | <a name="duplicate_name"></a>`duplicate_name` | 人物・科目・支払方法の個別契約で定める同名登録・更新 |
| 409 | <a name="referenced"></a>`referenced` | 家計簿・人物・科目・支払方法の削除を妨げる業務記録・参照が残る |
| 409 | <a name="period_conflict"></a>`period_conflict` | 人物・科目・支払方法の期間変更により、期間検証対象の既存記録が有効期間外となる |
| 503 | <a name="store_unavailable"></a>`store_unavailable` | 上記の一時的な保存先競合 |

共通コードの意味を対象の種類によって分けない。同一のHTTP状態でも異なる意味のコードは統合しない。機能固有のコードは機能別APIで定義する。Clientは呼出先・操作・HTTP状態と、Problem Detailsの `type`・`status`・`errors`・`field`・`latest` の共通／個別契約に従って処理し、`title`・`detail` の文言には依存しない。操作に定義されていないtype、HTTP状態とtype／statusの不一致、必須キーの欠落、既知項目の許容されない型・null・項目構成等は正常な業務エラーとして採用せず、[Clientの再送・通信失敗](retries.md#clientの再送通信失敗)に従う。認証・回数制限・圧縮等のHTTP境界エラーは[共通HTTP境界](http.md)に従い、業務エラーコードを新設しない。

## 機能固有の問題種別

固有の成立条件・HTTP状態・エラー箇所はリンク先を正本とする。本表は固定URIの参照先を提供する。

| typeの末尾識別子 | 定義 |
| --- | --- |
| <a name="category_income_expense_conflict"></a>`category_income_expense_conflict` | [科目API](../features/categories.md#6-競合失敗応答) |
| <a name="payment_method_valuation_conflict"></a>`payment_method_valuation_conflict` | [支払方法API](../features/payment-methods.md#6-競合失敗応答) |
| <a name="self_role_change"></a>`self_role_change` | [参加者API](../features/members.md#6-競合失敗応答) |
| <a name="self_exclusion"></a>`self_exclusion` | [参加者API](../features/members.md#6-競合失敗応答) |
| <a name="person_already_assigned"></a>`person_already_assigned` | [参加者API](../features/members.md#6-競合失敗応答) |
| <a name="invitation_invalid"></a>`invitation_invalid` | [招待API](../features/invitations.md#6-競合失敗応答) |
| <a name="invitation_used"></a>`invitation_used` | [招待API](../features/invitations.md#6-競合失敗応答) |
| <a name="invitation_revoked"></a>`invitation_revoked` | [招待API](../features/invitations.md#6-競合失敗応答) |
| <a name="invitation_expired"></a>`invitation_expired` | [招待API](../features/invitations.md#6-競合失敗応答) |
| <a name="duplicate_balance"></a>`duplicate_balance` | [残高API](../features/balances.md#6-競合失敗応答) |

## master_changedの成立条件

レシート・振替のPUTで、取引日の日付部分と該当する参照値・設定値が保存済みの値と同じで、現行マスタとの不整合を確認できる場合に限り400 `master_changed` を返す。取引日の日付部分や該当値を変更した場合、判断不能、参照先の不存在、POSTでの不整合は通常の `invalid_input` とする。マスタ版の送信は要求しない。不整合の具体的な対象・`field`・検証順序は機能別APIに従う。

## 対象・参照先・検索条件の不存在

UUIDが形式上有効な場合、IDの指定場所（パス・本文・クエリ）ではなく、個別操作における役割によって不存在時の応答を区別する。

| IDの役割 | 不存在時の応答 | 例 |
| --- | --- | --- |
| 操作対象を識別するID | 404 `not_found`（`field` 省略） | 更新・削除対象の行、支払方法の所有者別順PUTの対象人物、レシートの既存子ID、支払メモの対象支払方法 |
| 入力値として実在が必要な参照先ID | 400 `invalid_input`（該当項目名・パス） | 支払方法作成の所有者、参加者の対応人物、レシート・振替・残高の登録内容に使用するマスタ、振替自動補完で実在確認を要求する指定元 |
| 一覧・履歴候補の単なる絞り込み条件 | 200（個別契約の0件応答） | レシート・振替・残高一覧の所有人物／支払方法、品名候補の科目 |

- 対象の所属範囲（家計簿・親レコード等）外のIDも、その範囲で不存在として扱う。他の範囲の実在を公開しない。家計簿の不存在と未参加は区別せず404とする。権限不足・形式不正・更新版等との優先順位は[共通の検証原則](validation.md#共通の検証原則)と個別契約に従う。認可のために必要な参照先の実在確認は版照合前に行えるが、エラーの分類を変えない。
- ID集合の検証（並び順PUT等）は個別契約に従って400とする。支払メモは支払方法IDが操作対象の識別子であり、その支払方法の不存在は404、支払方法が存在してメモ行が未登録の場合は個別の新規登録・無変更・版競合の契約に従う。
- 個別契約で実在確認を行わない入力（残高の削除・無操作行、本人対応人物のない場合の振替自動補完等）には実在確認を追加しない。検索結果なし・招待トークンの不存在・成功済み再送の結果不在・更新版競合・マスタ不整合の固有契約も維持する。

## HTTP状態・検証優先順位

- 未認証・セッション失効・利用停止は401。指定した家計簿の未参加と不存在は同じ404、参加済みで役割不足は403、古いrevision・対応の重複は409、成功記録のある要求IDの不一致再使用は422。人物・参加者・招待の操作にも適用する。
- 失敗時の優先順位は[共通の検証原則](validation.md#共通の検証原則)、競合判定は[更新版・原子性](concurrency.md)に従う。
