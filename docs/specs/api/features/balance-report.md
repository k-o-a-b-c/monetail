# 年次残高集計API

## 1. 対象・関連契約

支払方法ごとの月末値と前年比、全対象行の計を円で一括取得する。[月末値・前年比・合計の業務仕様](../../business/features/analytics.md#残高集計の参照値)と[残高表](../../winui/features/analytics.md#年次残高表dec-560)を参照。月別に推算APIを呼ぶ契約ではない。

## 2. エンドポイントと権限

| メソッド・パス | 権限 | 成功 |
| --- | --- | --- |
| `GET /ledgers/{ledgerId}/reports/balances` | 家計簿のAdmin・Editor・Viewer | 200 |

[共通HTTP](../common/http.md)の認証・認可と共有参照枠を適用する。本人対応人物を必要とせず、本人以外の支払者も指定できる。

## 3. 値・業務制約

表示行と各月の対象、有効期間、参照する列と由来は[残高集計の参照値](../../business/features/analytics.md#残高集計の参照値)、合計の算出不能・金額範囲は[残高表の合計](../../business/features/analytics.md#残高表の合計と金額範囲)に従う。

## 4. リクエスト

本文不要。各クエリは[共通検証](../common/validation.md#jsonクエリ)に従い1回だけ指定できる。

| クエリ | 要否 | 値 |
| --- | --- | --- |
| `year` | 必須 | 半角数字4桁の西暦年（`0001`〜`9999`） |
| `ownerPersonId` | 任意 | 支払方法の所有人物。省略で全員。[共通UUID形式](../common/validation.md#uuid)に従う。有効な形式で対象に一致しない場合（別家計簿を含む）は0行 |
| `valuation` | 任意 | `bool.TryParse` で受理する真偽値。省略・falseで通常残高、trueで評価額モード |

## 5. 成功応答

全キーを必須とする。1月から12月の順に、欠測・対象外の月も省略せず12セルを返す。

| 項目 | 型・内容 |
| --- | --- |
| `comparisonMonth` | 全行共通の前年比の比較月を表す整数（1〜12）。比較月なしは `null` |
| `paymentMethods` | 対象支払方法を所有人物のマスタ順、同一人物内では支払方法のマスタ順に各1件。対象なしは空配列 |
| `paymentMethods[].paymentMethodId`・`ownerPersonId` | 支払方法・その所有人物のUUID文字列 |
| `paymentMethods[].ownerName`・`name` | 所有人物・支払方法の現在の名前。別途マスタを取得する必要はない |
| `paymentMethods[].months`・`total.months` | 各行または全対象行の月別セル配列 |
| `paymentMethods[].yearOverYear`・`total.yearOverYear` | 各行または全対象行の前年比セル。年計ではない |

各セルは次の2項目を返す。行が月末時点の対象外の欄も、対象内で算出不能の欄も、`amount` と `source` をともに `null` とする。各月と前年比の対象行はサーバーが判定し、対象外の行を欠測として合計に含めない。対象0件でも `total` 自体は返す。

| 項目 | 値 |
| --- | --- |
| `amount` | [符号付きInt64の金額文字列](../common/validation.md#数値)。0円は `"0"` |
| `source` | `recorded`（月末日付に登録）、`estimated`（推算）、`carried`（繰越評価額）のいずれか。前年比は比較月末の由来を使う |

有効な合計の `source` は、登録値だけなら `recorded`、推算を含めば `estimated`、繰越を含めば `carried`、推算・繰越を両方含めば `estimated_and_carried`（合計のみ）。`source` は欠測理由ではない。

## 6. 失敗応答・検証の順序

[共通の検証](../common/validation.md#共通の検証原則)の段階1・2の後、家計簿参加 → 許可クエリ・重複・必須年・各値の検証 → 集計・応答の順。非参加・家計簿不存在は404 `not_found`、クエリ不正は400 `invalid_input`（該当クエリ名）、一時的な保存先競合は503 `store_unavailable`。[業務エラー本文](../common/errors.md#業務エラー本文)を適用し、読取全体の失敗を空配列や欠測セルで代用しない。

## 7. 読取整合性

参加資格、人物・支払方法の属性・有効期間・順序、残高・評価額・取引・前年12月の基準額は[同一の読取スナップショット](../common/concurrency.md#読取整合性)で評価する。書込・版照合・再送記録は行わない。
