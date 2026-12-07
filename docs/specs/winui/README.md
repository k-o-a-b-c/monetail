# WinUIの画面仕様

Windows 11／WinUI 3版の表示と利用者操作を定める。旧Windows版との比較は[新旧比較](../../migration/feature-comparison.md)、ブラウザーの操作は[Web仕様](../web/onboarding.md)を参照する。

## 記載範囲と記述形式

| 記載する内容 | 正本 |
| --- | --- |
| 表示、初期状態、フォーカス、操作と遷移、入力の確定、エラーと復帰 | このページが案内する共通・機能別の画面仕様 |
| 業務規則、計算、権限 | [業務仕様](../business/README.md) |
| HTTP、JSON、認証方式、競合・再送の外部契約 | [API仕様](../api/README.md) |
| 物理スキーマ、制約、保存形式 | [DB仕様](../db/README.md) |
| WinUI・Presentation・Clientの責務、画面の寿命、Windowsの認証情報管理 | [WinUI構成](../../architecture/winui.md)・[Windows認証の構成](../../architecture/windows-authentication.md) |
| 標準コントロールの選定、実装とレビュー、検証手順 | [AGENTS.md](../../../AGENTS.md)・[開発Skill](../../../.agents/skills/README.md)・[テスト台帳](../../../tests/README.md) |
| 画面ID、実装状況、未決定事項 | [画面台帳](screen-inventory.md) |

- 機能別仕様の基本章立ては「対象・関連仕様」「画面構成」「初期状態」「操作」「画面遷移」「エラー・復旧」の順とする。複数画面を扱う機能は画面・操作フロー単位の章立てを使い、各章に必要な項目を記載してよい。操作の条件と結果、エラー時の表示・保持・復帰は観測できる形で書く。
- 共通の契約は共通仕様へ置き、機能別には固有の条件と適用する共通仕様への直接リンクを書く。別の正本にある規則はリンクする。実装クラスや状態の持ち方はアーキテクチャで扱う。
- 独立した画面や操作が大きくなった場合に限り、機能仕様を分割する。長い項目表や条件分岐には表を使う。
- 確定した画面契約を記載し、判断識別子（DEC番号）を維持する。判断時点の記録は[決定記録](../../history/decisions.md)、未決定事項は[画面台帳](screen-inventory.md#未決定事項)を更新する。

## 共通仕様

| 正本 | 内容 |
| --- | --- |
| [レイアウト](common/layout.md) | 配置、文字、テーマ、高DPI、アクセシビリティ |
| [ナビゲーション](common/navigation.md) | 共通ヘッダー、管理メニュー、家計簿切替と未保存保護、戻る操作 |
| [入力](common/input.md) | ラベル、入力候補、日付・時刻、貼り付け、IME・キー操作 |
| [一覧](common/lists.md) | マスタ一覧・管理操作・並び順変更、記録3一覧の読み込みと再試行 |
| [エラー](common/errors.md) | 入力エラー、更新競合、保存結果不明、管理画面の認証復帰、全画面の権限確認・復旧、対象不在 |

## 機能別仕様

| 正本 | 対応画面（[画面台帳](screen-inventory.md)） |
| --- | --- |
| [起動・接続・認証復帰](features/connection.md) | A01〜A05、M14〜M15 |
| [家計簿一覧・管理・切替](features/ledger-onboarding.md) | A06〜A09 |
| [記録ホームと共通フィルター](features/record-home.md)・[データ点検への入口](features/record-home.md#データ点検への入口dec-524) | R01、R10（入口・遷移のみ確定） |
| [レシート一覧・編集](features/receipts.md)・[履歴候補・自動補完](features/receipt-history.md) | R02〜R03 |
| [振替一覧・編集](features/transfers.md) | R04〜R05 |
| [残高一覧・編集](features/balances.md) | R06〜R07 |
| [集計・分析と内訳](features/analytics.md) | R08〜R09 |
| [支払メモ](features/payment-memos.md) | 記録ホーム・専用入力画面の共通右側パネル |
| [人物管理](features/persons.md) | M01〜M03 |
| [科目管理](features/categories.md) | M04〜M06 |
| [支払方法管理](features/payment-methods.md) | M07〜M09 |
| [参加者管理](features/members.md) | M10〜M11 |
| [招待管理](features/invitations.md) | M12〜M13 |
