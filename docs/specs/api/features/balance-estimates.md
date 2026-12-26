# 推算残高API

**指定日における支払方法別推算残高の外部契約の正本。**

## 1. 対象・関連契約

- [残高API](balances.md)の登録残高と[レシートAPI](receipts.md)・[振替API](transfers.md)の保存済み取引から推算する。参照のみで保存値は変更しない。
- [共通HTTP境界・認可・検証・回数制限](../common/http.md)、[認証API](../README.md#auth-api)、[セッション保護](../auth/security.md)、[Windows認証](../../../architecture/windows-authentication.md)、[残高DB](../../db/features/balances.md)、[残高画面](../../winui/features/balances.md)、[支払メモ画面](../../winui/features/payment-memos.md)、[Clientの再送・通信失敗](../common/retries.md#clientの再送通信失敗)。

## 2. エンドポイントと権限

| メソッド・パス | 動作 | 権限 | HTTP成功コード |
| --- | --- | --- | --- |
| `GET /ledgers/{ledgerId}/balances/estimates` | 指定日の一括推算 | Admin・Editor・Viewer | 200 |

参照の権限は[残高・推算残高の業務仕様](../../business/features/balances.md#3-権限)に従う。各要求で現在の認証・参加・操作権限を確認する。

## 3. 推算の値・業務制約

推算対象・基準残高・対象期間・計算順序・結果の判定は[残高・推算残高の業務仕様](../../business/features/balances.md#5-計算集計)に従う。

- 算出済みは `calculated`、データなしは `no_data`、範囲超過は `overflow` とする。
- 金額表現は[共通の数値形式](../common/validation.md#数値)のInt64金額文字列に従う。レシート・振替のInt32契約は維持。

## 4. リクエスト

UUID・JSON・クエリの共通形式は[共通入力・検証](../common/validation.md)に従う。

`GET /ledgers/{ledgerId}/balances/estimates?date=YYYY-MM-DD`

パスの `ledgerId` のUUID形式・照合・全桁ゼロの扱いは[共通入力・検証](../common/validation.md#uuid)に従う。必須クエリ `date` は[残高API第3節](balances.md#3-残高の値業務制約)と同じ暦日（[共通の日付・日時形式](../common/validation.md#日付日時)）。本文不要。

## 5. 成功応答・並び順

200 OKの成功応答は次の2項目。[成功応答のJSON形式](../common/validation.md#jsonクエリ)に従う。UUIDの応答形式は[共通形式](../common/validation.md#uuid)に従う。

| 項目 | 型 | 内容 |
| --- | --- | --- |
| `date` | 日付文字列 | 要求日（第4節の形式） |
| `estimates` | オブジェクト配列 | 対象支払方法ごとに1件。対象0件なら `[]` |

| `estimates[]` の項目 | 型 | 内容 |
| --- | --- | --- |
| `paymentMethodId` | UUID文字列 | 支払方法ID |
| `status` | 文字列 | `calculated` / `no_data` / `overflow` |
| `amount` | Int64金額文字列または`null` | `calculated` では第3節の金額文字列（`"0"` も可）、`no_data`・`overflow` では `null` |

配列の順序は保証しない。ページングなし。行単位のno_data・overflowは他行の返却を妨げない。表示名・表示順はClientがマスタで解決する。

## 6. 失敗応答

### エラー本文

本文形式・エラー箇所・HTTP境界での拒否は[共通エラー応答](../common/errors.md#業務エラー本文)に従う。

共有参照枠を使用する。

### HTTP状態・エラーコード

エラー箇所の解釈は[共通のエラー箇所の指定](../common/errors.md#エラー箇所の指定)に従う。

| HTTP | typeの末尾識別子 | 条件 | エラー箇所 |
| --- | --- | --- | --- |
| 400 | `invalid_input` | date欠落・型／書式・実在日不正 | `date` |
| 400 | `invalid_input` | 未知・重複クエリ | 該当クエリ名 |
| 404 | `not_found` | 家計簿不存在・非参加 | 省略 |
| 503 | `store_unavailable` | [一時的な保存先競合](../common/errors.md#業務エラー本文) | （キーなし） |

内部例外・DBの詳細を公開しない。全体障害を200・空配列・行単位の `no_data`／`overflow` に変換しない。

### 検証の優先順位

[共通の検証原則](../common/validation.md#共通の検証原則)の段階1・2を適用した後、下表の流れに従う。

矢印は共通の検証原則における優先順位を示す。

| 操作 | 検証・処理の流れ |
| --- | --- |
| GET | 家計簿参加 → 許可クエリ・重複・必須項目・日付の検証 → 対象取得・一括計算 → 応答 |

## 7. 整合性・認可

対象支払方法と所有人物の期間・基準残高・レシート・振替の全件を[共通の読取整合性](../common/concurrency.md#読取整合性)に従って同じDB読取スナップショットで取得し、そのデータで計算する。GETは参照のみで、書込再送記録は作成しない。取得失敗の画面復旧は[残高画面](../../winui/features/balances.md)に従う。
