# 文書の入口と更新先

**機能を変えるときは、対応する正本だけを更新する。** README・ロードマップ・決定履歴へ同じ仕様を転記しない。API実装状況・未対応差分はAPI実装・移行台帳、WinUIの実装状況は画面台帳で管理し、他文書への重複転記を避ける。リンク先が正しければ整合性は保てる。

| 内容 | 正本・更新先 |
| --- | --- |
| monetailの目的・主要概念・機能の全体像 | [製品概要](product-overview.md) |
| 新版の業務規則・計算・権限（段階的に移行） | [業務仕様の入口](specs/business/README.md) |
| 次の優先順位・残る作業 | [07 ロードマップ](07-roadmap.md) |
| 認証・全体アカウント管理APIの6正本 | [認証API](specs/api/README.md#auth-api) |
| 新APIのDB共通・機能別仕様・実装台帳 | [DB仕様の入口](specs/db/README.md) |
| 認証の物理保存・アカウント作成の再送記録 | [認証DB](specs/db/README.md#認証db) |
| Windows Clientの認証・DPAPI・保存・復元・排他 | [Windows認証](auth-windows-oauth.md) |
| Webの登録・ログイン・パスキー・全体アカウント管理 | [登録と管理の画面](ledger-onboarding.md) |
| APIの機能別実装状況・未対応差分・契約参照先 | [API実装・移行台帳](specs/api/README.md) |
| 家計簿DBの構成 | [家計簿DB](specs/db/features/ledgers.md) |
| 業務モデルの設計方針 | [DB仕様の設計方針](specs/db/README.md#業務モデルの設計方針) |
| 共通税区分・税率履歴の業務規則・全件取得契約 | [業務仕様](specs/business/features/tax-rates.md)・[API仕様](specs/api/features/tax-rates.md) |
| 共通税率履歴のDB・同期CLI・Clientメモリキャッシュ | [税率履歴DB](specs/db/features/tax-rates.md)・[同期CLI](ledger-core-schema.md#税率履歴の全履歴同期clid4-cli実装済み)・[Clientキャッシュ](ledger-receipt-ui.md#全家計簿共通の税率履歴キャッシュ方針確定d4-aで実装) |
| レシート4表の列・複合FK・CHECK・索引 | [レシートDB](specs/db/features/receipts.md) |
| レシートの業務規則・計算・API契約 | [業務仕様](specs/business/features/receipts.md)・[API](specs/api/features/receipts.md) |
| レシート専用入力・一覧・保存不可時のWinUI | [レシート画面](ledger-receipt-ui.md) |
| 振替の物理DB・入力値・CHECK・更新版・原子性 | [振替DB](specs/db/features/transfers.md) |
| 振替の業務規則・API契約 | [業務仕様](specs/business/features/transfers.md)・[API](specs/api/features/transfers.md) |
| 振替名候補・支払方法自動補完 | [業務仕様](specs/business/features/transfers.md#履歴候補自動補完)・[振替履歴API](specs/api/features/transfer-history.md) |
| 支払方法の評価額属性・残高保存条件 | [支払方法API](specs/api/features/payment-methods.md)・[残高API](specs/api/features/balances.md)・[残高DB](specs/db/features/balances.md) |
| 残高の業務規則・一覧・日付指定取得・一括書込 | [業務仕様](specs/business/features/balances.md)・[残高API](specs/api/features/balances.md) |
| 推算残高の計算・一括取得 | [計算仕様](specs/business/features/balances.md#5-計算集計)・[推算残高API](specs/api/features/balance-estimates.md) |
| 残高の物理DB・更新版・原子性 | [残高DB](specs/db/features/balances.md) |
| 残高一覧・専用入力・推算表示・復旧 | [残高画面](ledger-balance-ui.md) |
| 支払メモの業務規則・全件取得・一括書込 | [業務仕様](specs/business/features/payment-memos.md)・[支払メモAPI](specs/api/features/payment-memos.md) |
| 支払メモの物理DB・再送 | [支払メモDB](specs/db/features/payment-memos.md) |
| 支払メモ右パネル・編集・推算連携 | [支払メモ画面](ledger-payment-memo-ui.md) |
| 振替入力とホーム3一覧・画面動作・状態復旧 | [振替WinUI 3画面](ledger-transfer-ui.md) |
| 旧振替との機能差分・旧DB移行方針 | [振替旧版比較・移行](ledger-transfer-legacy.md) |
| レシート履歴候補検索・基本情報自動補完と候補UI | [業務仕様](specs/business/features/receipts.md#履歴候補自動補完)・[履歴API](specs/api/features/receipt-history.md)・[候補画面](ledger-receipt-suggestions.md) |
| レシート実装時の参照先・補足回帰条件 | [レシート実装の入口](ledger-receipt-implementation.md) |
| 家計簿の作成・参照・開く・名前変更・並び順・削除 | [業務仕様](specs/business/features/ledgers.md)・[API](specs/api/features/ledgers.md) |
| 業務APIの共通契約（HTTP・入力検証・エラー・カーソル・排他・再送） | [API仕様の入口](specs/api/README.md#2-配置と共通契約) |
| 旧Windows版DBの一度きりの引継ぎ | [旧DB引継ぎ](ledger-core-transition.md) |
| 科目5操作のHTTP・JSON・業務契約 | [科目API](specs/api/features/categories.md) |
| 支払方法5操作のHTTP・JSON・業務契約 | [支払方法API](specs/api/features/payment-methods.md) |
| 科目のDB・管理画面 | [科目DB](specs/db/features/categories.md)・[科目管理画面](specs/winui/features/category/README.md) |
| 支払方法のDB・管理画面 | [支払方法DB](specs/db/features/payment-methods.md)・[支払方法管理画面](specs/winui/features/payment-method/README.md)・[画面台帳](screen-inventory.md) |
| 人物仕様・人物画面 | [人物管理](ledger-persons.md) |
| 参加者・人物対応 | [参加者管理](ledger-participants.md) |
| 人物5操作のHTTP・JSON・業務契約 | [人物API](specs/api/features/persons.md) |
| 参加者の業務規則・3操作のAPI契約 | [業務仕様](specs/business/features/members.md)・[API](specs/api/features/members.md) |
| 人物・参加者のテーブルと更新版 | [人物DB](specs/db/features/persons.md)・[参加者DB](specs/db/features/members.md) |
| 共通再送の外部契約・物理保存 | [共通再送](specs/api/common/retries.md)・[再送DB](specs/db/features/operations.md) |
| 管理画面の共通エラー処理・操作者情報の更新 | [共通画面処理](specs/winui/common/management-errors.md) |
| 登録・ログイン・家計簿ホーム | [新規利用](ledger-onboarding.md) |
| 家計簿への招待・参加受諾の業務規則・API契約 | [業務仕様](specs/business/features/invitations.md)・[API](specs/api/features/invitations.md) |
| 家計簿招待の保存構成 | [招待DB](specs/db/features/invitations.md) |
| 家計簿への招待・参加のWinUI・Web画面 | [招待画面](ledger-invitations.md) |
| Windows版の接続・画面遷移 | [Windows接続](ledger-windows.md) |
| API起動・設定・DB初期化・復旧の操作 | [42 起動・運用](42-api-foundation.md) |
| 通信・認証・永続化・更新に関する配備共通要件 | [API配備・運用](deployment.md) |
| Git不要のGHCR配布とDockerサーバーの具体的な接続手順 | [Docker配備例](deployment-examples/docker-tailscale.md) |
| 構成の入口・旧見出しリンク | [04 構成](04-architecture.md) |
| 旧VB.NET・Windows Forms・SQLite・旧版の処理 | [旧Windows版](architecture-legacy.md) |
| 旧Windows版と新版の操作・機能差異と未決定事項 | [旧版／新版の比較](legacy-new-comparison.md) |
| 旧版／新版の計算・DB・移行時の値域と非互換点の監査 | [計算・DB・移行境界の照合](legacy-new-data-calculation-audit.md) |
| 旧WinFormsと現WinUI／Clientの実装差・テスト・未接続機能 | [旧版／新WinUIの実コード監査](legacy-new-winui-implementation-audit.md) |
| 旧版全機能と新版の最終対応58項目・実装状況・未決定・検証条件 | [新旧機能横断・最終比較台帳](legacy-new-final-parity-matrix.md) |
| 新Windows版の構成・WinUI 3・Client | [新Windows版](architecture-winui.md) |
| APIの責務・依存・承認済み目標構成 | [API構成](architecture-api.md) |
| リポジトリ配置・CI・関連資料 | [配置とCI](architecture-repository.md) |
| 新WinUI 3の機能別仕様の分割・正本移行状況 | [機能別仕様の移行台帳](specs/winui/README.md) |
| 新Windows版の画面一覧・遷移・実装状況・ナビゲーション見直し論点 | [画面台帳](screen-inventory.md) |
| 新Windows版の共通UI・配置・フォント・高DPI基準 | [UI_DESIGN.md](../UI_DESIGN.md) |
| 新Windows版のキー操作・日付と時刻の入力形式・補完 | [59 入力コントロール設計](59-input-controls-design.md) |
| 検証件数・実行方法・採用する結果 | [tests/README](../tests/README.md) |

仕様を変更したら該当の正本、テスト構成や採用結果が変わったらtests/READMEを更新する。優先順位が変わらなければ07を更新しない。重要な新しい仕様判断だけ[13 決定履歴](13-glossary-decisions.md)へ追記し、過去の状態を遡って直さない。新しい改修ごとに番号付き文書を増やさない。

## Windows版を調べる場合

- 操作: [09 ガイド](09-user-guide.md)／[01 機能](01-features.md)
- DB: [02 定義](02-database.md)／[10 データフロー](10-data-flow.md)／[11 検査・バックアップ](11-db-audit.md)
- 計算: [12 計算契約](12-calculation-contract.md)／[03 計算の説明](03-calculations.md)
- 要望・課題: [08 Windows要件](08-requested-enhancements.md)／[05 課題](05-issues.md)
- 個別仕様: 税端数[15](15-shop-tax-rounding-design.md)、入力[23](23-detail-input-validation.md)・[24](24-integer-money-expressions.md)、設定[19](19-database-startup-settings.md)、保存競合[18](18-stale-edit-protection.md)、保存時合計[39](39-receipt-saved-total-comparison.md)、Decimal[40](40-decimal-tax-calculation.md)・[41](41-decimal-discount-calculation.md)。その他は検索で必要な箇所だけ読む。

Windowsの個別仕様も、該当の契約・詳細だけを更新し、概要文書全てへの転記は不要。

## 必要なときだけ読む履歴

[決定履歴13](13-glossary-decisions.md)／[当初の判断14](14-decisions-2026-10-16.md)／[文書照合16](16-documentation-audit.md)／[実装・設計履歴](history.md)／[検証履歴](../tests/history.md)。**DEC番号は必要な行だけ検索し、決定履歴の全文を通常の実装時に読まない。** 当時の実装状態・件数・未決定を現在の契約と混同せず、現行仕様は上の正本を参照する。

旧33・44〜57は互換リンクを残す案内文に置き換えた。元の実装記録や設計は履歴へ保持し、今後の通常の改修では更新しない。
