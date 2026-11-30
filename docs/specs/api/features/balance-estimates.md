# 推算残高API・業務契約

**指定日における支払方法別推算残高の外部契約の正本。**

## 1. 対象・関連契約

- [残高API](balances.md)の登録残高と[レシートAPI](receipts.md)・[振替API](transfers.md)の保存済み取引から推算する。参照のみで保存値は変更しない。
- [共通HTTP境界・認可・検証・回数制限](../common/http.md)、[認証API](../../../auth-api-contract.md)、[セッション保護](../../../auth-session-security.md)、[Windows認証](../../../auth-windows-oauth.md)、[残高DB](../../../ledger-balance-db.md)、[残高画面](../../../ledger-balance-ui.md)、[支払メモ画面](../../../ledger-payment-memo-ui.md)、[Clientの再送・通信失敗](../common/retries.md#clientの再送通信失敗)。

## 2. エンドポイントと権限

| メソッド・パス | 動作 | 権限 | HTTP成功コード |
| --- | --- | --- | --- |
| `GET /ledgers/{ledgerId}/balances/estimates` | 指定日の一括推算 | Admin・Editor・Viewer | 200 |

現在の家計簿参加者は本人対応人物・所有者・作成者による制限なく取得可能。全体管理者も参加を迂回できない。

## 3. 推算の値・業務制約

- 対象日に支払方法・所有人物双方が有効な同一家計簿の全支払方法を対象とする（両端包含、null端は無制限）。
- 対象日より厳密に前の最新の非null登録残高（0を含む）を基準とし、その翌日から対象日の日末までの取引を使用する。同日登録残高は起点にしない。評価額のみの行は起点にも期間境界にも使わない。基準がなければ0から対象日までの全取引を使用する。
- ローカル取引日時の日付部分で期間を判定する。対象日の最終秒を含む。最小・最大暦日でも日付加算の範囲超過を起こさない。
- 基準残高 − 保存済みレシート合計額（`totalAmount`、収入は負額） − 振替出金額（`amount`） ＋ 振替入金額（`amount`）。対象支払方法の取引のみ。[レシートAPI](receipts.md#3-レシートの値業務制約)に従い、仮登録レシートも通常登録と同様に含める。評価額を使用しない。基準も対象取引もなければ `no_data`。基準残高があり、その後の対象取引が0件の場合は `calculated` として基準残高を返す。基準または対象取引があり、オーバーフローしなければ結果が0でも `calculated` とする。
- 個別取引を取引日時昇順、同日時はレシート→振替、同日時・同種類はIDのBINARY昇順で加減算する。Int32金額を先にInt64に拡張し、各演算を範囲検証する。途中または結果がInt64範囲を超えれば、後続で相殺可能でもoverflow。丸め・飽和・折返しはしない。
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

本文形式・`field`・HTTP境界での拒否は[共通エラー応答](../common/errors.md#業務エラー本文)に従う。

共有参照枠を使用する。

### HTTP状態・エラーコード

| HTTP | `code` | 条件 | `field` |
| --- | --- | --- | --- |
| 400 | `invalid_input` | 本文不要の操作に非空本文を送信（[共通入力・検証](../common/validation.md#jsonクエリ)） | `null` |
| 400 | `invalid_input` | date欠落・型／書式・実在日不正 | `date` |
| 400 | `invalid_input` | 未知・重複クエリ | 該当クエリ名 |
| 404 | `not_found` | 家計簿不存在・非参加 | `null` |
| 503 | `store_unavailable` | 保存先障害等 | （キーなし） |

内部例外・DBの詳細を公開しない。全体障害を200・空配列・行単位の `no_data`／`overflow` に変換しない。

### 検証の優先順位

[共通の検証原則](../common/validation.md#共通の検証原則)に従う。全操作で段階1（受付時の認証を含む共通HTTP境界）・段階2（JSON本文の共通検証または本文不要操作の空本文確認）を適用してから、下表の業務処理に進む。

矢印は共通の検証原則における優先順位を示す。

| 操作 | 検証・処理の流れ |
| --- | --- |
| GET | 家計簿参加 → 許可クエリ・重複・必須項目・日付の検証 → 対象取得・一括計算 → 応答 |

## 7. 整合性・認可

対象支払方法と所有人物の期間・基準残高・レシート・振替の全件を[共通の読取整合性](../common/concurrency.md#読取整合性)に従って同じDB読取スナップショットで取得し、そのデータで計算する。GETは参照のみで、書込再送記録は作成しない。取得失敗の画面復旧は[残高画面](../../../ledger-balance-ui.md)に従う。
