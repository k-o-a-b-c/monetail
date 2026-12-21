---
name: monetail-winui-architecture
description: "monetailのWinUI 3画面追加・遷移・オンデマンド生成・MVVM責務分離・MainWindow分離・構造レビュー用。API・DBのみの変更には適用しない。"
---

# monetail WinUIの画面構成と責務分離

本Skillは**画面構成と標準実装を選ぶ際の判断基準**を扱う。仕様承認は`AGENTS.md`、画面・操作は[WinUI仕様](../../../docs/specs/winui/README.md)、現状と分離候補は`docs/architecture/winui.md`、業務契約は対象機能の正本を参照する。具体的なAPI・XAML・LOB・コード品質・実行テストは[`winui-design`](../winui-design/SKILL.md)、[`winui-code-review`](../winui-code-review/SKILL.md)、[`windows-lob-xaml`](../windows-lob-xaml/SKILL.md)等を参照し、本Skillへ詳細を複製しない。

## 責務の境界

| 所有者 | 担当すること |
| --- | --- |
| `MainWindow` | 共通ナビゲーション、家計簿・アカウント切替、画面間の未保存離脱確認、Windowの寿命 |
| 画面の`UserControl`/`Page`（View） | XAML、データバインド、コントロール固有の入力・選択・フォーカス/IME・イベント接続 |
| `Monetail.Windows.Presentation`等のViewModel | 表示用の状態投影、入力可否・検証結果の表示、Command、画面内の非同期表示状態。既存Clientの状態を正本として利用 |
| `Monetail.Windows.Client` | 既存の業務モデル・編集下書き、API通信、認証・権限、保存、競合と復旧の契約 |

境界は**分離先の目標**であり、既存コードがこの構成になっているという意味ではない。既存Clientの下書き・更新版・401復帰などの状態をWinUIへコピーしない。画面固有の生入力・表示状態だけは必要に応じてViewが保持する。

## MVVMの適用基準

- 複雑な一覧・入力フォームは既存の `Monetail.Windows.Presentation`・`CommunityToolkit.Mvvm` を優先する。ViewModelはWinUIコントロール・他画面に依存せず、Clientの業務・編集・認証状態を複製しない。単純な表示やUIイベントのためだけにVMを作らない。
- Viewは前節のUI固有処理を担当し、業務判断・保存処理・一覧の独自再計算を持たない。入力操作まで機械的にCommand化しない。新規VM・Service・DI・変換層は既存実装で代替できない理由を示す。

## WinUI 3の標準実装を選ぶ基準

一般的なWinUIのAPI・XAML・バインディング・テーマ・アクセシビリティ・性能の規約は [winui-design](../winui-design/SKILL.md)・[windows-lob-xaml](../windows-lob-xaml/SKILL.md)・[winui-code-review](../winui-code-review/SKILL.md) を適用する。以下はmonetail固有の選定基準と適用方法。

- 新規・変更するコントロール、API、遷移パターンはWinUI Gallery・Microsoft公式サンプルを確認する。利用可能なら `winapp find-ui` と復元済みアプリ参照への `winapp find-api --project-dir` を使う。ツールを使えない場合はMicrosoft Learn・対象プロジェクト参照で代替する。資料の再利用と再確認は[AGENTS.md](../../../AGENTS.md#調査実装)に従う。
- 管理の左メニューは `NavigationView`、集計種別は `SelectorBar`、一覧・表は原則 `ListView` と `Grid` 項目テンプレート。候補は `AutoSuggestBox`、数値入力は精度・[入力仕様](../../../docs/specs/winui/common/input.md) を優先し `NumberBox` を無条件に採用しない。WPF/UWPのDataGrid・GridSplitter等をWinUI標準とみなさない。記録ホームの境界操作もWinUIで確認した標準相当の実装を選ぶ。
- 表示位置・選択・スクロール・ホイール・フォーカス・キー操作・仮想化の既定動作を実画面で確認し、必要な差分だけ補う。独自位置計算・ホイール処理は原則加えない。外部UIライブラリ・制御基盤・独自テンプレートは標準の代替がない場合に限り、装飾目的の外部ライブラリ・独自描画・P/Invokeは導入しない。

## 画面間で統一する実装パターン

- スタイル・レイアウトは標準Fluent・既存リソース・[共通レイアウト](../../../docs/specs/winui/common/layout.md) に従う。同じ意味・見た目を複数画面で使う場合だけ共通Style/ResourceDictionaryに抽出し、全体リソースはApp.xaml、画面固有値は画面内に置く。独自デザインシステムは作らない。RequestedThemeによる表示変更と設定保存を分け、表示変更で業務・通信・認証・保存契約を変えない。
- [入力仕様](../../../docs/specs/winui/common/input.md)・既存入力部品を再利用する。ラベル、初期フォーカス、操作配置、フィールド近傍のエラー、入力解析・保存可否は共通仕様とClient/Presentationの状態に揃える。IME・Enter・入力確定・検証時点・未保存確認は維持する。
- 読込中・空・失敗・再試行・保存結果・確認は [エラー](../../../docs/specs/winui/common/errors.md)・[一覧](../../../docs/specs/winui/common/lists.md)・機能仕様に従う。ProgressRing・InfoBar・入力欄近傍の文言・ContentDialogを用途に応じて使う。通信失敗で入力を消さず、保存成功・失敗・結果不明・競合・401を区別し、通知や表示条件を無断追加しない。
- 非同期処理の所有者をWindow/Shell・画面・Client/Presentationのいずれかに定める。離脱・検索条件変更で不要な読取を取消し、取消不能な旧応答も対象・要求世代を照合して適用しない。離脱後のView更新を禁止し、イベント・参照を解放する。保存等の二重実行は既存Command/状態で防ぐ。
- 保存・削除は離脱だけで未実行・失敗とみなさない。結果不明・再送・requestId・競合・401復帰・未保存保護は個別契約を優先する。全画面busy管理・汎用非同期Service・フラグ/イベント層を先回りで増やさない。

## 開発・CIと製品配布

- 既存の通常開発・[WinUI CI](../../../.github/workflows/winui.yml)は [WinUI.props](../../../src/Monetail.WinUI/WinUI.props) の非パッケージ構成（`WindowsPackageType=None`）を使い、既存プロジェクトのビルドとEXEによるスモークを行う。起動の切り分けでパッケージ種別を変更しない。上流Skillのpackaged既定・登録・アクティベーションは、packaged構成を扱う場合の手順であり、既存の開発構成を無断で切り替える理由にしない。
- 製品配布のMSIX Bundle・署名・App Installerは[確定仕様（DEC-526）](../../../docs/architecture/winui.md#製品配布更新削除dec-526)の別工程。通常のCI成功をインストール・更新・署名の検証とみなさない。未対応差分は[画面台帳](../../../docs/specs/winui/screen-inventory.md#配布更新アンインストール)に従う。
- 上流`winui-ui-testing` の修正・再実行2回までの指示は、その対話的なUI自動操作手順の制限。リポジトリCIの原因調査と承認範囲内の修正・再検証をそこで打ち切るルールではない。同じ失敗を根拠なく再実行せず、原因・修正または一過性と判断した根拠を残す。

## イベント・画面状態・性能のレビュー基準

- 非同期メソッドは原則 `async Task`、`async void` はイベント等の不可避な境界だけ。DispatcherQueueの非同期ラムダ・fire-and-forgetも例外、取消、寿命を扱い、UIスレッドで同期待機しない。
- ContentDialogは操作時に生成し、XamlRoot・開閉と保存の再入防止・GetDeferral()/Complete()・閉じる許否・参照解放・必要なフォーカス復帰を確認する。401・保存失敗で入力を失わない。
- 再訪時の検索・選択・スクロール・フォーカスは機能仕様ごとに保持する所有者と復元時点を決め、無条件には復元しない。画面の一時保持は次節の例外に限る。
- 狭幅はGridの可変サイズ・標準スクロール・VisualStateManager/AdaptiveTriggerを優先する。SizeChangedによる手動計算は必要時のみ。共通フィルター1行固定等の契約を維持する。
- 仮想化を維持し、頻繁なUpdateLayout()・VisualTree探索・再描画・UIスレッド上の重い処理を避ける。不可避な処理は対象イベント・画面に限定し、負荷と挙動を検証する。

## 画面構成・生成・寿命の原則

- 同一Windowの主領域は原則Frame/PageとFrame.Navigate。共通上部はShell、管理・設定の左メニューはNavigationView、画面内再利用部品はUserControl。例外の必要性と対象を明示する。
- 未訪問の画面やダイアログは起動時・MainWindow.InitializeComponentで先行生成せず、初回遷移・操作時に生成する。全画面のVisibility切替は行わない（画面内部の部分表示は可）。
- Page.NavigationCacheModeは原則Disabled。通常離脱時はWindowのフィールド・独自キャッシュ・イベント購読等で常駐させず、再訪時に新規生成する。復元が必要な値は契約に沿った所有者で保持する。
- レシート401復帰等、元のView/VM/実入力コントロール保持が必要な確定契約では復帰・破棄まで一時保持する。理由・終了条件・解放方法をPRで明示し、通常のキャッシュに広げない。
- 共通遷移・未保存確認・認証・家計簿切替の許否はShell/Windowが調停する。取消時は元画面・入力・メニュー選択を保持し、許可前に遷移・破棄しない。Windowは子画面のx:Nameを直接参照しない。独自ルーター・レジストリ・イベント中継を先回りで作らない。

## 実装・レビュー手順

1. 変更対象と影響範囲のPage/View・MainWindow・Client/VM・関連スモークから責務、遷移、状態、参照、購読を確認する。無関係な画面の全件調査は不要。
2. Viewの公開面は必要な表示データと操作通知に限定する。Window/Client全体を渡さず、ViewからWindow/他画面の内部コントロールを参照しない。partialの移動だけを責務分離とみなさない。
3. 構造変更は1 PRで1画面境界を基本とし、共通Shell/Frameの導入は独立工程にする。無関係な仕様変更は混ぜない。
4. 本Skillの各基準を変更差分と影響範囲で照合する。画面生成・解放、未保存取消、401一時保持、旧応答、イベント解放、非同期例外、ダイアログ再入、復元、負荷、入力・通知・標準動作を必要に応じて検証する。
5. MVVMの責務・直接依存・フィールド/フラグ/イベント/抽象化・状態重複・コード総量を比較し、行数だけで判断しない。既存の自動構造検査とレビュー・スモークの保証範囲を区別する。CIが未検出の項目や未実施の検証を合格扱いしない。
6. コードレビューでは [winui-code-review](../winui-code-review/SKILL.md) の全観点から該当箇所を確認する。全体監査の依頼や共通基盤への影響がある場合は範囲を広げる。アクセシビリティ、セキュリティ、データ保全を省略しない。検証は [tests/README.md](../../../tests/README.md) に従う。

### 画面契約の確認

- 旧版に対応画面がある場合は、着手時にDesigner・イベントと新版正本・現行実装を照合し、確認済みの比較を再利用する。入力コントロール・行数、初期値・未選択、Enter／Tab／IME、選択・解除、削除・保存後の状態を優先する。差分を「新版の確定変更・旧版継承・未決定」に分け、変更の承認根拠と不明な旧版挙動を記録する。
- PRでは比較記録を使い、影響したXAML属性（`AcceptsReturn`・`TextWrapping`等）、イベント、テスト期待値を照合する。必要な回帰をテストへ反映し、未確認事項を記載する。
- Tab、矢印、Space、Enter、IME、フォーカス順を[共通の入力仕様](../../../docs/specs/winui/common/input.md)と照合する。
- [高DPIの受入基準](../../../docs/specs/winui/common/layout.md#高dpiリサイズ)を参照する。他の倍率やモニター間移動の検証は、設定値・96DPIの撮影と区別する。

### 画面検証

変更に応じてビルド・起動・操作・リサイズ・フォーカス・選択・無効状態を検証する。撮影と結果の記録は[テスト・CI](../../../tests/README.md#winuiスモークの選択実行計測)に従う。

現行の画面・状態の所有者は[WinUI構成](../../../docs/architecture/winui.md#shellpageviewmodelの責務)を参照する。

Microsoftの[Windows設計ガイドライン](https://learn.microsoft.com/ja-jp/windows/apps/design/guidelines-overview)、[WinUI 3](https://learn.microsoft.com/windows/apps/winui/winui3/)、[NavigationView](https://learn.microsoft.com/windows/apps/design/controls/navigationview)を参照する。
