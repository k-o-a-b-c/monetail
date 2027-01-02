# テストの構成・実行と検証方針

本書は検証範囲・実行方法・CI選択・結果の記録方針の正本。確定契約は[業務・API・DB・画面の仕様](../docs/INDEX.md)に従う。

## 検証結果の記録

- 変更前は基点の関連する成功済みCIを確認する。変更後は影響範囲の関連テストを優先し、必要なCIを実行する。ローカル全件実行は原因調査やCIで不足する場合に限る。大きな変更は最小成立ケースから、多数の失敗は代表的な根本原因から調べる。既存の検証範囲・期待値を維持し、承認済み契約の変更だけを反映する。
- レビューは対象コミットの[Actions](https://github.com/k-o-a-b-c/monetail/actions/workflows/tests.yml)とPRの検証欄を参照する。共通境界に及ぶ回帰検証は省略しない。同一入力・実行条件の確認済み結果を使い、入力・環境の変更や根拠不足があれば該当範囲を再確認する。CIでの再利用条件は[CI選択](#必要なciだけを実行する)に従う。
- CIは原則45〜60秒間隔で状態だけ確認し、失敗箇所のログだけ読む。
- PRには実行結果とCIのリンクを記録し、今回の実行件数、成功記録の再利用、失敗・スキップ、未実施・未検証を区別する。本書の更新は方法・対象・方針の変更時に限り、後続に必要な未対応差分は台帳・構成正本に記録する。過去の結果は[履歴](../docs/history/README.md#凍結済み原文)と[以前のCI検証記録](ci-verification-records.md)を参照する。

## テスト構成

| 対象 | 主なテスト・検証 |
| --- | --- |
| 共通業務 | [Monetail.Domain.Tests](Monetail.Domain.Tests/)：型付きレシートの入力検証・マスタ照合・金額計算、残高推計。Domain専用CIで実行 |
| 新API・DB・認証 | [Monetail.Api.Tests](Monetail.Api.Tests/)：実HTTP・隔離SQLite、認証、認可、整合性、再送・競合、構造、CLI |
| Web画面 | [registration-ui.test.js](Monetail.Api.Tests/registration-ui.test.js)：製品JS、合成DOM・WebAuthn・通信 |
| Windows Client | [Monetail.Windows.Client.Tests](Monetail.Windows.Client.Tests/)：合成HTTP・一時保存先 |
| Windows Presentation | [Monetail.Windows.Presentation.Tests](Monetail.Windows.Presentation.Tests/)：表示状態、Command、画面と編集の責務 |
| Windows Storage | [Monetail.Windows.Storage.Tests](Monetail.Windows.Storage.Tests/)：実DPAPI |
| WinUI 3 | [Monetail.WinUI.Smoke](Monetail.WinUI.Smoke/)：製品ビルド・起動、実コントロールによるスモーク |
| 旧Windows | [CalculationTests](CalculationTests/)・[PersistenceTests](PersistenceTests/)・SQLite移行・旧VBとの計算照合 |
| CI・配備 | [CI補助スクリプト](../.github/scripts/)・Docker/Compose・配布・構造検査 |

SQLite移行・旧DB照合テストは[旧版の元DDLと更新SQL](../docs/legacy/README.md#旧windows版の資料)を読み込む。税端数・新旧計算照合の共有JSONは [`tests/fixtures/`](fixtures/) に置く。MSBuildのコピー先ファイル名は従来と同じ。

## 検証する範囲

- Clientは合成HTTPと一時保存先を使う。接続確認、OAuth/ループバック、セッション復元、更新と失効、別プロセスの認証変更、設定/トークン保存、家計簿の起動先・作成・切替、人物のCRUD/順保存/競合/再送を確認する。振替名候補の検索はループバックHTTPSでも検証し、接続先・末尾空白・予約文字を実際の要求で照合する。日付・時刻は補完期間・世紀選択・空欄・不正入力・全角・区切り・地域設定を検証する。
- StorageはWindowsのCurrentUser DPAPIを実際に使い、暗号化保存と新しいStoreでの復元、破損時の認証破棄と接続設定保持、平文の拒否を確認する。UIへの依存はない。
- WinUI 3は製品EXEを起動し、同じMainWindowのXAML・各partial・ClientConnection・PersonRowを使う別のスモークAppで合成データを検証する。ホーム、左右の人物管理、リサイズとテーマに加え、接続設定・ブラウザー起動の失敗と再開・認証キャンセル・実ループバックからの合成認可応答・保存ログインの確認と失効・家計簿作成の再送と選択・接続先変更・ログアウト成功／失敗を1シナリオとして確認する。製品Appから起動時の接続・復元を開始し、遅い接続での同じWindow内の待機表示・完了後の停止・タイムアウトも確認する。実データや保存済みの接続先/トークンは使用しない。 人物の削除確認では参照拒否・競合・通信失敗/応答喪失・降格/除外・認証失効を確認する。人物編集では保存・再送・競合・権限喪失・ContentDialogの保存／取消と背後の移動抑止、同一アカウントの再ログイン後の入力/版/要求IDの復元、別アカウント・別APIへの非引継ぎも検証する。参加者の役割/人物対応・除外/競合/権限喪失と、家計簿招待の発行/再送/コピー/取消も同じ画面の実コントロールで検証する。日付欄のEnter・Shift+Enterは実ウィンドウへキー入力を送り、フォーカス移動・日付の確定・同じEnterでは保存されないことを確認する。その他のショートカット分岐は製品と同じハンドラーを直接呼び出して確認する。実IMEでの変換操作は別途検証する。
- 支払メモは共有パネルの5列・4画面の入力寿命、幅と開閉のリセット、フォーカス領域別の実キー保存、送信中の操作、左の保存成功後に右の離脱を取り消す経路、401時の両入力と取得状態の復帰を合成HTTPのWinUIスモークで検証する。物理端末でのIME・高DPI・読み上げ等の受入とは区別する。
- 科目画面は同じ合成HTTP/WinUIシナリオ内で、基本の一覧・作成・削除を先に確認し、期間フィルター/日本語名/入力初期値/部分編集/作成応答喪失の同一要求ID再送/近傍エラー/参照拒否/全項目競合/全件順の競合/権限/認証復帰を確認する。人物フィルターではNULL・境界日・開始前/終了後・非表示本人・選択解除・全件共通順と保存応答の本人先頭を確認し、表示切替で追加GET・書込しないことを検証する。
- APIは実HTTP・合成アカウント・隔離SQLiteを使い、認証・現在の参加/役割・保存失敗の巻き戻し・同時操作・FK・再送・競合・招待の状態と消費・共有回数枠を検証する。CookieとWindows Bearerを区別する。
- 匿名自己登録は実IdentityのWebAuthn検証、保存各段階とコミットの巻き戻し、同時登録・重複鍵、移動窓・容量・信頼済みIP、再起動／認証リセット、DB初期化と再実行時のデータ保持を確認する。登録後の通常ログイン、Bearerでも自己登録のOrigin・CSRFが必要なこと、招待登録を成功数へ含めないことも対象とする。
- 全体AdminのWeb管理はHTML/JS/一覧/更新の権限、登録状態と招待用途の分離、メモ保存/初期化再実行/再送/ロールバック、画面内再認証と入力保持、五十音の安定順・URL破棄を対象とする。
- 招待は[確定済み認証・業務API仕様](../docs/specs/api/README.md)の有効期間・URL初回発行・ハッシュ保存・取消/再発行（CLI復旧・未知用途は取消対象外）・未登録/利用中/鍵残存へのCLI復旧拒否・二重消費・旧方式拒否・管理者権限変更とロールバック・CLI復旧のID/名前/ロール保持を確認する。画面は製品JSをNodeのvmで実行し、フラグメント除去、保存先の制約、キャンセル/通信失敗の再試行、明示ログイン、OAuth戻り先制限を検証する。実ブラウザーの検証とは区別する。
- Dockerは既存の起動確認に加え、Dockerサーバー用Composeのhostネットワーク・loopback限定待受・外部プロキシ非同梱、隔離bridgeでの秘密ファイル読込・非root起動・PFX再生成拒否・DB/管理者/PFXの保持・転送HTTPSとHost境界を確認する。実際の外部HTTPS終端へは接続しない。
- [Docker配布スモーク](Monetail.Api.Tests/release-smoke.sh)は、展開した配布物の初期化を `umask 022` で起動し、DB・Data Protectionキー・OAuth用ディレクトリの所有者とモード、PFX・読込設定の所有者とモード、`server.env` のモードと証明書生成の一時ファイルが残っていないことを確認する。バックアップの停止コピーを試す[サーバースモーク](Monetail.Api.Tests/server-smoke.sh)では、コンテナ内で試験用アーカイブを所有者のみ読み書き可能な状態で作る。配布版CLIで復元先だけをリセットし、未登録管理者への復旧リンクの拒否と同じIDへの登録招待再発行、元のDB・設定・鍵の非変更を確認する。実プロセスのCLIテストはSQLite Backup APIによる合成DBのコピーに同じリセットを実行し、有効だったセッションの失効、アカウント停止・鍵削除、元DBの非変更を確認する。実機のACL・共有フォルダーや外部の保管先は検証しない。
- 旧VB.NET版の計算・DB・画面・移行・性能は既存のテスト構成を維持する。実データ・利用者環境への適用を自動検証済みとは扱わない。

## レシート・税率履歴の後続回帰検証

以下は実装変更時に維持・確認する条件。

- 税率履歴同期CLI：[運用契約](../docs/deployment/api-operations.md#税率履歴の全履歴同期cli)に従い、dry-runの非変更、削除ガード、同値再適用時のID・revision保持、全件ロールバックを確認する。
- 税率候補・正式計算：[レシート画面](../docs/specs/winui/features/receipts.md#税率候補正式計算の表示)に従い、履歴0件のExempt初期非課税、履歴NULL・行欠落・課税0%の区別、期間端点・間隙・同率異区分、保存済み税率と下書き保持を確認する。履歴NULLの起源は明細の実税率に保存しない。
- 金額計算・人物按分：[業務計算契約](../docs/specs/business/features/receipts.md#5-計算集計)に従い、0～3人、正負、税率混在、税込／税抜、端数方式の固定例で検証する。未決定の人物按分最終丸め等は確定しない。
- 履歴候補操作：[共通の履歴候補仕様](../docs/specs/winui/common/input.md#履歴候補の表示操作取得)に従い、レシート・振替の矢印移動で文字列を変更しないこと、Enterでの候補確定と次のEnterでの移動、Tab・Esc・候補外クリック、自由入力、IME・二重イベント、検索中・0件の非表示、古い応答の破棄、取得失敗時の入力継続を実画面で確認する。候補移動で業務値確定・補完・保存が発生しないことも確認する。ComboBoxとAutoSuggestBoxのEnterを区別する。
- レシートの履歴操作はWinUIスモークの `receipt-history-input`・`receipt-history-recovery`・`receipt-autofill-save` で、標準入力欄から合成HTTPまでを検証する。実IMEの種類による違いは、合成通知とは別に確認する。
- レシートの自動補完：[補完の復旧仕様](../docs/specs/winui/features/receipt-history.md#5-エラー復旧)に従い、補完失敗後の同一店名再確定、正常0件・取得中の再取得抑止、手動値の保護、所在地の再クリア防止を確認する。
- レシートの全体書込：登録・更新・流用・削除の要求種別と子ID、確認取消、未反映・不正入力の送信停止、明示的な競合再読込・結果不明時の固定要求を確認する。保存月の振替先頭取得と、条件が変わらない削除後の全期間追加取得を区別し、遅着した応答を採用せず失敗した一覧だけを再試行する。
- 科目の削除・再追加：[レシート画面](../docs/specs/winui/features/receipts.md)に従い、更新前の同一科目再追加で既存グループIDを維持し、削除した明細・メモを復元しないことを確認する。再追加なしの削除、新規科目・明細、流用登録、更新成功後に再追加する場合のIDもAPI契約と照合する。

## APIの構造変更と検証

[API構成](../docs/architecture/api.md)の目標構成に移行する際の検証方針（未実施の検証を含む）。

- APIの外部契約・業務上の振る舞いを中心に、ASP.NET Core標準のWebApplicationFactoryによる統合テストと本番と同じSQLiteプロバイダーを優先する。実際の認証基盤を使う試験、認可・排他・再送・ロールバック・DB制約の実DBによる試験を維持する。計算・複雑な業務ルールは必要に応じ単体テストを追加する。Mockは最小限とする。
- 実行時とテスト時のDI・EFモデル・DB初期化・構造検証を照合する。認証サービス・Identity・OpenIddict・業務処理が同一Scoped DbContextを利用し、各操作に必要なトランザクションを共有できることを確認する。業務APIの受付時認証・認可と書込の原子性は[共通HTTP](../docs/specs/api/common/http.md#共通http境界認可)・[更新版・原子性](../docs/specs/api/common/concurrency.md)に従って検証し、受付後の失効だけによる中断・同じ認可条件の重複照会・応答圧縮形式を理由とする書込中断を要求しない。認証固有の確定前照合は[認証共通契約](../docs/specs/api/auth/security.md#検証順序とエラー応答)に従って検証する。アプリ固有設定の分離と認証ライブラリの業務非依存を、業務機能を参照しないテスト用ホストでも確認する。
- 既存の検証範囲・期待値を維持する。確定済みAPI契約との未対応差分を実装する場合のみ対応する期待値を更新する。構造検査は必要性に応じて導入を検討し、未導入・未実施は報告する。影響範囲にはプロジェクト参照、CI入力・Dockerビルド、Webリソース、管理コマンド、Client契約を含める。

## DB共通基盤の標準化（工程1-B1）

- [初期化と認証DB](Monetail.Api.Tests/AuthDatabaseTests.cs)・[実CLI](Monetail.Api.Tests/AuthenticationCommandTests.cs)で、空／未存在DBへの複数プロセス同時初期化、SQLiteの書込ロック競合とタイムアウト・取消、途中失敗・構造不一致・取消のロールバック、再初期化、通常のプール接続への復帰を確認する。初期化の競合は、複数接続を同時に開始し、ファイル未存在と空ファイルの両方で確認する。WALに切替済みの空DBでは別の読取接続があっても再初期化できる。初期化接続は非プール。通常接続ではWAL・FULL・外部キー有効・通常のロックモードを確認する。既存の旧版・別用途・不正構造のDBは値とファイル内容を保持して拒否する。
- [生成スキーマ](Monetail.Api.Tests/DatabaseSchemaTests.cs)でEFモデルのPK・FK・CHECK・索引、初期マスタと独自トリガーなしを確認する。名前索引のBINARYと、NOCASEに改変したDBの拒否を検証する。[支払方法API](Monetail.Api.Tests/PaymentMethodApiTests.cs)で所有者の変更拒否、[税率同期CLI](Monetail.Api.Tests/TaxRateSyncCommandTests.cs)で同一区分の期間重複・書込権取得後の既存データ検証・並行実行・ロールバックを確認する。
- 既存の業務・認証のE2E、Docker、旧版計算照合はCIの検証範囲。不適合DBの拒否テストは標準のホスト起動処理を通して待受け前の失敗を確認する。電源断・実ストレージの耐久性と実運用DBでの操作は検証範囲外。

## DB物理名の統一（工程1-B2）

- [AuthDatabaseTests](Monetail.Api.Tests/AuthDatabaseTests.cs)と[AdminEnrollmentCodeReissueTests](Monetail.Api.Tests/AdminEnrollmentCodeReissueTests.cs)で認証参照・再送・招待コードの部分一意索引を検証する。既存の科目・支払方法・レシート・振替の実SQLiteテストで複合参照、CHECK・一意違反、一覧・履歴の実行計画とカーソル、書込再送・排他を検証する。実運用DBでの操作は検証範囲外。
[DatabaseSchemaTests](Monetail.Api.Tests/DatabaseSchemaTests.cs)で旧列名を持つ認証・業務DBを初期化・ホスト起動時に拒否し、構造と保存値を保持することを確認する。過去のスキーマ比較と非変更確認は[工程1-B2の検証記録](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db物理名の統一工程1-b2)を参照する。

## DB保存形式の標準化（工程1-B3）

- [実SQLiteの保存・再送](Monetail.Api.Tests/DatabaseSchemaTests.cs)で、業務IDと参照列の大文字D表記、標準の取引日時と公開APIの日時、enum/TEXT、数値と真偽値の型、SHA-256の32バイトBLOBを検証する。無変更PUTの条件付きINSERTと再送でも元の業務行・監査・成功記録を維持し、整合性・外部キーを確認する。
- [レシート一覧](Monetail.Api.Tests/ReceiptListPerformanceTests.cs)と[振替一覧](Monetail.Api.Tests/TransferListQueryPlanTests.cs)で、実SQLのGuid・ローカルDateTimeパラメーターと `EXPLAIN QUERY PLAN` の索引利用を確認する。レシートは合成10万件に対する月全件の件数・非圧縮JSONバイト数を出力する。月境界・同日時・全期間の継続カーソル、振替のフォーカス指定もAPIテストで検証する。
- UTC列は[認証セッション・登録コード](Monetail.Api.Tests/AuthDatabaseTests.cs)と[業務監査・再送記録](Monetail.Api.Tests/DatabaseSchemaTests.cs)、[振替](Monetail.Api.Tests/TransferSchemaTests.cs)を実SQLiteから再読込し、UTCのKind、小数秒、NULLを確認する。取引日時のKindはUnspecified。
- [明細・振替のDB制約](Monetail.Api.Tests/ReceiptSchemaTests.cs)、[科目と税率のDB制約](Monetail.Api.Tests/CategoryTaxSchemaTests.cs)、[税率同期CLI](Monetail.Api.Tests/TaxRateSyncCommandTests.cs)で、確定済みの値域・期間・FK・列挙値とDecimal精度・NULLと0の区別を確認する。形式検証は各API・CLIの異常系で確認する。工程1-B2の構造のDBは非変更で拒否する。実運用DBでの操作は検証範囲外。
過去のスキーマ・全件列挙照合は[工程1-B3の検証記録](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db保存形式の標準化工程1-b3)を参照する。

## Migrationの設計時実行環境（工程1-C）

[設計時ホストのスモーク](Monetail.Api.Tests/ef-design-time-smoke.sh)をLinuxでリポジトリのルートからBashで実行する（Python 3と `sha256sum` を使用）。CIの `api-foundation` でも実行する。ローカルツール復元・Debugビルド後に `dbcontext info` を実行し、接続設定なし・未存在ファイルの指定・既存の隔離SQLiteの指定で同じインメモリ設定を返すこと、DBの新規作成やファイルの変更がないことを確認する。

`dbcontext script` が出力したモデルのSQLを検証用のメモリ内で評価し、通常の `initialize-db` が作成したSQLiteと全スキーマ項目および初期データを照合する。Identityのパスキー表、OpenIddictの表・デスクトップ公開クライアント、業務表が含まれ、Migration履歴表がないことを検証する。通常起動と初期化の回帰は既存のAPIテストと[Dockerスモーク](Monetail.Api.Tests/docker-smoke.sh)で確認し、ReleaseイメージにDesignパッケージが含まれないことも検査する。

## 認証ライブラリの独立化（工程1-A）

[AuthLibraryTests](Monetail.Api.Tests/AuthLibraryTests.cs)は、APIホストとCLI相当の登録の両方で基底・具象DbContextとOpenIddictの同一Scoped実体、別scopeの分離、Identityと業務の書込を含む実SQLiteの一括ロールバックを検証する。業務モデルを持たないホストでは、認証テーブル、管理者招待、認証画面、CSRF、OAuth Discoveryに加え、合成パスキーによる招待登録とログイン、本人情報取得、ログアウト後の旧セッションCookieの拒否までを同じホストで検証する。

[AuthDatabaseTests](Monetail.Api.Tests/AuthDatabaseTests.cs)・[HealthTests](Monetail.Api.Tests/HealthTests.cs)・[InitialMasterValidationTests](Monetail.Api.Tests/InitialMasterValidationTests.cs)・[DesktopOAuthTests](Monetail.Api.Tests/DesktopOAuthTests.cs)は、正常DBと未準備・不整合DBの起動条件、待受け開始後に構造照会を繰り返さないこと、稼働中に必要な認証保存先が失われると500となることを確認する。業務処理については[家計簿API](Monetail.Api.Tests/LedgerApiTests.cs)と[保存先障害](Monetail.Api.Tests/BusinessStoreFailureTests.cs)で、恒久的な障害の500とSQLiteロックの503を区別する。Dockerスモークは未作成DBの起動拒否、明示初期化後の非root起動、発行されたライブラリとNOTICEを検査する。家計簿招待の許可された戻り先、別Origin・資格情報付き・クエリ付き・フラグメント付きの拒否はWebテストで確認する。

[ブラウザー専用サンプルのスモーク](Monetail.Api.Tests/browser-authentication-sample-smoke.sh)は、CIの `api-foundation` でサンプルのReleaseビルドに続けて実行する。隔離した一時ディレクトリで空のSQLite DBを初期化し、初期管理者の招待リンクが一度だけ発行されること、一時証明書でHTTPS接続を検証できること、ログイン画面が200・未認証の `/sample/whoami` が401になることを確認する。ローカルではLinux（Bash・curl、空きポート7443）でサンプルをReleaseビルド後、同じスクリプトを実行する。実ブラウザーでのパスキー操作は起動確認と分け、認証関連の変更時に独立した非必須の [Authentication Browser CI](../.github/workflows/authentication-browser.yml) で実行する。Ubuntu 24.04のGoogle ChromeとWindows Server 2025のMicrosoft Edgeを同じRelease構成・同じシナリオで実際に起動し、各ブラウザーの仮想認証器で新規登録・ログイン・パスキー追加操作からの本人再確認・2本目のパスキー追加と再ログインを確認する。本人再確認後に明示操作まで鍵を追加しないこと、管理画面でログインし直しても招待メモを自動送信しないことを検証する。DevToolsでライト／ダークの設定を切り替え、登録・ログイン・管理の各画面で代表要素の文字色と背景色が追従することを確認する。管理画面では幅320 CSS pxで一覧内だけが横スクロールし、Tab・Enter・Escで新規招待ダイアログを開閉してフォーカスが戻ることを確認する。履歴復帰のログは実際の `pageshow.persisted` と新規文書を区別する。この検証はWindowsの家庭用PCやWindows Hello、Safari・Android Chrome、実機の表示・キー入力・物理認証器とは別。ローカルでも[サンプルの手順](../samples/Authentication.Browser/README.md#ブラウザーテストを実行する)に従って `--browser` で実行できる。
同じChrome・Edgeで[家計簿招待受領の実コントロール](Monetail.Api.Tests/browser-authentication-sample-ledger-invitation.mjs)も検証する。本人・CSRFは実サンプルのHTTPSセッション、招待画面とJSは製品ファイル、業務応答は合成である。狭幅・明暗、参加・完了・戻る、結果不明の履歴復帰・明示再試行を確認し、履歴復帰は実BFCacheと新規文書を区別する。本番APIからのページ配信・セキュリティヘッダーは `LedgerInvitationPageTests`、業務処理・SQLiteはAPI統合試験が別に検証する。


認証分離前の生成DB・トークンとの当時の照合結果は[工程1-Aの検証記録](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#認証ライブラリの独立化工程1-a)を参照する。

## 認証APIの共通HTTP境界（工程2-A）

- [DesktopOAuthTests](Monetail.Api.Tests/DesktopOAuthTests.cs)でCookie・Bearerとその併送、空・未対応のAuthorization、招待登録・自己登録を含むブラウザー専用経路、401のチャレンジ、認証DBの恒久・内部障害500と一時的な競合503、OAuthと認証共通IP枠・`Retry-After` を実HTTP・隔離SQLiteで確認する。[独立認証ホスト](Monetail.Api.Tests/AuthLibraryTests.cs)と[圧縮境界](Monetail.Api.Tests/DesktopOAuthCompressionTests.cs)も回帰対象とする。
- [PasskeyLoginTests](Monetail.Api.Tests/PasskeyLoginTests.cs)・[SelfRegistrationTests](Monetail.Api.Tests/SelfRegistrationTests.cs)でFetch Metadata・OriginとCSRFトークンの判定、事前拒否のチャレンジ非消費・DB非変更、固定HTTPSと信頼プロキシでのHSTS、HTTPのhealth、保護経路のセキュリティヘッダーを確認する。`/tax-rates` の現行実装状況は[API実装台帳](../docs/specs/api/README.md)を参照する。
- [Webテスト](Monetail.Api.Tests/registration-ui.test.js)で本人情報の応答検証、403からの復帰、別アカウントへの非引継ぎ、再確認後の明示操作、書込結果不明時の一覧再試行と同画面での再登録停止を検証する。ブラウザーと認証器の入出力は合成する。実配備のTLS・リバースプロキシおよび実認証器での操作は検証範囲外。

## 認証APIのJSON境界とチャレンジ（工程2-B）

[AuthJsonBoundaryTests](Monetail.Api.Tests/AuthJsonBoundaryTests.cs)と既存のパスキー・管理APIテストで、HTTP境界の415・413と非消費、全5用途の204、Problem Details・PATCHの対応形式通知、本文不要の処理とCSRFヘッダーを検証する。DEC-473の非UTF-8 charset、BOM、不正UTF-8、JSON構文不正は全5用途で400・旧Cookieの再利用拒否・隔離SQLiteの非変更を確認する。実Kestrelでは長さ不明のJSONが64 KiBを超えたときの413と、同一チャレンジでの再試行を確認する。用途別状態・Cookie・同時消費・再起動・容量と、隔離SQLiteの確定条件・ロールバックを維持する。独立認証ホストとNodeによるWeb操作も回帰検証する。

## 認証APIの登録条件と認証ID（工程2-C）

`PasskeyManagementTests`・`PasskeyEnrollmentTests`・`SelfRegistrationTests` で、登録用途と資格情報IDの一意性、20個上限と並行追加・削除、旧チャレンジ再送、原子的な保存を検証する。自己登録は実HTTPで開始IP枠、`Retry-After`、認証共通枠との独立、登録モード・Origin・CSRF、従来の全体100件枠の廃止を確認する。窓更新は同じ標準リミッターの短い窓を使う。

管理API・初期管理者・自己登録で、認証IDのv4・保存表記・API表記とUUIDパスの照合を検証する。新規DBに専用表・索引が存在しないこと、Identity・OpenIddict・業務を含む設計時・実行時のモデルの一致を確認する。実SQLiteに余分な表・索引・トリガーを置き、初期化CLI・API起動・認証管理CLI・税率同期CLIで構造不適合として拒否され、変更されないことを検証する。税率同期の途中失敗は構造照合の完了後に一時トリガーで注入し、実際に先行した書込のロールバックを確認する。

## 全体アカウント作成の再送（工程2-D）

[AdminAccountCreationTests](Monetail.Api.Tests/AdminAccountCreationTests.cs)でヘッダーと独自JSONの検証、UUID値照合、初回入力ハッシュとメモ変更後の照合、同一／不一致の並行要求、現在の認可、SQLiteでの原子的な保存・ロールバック、再起動後の同一再送とURLの非再公開を確認する。Nodeの[管理画面テスト](Monetail.Api.Tests/admin-accounts-ui.cases.js)で、結果不明時の編集停止・離脱確認、明示再試行のキーと本文、422と開き直し、認証復帰を確認する。

## 認証内部の責務整理

[独立認証ホスト](Monetail.Api.Tests/AuthLibraryTests.cs)と実行時・CLI相当のDIで、認証サービスのScoped寿命とDbContextの共有を確認する。[ログインの回帰テスト](Monetail.Api.Tests/PasskeyLoginTests.cs)では、確定直前にDB上の表示名が無効になった場合に、追跡済み値でログインを続行せず、鍵カウンターとセッション保存を巻き戻すことを確認する。招待・再送・パスキー・OAuthの機能別検証は各節を参照する。

## Windows Clientの認証更新と排他（工程2-E）

Clientの `SessionTests` と `TransportTests` で更新トークンの欠落・同値・不正型、重複JSONキー、コード交換との区別、401後の再確認、応答喪失・保存失敗、更新直後の保存順を検証する。[Windows Storageのプロセステスト](Monetail.Windows.Storage.Tests/AuthenticationProcessTests.cs)では実DPAPIと別プロセスを使用し、更新とログイン・ログアウト、接続先変更、破損削除、遅延応答、待機取消と異常終了後の解放を確認する。ネットワーク応答は制御用の合成応答を使う。WinUIスモークは従来の起動・401編集復帰も確認する。

## Windows認証ライブラリの独立利用

- Clientテストでは、同一接続先でのトークン差替えと接続先自体の差替えを別々に検証し、無効化を重複通知しないことを確認する。同じ接続先でセッションが差し替わった場合も遅延成功・確定失敗を適用せず、書込結果不明の区分を維持すること、接続破棄後の更新応答を保存しないことを確認する。
- Windows Storageの独立利用プロジェクトは `Monetail.Windows.Authentication` のみを製品プロジェクトとして参照し、フレンド指定のないアセンブリから公開APIだけを呼ぶ。公開面の構造テストでは、保存型と内部向けメンバーが公開されていないことを確認する。別々のクライアントID・スコープ・表示名・保存先を持つ2アプリを構成し、合成認証サーバー、実ループバック、実DPAPIでログイン・復元・更新・ログアウトと保存先の独立を確認する。版1の従来形式を直接作る互換テストでは、復元後の更新・ログアウトと設定ファイルの保持も確認する。
- APIの [AuthLibraryTests](Monetail.Api.Tests/AuthLibraryTests.cs) は業務モデルのない実認証ホストへ別アプリを登録する。2つの認証ライブラリを組み合わせ、合成パスキーでのブラウザーログイン、実ループバックでの認可コード交換、保存・復元・更新・ログアウト、およびブラウザーセッションの維持を確認する。HTTPSの要求はTestServer、ファイル保護はテスト用の鍵を使用する。
- ログアウト確定前のログイン試行は、保存値が空でも確定を拒否する。確定後に開始した試行は許可する。Clientの実ループバックでは要求ヘッダーの上限と終端の分割も検証する。
- Windows認証ライブラリの変更は APIの統合テスト、Windows Client・Presentation、Windows Storage、WinUI を検証対象とする。業務Clientのマスタ検証では、税率ヒット時の認証読込・通信なし、家計簿切替で取得済み税率を維持しつつ進行中の取得を取消、失効・差替え後の遅延応答・管理応答の拒否を確認する。共有取得では最初・後続・全待機者の取消、待機者がいない場合の拒否による権限未確認化、同じ権限拒否に対する家計簿個別GETの共有、正常なマスタ応答では権限確認のGETを送らないこと、旧404の遮断を、応答順序を制御して検証する。PresentationではホームのSuspend・Dispose・Rebindによる待機取消と、Client側の通信取消を区別する。WinUIスモークでは画面遷移とキャッシュの差替え・破棄、権限確認失敗後の画面からの明示再試行を検証する。

## OAuth標準設定（工程2-F）

[DesktopOAuthTests](Monetail.Api.Tests/DesktopOAuthTests.cs)で、通常のトークン更新、認可コードと更新トークンの再利用拒否、関連認可の失効、独立したブラウザー・Windowsセッションの維持、再認可、固定期限、再起動相当ホストでの失効維持を確認する。隔離SQLiteとWebApplicationFactoryを使用する。通常の並行更新要求も確認する。
[更新障害の回帰](Monetail.Api.Tests/DesktopOAuthRecoveryTests.cs)では、隔離SQLiteのセッション読込に既知の障害を注入し、HTTP境界の500・503、トークンの未発行、解除後の更新成功を確認する。別接続のSQLite書込ロックを保持したまま、独立した2セッションの通常更新をクライアントから並行して送る。ロックは両応答まで保持し、サーバー内での順序や同時到達は前提にしない。どちらも標準の400 `invalid_grant` でトークンを返さず、トークン行数と使用済み件数が変わらないことを確認する。解除後は同じDB・鍵の新しいTestServerに既存Cookieを渡し、認可から交換・本人取得までを行う。更新しなかった別のWindowsセッションとブラウザーでも本人情報を取得する。全実行順序、実プロセスの再起動、失効の書込み自体が失敗した場合の動作を網羅しない。
実KestrelのループバックHTTPSでは、テスト側で更新成功応答の書き出し直前に接続を切断し、確定済みの更新と通信失敗を区別する。切断後は新規ホストで明示的なやり直しの拒否・関連アクセスの失効・別端末の利用を確認する。この試験のブラウザーによる本人取得と再認可の開始は元のホストで、コード交換とその後のアクセスは新規ホストで行う。中継装置や実プロセス停止の試験ではない。

## WinUI構造検査（新規違反のみ）

`tests.yml` の全PR・main pushで`.github/scripts/check_winui_structure.py`を実行し、差分内の新しい旧画面切替呼出し・WPF/UWP UI参照と、`MainWindow.xaml`への新規画面/`ContentDialog`先行配置を拒否する。既存構造は移行完了まで許容し、Python単体テストで差分行番号・既存許容・正常な`Frame`追加を確認する。MVVM責務・画面寿命・UI動作はこの静的検査では保証せず、レビューとWinUIスモークで確認する。

## WinUIスモークの選択実行・計測

[run.ps1](Monetail.WinUI.Smoke/run.ps1)は`-Scenario`で1つだけ選択し、`-ListScenarios`で名前とスイートを表示する。指定なしは専用入力・科目、接続・家計簿、その他の既存画面、記録一覧・遷移、レシート編集の5プロセスで全件実行し、各120秒の上限・失敗時の非ゼロ終了・`-Capture`による画像と既存ファイル名を維持する。直接exeを起動する場合も、`--scenario`なしでは全件を選ぶ。CIの全件範囲は減らさない。

```powershell
dotnet build src/Monetail.WinUI/Monetail.WinUI.csproj -c Release -r win-x64 -p:Platform=x64 -o "$env:TEMP\monetail-app"
dotnet build tests/Monetail.WinUI.Smoke/Monetail.WinUI.Smoke.csproj -c Release -r win-x64 -p:Platform=x64 -o "$env:TEMP\monetail-smoke"
$paths = @{
    AppPath = "$env:TEMP\monetail-app\Monetail.WinUI.exe"
    SmokePath = "$env:TEMP\monetail-smoke\Monetail.WinUI.Smoke.exe"
    OutputPath = "$env:TEMP\monetail-smoke-results"
}
& tests/Monetail.WinUI.Smoke/run.ps1 @paths -ListScenarios
& tests/Monetail.WinUI.Smoke/run.ps1 @paths -Scenario transfer-reauthentication
& tests/Monetail.WinUI.Smoke/run.ps1 @paths -Scenario input-controls
& tests/Monetail.WinUI.Smoke/run.ps1 @paths
# 必要時の撮影・参加者復帰の反復
& tests/Monetail.WinUI.Smoke/run.ps1 @paths -Capture
& tests/Monetail.WinUI.Smoke/run.ps1 @paths -Scenario participant-authentication-recovery -RepeatParticipantRecovery
```

[App.Scenarios.cs](Monetail.WinUI.Smoke/App.Scenarios.cs)にシナリオを明示登録する。各シナリオの既存の合成接続/Window初期化を使い、初期ホーム/管理画面と操作ヘルパーの確認は依存があるため`shell`にまとめる。シナリオ内部の確認項目は個別化しない。共通Windowは、単独の入力コントロール試験が自分のWindowを閉じた際に、結果記録前にアプリが正常終了するのを防ぐために保持する。`--transfer-editor-only`、`--master-editors-only`、`--scenario connection-flow`、`--existing-only`、`--record-lists-only`、`--receipt-editor-only`、`--receipt-history-only`をこの順に実行し、全シナリオを1回ずつ検証する。

[SmokeScenarioExecution.cs](Monetail.WinUI.Smoke/SmokeScenarioExecution.cs)は名前の選択と`Stopwatch`計測だけを行う。`smoke-result.json`の既存項目に`scenarios`を追加し、各行に`name`・`suite`・`passed`・`elapsedMilliseconds`・`checks`（このシナリオで成功した確認数）を記録する。実行中は全体`passed:false`で途中結果を保存し、全件成功後だけtrueとする。例外/キャンセルでも失敗行と経過時間を記録して例外を伝播する。ネイティブクラッシュ/強制終了では進行中の完了時間は得られず、最後に書けた結果と既存診断ログを確認する。時間は各シナリオ本体の壁時計経過で、ビルド/製品起動/共通Window準備は含まない。

[verify-scenario-selection.ps1](Monetail.WinUI.Smoke/verify-scenario-selection.ps1)で、一覧と全件結果の名前・順序、計測と確認数、入力コントロール・振替認証復帰・初期画面の単独起動、初期画面4枚のPNG出力、不正指定時の非ゼロ終了と確認未実行をWindows CIで検証する。既存ClientのxUnitでは、選択・計測のソースをリンクして確認する。リンク先はCI選択と指紋にも反映する。

通常の全件スモークは撮影せず、選択実行の回帰検証が撮影機能を確認する。レビュー用の画像は必要時に合成データで撮影し、環境・DPI・サイズ・フォント差を記録する。Actionsで撮る場合は[WinUI 3 foundation](../.github/workflows/winui.yml)を既存ブランチで `capture=true` として手動実行する。レビュー用の撮影結果は通常検証の成功記録に登録しない。

日付入力のキー操作・科目日付フォーカス・振替の遅延補完・振替一覧の垂直スクロールバー操作、人物編集・振替補完の401復帰の安定性を確認するPRでは、作成時または次のpush前に本文に `[repeat-winui-inputs]` を付ける。本文編集だけではCIを起動しない。PRのCI計画はこの指定がある場合に限り、差分が文書だけでもWinUIを対象に加え、WinUIの成功記録を再利用しない。他のジョブの選択・成功記録には影響しない。WinUIジョブで通常の全件検証に加え、`categories`・`transfer-suggestions`・`transfer-list`・`input-controls`・`person-reauthentication`・`transfer-autofill-save` をそれぞれ10回、個別の新規プロセスで実行する。最初の失敗で停止し、途中までの診断と回別の結果を残す。成功するまでの再試行や通常CIの恒常的な反復は行わない。

参加者の認証復帰を調査する場合は、そのシナリオだけを `-RepeatParticipantRecovery`（直接起動は `--repeat-participant-recovery`）で5回反復する。通常CIは1セット。`ui-invoke.txt` のinvoke番号からUIAの `target/create_peer/get_pattern/invoke_provider/returned` とダイアログの開閉を照合する。Invokeは[ButtonAutomationPeer](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.automation.peers.buttonautomationpeer?view=windows-app-sdk-1.8)を使う。

## 実行方法（リポジトリ直下）

Domain・API・Windows Client・Windows Presentation・Windows Storageのテストは、実行ファイル形式のxUnit v3プロジェクトとして構成する。リポジトリ直下の `global.json` は .NET 11 SDKの `dotnet test` に Microsoft Testing Platform v2を指定する。

API・Windows Client・Windows Presentationでは、既存テストの取消条件を維持するため、テストランナーのトークンへの置換を求める `xUnit1051` をプロジェクト単位で無効にする。

Webレシート・振替の画面間試験は [Web Receipt Browser](../.github/workflows/web-receipt-browser.yml) で実行する。専用の一時DB・認証器で実ホストにログインし、通常計算と計算通信失敗時の明示登録、保存月一覧の取得再試行で登録を再送しないことを確認する。月一覧の取引日時から既存レシートを開き、閲覧・訂正、2画面間の版競合・明示再読込、削除の取消・確定、書込後の一覧取得だけの再試行を実際のAPIで検証する。[振替の試験](Monetail.Api.Tests/browser-receipt-registration-transfers.mjs)では、同じホストで月一覧を切り替え、登録・閲覧・編集・競合の明示再読込・削除の取消と確定を行い、成功後の一覧再試行で書込を繰り返さないことを検証する。[試験スクリプト](Monetail.Api.Tests/browser-receipt-registration.sh)はReleaseビルドと開発時のみのPlaywright・Chromiumを使用し、製品依存には追加しない。レシート・振替の［流用登録］では、既存の編集画面から別件がPOSTされ、元の保存内容・版が変わらないことも確認する。実機のOS認証器・日本語IME・Safari/Androidとの独立確認は別に扱う。

ブラウザーのスクリプト検証はNode.jsで`node --test tests/Monetail.Api.Tests/registration-ui.test.js`を実行する。DOM・WebAuthn・通信だけを合成し、製品のスクリプト本体を実行する。CIではAPIテストと同じ検証入力に含める。API全件・Node検証・旧VB実計算照合と、同じAPI検証ジョブで必要になったDocker/Compose検証の成功後にだけ、api成功記録を保存する。旧VB実計算照合の入力もapiの指紋に含める。

```sh
# .NET 11 / LinuxまたはWindows
dotnet test --project tests/Monetail.Domain.Tests/Monetail.Domain.Tests.csproj --configuration Release
dotnet test --project tests/Monetail.Api.Tests/Monetail.Api.Tests.csproj --configuration Release
dotnet test --project tests/Monetail.Windows.Client.Tests/Monetail.Windows.Client.Tests.csproj --configuration Release
dotnet test --project tests/Monetail.Windows.Presentation.Tests/Monetail.Windows.Presentation.Tests.csproj --configuration Release
# .NET 11 / Windows
dotnet test --project tests/Monetail.Windows.Storage.Tests/Monetail.Windows.Storage.Tests.csproj --configuration Release
dotnet build src/Monetail.WinUI/Monetail.WinUI.csproj --configuration Release --runtime win-x64 -p:Platform=x64
# 旧版の計算検証（.NET 11 SDK）
dotnet run --project tests/CalculationTests/CalculationTests.vbproj
python3 -m unittest discover -s tests -p 'test_*migration.py' -v
# CI選択
python3 -m unittest discover -s .github/scripts -p 'test_*.py' -v
```

APIのレシート・振替・マスタ期間のHTTPテストは機能別クラスで実行する。各ケースが独立した`RecordApiFixture`でDB・ホスト・認証状態を準備する。xUnitはクラス間で最大2並列とし、レシート一覧・履歴の性能計測2件は専用collectionで他のテストと並行させない。

CIでは[固定分割表](Monetail.Api.Tests/api-shards.json)から `--filter-class` の引数を作り、4ジョブを別runnerで実行する。新しいAPIテストクラスを追加する場合は、実測時間を目安に分割表のいずれか1か所へ追記する。分割1が `--list-tests json` を使ってフィルターなしで全ケースを `inventory.json` に列挙し、分割ごとの`api-test-results-1`～`api-test-results-4`成果物に固有のTRXを保存する。`api-success`は全必須ジョブが成功し、4分割の実行結果が列挙と一致した場合だけ、APIの成功記録を保存する。失敗やスキップ、列挙や結果の欠落、重複IDは拒否し、同じ表示名のTheoryも出現回数で照合する。API検証が不要な場合と成功記録を再利用する場合は分割・集計を省略する。

実行概要に分割別件数・経過時間と、クラス別の累積時間・最遅20ケースを表示する。ローカルでも `--report-xunit-trx --report-xunit-trx-filename api.trx --results-directory /tmp/monetail-api-tests` をAPIテストコマンドに追加し、`python3 .github/scripts/api_test_results.py summary /tmp/monetail-api-tests/api.trx` で集計できる。ケース時間の合計、各ジョブの経過時間、CI全体の経過時間は区別する。

失敗ジョブの再実行では、再実行した分割の成果物だけを同名で上書きする。`api-success`は再実行で得たTRXと、再実行が不要だった分割のTRXを使って全ケースを照合する。

### APIのHTTP圧縮

[圧縮のHTTPテスト](Monetail.Api.Tests/DesktopOAuthCompressionTests.cs)は、実OAuth経路のBearerと隔離SQLiteを使う。zstd・非圧縮でJSONの意味を保ち、不正な品質値・重複・受理形式なしでも応答のためだけに業務処理や保存・再送を拒否しないことを確認する。Cookie・秘密を含む家計簿招待・認証関連・healthは圧縮しない。要求の415通知、受信・展開後64 KiBと8 MiBウィンドウ、破損、本文なし201/204を検証する。実Kestrelでは直接HTTPS・信頼プロキシ経由の通信と要求途中の切断を確認する。

業務JSONのContent-Type不適合は415、PATCHはAccept-Patch、圧縮形式拒否はAccept-Encodingだけで区別する。本文を使わないGET・家計簿を開く操作・招待取消では、非圧縮本文を操作入力にしない。[家計簿の選択](Monetail.Api.Tests/LedgerAccountStateTests.cs)・[招待取消](Monetail.Api.Tests/LedgerManagementTests.cs)・実Kestrelの長さ不明GETで照合する。標準ルーティングの405 Allowと[業務回数制限の429 Retry-After](Monetail.Api.Tests/LedgerRateLimitTests.cs)も確認する。

[境界テスト](Monetail.Api.Tests/DesktopOAuthCompressionBoundaryTests.cs)では全業務ルートのメタデータ、JSONとProblem Detailsの圧縮設定、小さい本文の既知長・不明長を確認する。[招待の回帰テスト](Monetail.Api.Tests/LedgerManagementTests.cs)は招待参加・取消の非圧縮成功とDB状態を確認する。その他のHTTP仕様との差分は[HTTP実装台帳](../docs/specs/api/implementation/http.md)を参照する。

旧Windowsでは`dotnet run --project tests/PersistenceTests/PersistenceTests.vbproj`で画面・実SQLiteを確認する。性能計測は同コマンドに`--measure-receipt-reads CSVのパス`を渡し、通常テストと区別する（[測定条件](../docs/legacy/receipt-read-performance.md)）。APIのDocker確認は[起動・運用](../docs/deployment/api-operations.md)を参照する。

NAS構成の確認はLinux上のDocker・Bash・OpenSSL・Python 3・curlを使い、APIイメージをビルドしてから`bash tests/Monetail.Api.Tests/server-smoke.sh monetail-api:ci`を実行する。隔離したDB・秘密ファイルとComposeプロジェクトは終了時に削除し、実Tailscaleサービスは起動しない。

## 新版製品の依存関係

[src/Directory.Build.targets](../src/Directory.Build.targets)は、両認証ライブラリからMonetail製品への参照、`Monetail.Domain`のBCL外参照、UI非依存のWindowsライブラリからUIへの参照をビルドエラーにする。宣言と解決結果を検査し、APIのDockerビルドにも適用する。既存xUnitは実DLLの参照を確認する。

`bash tests/Monetail.Api.Tests/architecture-dependencies-smoke.sh` は隔離したプロジェクトで、条件付き・未使用・推移的な禁止参照を実ビルドで拒否することを確認する。CIでは既存の `api-foundation` で実行する。WinUI構造検査は従来どおり実行し、APIの機能内・機能間の構造は再設計時に扱う。

## 型単位のコードメトリクス

必要時に、.NET 11 SDKと対応するVisual Studio／MSBuildを備えたWindowsで、公式の[Microsoft.CodeAnalysis.Metrics](https://www.nuget.org/packages/Microsoft.CodeAnalysis.Metrics/5.6.0)を実行する。リポジトリのルートで計測対象を既存の手順でReleaseビルドしてから、計測用のPowerShellセッションで以下を実行する。WinUIとSmokeのビルドはWindows CIと同じx64構成（`-r win-x64 -p:Platform=x64`）を使う。

Metrics 5.6.0の配布物にはプロジェクト読み込み用のBuildHostが同梱されていない。同梱のWorkspaces DLLと一致する公式の `Microsoft.CodeAnalysis.Workspaces.MSBuild` 4.12.0から、一時ディレクトリにBuildHostを補う。

```powershell
$out = Join-Path ([IO.Path]::GetTempPath()) "monetail-metrics-$([guid]::NewGuid())"
nuget.exe install Microsoft.CodeAnalysis.Metrics -Version 5.6.0 -OutputDirectory $out -NonInteractive
if ($LASTEXITCODE -ne 0) { throw 'Metrics install failed' }
$bin = Join-Path $out 'Microsoft.CodeAnalysis.Metrics.5.6.0/Metrics'
$zip = Join-Path $out 'workspace.zip'
Invoke-WebRequest 'https://api.nuget.org/v3-flatcontainer/microsoft.codeanalysis.workspaces.msbuild/4.12.0/microsoft.codeanalysis.workspaces.msbuild.4.12.0.nupkg' -OutFile $zip
$workspace = Join-Path $out 'workspace'
Expand-Archive $zip $workspace
$dll = 'Microsoft.CodeAnalysis.Workspaces.MSBuild.dll'
if ((Get-FileHash (Join-Path $bin $dll)).Hash -ne (Get-FileHash (Join-Path $workspace "lib/net472/$dll")).Hash) {
    throw 'BuildHost does not match the Metrics workspace assembly'
}
Copy-Item (Join-Path $workspace 'contentFiles/any/any/BuildHost-*') $bin -Recurse
$metrics = Join-Path $bin 'Metrics.exe'
$env:Configuration = 'Release'
foreach ($project in (git ls-files -- '*.csproj')) {
    $env:Platform = if ($project -match 'Monetail\.WinUI') { 'x64' } else { 'AnyCPU' }
    $env:RuntimeIdentifier = if ($project -match 'Monetail\.WinUI') { 'win-x64' } else { $null }
    $report = Join-Path $out (([IO.Path]::GetFileNameWithoutExtension($project)) + '.xml')
    & $metrics "/project:$(Join-Path $PWD $project)" "/out:$report"
    if ($LASTEXITCODE -ne 0) { throw "Metrics failed for $project" }
    [xml]$xml = Get-Content $report -Raw
    if ($xml.CodeMetricsReport.Targets.Target.Name -ne [IO.Path]::GetFileName($project) -or
        $xml.SelectNodes('//NamedType/Metrics/Metric[@Name="ClassCoupling"]').Count -eq 0) {
        throw "Unexpected Metrics XML for $project"
    }
}
```

XMLの`NamedType`はプロジェクトと名前空間を含めて識別し、`partial`型全体の複雑度・結合度・ソース行・実行行・保守容易性を確認する。メンバーの`File`とプロジェクトの`Compile`項目から、製品・テスト・Smoke・リンクされたソース・生成コードを区別する。Smokeにリンクされた製品コードは製品側にも現れるため、改善件数を集計するときは重複を除く。

Windowsで全13プロジェクトのXML生成を確認した。`Metrics.exe`はワークスペース診断を表示せず、終了コード0でも計測用コンパイルにエラーが残る。WinUIとSmokeのXMLにはx64のXAML生成コードが現れ、Smokeではリンクされた製品ソースも確認できる。両者には生成ファイルの重複と参照解決の診断があり、通常ビルド相当の値は確認できていない。Presentation・Presentation.TestsでもMVVM生成メンバーの未解決を確認した。これら4プロジェクトの値は参考扱いとし、他のプロジェクトも比較に使う際は読み込み診断と入力の解決状況を確認する。メトリクスは通常CIの合否判定に使わない。

## 不要コードと重複の確認

新版C#では、未使用のprivateメンバー（`IDE0051`）と書き込み後に読み取られないprivateメンバー（`IDE0052`）をIDEの提案として扱う。必要時に、リポジトリのルートからBashでコミット済みの内容を一時ディレクトリに展開し、そのコピーで2ルールを警告にしてビルドする。

```bash
snapshot=$(mktemp -d)
git archive HEAD | tar -xf - -C "$snapshot"
cat >> "$snapshot/.editorconfig" <<'EOF'

[*.cs]
dotnet_diagnostic.IDE0051.severity = warning
dotnet_diagnostic.IDE0052.severity = warning
EOF
(cd "$snapshot" && dotnet build src/Monetail.Authentication/Monetail.Authentication.csproj \
    -c Release -p:EnforceCodeStyleInBuild=true -clp:NoSummary)
```

ビルド出力の `IDE0051`・`IDE0052` を確認する。対象の `.csproj` は差し替えられる。WinUIとSmokeはWindowsで `-r win-x64 -p:Platform=x64` を指定する。削除前にDI・リフレクション・XAML・ソース生成経由の使用と、代入を消す際の副作用を確認する。

重複は、必要時にBashとNode.js/npmを使ってjscpd 5.4.3で調べる。Git管理下の新版製品・テストのC#とJavaScriptを一時領域に物理ファイル単位でコピーするため、旧版や生成物を除外し、リンクされたソースを二重計上しない。

```bash
sources=$(mktemp -d)
report=$(mktemp -d)
git ls-files -z --deduplicate -- 'src/*.cs' 'src/*.js' 'tests/Monetail*/*.cs' 'tests/Monetail*/*.js' \
    ':(exclude,glob)**/bin/**' ':(exclude,glob)**/obj/**' ':(exclude,glob)**/*.g.cs' \
    ':(exclude,glob)**/*.g.i.cs' ':(exclude,glob)**/*.generated.cs' ':(exclude,glob)**/*.Designer.cs' \
    | tar --null -T - -cf - | tar -xf - -C "$sources"
(cd "$sources" && npm exec --yes --package=jscpd@5.4.3 -- jscpd \
    --min-tokens 100 --min-lines 5 --mode weak --format csharp,javascript \
    --reporters json --output "$report" --fail-on-empty .)
printf 'Report: %s/jscpd-report.json\n' "$report"
```

製品・テスト・Smokeを区別して結果を読み、同じ契約の重複から共通化を検討する。依存境界や操作・検証の意図を明確にする重複は維持する。件数・重複率はCIの合否判定に使わない。

## 必要なCIだけを実行する

新版C#の.NET SDK標準Analyzerは、[.editorconfig](../.editorconfig)の`[*.cs]`で`warning`に設定した診断を既存のCIビルドで確認する。`CA1502`と`CA1506`はSDKの標準閾値を使う。既存の指摘は警告のまま扱い、対象ルールの警告件数とビルド時間は導入PRに記録する。

自動起動はPRの作成・更新と`main`へのpushだけとする。作業ブランチのpushとPRで同じ検証を二重起動しない。WinUI 3の通常検証も[Tests](../.github/workflows/tests.yml)から[再利用ワークフロー](../.github/workflows/winui.yml)を呼び出し、独立したpush/PR起動は行わない。PR更新時は同じPRの古い実行を中止する。

[select_tests.py](../.github/scripts/select_tests.py)が変更と参照プロジェクトから検証対象を選び、[ci_plan.py](../.github/scripts/ci_plan.py)が同じ入力の成功記録を確認する。PRは分岐点以降の全差分を対象にし、最後のコミットが文書だけでも、PR内の未検証・失敗した変更を取り落とさない。改名・削除も扱い、未分類の変更は失敗させる。

| 変更 | 確認対象（同じ入力の成功記録があれば再利用） |
| --- | --- |
| 通常の文書 | 軽量なCI判定。配布入力は下のDocker配布文書を参照 |
| APIソース／テスト | API、製品ソースではDockerも確認 |
| Clientソース | Client・Windowsの実DPAPI・WinUI 3 |
| Clientテストだけ | Client |
| Storageテストだけ | Windowsの実DPAPI |
| WinUI 3／スモーク | WinUI 3のビルド・製品起動・画面スモーク |
| Dockerfile等／Compose／NAS配備 | Dockerfile等はDocker、Compose・NAS配備はDocker＋Compose。Composeでは`deploy/docker/*.sh`をファイルごとに構文検査する |
| Docker配布文書 | `docs/deployment/README.md`・`docs/deployment/docker-tailscale.md`の変更・削除はDocker。配布アーカイブを確認する |
| 新版C#の共通設定 | `.editorconfig`はホスト側の新版C#検証。`src/Directory.Build.targets`はDockerビルドにも適用する |
| 旧Windows・計算・SQL等 | 依存するテスト、ビルド、必要なら性能計測 |
| 共通CI・判定処理・SDK／ビルド設定 | 全対象。WinUI専用ワークフローの変更はWinUIのみ |

`.github/scripts/` 内の `registry_image.py` と `test_registry_image.py` だけは常時実行するPython検証で確認し、製品の選択・指紋から除く。

再利用には、各検証に影響するファイルのパス・Gitオブジェクト・実行属性から求めた指紋を使う。製品だけでなくテスト、参照先、CI定義、共通ビルド設定を含め、チェックアウトしたPRのマージ後ツリーで照合する。入力が変われば別の記録となる。既存の未分類ファイルは指紋から黙って落とさず、保守的に全検証へ含める。

[成功記録用アクション](../.github/actions/ci-proof/action.yml)は、各検証が成功した後にだけ、指紋と元のCIへのリンクをActions cacheへ保存する。中断・失敗を成功として保存しない。復元は完全一致だけとし、記録なし・不一致・破損・キャッシュ障害は再実行する。Windowsで保存した記録もLinuxの判定ジョブで照合する。キャッシュは最適化であり、GitHub側で消去されたら検証し直す。再利用の有無と元の成功CIは実行概要へ表示し、再実行していないものを今回の検証件数へ加算しない。

`main`では現在の全対象の成功記録を確認し、以前のpushが未検証でも次のpushで取り落とさない。PR専用キャッシュを`main`の成功記録として流用せず、GitHubのキャッシュ公開範囲に従う。main取り込み後の確認はPRとの二重起動とは区別する。

NuGetパッケージは[共通アクション](../.github/actions/nuget-cache/action.yml)でキャッシュする。OS・アーキテクチャ・ジョブ・実SDK版・プロジェクト/依存設定でキーを分け、並列ジョブが部分的なパッケージ群を同じキーへ保存しないようにする。旧版の`packages.config`用フォルダーも含める。依存設定が変わった場合は既存パッケージを種として復元できるが、NuGetの依存解決とテスト/ビルドは省略しない。成功結果の再利用とは別の仕組みで、キャッシュ障害時も通常の復元へ戻る。

SDK・CIランナーイメージ・Dockerベースイメージ等のツールチェーンが更新されたら、Actionsの「Tests」で検証対象のブランチを選び、`force=true`で手動実行する。入力指紋が同じ場合も成功記録を再利用せず、全検証を実行する。

## 新版Windowsの手動確認（未実施）

[新版Windowsの横断受入](windows-acceptance.md)に、画面ID別の自動検証と物理端末での手順・期待結果を分けて記載する。

実機では[認証API](../docs/specs/api/README.md#auth-api)・[文書の入口](../docs/INDEX.md#新版の仕様)・[入力コントロール設計](../docs/specs/winui/common/input.md)の契約に沿って確認する。ARM64、100／125／150／200%の物理端末、モニター間移動・ハイコントラスト・日本語IME・実キー入力、物理認証器を使ったブラウザーのパスキー操作、本番配備・実DB移行は未検証。

## 旧Windowsで画面を手動確認する手順（利用者環境では未実施）

手順は[旧Windows版の手動確認チェックリスト](legacy-manual-checks.md)を参照する。**利用者環境での実施は未確認**。必ずDBのバックアップ・テスト用コピーを使い、旧アプリと新アプリで同じDBを同時利用しない。


### 3マスタの期間入力（DEC-528）

人物・科目・支払方法の実際の追加／編集ダイアログを開き、両端の欄で生入力、欄移動、近傍エラー、保存／Ctrl+Enter、修正と明示した空欄を照合する。不正入力を空欄として送信する旧期待はDEC-528に合わせて廃止した。人物では別の読取で401になったときの未確定日付・文字選択・表示位置の復元、取消・Escでの無送信も確認する。記録の必須日付・時刻の旧補完は別のテストに残す。実IME・物理端末・支援技術の確認は別途必要。

### 3マスタの作成結果不明と操作通知（DEC-261・530）

実ダイアログで、人物の再送429、科目の同名拒否、支払方法の再送415でも元の要求IDと本文を保持し、結果不明のInfoBarと拒否理由を区別する。科目の実登録後の応答喪失→同一要求403→家計簿GETによる降格・参加解除では、自動再送や余分な一覧取得を行わず、編集または遷移先で未保存と断定しないことを確認する。参加解除後の所属一覧GETが401なら、同じ本人・接続先でのみ所属一覧に終了理由を引き継ぎ、旧編集は復元しない。権限確認失敗時の明示再試行はGETだけで、旧POSTは次の明示再送まで行わない。

### 参加者・招待の権限喪失と操作通知

参加者の編集・除外、招待の発行・再発行・取消を実画面から操作する。招待の応答喪失→再送429・403→権限確認失敗→明示GET→同一要求の再送200、または降格／参加解除での終了を確認する。409で再送終了後の一覧GETが失権を確認した場合も終了理由を維持する。所属一覧401後の同一本人・別本人、ヘッダーの所属一覧を取得した場合、初回201のURL表示中の降格、権限未確認で明示離脱する場合、取消確認で429の後に降格が確定した場合も、行き先・通知・旧要求の破棄を照合する。
