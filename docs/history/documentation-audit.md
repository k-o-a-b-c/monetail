# 文書と実装の照合記録

照合日: 2026-10-18。基準はmainの `e7e0f33bde3e69818726ea5a2cb63fc4a1851938`（PR #3取り込み後）。本記録は今回追加した文書で、照合対象は基準コミットに存在する**全17件のMarkdownと関連5資料**。新しい機能改修ではなく、実装済み・保留・未確認の記述を揃える作業である。

> 本書は[PR #4](https://github.com/k-o-a-b-c/monetail-legacy/pull/4)で照合した**基準コミット時点の履歴**。以下の40件やLEG-005／LEG-012未改修は当時の状態を表し、後続改修の現在の状態・検証結果は[課題](../legacy/issues.md)・[テスト](../legacy/test-cases.md)・[決定記録](legacy-tax-rounding-decisions.md)を参照する。

## 実装と検証の基準

| 対象 | 照合した現行動作 |
| --- | --- |
| 税端数（[PR #1](https://github.com/k-o-a-b-c/monetail-legacy/pull/1)） | 税率ごとに合算後、レシートに保存したfloor/half_upで計算。floorは既存Double式を維持、half_upの税額はDecimalとAwayFromZero（負の中間値もゼロから遠い側） |
| 初期選択と画面 | 同じ店名・現在の利用者の直近レシート（日付降順・同日時はseq降順）を使う。店舗マスタの値は使わず、未登録店も利用可能。端数ラジオは内税／外税と独立 |
| 編集と流用 | 内税／外税・端数方式は画面だけで保持し、GetTotalへ選択値を渡す。確認後にReceiptへ転記。レシート全体のディープコピーは未導入で、明細等は従来の共有オブジェクト編集。流用は従来どおり確認後に新規保存して閉じる |
| 外部キー（[PR #2](https://github.com/k-o-a-b-c/monetail-legacy/pull/2)） | 更新は対象者割当→明細→グループを削除して子を再INSERT。削除操作は同じ子削除後に親を削除。処理失敗時は、その操作のトランザクション内のDB変更をすべて巻き戻す。接続のFK設定・DDLは変更しない |
| NULL読込（[PR #3](https://github.com/k-o-a-b-c/monetail-legacy/pull/3)） | 所在地とレシート・グループ・明細のタグの4列、6読込箇所だけNULLをモデル上の空文字へ変換。一覧・残高・子再読込・画面取消で保存済みNULLと金額を維持。明示保存時は既存処理で空文字を保存 |
| 維持・保留 | オーケーは既存discount_feeへの手入力を維持。マスタ画面の作成は見送り。ポイントは一部実装で採用範囲未決定。小数割引率の読込と支払メモ一括保存は未改修 |
| 構造 | 元DDLは16表・90列・17FK（複合FKは2件）。移行SQLは店舗とレシートに計2列を追加し、一時DBは92列。元DDLファイルは元のまま保持 |
| 自動検証 | 計算20件（JSON11＋VB9）・移行5件・Windows実SQLite／画面15件（従来8＋FK4＋NULL3）の計40件と、既存ソリューションのNuGet復元・Windowsビルドが[基準mainのCI](https://github.com/k-o-a-b-c/monetail-legacy/actions/runs/39120545702)で成功 |

## Markdown全件の確認範囲

| ファイル | 今回照合・修正した内容 |
| --- | --- |
| [README](../../README.md) | 取り込み済み機能、CI結果、元DDLと移行後、利用者環境で未確認の範囲、文書案内 |
| [機能一覧](../legacy/features.md) | 税端数・履歴・流用・FK／NULL対応、設定ボタン非表示とポイント保留 |
| [DB仕様](../legacy/database.md) | 元DDL90列／移行後92列、複合FK2件、現行税方式とNULL読込 |
| [計算仕様](../legacy/calculations.md) | 両端数方式、旧floor互換性、half_up負額の採用、参考額と会計合計の区別 |
| [構成・開発環境](../INDEX.md#新版のアーキテクチャ) | テスト／CIとWindowsビルド、画面とReceiptの値の境界 |
| [課題一覧](../legacy/issues.md) | 税端数・CI・FK・NULLの完了、マスタ見送り、未改修課題の維持 |
| [テスト](../legacy/test-cases.md) | 自動テスト40件と手動・実データ未実施の区別、現在の計算ケース |
| [ロードマップ](../INDEX.md#ロードマップ) | 完了済みチェック項目、保留機能、未着手の次候補 |
| [改修要件](../legacy/requested-enhancements.md) | 未実装・マスタ初期値の旧記述を、実装済み・直近履歴へ更新 |
| [操作ガイド](../legacy/user-guide.md) | ラジオ・取消・従来の即時流用・NULL空欄表示と手動確認の範囲 |
| [DB・処理フロー](../legacy/data-flow.md) | 画面保持／確認後転記、2読込経路、子からの削除順、NULLの6箇所 |
| [DB監査](../legacy/db-audit.md) | 読取検査とNULL件数SQL、移行済みかの確認、実DB未確認の区別 |
| [計算互換性](../legacy/calculation-contract.md) | 両方式の式・符号別集計・参考配分・実装済みの検証範囲 |
| [用語・決定](decisions.md) | 確定・実装済み・見送り・未決定の整理 |
| [決定記録](legacy-tax-rounding-decisions.md) | 現行の履歴・画面保持方式、置き換え済み旧案の明示、PR #1〜#3 |
| [詳細設計](../legacy/shop-tax-rounding-design.md) | 本文に残るDecimal化・負額の旧提案と、末尾の採用済み仕様の統一 |
| [tests/README](../../tests/README.md) | 実行方法・件数・CI結果、手動手順、移行SQL再実行の回避 |

## 関連資料5件

| ファイル | 確認結果・変更範囲 |
| --- | --- |
| [元DDL](../legacy/database/schema/monetail_schema.sql) | 全文と物理構造を確認。取得時のスナップショットとしてバイト単位で変更なし |
| [移行SQL](../legacy/database/migrations/20261017_01_shop_tax_rounding.sql) | 実DBへの適用を断定する古いコメントを修正。実行SQLは変更なし |
| [期待値JSON](../../tests/fixtures/tax-rounding-cases.json) | 11ケースとVBテストの参照を確認。データは変更なし |
| [Testsワークフロー](../../.github/workflows/tests.yml) | Linuxの計算・移行、Windowsの実SQLite／画面・既存ビルドの実行経路を確認。ファイルは変更なし |
| [旧SQLメモ](../../HouseholdAccountsBeta/HouseholdAccountsBeta/Data/Data/TextFile1.txt) | 旧分類集計の参考SQLであることをコメントで明記。税率別の会計計算を表す正本ではなく、元のSQL本体は変更なし |

## 文書整備の検証と残る範囲

- ローカル参照先、Markdownのコードフェンス、既定値・状態・件数を横断確認済み。新規の本記録を含む文書どうしの参照も対象とする。
- 元DDL・JSON・ワークフローの不変、移行SQLと旧メモの実行SQL不変、アプリ・テストコードの変更がないことを確認済み。
- 一時SQLiteで元DDL／移行SQLの構造と、DB監査のSQL例を確認済み。履歴として残す旧案は置き換え済みと明示し、現行仕様として読める記述は訂正する。
- 利用者のWindowsでの手動確認、実レシートの照合、実DBの移行適用状況・FK設定・整合性・復旧リハーサルは未確認。自動テスト成功をこれらの確認済み結果へ置き換えない。
- 既存floorの個人別参考額は従来どおり、half_upの個人別最終端数は四捨五入。参考額の合計と会計合計の一致は保証しない。対象者0人等に残る確認も完了扱いにしない。
- 新しい機能改修は実施していない。次の改修候補はLEG-005／LEG-012で、マスタ画面見送り・ポイント採否未決定は継続する。
