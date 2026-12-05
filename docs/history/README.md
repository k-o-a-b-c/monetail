# 設計・判断・検証の履歴

履歴の状態、提案、未決定、テスト件数は記録時点のもの。現行の契約・実装状況・検証結果は[文書の入口](../INDEX.md)を参照する。

- [DEC・ADRの決定記録](decisions.md)

## 凍結済み原文

整理前のコミットを指定して、原文と相対リンクの参照先を同じ時点の状態で保存している。

- [実装・設計の履歴](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/history.md)
- [テスト・CIの個別検証記録（整理前の原文）](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md)
- [検証履歴](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/tests/history.md)

## 旧Windows版の調査・改修・検証

現行ツリーでは[旧版資料](../legacy/README.md)に操作・入力・計算・DB・データフローを整理した。改修時の前提・判断・検証範囲は以下の原文で確認する。

- [機能一覧](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/01-features.md)・[旧版の課題一覧](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/05-issues.md)・[店舗別の税端数と割引の改修要件](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/08-requested-enhancements.md)
- [旧用語集](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/13-glossary-decisions.md#1-用語集現行の意味)・[旧版の税端数と既存データの判断](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/14-decisions-2026-10-16.md)・[レシート単位の端数設計](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/15-shop-tax-rounding-design.md)
- [旧版の回帰ケース表](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/06-test-cases.md)・[採番・編集競合の初期検証](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/17-concurrent-persistence-validation.md)・[更新版の設計・検証](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/18-stale-edit-protection.md)
- [残高日付境界の再現記録](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/20-balance-date-boundaries.md)・[日末残高](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/21-end-of-day-balance.md)・[人別分類集計](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/22-person-group-statistics.md)
- [明細入力](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/23-detail-input-validation.md)・[整数式](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/24-integer-money-expressions.md)・[レシート金額の範囲](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/25-receipt-amount-overflow.md)
- [分類・収支の金額範囲](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/26-statistics-amount-overflow.md)・[残高の金額範囲](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/27-balance-amount-overflow.md)・[振替入力](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/28-transfer-input-validation.md)
- [残高入力](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/29-balance-input-state.md)・[レシート入力](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/30-receipt-input-validation.md)・[集計詳細の金額範囲](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/31-detail-view-amount-overflow.md)
- [レシート一覧の金額範囲](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/32-receipt-list-amount-overflow.md)・[レシートの一括読込](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/35-batch-receipt-reads.md)・[支払方法別の一括読込](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/36-batch-payment-receipt-reads.md)
- [レシートの子再読込](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/37-receipt-child-reload-state.md)・[税率の初期選択](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/38-tax-default-selection.md)・[保存時合計の比較](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/39-receipt-saved-total-comparison.md)
- [従来の計算・税・値引の説明](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/03-calculations.md)・[税計算のDecimal化](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/40-decimal-tax-calculation.md)・[値引計算のDecimal化](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/41-decimal-discount-calculation.md)

## 新旧比較と新版の検証

現時点の差分確認は[新旧比較と引継ぎ](../migration/feature-comparison.md)、現行の検証方針と結果の参照先は[テスト台帳](../../tests/README.md)を参照する。

- [リポジトリ文書と実装の照合](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/16-documentation-audit.md)・[新規利用の初期設計](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/ledger-onboarding.md#新規利用の方針dec-037046)
- [旧版との操作比較の原文](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/legacy-new-comparison.md)・[旧版との機能横断比較台帳](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/legacy-new-final-parity-matrix.md)
- [旧版とのWinUI実装照合](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/legacy-new-winui-implementation-audit.md)・[旧版との振替比較](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/ledger-transfer-legacy.md)
- [旧版とのDB・計算監査](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/legacy-new-data-calculation-audit.md)・[WinUIの移行経緯・当時の構成と計測](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md)
