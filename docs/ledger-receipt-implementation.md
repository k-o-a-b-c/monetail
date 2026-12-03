# レシート機能：Codex実装の入口

本書は**実装範囲と文書の読み分け**を示す作業ガイドであり、既存の業務契約を再定義しない。仕様が「確定」「提案」「未決定」のどれかを見極め、未承認部分を推測で固定しない（[AGENTS.md](../AGENTS.md)）。

## 参照先（必要な工程だけ読む）

| 実装対象 | 主な正本 | 追加で確認 |
| --- | --- | --- |
| DB4表・SQLiteモデル | [レシートDB](specs/db/features/receipts.md) | [既存の初期化方式](42-api-foundation.md#db初期化登録復旧コマンド)、[科目DB](specs/db/features/categories.md)、[支払方法DB](specs/db/features/payment-methods.md) |
| 計算・保存/読取API | [レシートAPI](specs/api/features/receipts.md) | [計算契約](specs/business/features/receipts.md#5-計算集計)、[再送契約](specs/api/common/retries.md) |
| 一覧GET・カーソル | [レシートAPI](specs/api/features/receipts.md) | [画面の一覧操作](ledger-receipt-ui.md) |
| 候補GET・店名補完 | [履歴API](specs/api/features/receipt-history.md) | [レシートAPI](specs/api/features/receipts.md) |
| Windows Client・WinUI | [レシート画面](ledger-receipt-ui.md) | [共通UI](../UI_DESIGN.md)、[入力コントロール](59-input-controls-design.md)、[履歴候補](ledger-receipt-suggestions.md) |

**重要：DB初期化・Migrationの運用境界は[API起動・DB初期化](42-api-foundation.md#db初期化登録復旧コマンド)に従う。**

## 実装PRの推奨分割

現在の未対応差分・検証条件は[レシート・履歴候補のAPI実装台帳](specs/api/implementation/transactions.md)・[業務DB実装台帳](specs/db/implementation/business.md#レシート)・[画面台帳](screen-inventory.md)を参照する。実装済み工程の分割・結果はGit履歴と[テスト台帳](../tests/README.md)を参照する。旧工程番号は現在の作業順を指示しない。

確定契約を維持し、DB・計算・API・Client・画面の変更を検証可能な単位に分ける。CI成功と実Windows画面・実運用DBでの検証は区別する。

## レシート401認証復帰の実装境界

復帰条件・未保存入力・要求保持・結果不明・競合の確定契約は[レシート画面](ledger-receipt-ui.md#401再認証と元の画面復元dec-268)、入力Pageの保持・通常離脱時の解放は[WinUI構成](architecture-winui.md#pr3入力pageへの移管)に従う。保存操作起因の401、保留中の書込要求、結果不明と409の画面接続・検証状況は画面台帳とテスト台帳を参照する。

## 工程6-D4の実装前整理（調査済み事実と分割案）

<a id="現状確認工程6-d4-cまで"></a>
<a id="推奨する小prの境界d4-0d4-ad4-clid4-bd4-c実装済み"></a>
<a id="d4着手前の実装境界確認済み後続"></a>

税率履歴の読取・正式計算・画面接続の確定契約は[共通税区分・税率履歴API](specs/api/features/tax-rates.md)、[税率履歴DB](specs/db/features/tax-rates.md)、[計算契約](specs/business/features/receipts.md#5-計算集計)、[レシートUI](ledger-receipt-ui.md)を参照する。現在の未対応差分は[マスタAPI実装台帳](specs/api/implementation/masters.md)と画面台帳で管理する。

### 税率履歴：全件GETと全履歴同期CLI（仕様確定）

#### 1. 全件GETの応答JSON（D4-A実装済み）

[共通税区分・税率履歴API](specs/api/features/tax-rates.md)を参照する。

#### 2. 管理CLI：将来の改定まで扱う全履歴同期（D4-CLI実装済み）

[税率履歴同期CLI](ledger-core-schema.md#税率履歴の全履歴同期clid4-cli実装済み)・[DB初期化・管理コマンド](42-api-foundation.md#db初期化登録復旧コマンド)を参照する。回帰条件はdry-runの非変更、削除ガード、同値再適用時のID・revision保持、全件ロールバック。登録用JSONは[`config/tax-history.json`](../config/tax-history.json)であり、自動投入しない。

#### 3. Clientキャッシュ・受入条件（仕様確定）

[Clientキャッシュ契約](ledger-receipt-ui.md#全家計簿共通の税率履歴キャッシュ方針確定d4-aで実装)・[税率候補と正式計算](ledger-receipt-ui.md#税率候補正式計算の画面接続工程6-d4-c実装済み)を参照する。回帰条件は履歴0件のExempt初期非課税、履歴NULL・行欠落・課税0%の区別、期間端点・間隙・同率異区分、保存済み税率と下書き保持。履歴NULLの起源は明細の実税率に保存しない。

## DB実装の判断境界

[レシートDB正本](specs/db/features/receipts.md)・[DB実装台帳](specs/db/implementation/business.md#レシート)に従う。未承認の列・型・制約を追加しない。追加索引の候補・必要性は実装台帳で管理し、実行計画・代表データで検証する。

## PR工程別・実装前確認と受入検証

API・DBの受入条件は上記の実装台帳、旧データの引継ぎは[旧DB引継ぎ](ledger-core-transition.md)・[移行前監査](legacy-new-data-calculation-audit.md)を参照する。補足の回帰条件：

- 金額計算・人物按分は[計算契約](specs/business/features/receipts.md#5-計算集計)に従い、0～3人、正負、税率混在、税込／税抜、端数方式の固定例で検証する。
- 候補の矢印・Tab・Esc・Enter、プレビューと業務値確定の分離、自由入力復元、次欄移動、IME・二重イベントは[履歴候補画面](ledger-receipt-suggestions.md)と[入力仕様](59-input-controls-design.md)に従い実画面で検証する。ComboBoxとAutoSuggestBoxのEnterの挙動を混同しない。[MicrosoftのAutoSuggestBox仕様](https://learn.microsoft.com/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.controls.autosuggestbox)を参照。
- 履歴候補の検索計画・索引・負荷、キャンセル・古い応答の破棄を確認する。通信サイズ制限は[共通HTTP](specs/api/common/http.md#clientの通信制限)を参照する。

**現行の対象外（将来の別判断）**：必須の店舗マスタ、明細の税区分コード・別の課税対象フラグ、グループ専用表示順、明細の周期列、旧ポイント明細（`t_receipt_points`）、週/月/年から次回入力候補を計算する月末・曜日・営業日ルール。周期の現行確定契約は[レシートの業務仕様](specs/business/features/receipts.md#4-業務ルール)を参照。これらの機能を先取りしてDBに追加しない。

## 未決定・後続検証（独断で確定しない）

- 物理設計で未承認の列・制約の採用可否は、上記**DB実装の判断境界**に従う。性能索引はユーザー向け仕様と区別し、必要性を計測してPRで説明する。
- API・計算・旧データ移行に関する未決定事項は[API実装台帳](specs/api/README.md)および上記の工程別参照先に従う。画面上の標準コントロール差異やIME／フォーカスは実機で検証する。
- 旧Windows版DBの実データ移行（`total=NULL`等）。**新API DBの現行モデル初期化**と**旧Windows版からの業務データ移行**は別工程。
- Migrationの設計時実行環境の実装差分は[共通の実装台帳](specs/db/implementation/auth.md#migrationの設計時実行環境認証業務共通)を参照する。
