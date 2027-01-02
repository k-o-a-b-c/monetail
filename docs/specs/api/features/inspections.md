# データ点検API

## 1. 対象・関連契約

[データ点検](../../business/features/inspections.md)の種別ごとに、同一家計簿・全期間の対象をサーバーで抽出する。

## 2. エンドポイントと権限

| メソッド・パス | 権限 | 成功 |
| --- | --- | --- |
| `GET /ledgers/{ledgerId}/inspections/receipts` | Admin・Editor・Viewer | 200 |
| `GET /ledgers/{ledgerId}/inspections/balances` | Admin・Editor・Viewer | 200 |

[共通HTTP境界](../common/http.md)の共有参照枠を用いる。本人対応の有無にかかわらず参照できる。

## 3. 値・業務制約

対象・理由は[業務仕様](../../business/features/inspections.md)に従う。データの保存・修正・版更新は行わない。

## 4. リクエスト

本文なし。任意の `cursor` のみ指定可能。省略時は先頭から、指定時は同機能・家計簿の続きから取得する。[共通ページング](../common/pagination.md)のキーセット方式を使う。

## 5. 成功応答

両種別とも `{ rows, nextCursor }`。該当した表示行を最大100件返し、続きがある場合だけ前ページ末尾の継続位置を表す不透明文字列を返す。対象なしは空配列と `null`。全キー必須。

| 両種別の行項目 | 値 |
| --- | --- |
| `paymentMethodId`・`ownerPersonId` | 支払方法と所有人物のUUID文字列 |
| `paymentMethodName`・`ownerName` | 支払方法と所有人物の現在の名称 |

| レシート固有の行項目 | 値 |
| --- | --- |
| `receiptId`・`transactionAt` | レシートUUID文字列・秒精度のローカル取引日時文字列 |
| `shopName`・`shopLocation`・`memo` | 店名、所在地（文字列またはnull）、レシートメモ（文字列またはnull） |
| `totalAmount` | 保存済み会計合計（Int32整数） |
| `isProvisional`・`hasUnassignedDetail` | 仮登録・対象人物0人の明細ありを示す真偽値。少なくとも片方がtrue |

レシートは取引日時降順、同日時はレシートID降順。

| 残高差異固有の行項目 | 値 |
| --- | --- |
| `date` | 登録日（YYYY-MM-DD） |
| `balance`・`estimatedBalance` | 登録残高・推算残高。[符号付きInt64金額文字列](../common/validation.md#数値)。両者は異なる |

残高差異は登録日降順、同日は残高登録ID降順。登録日・支払方法が行を一意に識別する。

## 6. 失敗応答・検証の順序

[共通検証](../common/validation.md#共通の検証原則)の段階1・2の後、参加資格→許可クエリと重複→カーソル→抽出・応答の順。家計簿不存在・非参加は404 `not_found`、クエリ不正は400 `invalid_input`、不正な継続位置は400 `invalid_cursor`、一時的な保存先競合は503 `store_unavailable`。[共通エラー](../common/errors.md)に従い、取得失敗を0件に置き換えない。

## 7. 読取整合性

1要求内では参加資格と残高・取引・明細・対象人物・マスタを[同一の読取スナップショット](../common/concurrency.md#読取整合性)で評価する。ページ間のスナップショットは固定しない。
