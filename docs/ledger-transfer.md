# 振替仕様：参照案内

<a id="振替仕様入口codex実装順残課題"></a>

振替の確定契約・実装差分は以下の担当文書を参照する。旧工程の進捗はGit履歴・テスト台帳を参照する。

| 作業 | 正本 | 参照する内容 |
| --- | --- | --- |
| DB・入力値 | [振替DB](specs/db/features/transfers.md) | `ledger_transfers`、キー・FK・CHECK、金額・日時・文字列、版・監査、原子性 |
| API・認可 | [振替API](specs/api/features/transfers.md)／[振替履歴API](specs/api/features/transfer-history.md) | 権限、一覧／詳細／候補／補完、カーソル、書込、再送・競合 |
| WinUI 3・ホーム | [振替画面・3一覧](ledger-transfer-ui.md) | 入力・候補・日付・離脱、月指定／全期間、レイアウト、読込・エラー、保存後の復帰 |
| 旧版差分・移行 | [旧版比較・移行方針](ledger-transfer-legacy.md) | WinFormsとの相違、移行時の値域差、旧DB読み取り専用、変換未決定 |
| 共通の実装済み基盤 | [レシートDB](specs/db/features/receipts.md)／[レシートAPI](specs/api/features/receipts.md)／[レシート画面](ledger-receipt-ui.md) | 共通パターンの参照。振替の実装完了を意味しない |

## Codex向け実装の順番

現在の未対応差分は[振替API実装台帳](specs/api/implementation/transactions.md#振替api振替履歴apiの未対応差分)・[振替DB実装台帳](specs/db/implementation/business.md#振替)・[画面台帳](screen-inventory.md)を参照する。実装・検証の単位は[開発規約](../AGENTS.md)に従い、旧工程番号を現在の作業順とはみなさない。

## 未決定・要整合（実装時に利用者へ確認）

- ホームのペイン・Windowの最小寸法は[振替画面](ledger-transfer-ui.md#配置比率個人ローカル保存2026-11-14確定)に従う。
- 登録済み残高履歴の取得契約は[残高API](specs/api/features/balances.md)、推算は[推算残高API](specs/api/features/balance-estimates.md)、振替保存後のキャッシュ失効・再取得は[振替画面](ledger-transfer-ui.md)、支払メモの更新条件は[支払メモ画面](ledger-payment-memo-ui.md)に従う。全期間表示は登録済み残高履歴を対象とし、合算しない。
- 追加列・型・NULL・制約・索引、金額のInt64化の未承認事項は[振替DB実装台帳](specs/db/implementation/business.md#振替)を参照する。
- 旧データの0円・負額、日時の小数秒、NULL名・メモ、旧支払方法コードから新版UUIDへの変換は[旧版比較・移行方針](ledger-transfer-legacy.md)・[旧DB引継ぎ](ledger-core-transition.md)に従い、実データ調査後に別途承認する。
