# 新Windows版 WinUI 3・Clientの構成

[全体構成](../INDEX.md#新版のアーキテクチャ)・[画面仕様](../specs/winui/README.md)・[テスト台帳](../../tests/README.md)

## 新版Windows版の構成

新版はWindows 11のみを対象に、C#・.NET 11 STS・WinUI 3（Windows App SDK 2.7.0）を使う。`Monetail.WinUI`はWindows向け。WinUIに依存しない`Monetail.Windows.Presentation`・`Monetail.Windows.Client`・`Monetail.Windows.Authentication`は.NET 11。旧VB.NET／.NET Framework 4.8のアプリとは独立し、旧版の実行ファイル・プロジェクトを参照しない。

開発・CIでは.NET 11 SDKを使用する。製品配布の仕様は以下、現行実装・検証との差分は[画面台帳](../specs/winui/screen-inventory.md#配布更新アンインストール)で管理する。

### 製品配布・更新・削除（DEC-526）

- 製品のサポート対象はWindows 11 26H2以上とする。MSIXの最低ビルドは `10.0.26300.0` とする。26H1（ビルド28000）のようにビルド順とリリース名の順が異なる場合があるため、最低ビルドを満たすことだけでサポート対象とはみなさない（[Windowsリリース情報](https://learn.microsoft.com/windows/release-health/windows11-release-information)）。
- Microsoft Storeを介さず、x64・Arm64をまとめた自己署名済みMSIX Bundleを配布する。.NETとWindows App SDKの両方を自己完結配置（`SelfContained=true`・`WindowsAppSDKSelfContained=true`）とし、ランタイムの更新もアプリの更新に含める。
- パッケージ識別子は `Identity.Name=Monetail`、`Identity.Publisher=CN=Monetail`、`Application.Id=App` とし、アプリと発行者の表示名は `Monetail`。更新時も識別子を維持する。
- GitHubのリリースタグ `vMAJOR.MINOR.PATCH` を版の正本とし、Actionsで `MAJOR.MINOR.PATCH.0` をMSIX Bundle・構成パッケージ・App Installerの対応する版に反映する。初回配布は `v1.0.0` → `1.0.0.0` とする。Majorは1以上とし、各要素はMSIXおよび[App Installerの版の制約](https://learn.microsoft.com/uwp/schemas/appinstallerschema/element-s4-appinstaller)に従う。更新版は増加させ、同一識別子・同一版で異なる内容を配布しない。
- GitHub Actionsでビルド・署名する。通常CIと署名処理を分離し、保護されたmainから手動で実行するリリース用の署名専用EnvironmentにPFXとパスワードをSecretsとして保管する。Environmentの利用ブランチをmainに制限し、PRの処理には署名Secretsを渡さない。外部ActionsはコミットSHAで固定し、秘密鍵をリポジトリ・ログ・成果物・キャッシュへ残さない。利用者には公開証明書（CER）のみを渡し、各PCで信頼設定を行う。自己署名証明書はコード署名用、有効期間5年とし、SubjectはPublisherと一致させる。配布物の署名にタイムスタンプを付与する。GitHub Releasesへの公開前に、署名・署名者・タイムスタンプの検証を成功させる。初回インストール前に、各PCで正当性を確認したCERをローカルコンピューターの「信頼されたユーザー」（Trusted People）に登録する。期限前に同一Subjectの証明書を手動発行し、署名Secretsと公開証明書を更新、各PCで新証明書を信頼する。秘密鍵の流出時は配布を停止し、旧証明書の信頼解除と再発行・再設定を行う。
- 署名済みMSIX Bundleは公開リポジトリのGitHub Releasesに公開し、そこから取得して配布サーバーに手動で配置する。公開されたBundleは誰でも取得できるが、家計簿へのアクセスには既存の認証・認可を必要とする。現運用ではNASのHTTPS配布領域を利用する。GitHubにNASの接続情報を登録せず、アプリは特定のサーバー製品やVPNに依存しない。公開先ドメイン・サーバー上の保存先は環境ごとに定める。`Monetail.appinstaller` のHTTPS URLを固定し、版付き `Monetail_<Version>.msixbundle` と `Monetail.cer` を静的配信する。配布環境側でApp Installerファイルの `Uri` に固定のHTTPS URLを、`MainBundle` の `Uri` に版付きBundleのHTTPS URLを設定し、`Name`・`Publisher`・`Version` を実際のBundleの識別子・版と一致させる。新Bundleを配置・確認してから、同じURLのApp Installerファイルを更新する。Webサーバーは標準のMIMEタイプ（`.appinstaller`: `application/appinstaller`、`.msixbundle`: `application/msixbundle`）とHTTPの範囲要求に対応させ、GET・HEAD応答で正しい `Content-Length` を返す（[App Installerの配信時の注意](https://learn.microsoft.com/windows/msix/app-installer/troubleshoot-appinstaller-issues)）。
- 初回は配布先のHTTPS URLから `.appinstaller` をダウンロードし、開いてWindows標準のApp Installerでインストールする。既定で無効な `ms-appinstaller:` URI方式を必要としない（[App Installerファイル](https://learn.microsoft.com/windows/msix/app-installer/app-installer-file-overview)）。更新はApp Installerの `OnLaunch` を使用し、`HoursBetweenUpdateChecks=0`、`ShowPrompt=false`、`UpdateBlocksActivation=false` とする。`AutomaticBackgroundTask` は設けない。`ForceUpdateFromAnyVersion` も設定せず、標準の更新動作に従いダウングレードを許可しない。配布先へ接続できない場合や更新未適用でも更新機能による起動制限を行わない。独自アップデーターは設けない。
- 更新時はローカル設定・認証情報・レイアウトを保持する。アンインストールはWindows標準の操作とし、パッケージ専用データ領域内のアプリ独自のファイル・設定を削除する。残すかどうかの選択画面やアプリ内の専用データ削除操作は設けない。サーバー上のアカウント・家計簿データは削除しない。手動登録した証明書、ダウンロード済み配布ファイル、OSのログ等は標準アンインストールの削除対象外。

公式資料：[パッケージ識別子・版](https://learn.microsoft.com/windows/apps/desktop/modernize/package-identity-overview)・[Web配布](https://learn.microsoft.com/windows/msix/app-installer/installing-windows10-apps-web)・[MSIX署名](https://learn.microsoft.com/windows/msix/package/sign-msix-package-guide)・[自己完結配置](https://learn.microsoft.com/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)・[App Installer更新設定](https://learn.microsoft.com/windows/msix/app-installer/update-settings)・[MSIXデスクトップアプリのデータ分離](https://learn.microsoft.com/windows/msix/desktop/desktop-to-uwp-behind-the-scenes)・[GitHub Environment](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/manage-environments)。

### Windowsクライアントのローカル保存先

製品版ではWindowsユーザーごとのMSIXパッケージ専用データ領域（`ApplicationData.Current.LocalFolder`）にアプリ独自の永続ファイルを保存し、パッケージ外へ独自の残存ファイルを作らない。認証情報のDPAPI保護・原子的な保存・排他等の契約は[Windows Clientの認証](windows-authentication.md#復元失効と排他)を維持する。製品版の初回インストールでは開発版の設定・認証情報・レイアウトを移行せず、新規インストールとして扱う。移行専用処理や開発版ファイルの自動削除は設けない。

現行のビルド・起動・スモークと画像取得条件は[テスト台帳](../../tests/README.md)に従う。

業務の読み書きはAPIへ委譲し、画面からSQLiteへ接続しない。必要なデータと処理を一操作でまとめ、認証・認可を維持したうえで不要な通信を避ける。新しい名前・型はC#の命名慣習と責務で決める。旧版のフォームとコントロールは操作・配置・計算の[比較資料](../migration/feature-comparison.md)として使う。

## Shell・Page・ViewModelの責務

以下は責務の境界と現行の実装構成を記述する。クラス・処理名を記した現行構成と確定済みの目標構成を区別し、未対応項目は[画面台帳](../specs/winui/screen-inventory.md)を正本とする。現行の実装構造を後続実装へ強制しない。

| 所有者 | 責務 |
| --- | --- |
| `MainWindow` | 共通ヘッダーと画面遷移の許可、Window寿命、家計簿・本人・接続先、横断の未保存確認、認証復帰、共通操作状態と通知 |
| Page／UserControl | XAML・フォーカス・IME・表示位置・画面内ダイアログ。Page内のコントロールはShellへ公開しない |
| `Monetail.Windows.Presentation` | 表示投影、通知、検証表示、選択・取得の画面状態、CommunityToolkit.MvvmのCommand |
| `Monetail.Windows.Client` | 業務API通信・業務権限情報・マスタキャッシュ・業務下書き・保存版と不変の書込要求。認証は `Monetail.Windows.Authentication` のセッションを使う。表示層は同じ編集モデルを再利用する |
| `Monetail.Windows.Authentication` | [認証通信、ブラウザー認証、接続設定、DPAPI保存、排他、セッション](windows-authentication.md) |

主遷移は`WorkspaceHost`の標準Frameで行う。家計簿一覧・記録ホーム・管理・専用入力Pageを必要時に生成する。通常離脱は読取・購読を終了してPageを解放する。401での一時退避では元の業務PageをNavigateせず非表示で保持し、別の認証Frameへ切り替える。共通の起動・認証の状態は[接続と認証](#接続と認証)、入力の保持は[入力Page](#レシート振替の入力page)を参照する。

表示と操作通知だけを持つ起動・ログイン・接続失敗のPageには専用VMを設けない。

## 接続と認証

起動時に `WindowComposition` がWindowごとの標準DIコンテナーを作り、そこから解決した `ClientConnection` と解放処理を `MainWindow` に渡す。認証接続・現在の業務Client・共有HttpClientはこの接続だけが所有し、二重に登録しない。閉じる操作が確定すると、Shellは画面の購読・読取を終了し、Windowのコンテナーを破棄する。メモリ上の接続・セッションとマスタキャッシュは他のWindowと共有しない。ローカル設定・認証情報の保存先は従来どおりアプリ単位である。

接続先や認証セッションが変わる業務Client、家計簿・本人単位の編集状態、Frameが生成するPageはコンテナーの常駐サービスにしない。再ログイン時の照合・再接続や画面離脱時の解放はそれぞれの所有者が行う。

初回の`ConnectionSetupPage`と管理内の接続設定は、共通の`ConnectionSettingsView`を使う。双方向のx:Bind、Enter・IME・フォーカスはView、URLの生入力と検証・Commandは`ConnectionSettingsViewModel`が保持する。URLの解析・検証と接続確認・保存は認証ライブラリに委譲する。`ClientConnection` はホスト固有の設定を渡し、認証ライブラリが所有する現セッションに対応する `MonetailApiClient` を組み立てる。業務操作は `MonetailApiClient` の機能別partialを入口とし、事前検証・要求の組み立て・認証付き実行をまとめる。認証復帰では保持中の画面コンテキストに現在のAPIを渡す。開発版は `%LOCALAPPDATA%\Monetail` を渡す。製品版の確定方針は[ローカル保存先](#windowsクライアントのローカル保存先)、認証情報の保存・分離は[Windows Clientの認証](windows-authentication.md#ライブラリとホスト)に従う。

業務APIクライアントは認証セッションごとに1つの `MasterCache` を所有し、認証無効化の通知で全マスタを同期的に無効化する。通知から認証処理や画面更新へ再入しない。業務APIクライアントの破棄時に購読を解除し、終了した世代の応答はキャッシュにも画面にも反映しない。

`AuthenticationFlow`が認証前のFrame、Page購読、接続設定・認証復元、OAuthの待機・取消、失敗と再試行を所有する。`PrepareInitialDestination`でWindow.Activate前に、接続先と`ClientSession.HasSavedAuthentication`をローカルで確認する。実際に復元するときはトークンを再読込してサーバーで検証する。Windowへトークンを渡さない。[接続・起動の画面仕様](../specs/winui/features/connection.md)

- `StartupPage`は保存認証を検証するときだけ生成する表示専用Page。`LoginPage`は認証待ちへ切り替えても同じ実体を使い、ブラウザー再表示と取消を通知する。`FailurePage`は失敗時だけ生成し、操作をフローへ通知する。
- 接続・認証確認の読取期限は10秒、OAuthの利用者待機にはその上限を適用しない。Pageの離脱とWindowの寿命で取消し、遅延応答の適用前にも現在のPageを照合する。認証完了後の家計簿取得と編集復帰の調停はShellが行い、編集復帰で必要なマスタ取得はPage解放の取消から切り離す。
- フローを解放するとPage購読とFrame参照、ブラウザー待受、取消・再試行の保持を解く。次の401やログアウトでは必要時に新しいフローを生成する。通常業務の`RunAsync`は共通の例外分類・busy・401退避を所有する。接続・認証の失敗通知はフローで扱い、通常業務は該当画面で通知する。

### 認証後の家計簿一覧と認証復帰

`MonetailApiClient.StartLedgersAsync` は前回の家計簿を開き、有効な選択先がなければ所属一覧を取得する。Shellが共有する `LedgerChoiceState` を所属一覧・順序版・取得結果・対象別権限確認状態の正本とし、起動時と管理の `LedgerChoiceView` が行選択、追加・名前変更・削除の標準ダイアログ、並び順画面の開始・取消を所有する。名前・元版・保留入力は `LedgerRenameViewModel`、削除対象・再確認状態は `LedgerDeleteViewModel` が管理し、`LedgerRowActions` で書込結果と共通の対象個別GETを扱う。Shellは本人・接続先と画面寿命、認証復帰、検証済みの全一覧による現在家計簿の権限反映・参加喪失時の遷移を調停する。作成の入力・再送可否・終端は `LedgerCreateViewModel` が管理し、送信に使う正規化済みの名前と要求IDはClientの `LedgerCreationDraft` に保持する。編集中の順序と元版は既存の `LedgerOrderViewModel` だけが保持する。初回成功と成功再送はいずれも応答の一覧を未選択で表示する。明示的な一覧更新は一覧GETだけを行う。現在の家計簿とマスタキャッシュは開く操作で切り替える。[画面仕様](../specs/winui/features/ledger-onboarding.md)・[実装台帳](../specs/winui/screen-inventory.md)

レシート・振替・残高・管理の認証復帰は `MainWindow` が調停する。保持中の本人・接続先・家計簿を照合し、`MonetailApiClient.GetLedgerAsync` で現在の参加・権限を確認する。役割と本人対応は業務Clientが家計簿ごとに一組で保持する。家計簿を開いた応答・最新の所属一覧・家計簿個別GETから権限を反映する。人物・科目・支払方法の通常の成功応答には権限情報がなく、権限確認のための追加GETは行わない。共有マスタ通信の403・404は待機者の有無にかかわらず権限未確認化の対象とする。同じ権限拒否に対し、確認回数が残る操作は一回の個別GETを共有する。各操作は共有確認を自分の一回として扱う。待機取消は個別GETの通信に伝播しない。確定済みの書込結果と、その後の権限確認結果は区別する。画面を維持したまま現在のAPIを渡し、ViewModelは機能固有の入力、不変要求、一覧・マスタ読取、操作可否を所有する。Pageはダイアログと入力位置を復元する。破棄と再試行は[認証復帰の画面仕様](../specs/winui/features/connection.md#認証失効復帰)に従う。

結果不明の書込では、ViewModelが送信済みの不変要求を保持し、初回拒否と再送への拒否を区別する。振替と管理は `MonetailApiClient` の現在の権限を参照する。個別GETの確認失敗中は書込を止め、明示再試行では確認GETだけを行う。家計簿作成には確認先IDがないため、正規の再送404では作成ViewModelが保留要求を終了し、Shellが所属一覧を取得する。起動時と管理画面の共用一覧で標準の作成ダイアログを使う。認証失効時は未送信入力も退避し、Shellが本人と接続先を照合して元の一覧とダイアログを復元する。再送404後の所属一覧取得で認証が失効した場合は、復帰後に所属一覧だけを明示再試行できる。422 `request_conflict` で終了した要求にはこの再試行を出さない。

## 記録ホームと一覧

確定仕様はレシート・振替・残高の3一覧と記録内で共有する支払メモパネル。共通フィルター・各一覧の取得と復帰は[記録ホーム](../specs/winui/features/record-home.md)、パネルの入力・保存・離脱は[支払メモ](../specs/winui/features/payment-memos.md)に従う。レシート・振替の月指定は全件を取得し、保存行をIDで選択する。残高一覧は同日分を登録日1行にまとめる。登録日を開くと同じWindowで残高専用Pageへ切り替える。ShellはFrameとは別に右側の `PaymentMemoPanel` を所有し、同じ記録機能内の4画面で `PaymentMemoPanelViewModel` と入力を保持する。

`RecordHomePage`が共通検索と各一覧の入力・フォーカス・IMEを扱う。家計簿単位の`RecordHomeViewModel`が共通検索の`RecordSearchState`と3一覧のVMを持ち、Viewの再生成でも確定条件・下書き・行・選択・縦横位置を再利用する。共通キーワードは同じ入口から店名・振替名へ適用する。表示位置は一覧VMが保持し、Viewの`ListViewportController`が測定と適用を行う。

### 記録ホームのレイアウト設定

[境界調整と復元の画面仕様](../specs/winui/features/record-home.md#配置と境界調整)、[支払メモパネルの幅・開閉状態](../specs/winui/features/payment-memos.md#配置表示対象)、[集計表の名前列幅](../specs/winui/features/analytics.md#科目別表残高表の名前列幅dec-561)に対応する保存先を定める。保存ファイルは[ローカル保存先](#windowsクライアントのローカル保存先)の`layout.json`（接続設定・認証情報と同じアプリ専用ディレクトリ）。例：`{"homeTopRatio":0.6,"homeBottomLeftRatio":0.6666667,"memoPanelWidth":420,"memoPanelExpanded":true,"reportNameWidth":160}`。**Windowsユーザー単位で保存し、家計簿・Monetailログインアカウントとは紐付けず、サーバーDB・APIには保存しない**。[表示レイアウトの一括リセット](../specs/winui/common/layout.md#表示レイアウトのリセットdec-525)では対象5項目の保存状態を初期化し、同じローカル設定に反映する。認証情報や他の設定の保存先を初期化しない。

境界の入力は `HomeLayoutBoundary`（WinUIの `RangeBase`、`Thumb`、標準RangeValue）、利用できる範囲の測定と表示への適用は各画面が担う。一覧の状態やキーボード入力をShellへ移さない。ホーム表示中のWindow最小寸法は標準 `OverlappedPresenter` に適用し、離脱時に元に戻す。ローカル設定は `HomeLayoutSettings` が明示調整／リセット時だけ更新する。リサイズ・文字拡大による一時的な表示の補正では書き込まない。`reportNameWidth` は文字倍率100%での希望幅（DIP）で、項目のない旧設定でも他の項目はそのまま読み込む。管理メニューは現在の機能を閉じず、標準の確認ダイアログから表示レイアウトを初期化する。

### 記録ホームの取得・マスタ更新の所有者

`RecordHomeViewModel`が`RecordSearchState`と3一覧のVMを生成し、人物・支払方法とレシート・振替・残高を現在の業務APIから取得する。共有マスタの通信は業務Clientの `MasterCache` が所有する。一覧ごとの取消やホームのDisposeはホーム側の待機を終了する。通常のPage離脱はSuspendで行・選択・検索・表示位置を保持する。全待機者が離れても、有効な文脈で開始済みのマスタ通信は完了できる。取消済みの一覧は後続のマスタや一覧の通信を始めない。業務APIの差替え後は現在のAPIのキャッシュだけを参照する。

`MonetailApiClient.MastersChanged`の購読はShellの1か所を維持する。Shellは現在の家計簿/Window寿命を確認して、ホームの`MastersChanged`と編集中Pageへ通知する。人物・支払方法の選択肢と一覧名称の再投影はホームが担当し、検索下書き・適用条件・行選択・表示位置は[記録ホームの候補仕様](../specs/winui/features/record-home.md#人物支払方法の選択候補dec-518)と[取得・更新仕様](../specs/winui/features/record-home.md#一覧の取得更新)に従って保持または更新する。ホームに新しい購読や中継イベントを作らず、破棄済み/他家計簿の通知は無視する。登録可否・認証エラーの遷移・画面間の通知はShellに残す。

401で入力PageとホームVMを保持したまま接続設定を再読込すると、API/セッションが同じ接続先でも再生成される。Shellが本人・家計簿・接続先の一致を確認した後、ホームにも`Rebind`で現在のAPIを渡す。Rebindは旧APIへの待機を中断し、既存一覧の取得世代で遅延応答を無効化する。認証失効・家計簿切替・業務Client破棄ではキャッシュ側が旧世代の共有通信を取り消す。行・選択・検索は作り直さず、再接続だけでは一覧GET/書込を始めない。入力Pageが復帰時に再取得したマスタを、後続の明示的な一覧取得でも共有する。別本人/接続先では従来どおり破棄する。

### 一覧の取得・表示境界

- `CursorListViewModel<TItem, TKey>`が行・選択、取得状態、カーソル、世代・取消・補充予算、失敗と再試行を保持する。行キーはレシート・振替のID、残高の登録日。各VMは型付き検索、表示行の投影、一覧エラー分類と操作通知を持つ。共通基底はWinUIやHTTPに依存しない。月指定全件と全期間のカーソル取得は[一覧API](../specs/api/common/pagination.md)と[実装台帳](../specs/api/README.md)に従う。
- 現行のカーソル経路では追加取得・中断再開・不正カーソルの一度の復旧を共通基底が扱う。レシート・振替の保存行は、取引月の一覧を一度読み込んでIDで選択する。保存行の選択・表示は`ListViewportController.ShowSavedSelection`が予約実行時にVMと選択を再確認する。業務契約の保存後条件調整は`RecordSearchState`を使う。
- Page離脱は`Suspend`で行と選択を保持する。復帰処理はPageの読取寿命に従い、異なるPageへ古い結果を適用しない。家計簿の破棄は`Dispose`で通信停止・世代の無効化・行と選択の消去を行う。想定外の例外を取得失敗に変換して続行しない。
- `RecordListPanel`は初回読込・0件・失敗・再試行・操作通知など、`RecordListFooter`は追加ページの状態を表示する。Footerは`ListView.Footer`の内部に置き、一覧外にScrollViewerを重ねない。x:Bindは同じ`IRecordListState`を参照し、別の状態を持たない。型付きDataTemplate、列、選択、登録・編集Commandは各一覧Viewが所有する。残高一覧にも共通枠を使用する。入力画面との接続状況は[画面台帳](../specs/winui/screen-inventory.md)を参照する。

## 管理機能のPage・ViewModel境界

管理内の遷移は`ManagementPage`の内側Frameが担当する。Shellは共通ナビゲーション、画面横断の未保存確認、認証/家計簿/接続先、共通busyと例外分類、Window寿命だけを調停する。管理内のコントロールや各編集値をWindowへ転送しない。

| 機能 | View | Presentationの所有者 | 維持するClient契約 |
| --- | --- | --- | --- |
| 人物・共通順 | `PeoplePage`・`PersonEditorDialog` | `PeopleManagementViewModel` | 本人の名前とAdminの期間/削除/順序、行版と全体順序版、`PersonCreationDraft` |
| 科目・共通順 | `CategoriesPage`・`CategoryEditorDialog` | `CategoriesManagementViewModel` | 収支/税区分/全期間、Admin操作、行・順序競合時の入力保持と明示再読込、`CategoryCreationDraft` |
| 支払方法・所有者別順 | `PaymentMethodsPage`・`PaymentEditorDialog` | `PaymentMethodsManagementViewModel` | 所有者固定、Admin/本人Editor、所有者別の全件順序と版、`PaymentMethodCreationDraft` |
| 参加者・招待 | `ParticipantsPage`・`ParticipantEditorDialog`・`InvitationCancellationDialog` | `ParticipantsManagementViewModel` | 本人役割の固定、人物候補、競合後の明示再読込と候補再生成、`LedgerInvitationDraft`と同じrequestIdによる再送 |

一覧行・選択・フィルター・操作可否・通知/検証結果・Commandは各VM、フォーカス/IME・ダイアログの生成/deferral/表示/解放はViewに置く。対応人物の候補可否はVMの値を正本とし、Viewで標準ComboBoxItemのIsEnabledへ反映する。候補の作り直し中は選択イベントを外し、UI再生成で選択値を消さない。保存値・旧revision・作成要求は既存Client DTO/Draftの**同じ参照**を用い、業務編集モデルやHTTPエラー分類を複製しない。名前/期間/選択値の生入力はUI用の値として保持し、正規化・検証は既存Clientへ委ねる。検証のfield/メッセージは一組から各近傍表示へ投影し、元の入力欄へフォーカスを戻す。

`ManagementContext`は現在の本人/家計簿/接続先、共有の現在権限、現在の業務API、Windowの操作実行コールバックをまとめる。busyはWindowの表示用投影であり、別の保存処理を開始する状態機械にはしない。401再試行でClientが再構成されても、本人/接続先を照合した後に業務APIの参照だけを差し替え、、入力・版・作成要求を置き換えない。`IManagementFeature`はViewの読取/ダイアログ寿命を管理Pageへ渡す小さな契約に限定する。CRUDの認可・競合形式・順序保存が異なるため、汎用CRUD基底VMやService/DI/イベントバスは設けない。

通常の管理内移動と記録への復帰ではPage・購読・読取取消元を解放する。家計簿を開いている間はVMの一覧設定と必要な再送Draftを保持し、家計簿/本人/接続先の破棄時にまとめて解放する。招待の未完了発行Draftの保持・破棄条件は[招待画面](../specs/winui/features/invitations.md#画面遷移)と[権限喪失時の共通処理](../specs/winui/common/errors.md#権限喪失削除済み結果への再送)に従う。ダイアログの通常終了は入力と対象/要求参照を解放し、並び順のキャンセルは未保存順だけを破棄する。401では元の管理Page・実ダイアログ・VMを一時非表示で保持し、4種類の全入力Snapshotを作らない。初回の退避で従来どおり記録一覧とマスタを解除し、連続401では保持中の管理入力を上書きしない。

復帰はWindowが同じ本人/家計簿/接続先を確認して元の家計簿を開く。操作者情報はClient共通状態に集約し、各VMは現在の操作可否と必要な取得を反映する。入力・版・要求の寿命、取得順、競合・権限喪失時の復旧は[共通エラー仕様](../specs/winui/common/errors.md)を正本とする。通常の通信失敗はViewへ渡したfailed通知先に表示し、Windowの`ShowError`は管理詳細の分岐を持たない。

`ContentDialog.Hide()`時の401処理内では、PrimaryButtonのdeferralが待っている`ShowAsync`の完了を待たない。次回の復帰で閉じたTaskの完了を確認してから同じダイアログを表示する。画面を外した読取の取消/遅延401は新画面へ適用せず、書込には読取用の取消元を流用しない。Popupが非表示になった時点と、Task/参照の通常解放が終わる時点を区別する。

管理内の接続設定は`ConnectionSettingsPage`から既存の共通`ConnectionSettingsView`/VMを使用する。ログイン情報は単純な`AccountPage`で表示し、専用VMは増やさない。


共通ヘッダーの家計簿切替はWindowが調停する。Windowは管理VMを通じて各機能VMの `HasOrderChanges` を参照し、許可された切替が成功したときだけ既存の破棄経路へ進む。判定・確認と保持の条件は[家計簿切替の画面仕様（DEC-348）](../specs/winui/common/navigation.md#管理画面からの家計簿切替と未保存順序)に従う。

## レシート・振替の入力Page

残高専用Pageも同じ境界を使う。登録日と行編集、日付確認・推算・書込の復旧は画面の編集状態、受信検証はClient、入力・フォーカス・確認はView、画面遷移と本人・家計簿の寿命はShellが担当する。[残高画面](../specs/winui/features/balances.md)を操作の正本とし、[支払メモ](../specs/winui/features/payment-memos.md)の共有パネルは、本日分の推算を専用入力の対象日とは独立して取得する。

`ReceiptEditorPage`と`TransferEditorPage`を必要時に生成する。Pageは確認ダイアログ、フォーカス・選択・スクロール、未確定文字列、候補の表示を所有する。既存EditorViewModelは操作可能状態、検証表示、通信・復帰の調整を行う。各Editorの復帰読取は専用の試行を持ち、後続の画面反映・表示位置復元でも同じ試行かを照合する。復元をDispatcherに予約した後も、現在の試行が表示復元を終えるまで最初の位置を保持する。`RecordEditorContext`は現在のApi/Session/Masters、本人・家計簿・接続先、Window寿命を渡し、入力の複製を持たない。

通常離脱の確認を取り消したらNavigateせず、元のPageを維持する。確定した離脱ではPage・購読・読取を解放して、保持中の一覧VMへ戻る。確定401・認証コンテキスト変更での退避では元のPage・VM・実入力コントロールを非表示で維持する。復帰時に現在のコンテキストを再接続し、Pageが入力位置を復元する。破棄条件・再取得・再試行は[認証復帰の画面仕様](../specs/winui/features/connection.md#編集中の認証失効と復帰)に従う。終了確認はShellで一度だけ行う。

- **レシート**：`ReceiptEditorState`と親・明細Draft、反映済みGroupsを使う。Local Keyと保存済みIDを区別し、保留中の切替は`PendingTransition`／`ResolveTransition`で適用・破棄・取消を扱う。`ReceiptDetailInput`が入力中の数値文字列を保持する。マスタ・税率の再取得と表示だけで保存済み実税率や版を変えない。画面の金額は`ReceiptCalculationDisplay.Evaluate`が反映済み明細だけを[共通計算](api.md#業務型共通計算の参照関係)へ渡す。下書きは適用も破棄もせず、保存準備の`ReceiptEditorState.PrepareSave`では未反映の変更を拒否する。画面からの全体保存は[画面台帳](../specs/winui/screen-inventory.md)を参照。
- **振替**：`TransferEditorState`と`TransferDraft`は、支払方法の既存・手動・自動補完の由来を区別する。名前・日付・指定元と処理寿命を照合して遅延補完を拒否する。VMは`TransferWriteRequest`を同じ参照で保持し、結果不明時は利用者の明示操作で再送する。401からの復帰では自動書込・詳細再取得を行わない。版競合後は入力を保持し、利用者が明示した通常の詳細GETと必要なマスタ・権限確認が成功してから初期化する。書込結果不明と読取取消を区別し、保存後は保持した一覧VMへ検索条件と保存行を渡す。

[レシート画面](../specs/winui/features/receipts.md)・[振替画面](../specs/winui/features/transfers.md)・[入力コントロール](../specs/winui/common/input.md)

## Clientの通信とキャッシュ

- `MonetailApiClient` は `ClientSession.ExecuteAuthenticatedAsync` の内側でHTTP送信と応答検証を行う。業務操作の公開メソッドにはアクセストークンを渡さない。レシート・振替の書込入口では家計簿と操作種別、参加者の更新・除外では本人操作の制約を照合する。業務APIの成功・エラー本文は[共通の通信制限](../specs/api/common/http.md#clientの通信制限)内で受信・展開し、操作別に検証してから権限やキャッシュへ反映する。招待は非圧縮、認証APIは固有の上限を維持する。サーバー内部メッセージは画面へ渡さない。
- `ReceiptWriteRequest`・`TransferWriteRequest`は対象・操作・家計簿・requestId・更新版・送信JSONを固定する。認証更新後も同一要求を使用する。通信断・タイムアウト・異常な成功応答は確定失敗にしない。POSTのLocationから発行済みIDを得る。未取得の更新版は作らず、Clientから自動詳細GETや業務再送を行わない。

### 家計簿別マスタキャッシュ（DEC-255）
- 人物・支払方法・科目は**家計簿別のメモリキャッシュ**とする。初回利用時に必要なマスタを取得し、各マスタ管理画面を開くたびに当該一覧を再取得、自分の更新成功時はAPI応答で更新。通常のレシート表示・編集では再取得しない。
- 確定した家計簿切替では家計簿別マスタだけを破棄する。認証無効化・ログアウト成功・アカウント変更・接続先変更では全マスタを破棄する。TTL、定期確認、ディスク永続化、版確認専用APIは設けない。税区分・税率履歴の共通マスタは家計簿単位の管理対象と区別。
- 他端末の変更の反映は次の取得時まで遅れ得る。マスタ由来の保存エラーだけは例外的に該当マスタを再取得し、レシート入力の自動変更・自動再保存は行わない。APIの権限・有効期間・参照整合性チェックは省略しない。


### 推算残高キャッシュ

推算の計算・対象期間は[残高・推算残高の業務仕様](../specs/business/features/balances.md#5-計算集計)、通信契約は[推算残高API](../specs/api/features/balance-estimates.md)を正本とする。Clientは計算や保存を行わない。支払メモの本日分だけを現在の家計簿・ローカル日付に対応するメモリ内キャッシュとして記録内で共有する。残高入力画面の確定日分の取得は[残高画面](../specs/winui/features/balances.md#推算残高の表示反映差異)、支払メモの本日分の取得条件は[支払メモ画面](../specs/winui/features/payment-memos.md#推算残高の表示と取得)を正本とする。

書込成功時だけ、旧・新日付の影響も考慮し、次の範囲を失効させる（DEC-522・523）。

| 書込対象 | 失効対象 |
| --- | --- |
| レシート | 登録・流用登録・削除の支払方法、更新の変更前後の支払方法（重複除去） |
| 振替 | 登録・流用登録・削除の振替元・先、更新の変更前後の振替元・先（重複除去） |
| 残高 | 非nullの登録残高の追加・金額変更・削除・登録日変更で影響する支払方法。残高が変更前後ともnullの評価額のみの行の追加・更新・削除、残高と登録日が変わらない評価額・メモの変更では失効しない |
| 支払メモ | 失効しない |

失効した本日分は[支払メモの取得条件](../specs/winui/features/payment-memos.md#推算残高の表示と取得)に従って再取得する。古い推算値・再取得失敗時の旧値は最新として扱わない。保存済みの基準残高・評価額等は変更しない。記録一覧の再取得は推算の失効とは独立し、[保存・削除後の一覧復帰](../specs/winui/features/record-home.md#保存後の一覧復帰)に従う。専用通知API・DBテーブル・定期ポーリングは設けない。

### 共通税率履歴キャッシュ

Windows Clientは取得した税率履歴の通信行を検証し、その場でDomainの `TaxRatePeriod` に一度だけ変換する。キャッシュ内の同じ履歴から、レシートの取引日に合わせて候補・初期値・税率の適合を判定する。

HTTP・JSON・認証・認可・失敗応答の正本は[共通税区分・税率履歴API](../specs/api/features/tax-rates.md)を参照する。以下はClientキャッシュとレシート入力への接続契約。

- Windows Clientは取得した全履歴を**接続先・認証アカウントのコンテキスト単位のメモリキャッシュ**に保持する。家計簿単位の人物・科目・支払方法キャッシュとは区別し、キャッシュヒット時は認証確認・トークン更新・通信を行わない。取得済みの税率履歴は同一コンテキストの家計簿切替・日付変更で維持する。家計簿切替時は進行中の取得を取り消し、旧家計簿の応答を適用しない。別プロセス等の認証変更は次の認証付き操作での検出を待つ。
- 接続先変更・接続の破棄、明示的な再ログイン／復元、ログアウト成功、認証失効・別ログイン検出でキャッシュを破棄し、次の利用時に取得する。通常のトークン更新と通信障害によるログアウト失敗では破棄しない。通信応答は認証コンテキストとキャッシュ世代の照合後に格納・返却し、無効化前の遅延応答を採用しない。取得失敗はキャッシュせず、自動再取得しない。ディスク永続化・TTL・定期確認は設けない。
- キャッシュを用いた税率候補・初期選択・日付変更の規則は[レシート画面仕様](../specs/winui/features/receipts.md#税率候補正式計算の表示)を参照する。
- **キャッシュは保存可否の保証ではない**。保存時の最新マスタによる検証は[レシートAPI](../specs/api/features/receipts.md)に従う。保存拒否時の再取得・入力値保持・再選択は[レシート画面](../specs/winui/features/receipts.md#競合権限喪失認証復帰)に従う。

各画面の実装状況は[画面台帳](../specs/winui/screen-inventory.md)、外部契約は[API仕様](../specs/api/README.md)を参照する。実装経緯と変更前後の数値は[凍結した旧構成資料](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md)で参照できる。

### 年次集計

`ReportsPage` は標準の `SelectorBar`、共通フィルター、科目別専用条件・残高の表示モードと表の表示・位置復元を担当する。`ReportsViewModel` が選択中の集計、専用条件、候補、取得・取消・エラーを管理する。年と支払者は記録の確定した検索条件を共有する。Clientは人物と科目を既存のマスタキャッシュで管理し、集計結果の寿命は集計画面に限る。操作と表示の正本は[集計・分析画面](../specs/winui/features/analytics.md#表示条件と年次集計表)。

科目別表は取得時の適用条件と科目IDを保持する。内訳の生存期間に限り `CategoryBreakdownViewModel` がモード・ページ・再試行を所有し、既存のカーソル一覧と同じ世代／取消を使う。記録一覧とは異なり、ビューポートで自動補充しない。元セルとスクロール位置の復元は `ReportsPage` が担当し、Shellに内訳の状態を追加しない。
