# 年次科目別集計API

## 1. 対象・関連契約

指定年の科目ごとの月額・年額と全科目の計を一括取得する。[集計・分析の業務仕様](../../business/features/analytics.md#科目別集計の対象人物)と[集計画面](../../winui/features/analytics.md#年次科目別表dec-559)を参照。

## 2. エンドポイントと権限

[共通HTTP](../common/http.md)の認証・認可と共有参照枠を適用する。本人に対応する人物の有無を問わず、本人以外の支払者・明細対象人物も指定できる。

| メソッド・パス | 動作 | 権限 | HTTP成功コード |
| --- | --- | --- | --- |
| `GET /ledgers/{ledgerId}/reports/categories` | 1年分の科目別集計を取得 | 家計簿のAdmin・Editor・Viewer | 200 |

## 3. 値・業務制約

対象科目と人物集合の比較は[科目別集計の対象](../../business/features/analytics.md#科目別集計の対象人物)、計算は[通常額](../../business/features/analytics.md#通常の科目別金額)・[1人分](../../business/features/analytics.md#1人分の期間参考額)・[計](../../business/features/analytics.md#科目別表の全科目の計)に従う。形式が有効な未知の人物ID（他家計簿を含む）も指定集合に残し、一致判定と選択人数の判定に用いる。支払者に一致する所有人物がいなければ対象取引は0件。

## 4. リクエスト

本文不要。各クエリは[共通の検証](../common/validation.md#jsonクエリ)に従い1回だけ指定できる。`ledgerId` と `ownerPersonId` は[共通UUID形式](../common/validation.md#uuid)に従う。

| クエリ | 要否 | 値 |
| --- | --- | --- |
| `year` | 必須 | 西暦年を表す半角数字4桁（`0001`〜`9999`） |
| `ownerPersonId` | 任意 | 支払方法の所有人物のUUID。省略で全員 |
| `personIds` | 任意 | 明細対象人物のUUIDをカンマで区切る。省略で未選択。各要素はD形式に限定し、空文字・空要素・全桁ゼロ・UUID値の重複を拒否する |
| `exactMatch` | 任意 | 完全一致。省略時は `false`（部分一致） |
| `onePerson` | 任意 | 1人分。省略時は `false`。`true` は部分一致で明細対象人物を1人だけ指定した場合に限る |

真偽値は `bool.TryParse` の受理形式に従う。Clientは `true`・`false` と小文字のD形式UUIDを使い、未選択時に `personIds` を送らない。人数による独自上限を設けず、URL長による通信失敗でも条件の切り詰め・自動分割・別方式への自動切替は行わない。

## 5. 成功応答・並び順

`200 OK` のJSONオブジェクト。全キーを必須とし、金額以外に `null` を許可しない。

| 項目 | 型・内容 |
| --- | --- |
| `categories` | 科目行の配列。[科目一覧](categories.md)と同じ順序で対象科目を各1件返す。対象科目なしは空配列 |
| `categories[].categoryId` | UUID文字列。名称は科目マスタから解決する |
| `categories[].months`・`total.months` | 1月から12月までの順に金額12件の配列 |
| `categories[].annual`・`total.annual` | 年間の金額 |
| `total` | 全科目の計を示すオブジェクト |

金額は[符号付きInt64金額文字列](../common/validation.md#数値)。範囲外の欄だけ `null`。対象取引がない科目も返し、取引なし・正負相殺は `"0"`。対象科目がない場合も `total` の全欄を `"0"` とする。

## 6. 失敗応答・検証の順序

[共通の検証原則](../common/validation.md#共通の検証原則)の段階1・2の後、家計簿参加 → 許可キー・重複・必須年・各値の形式・人物集合と条件の組み合わせ → 科目・取引の抽出と集計 → 応答の順。[業務エラー本文](../common/errors.md#業務エラー本文)と共通HTTP契約を適用する。

| HTTP | 問題種別 | 条件・項目 |
| --- | --- | --- |
| 400 | `invalid_input` | 未知・重複クエリ、年の欠落、形式・値の不正、人物IDの重複は該当クエリ名。1人分の条件不成立は `onePerson` |
| 404 | `not_found` | 家計簿不存在・非参加。項目なし |
| 503 | `store_unavailable` | 一時的な保存先の競合。項目なし |

## 7. 整合性・再送

参加資格、科目集合と順序、支払方法、取引、明細対象人物と各欄を[同じ読取スナップショット](../common/concurrency.md#読取整合性)で評価する。参照のみで書込再送キー・版確認は不要。
