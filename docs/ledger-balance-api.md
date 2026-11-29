# 残高・推算残高API（参照案内）

外部契約は[残高API](specs/api/features/balances.md)・[推算残高API](specs/api/features/balance-estimates.md)へ移行した。物理DBは[残高DB](ledger-balance-db.md)、画面は[残高画面](ledger-balance-ui.md)、実装状況は[API実装台帳](specs/api/README.md)。旧リンク用の見出しを保持する。

## 1. 確定済みの契約（DEC-331〜347）

[正本を参照](specs/api/features/balance-estimates.md)。

## 2. 一括GETと応答フィールド（DEC-341・確定／未実装）

[正本を参照](specs/api/features/balance-estimates.md#5-成功応答識別と並び順)。

## 3. 参照権限（DEC-342・確定／未実装）

[正本を参照](specs/api/features/balance-estimates.md#2-エンドポイントと権限)。

## 4. HTTPエラー（DEC-343・確定／未実装）

[正本を参照](specs/api/features/balance-estimates.md#6-競合失敗応答)。

## 5. 一括推算時のDB読み取り一貫性（DEC-344・確定／未実装）

[正本を参照](specs/api/features/balance-estimates.md#7-整合性再送)。

## 6. 推算結果の配列順序と画面表示順（DEC-345・確定／未実装）

[正本を参照](ledger-balance-ui.md)。

## 7. 推算一括GETの取得失敗時のWinUI表示（DEC-346・確定／未実装）

[正本を参照](ledger-balance-ui.md)。

## 8. 取得失敗時だけの手動再試行（DEC-347・確定／未実装）

[正本を参照](ledger-balance-ui.md)。

## 9. 他の関連仕様

[正本を参照](ledger-balance-db.md)。
