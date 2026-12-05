# テストの構成・実行と結果

件数・実行方法・採用結果の正本。旧VB.NET版の検証と、新版WinUI 3・Clientの検証を区別する。過去の詳細は[CI検証記録](ci-verification-records.md)と凍結済みの[履歴](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/tests/history.md)、旧Windows版の手動確認は[専用チェックリスト](legacy-manual-checks.md)を参照する。実装のない画面を検証済みとは扱わない。

| 対象 | 件数 |
| --- | ---: |
| 旧版の計算 | 35 |
| SQLite移行（税端数・更新版） | 10 |
| 旧版Windowsの実SQLite・画面・起動設定 | 98 |
| ASP.NET Core API | 2224 |
| 登録・ログイン・管理・家計簿招待画面のJavaScript（Node・合成DOM/WebAuthn） | 65 |
| Windows Client（接続・認証・保存・家計簿・人物・参加者・招待・支払方法・科目・税率履歴・レシート読取/書込・補完・編集モデル・共通計算/税率表示・振替読取/書込/編集モデル・スモーク実行制御） | 1210 |
| Windows Presentation（接続先設定VM・記録ホーム/管理メニューVM・レシート/振替一覧VM・振替編集VM・レシート編集VM・管理4機能VM・投影・Command・共通ページング・復帰） | 205 |
| Windowsの実DPAPI・保存 | 3 |
| WinUI 3の製品起動・画面スモーク（専用入力／既存全画面の2プロセス・39シナリオ） | 2 |
| CIの実行対象選択・成功結果の再利用・配布条件・税率JSON検証・WinUI構造検査（Python） | 104 |
| 合計 | 3956 |

SQLite移行・旧DB照合テストは[旧版の元DDLと更新SQL](../docs/legacy/README.md#旧windows版の資料)を読み込む。税端数・新旧計算照合の共有JSONは [`tests/fixtures/`](fixtures/) に置く。MSBuildのコピー先ファイル名は従来と同じ。

## レシート・税率履歴の後続回帰検証

以下は実装変更時に維持・確認する条件であり、今回の文書整理で新たに実行した結果ではない。

- 税率履歴同期CLI：[運用契約](../docs/deployment/api-operations.md#税率履歴の全履歴同期cli)に従い、dry-runの非変更、削除ガード、同値再適用時のID・revision保持、全件ロールバックを確認する。
- 税率候補・正式計算：[レシート画面](../docs/specs/winui/features/receipts.md#税率候補正式計算の表示)に従い、履歴0件のExempt初期非課税、履歴NULL・行欠落・課税0%の区別、期間端点・間隙・同率異区分、保存済み税率と下書き保持を確認する。履歴NULLの起源は明細の実税率に保存しない。
- 金額計算・人物按分：[業務計算契約](../docs/specs/business/features/receipts.md#5-計算集計)に従い、0～3人、正負、税率混在、税込／税抜、端数方式の固定例で検証する。未決定の人物按分最終丸め等は確定しない。
- 候補操作：[履歴候補画面](../docs/specs/winui/features/receipt-history.md)・[入力仕様](../docs/specs/winui/common/input.md)に従い、矢印・Tab・Esc・Enter、プレビューと業務値確定の分離、自由入力復元、次欄移動、IME・二重イベントを実画面で検証する。ComboBoxと[AutoSuggestBox](https://learn.microsoft.com/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.controls.autosuggestbox)のEnterの挙動を混同しない。

## APIの構造変更と検証

[API構成](../docs/architecture/api.md)の目標構成に移行する際の検証方針（未実施の検証を含む）。既存のテスト件数・採用結果を変更するものではない。

- APIの外部契約・業務上の振る舞いを中心に、ASP.NET Core標準のWebApplicationFactoryによる統合テストと本番と同じSQLiteプロバイダーを優先する。実際の認証基盤を使う試験、認可・排他・再送・ロールバック・DB制約の実DBによる試験を維持する。計算・複雑な業務ルールは必要に応じ単体テストを追加する。Mockは最小限とする。
- 実行時とテスト時のDI・EFモデル・DB初期化・構造検証を照合する。認証サービス・Identity・OpenIddict・業務処理が同一Scoped DbContextを利用し、各操作に必要なトランザクションを共有できることを確認する。業務APIの受付時認証・認可と書込の原子性は[共通HTTP](../docs/specs/api/common/http.md#共通http境界認可)・[更新版・原子性](../docs/specs/api/common/concurrency.md)に従って検証し、受付後の失効だけによる中断・同じ認可条件の重複照会・応答圧縮形式を理由とする書込中断を要求しない。認証固有の確定前照合は[認証共通契約](../docs/specs/api/auth/security.md#検証順序とエラー応答)に従って検証する。アプリ固有設定の分離と認証ライブラリの業務非依存を、業務機能を参照しないテスト用ホストでも確認する。
- 既存の検証範囲・期待値を維持する。確定済みAPI契約との未対応差分を実装する場合のみ対応する期待値を更新する。構造検査は必要性に応じて導入を検討し、未導入・未実施は報告する。影響範囲にはプロジェクト参照、CI入力・Dockerビルド、Webリソース、管理コマンド、Client契約を含める。

## DB共通基盤の標準化（工程1-B1）

- [初期化と認証DB](Monetail.Api.Tests/AuthDatabaseTests.cs)・[実CLI](Monetail.Api.Tests/AuthenticationCommandTests.cs)で、空／未存在DBへの複数プロセス同時初期化、SQLiteの書込ロック競合とタイムアウト・取消、途中失敗・構造不一致・取消のロールバック、再初期化、通常のプール接続への復帰を確認する。初期化の競合は、複数接続を同時に開始し、ファイル未存在と空ファイルの両方で確認する。WALに切替済みの空DBでは別の読取接続があっても再初期化できる。初期化接続は非プール。通常接続ではWAL・FULL・外部キー有効・通常のロックモードを確認する。既存の旧版・別用途・不正構造のDBは値とファイル内容を保持して拒否する。
- [生成スキーマ](Monetail.Api.Tests/DatabaseSchemaTests.cs)でEFモデルのPK・FK・CHECK・索引、初期マスタと独自トリガーなしを確認する。名前索引のBINARYと、NOCASEに改変したDBの拒否を検証する。[支払方法API](Monetail.Api.Tests/PaymentMethodApiTests.cs)で所有者の変更拒否、[税率同期CLI](Monetail.Api.Tests/TaxRateSyncCommandTests.cs)で同一区分の期間重複・書込権取得後の既存データ検証・並行実行・ロールバックを確認する。
- 既存の業務・認証のE2E、Docker、旧版計算照合はCIの検証範囲。不適合DBの拒否テストは標準のホスト起動処理を通して待受け前の失敗を確認する。電源断・実ストレージの耐久性と実運用DBでの操作は検証範囲外。

## DB物理名の統一（工程1-B2）

- 基点 `f300d7f` と変更後の `initialize-db` が生成したSQLiteを比較した。`sqlite_schema` の全111項目、30列の改名、明示CHECK名と列名から派生するEF規約名を照合した。想定した改名を反映したDDLは一致し、列型・NULL・既定値、PK・FK・削除動作、索引の列順・照合・一意性・部分条件、税区分・OAuth初期値を維持した。両DBの `integrity_check` と `foreign_key_check` が成功した。
- 管理者の検証データを含む基点のDBに変更後の初期化CLIを実行し、終了コード1とDB本体のSHA-256の一致を確認した。[DatabaseSchemaTests](Monetail.Api.Tests/DatabaseSchemaTests.cs)でも、旧列名を持つ認証・業務DBを初期化・ホスト起動時に拒否し、構造と保存値を保持することを確認する。
- [AuthDatabaseTests](Monetail.Api.Tests/AuthDatabaseTests.cs)と[AdminEnrollmentCodeReissueTests](Monetail.Api.Tests/AdminEnrollmentCodeReissueTests.cs)で認証参照・再送・招待コードの部分一意索引を検証する。既存の科目・支払方法・レシート・振替の実SQLiteテストで複合参照、CHECK・一意違反、一覧・履歴の実行計画とカーソル、書込再送・排他を検証する。実運用DBでの操作は検証範囲外。

## DB保存形式の標準化（工程1-B3）

- 基点 `02084a7` と変更後の実SQLiteで111スキーマ項目を照合した。8表で列型・列挙値CHECKの変更と12本の補助CHECKの廃止を確認し、PK・FK・索引・初期データは一致した。管理者・家計簿・再送記録を持つ旧構造のDBは初期化CLIが拒否し、DB本体のSHA-256は一致した。
- [実SQLiteの保存・再送](Monetail.Api.Tests/DatabaseSchemaTests.cs)で、業務IDと参照列の大文字D表記、標準の取引日時と公開APIの日時、enum/TEXT、数値と真偽値の型、SHA-256の32バイトBLOBを検証する。無変更PUTの条件付きINSERTと再送でも元の業務行・監査・成功記録を維持し、整合性・外部キーを確認する。
- [レシート一覧](Monetail.Api.Tests/ReceiptListFocusSecurityTests.cs)と[振替一覧](Monetail.Api.Tests/TransferListQueryPlanTests.cs)で、実SQLのGuid・ローカルDateTimeパラメーターと `EXPLAIN QUERY PLAN` の索引利用を確認する。月境界・同日時・フォーカス・継続カーソルは既存APIテストで検証する。
- UTC列は[認証セッション・登録コード](Monetail.Api.Tests/AuthDatabaseTests.cs)と[業務監査・再送記録](Monetail.Api.Tests/DatabaseSchemaTests.cs)、[振替](Monetail.Api.Tests/TransferSchemaTests.cs)を実SQLiteから再読込し、UTCのKind、小数秒、NULLを確認する。取引日時のKindはUnspecified。
- 2,232件と工程1-B3当初の2,211件の全列挙を、Theoryの引数と出現回数を含めて照合した。2,178件は表示名一致、32件は改名・承認済み制約に応じた期待値変更、22件は補助CHECKの廃止に伴う削除で、保存・再送検証を1件追加していた。削除した22件分の入力検証は[税率同期CLI](Monetail.Api.Tests/TaxRateSyncCommandTests.cs)の不正日付10件、[レシートAPI](Monetail.Api.Tests/ReceiptApiTests.cs)の取引日時6件・明細順位6件で確認する。非整数の順位はHTTPで指定できる不正型を使い、いずれも失敗時のDB非変更も検証する。
- [明細・振替のDB制約](Monetail.Api.Tests/ReceiptSchemaTests.cs)、[科目と税率のDB制約](Monetail.Api.Tests/CategoryTaxSchemaTests.cs)、[税率同期CLI](Monetail.Api.Tests/TaxRateSyncCommandTests.cs)で、確定済みの値域・期間・FK・列挙値とDecimal精度・NULLと0の区別を確認する。形式検証は各API・CLIの異常系で確認する。工程1-B2の構造のDBは非変更で拒否する。実運用DBでの操作は検証範囲外。

## Migrationの設計時実行環境（工程1-C）

[設計時ホストのスモーク](Monetail.Api.Tests/ef-design-time-smoke.sh)をLinuxでリポジトリのルートからBashで実行する（Python 3と `sha256sum` を使用）。CIの `api-foundation` でも実行する。ローカルツール復元・Debugビルド後に `dbcontext info` を実行し、接続設定なし・未存在ファイルの指定・既存の隔離SQLiteの指定で同じインメモリ設定を返すこと、DBの新規作成やファイルの変更がないことを確認する。

`dbcontext script` が出力したモデルのSQLを検証用のメモリ内で評価し、通常の `initialize-db` が作成したSQLiteと全111スキーマ項目および初期データを照合する。Identityのパスキー表、OpenIddictの表・デスクトップ公開クライアント、業務表が含まれ、Migration履歴表がないことを検証する。通常起動と初期化の回帰は既存のAPIテストと[Dockerスモーク](Monetail.Api.Tests/docker-smoke.sh)で確認し、ReleaseイメージにDesignパッケージが含まれないことも検査する。

## 認証ライブラリの独立化（工程1-A）

[AuthLibraryTests](Monetail.Api.Tests/AuthLibraryTests.cs)は、APIホストとCLI相当の登録の両方で基底・具象DbContextとOpenIddictの同一Scoped実体、別scopeの分離、Identityと業務の書込を含む実SQLiteの一括ロールバックを検証する。業務モデルを持たないホストでは、認証テーブル、管理者招待、認証画面、CSRF、OAuth Discoveryに加え、合成パスキーによる招待登録とログイン、本人情報取得、ログアウト後の旧セッションCookieの拒否までを同じホストで検証する。

[AuthDatabaseTests](Monetail.Api.Tests/AuthDatabaseTests.cs)・[HealthTests](Monetail.Api.Tests/HealthTests.cs)・[InitialMasterValidationTests](Monetail.Api.Tests/InitialMasterValidationTests.cs)・[DesktopOAuthTests](Monetail.Api.Tests/DesktopOAuthTests.cs)は、正常DBと未準備・不整合DBの起動条件、待受け開始後に構造照会を繰り返さないこと、稼働中に必要な保存先が失われた場合の503を確認する。Dockerスモークは未作成DBの起動拒否、明示初期化後の非root起動、発行されたライブラリとNOTICEを検査する。家計簿招待の許可された戻り先、別Origin・資格情報付き・クエリ付き・フラグメント付きの拒否はWebテストで確認する。

変更前のAPI（`3e029807`）と変更後が生成したSQLiteを比較し、`sqlite_schema` の114項目と固定初期データが一致した。変更前のAPIで発行した検証用CookieとOAuthトークンを使い、変更後で本人確認、トークン更新、業務データ読取・更新、再起動後の再利用、変更前APIへの切り戻しを確認した。`integrity_check` と `foreign_key_check` は各段階で成功した。Nodeの65件とCI補助のPython 101件も成功。CIの結果は[PR #275](https://github.com/k-o-a-b-c/monetail/pull/275)を参照する。

## 認証APIの共通HTTP境界（工程2-A）

- [DesktopOAuthTests](Monetail.Api.Tests/DesktopOAuthTests.cs)でCookie・Bearerとその併送、空・未対応のAuthorization、招待登録・自己登録を含むブラウザー専用経路、401のチャレンジ、認証DB障害、OAuthと認証共通IP枠・`Retry-After` を実HTTP・隔離SQLiteで確認する。[独立認証ホスト](Monetail.Api.Tests/AuthLibraryTests.cs)と[圧縮境界](Monetail.Api.Tests/DesktopOAuthCompressionTests.cs)も回帰対象とする。
- [PasskeyLoginTests](Monetail.Api.Tests/PasskeyLoginTests.cs)・[SelfRegistrationTests](Monetail.Api.Tests/SelfRegistrationTests.cs)でFetch Metadata・OriginとCSRFトークンの判定、事前拒否のチャレンジ非消費・DB非変更、固定HTTPSと信頼プロキシでのHSTS、HTTPのhealth、保護経路のセキュリティヘッダーを確認する。`/tax-rates` は保護対象として登録し、新規ルート自体の実装は後続とする。
- [Webテスト](Monetail.Api.Tests/registration-ui.test.js)で403後の本人情報、入力保持、別アカウントへの非引き継ぎ、再確認後の明示実行を検証する。ブラウザーと認証器の入出力は合成する。実配備のTLS・リバースプロキシおよび実認証器での操作は検証範囲外。

<a id="record-home-ownership"></a>

## 記録ホームの取得・マスタ更新の責務分離

[RecordHomeOwnershipTests](Monetail.Windows.Presentation.Tests/RecordHomeOwnershipTests.cs)の追加8件で、実Clientと合成HTTPを使い、両一覧の人物/支払方法取得の共有、片方の取消・ホーム中断/再開、破棄/Window終了と二重Dispose、旧応答/再生成、明示通知による両一覧名/共通フィルターの更新、検索・選択・表示位置の保持、API/セッション再構成後の取得を確認する。キャッシュ自体をホーム単体のDisposeで消さないことも確認する。既存の検索・ページング・編集・再送テストは維持する。

[StartupScenario](Monetail.WinUI.Smoke/StartupScenario.cs)の既存401＋接続再試行を、レシート/振替それぞれについて強化した。同じホーム/入力Page/モデル/実コントロールを保持し、接続再構成後の明示一覧再取得が新しいAPI/セッションと復帰済みの共有マスタを使い、入力を変更しないことを追加確認する。認証復帰自体の不要な一覧/詳細GET・自動書込なしの既存検証は変更しない。既存ReceiptListScenarioの管理画面でのマスタ再取得・名称反映・追加GETなし・選択保持・ログアウト破棄も維持する。

ローカルClient全1,210件・Presentation全205件（追加8件を含む）が成功。基点main `b61b773`の既存Windows全39シナリオ/995確認の成功を変更前結果として用いる。ソース`5eba367`の[Tests 45128332075](https://github.com/k-o-a-b-c/monetail/actions/runs/45128332075)が成功し、製品/検証用WinUI x64 Release・製品実起動、全39シナリオ/999確認（前半14/458、後半25/541）、個別3シナリオ、全件登録順照合・不正指定拒否・計測/撮影検証が成功した。両ビルド各5件の既存WUI2011を維持し、新規コンパイラー警告/エラーなし。今回の全件実行で既知のネイティブ停止/IME断続失敗は再発していないが、原因解消とは扱わない。git diff --check・C#構文・WinUI構造検査・文書内のローカル参照先検査も成功。以降は検証文書だけを更新し、同一入力の成功fingerprintを再利用する。最終CIは[PR #248](https://github.com/k-o-a-b-c/monetail/pull/248)へ記録する。途中の新規単体試験では、合成ストアがLoadごとに有効期限を変えて認証変更を起こしたことと、同じセッションの中断不能応答を待つテスト内の順序で失敗/停止した。固定の合成トークンと、旧応答の解放順を修正した。製品の認証判定・期待値・タイムアウトは緩和していない。最初のWindows CI [45128090496](https://github.com/k-o-a-b-c/monetail/actions/runs/45128090496)はClient全1,210件・Presentation全205件が成功し、WinUIビルドはRecordSearchStateにも必要なusingの削除でCS0246（続いてXAML WMC1509/9999）となった。該当usingを戻し、上記の再実行が成功した。

Linux環境から実WindowsのIME/高DPI/タッチを手動検証していない。既知の断続的なネイティブ停止0xC000027B/0xC0000005とIME失敗は対象外・原因未解決のままとし、再実行成功だけで解決済みとしない。責務・状態・依存・コード量の比較は[構成正本](../docs/architecture/winui.md#記録ホームの取得マスタ更新の所有者)を参照する。

<a id="management-mvvm-pr2"></a>

## 入力画面の標準Page化（Draft PR #246 / PR3）

既存EditorViewをReceiptEditorPage/TransferEditorPageへ直接置換し、同じVM/Client編集状態を利用する。レシート全体保存は引き続き無効。責務・状態・行数の比較は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#pr3入力pageへの移管)を参照する。

[RecordEditorLifecycleTests](Monetail.Windows.Presentation.Tests/RecordEditorLifecycleTests.cs)の追加8件で、既存ClientによるPOST/PUT/DELETE、不変要求と送信内容の明示再試行、409の区別・入力/旧revision保持、認証後の同じDraft/要求、レシートのマスタ失敗/再試行と未反映入力の保持、追加詳細GET/自動書込なし、二重解放を確認する。ローカルPresentation全197件と追加8件が成功し、Windowsの[Tests 45085891146](https://github.com/k-o-a-b-c/monetail/actions/runs/45085891146)でもClient全1,210件・Presentation197件が成功した。以降の同一入力はCIの成功fingerprintを再利用する。変更前はPR #244採用の[45021485046](https://github.com/k-o-a-b-c/monetail/actions/runs/45021485046)の成功結果を用いる。API/DB/Docker/旧Windows等の非変更対象も同じ既存CI選択に従い、構成合計3,882件を今回同時に全件実行した意味ではない。

[EditorPageLifetimeScenario](Monetail.WinUI.Smoke/EditorPageLifetimeScenario.cs)を`editor-page-lifetime`（9確認）として追加した。未訪問Page未生成、標準Frame/共通ヘッダー/左上戻る、通常離脱のPage/VM接続解除・空の遷移履歴、新しいホームPageと同じ一覧VM、再訪の新Page、実WM_CLOSEの連続要求と一つの確認・取消時の同じ入力を確認する。既存38シナリオを維持し、旧Window NameScope/常駐ダイアログ待機を現在のPage/必要時ダイアログへ変更した。ReceiptViewportScenarioは再生成ホームの実ListViewで同じVM/選択と縦横位置を、TransferSafetyScenarioの追加2ケース（4確認）は通常更新/保存して移動の成功後に一覧401となった場合のログイン維持・再保存/詳細GETなしを検証する。401/連続401/競合/結果不明/保存行探索/キーボード/IMEの期待値・タイムアウトは緩和しない。

最終製品/テストソース`896767d`の[Tests 45113343298・attempt 3](https://github.com/k-o-a-b-c/monetail/actions/runs/45113343298/attempts/3)が成功した。製品/検証用WinUI x64 Release・製品実起動、全39シナリオ/995確認、個別3シナリオ（input-controls/transfer-reauthentication/shell）、全件登録順照合、不正指定拒否、計測と4 PNG生成の検証が成功。前半14シナリオ/454確認は82.281秒、後半25/541は94.718秒で、各120秒上限を維持した。既存WUI2011は両ビルド各5件（移管したReceiptEditorPageの安定した操作バインド）で、新規警告/エラーなし。git diff --check（基点との差分全体）、C#構文・4 XML・構造検査・ローカル文書パス検査も成功。製品C#/XAMLは21,271→21,594行（+323）、MainWindowは1,969→1,413行（-556）。後続は検証文書だけを更新し、同一入力の成功fingerprintを再利用する。文書更新後の最終CIは[PR #246](https://github.com/k-o-a-b-c/monetail/pull/246)に記録する。

[45112685316](https://github.com/k-o-a-b-c/monetail/actions/runs/45112685316)では製品/検証用Release・起動と全39シナリオ/995確認（前半454/77.673秒、後半541/86.172秒）が成功し、末尾の登録順照合だけが失敗した。カタログを既存のプロセス順へ配置し直し、各プロセス内の実行順と検証条件は変えていない。先行[45090341402](https://github.com/k-o-a-b-c/monetail/actions/runs/45090341402)は38件まで進行後に120秒へ達したため、新設Page寿命と独立した人物削除/順序/順序再認証を前半へ配分した。2プロセス/各120秒、全件で各1回、個別指定と参加者復帰の反復対象を維持する。実IME試験は元のプロセスに残す。

途中の移管時失敗は、名前空間不足、解放済みホーム/未生成ダイアログへの参照、権限変更時の移設期待先ミス、Page接続前のXamlRootなしでのフォーカス取得だった。現在の所有者とLoadedを確認し、位置未成立を扱う。未確定日付の保持不一致は401前に発生しており、新たに追加していたLoaded時のフォーカス操作を撤去し、試験のFrame初回フォーカス確定を待ってから入力するよう修正した。共通busy前の補完抑止を増やす試行は取り下げ、製品のDateInputBoxの補完契約は変更しない。初回の追加単体試験ではfixtureの家計簿JSON/revision・所有者順序が不正で失敗し、実Clientの検証に合う架空データへ修正した。

[45111416352](https://github.com/k-o-a-b-c/monetail/actions/runs/45111416352)は明細メモの合成IME確定Enterでフォーカスが移る確認に失敗した（composing=False、保存済みメモ/明細は不変）。直前の同じ製品コードでは当該26確認が通過しており、原因未特定。期待値・製品FormKeyboardは変更しない。[45112089973](https://github.com/k-o-a-b-c/monetail/actions/runs/45112089973)は追加した保存後401試験のSettings操作直後に0xC000027Bで停止した。管理例外の詳細は残らず、既知の停止と同一原因とは断定しない。Page接続前にダイアログを開かないガードと入力前のLoaded待機を追加し、次の成功実行の記録では両ケースとも待機前はloaded=False/rootPresent=Falseだった。登録順修正後の[45113343298・attempt 1](https://github.com/k-o-a-b-c/monetail/actions/runs/45113343298/attempts/1)は親レシートメモの合成IME確定Enter（composing=False）で失敗し、同一ソースの[attempt 2](https://github.com/k-o-a-b-c/monetail/actions/runs/45113343298/attempts/2)は振替候補のTabで自由入力/候補キャッシュを保持する確認が失敗した。直前の全件成功と製品コード・プロセス内実行順は同一で、いずれも原因未特定。失敗ジョブだけを同条件で再実行し、成功/失敗を分けて記録する。これらの再実行成功を0xC000027B/0xC0000005・IMEの断続失敗の根本解消とは扱わない。

WinApp CLIはLinux環境にないため未実行。Windows CIのRelease/実起動/自動操作と既存Analyzer/構造検査で確認する。実Windows手動の物理IME・タッチ・高DPI/文字拡大・支援技術、実API/OAuth、ヒープによるGC回収計測は未実施。参照解除を実GC回収と同一視しない。

## 管理機能Page/MVVM分離（Draft PR #244 / PR2）

[PeopleManagementViewModelTests](Monetail.Windows.Presentation.Tests/PeopleManagementViewModelTests.cs)と[ManagementFeatureViewModelTests](Monetail.Windows.Presentation.Tests/ManagementFeatureViewModelTests.cs)で、Clientの入力検証/近傍エラー、生入力保持、作成Draft/requestId再送、行409の明示採用、順序/旧版/選択を保持する復帰、現在権限とCommand可否、支払方法の同じEditor/降格/人物対応変更後の所有者・同一作成要求の保持、招待の未完了Draftの通常移動時保持、所有者候補の差替え、破棄済み読取の遅延401と二重Disposeを確認する。既存の管理メニュー承認テストも維持する。Clientの業務状態・API/DBは変更しない。

[ManagementMvvmScenario](Monetail.WinUI.Smoke/ManagementMvvmScenario.cs)を独立シナリオ`management-mvvm`として追加する。人物Page内部へのWindow参照なし、未訪問ダイアログ未生成、未承認の遷移取消、通常キャンセルでの入力/参照解放、通常再訪の新Page/同VM、離脱済みログイン情報Pageの表示名購読解除、連続401の同一Page/VM/実入力コントロール・作成Draftと自動保存なしを確認する。既存36シナリオは維持し、旧CategoryListView/WindowのNameScope・private取得を、機能Page/必要時ダイアログの現在の所有者へ変更する。閉じた画面の取得だけを前提にせず、キャンセルは論理的な解放、401は一時非表示での保持を待つ。別本人/接続先への変更は解放済みコントロールを再取得せず、元VMの入力/順序の消去と画面参照の解放を確認する。未完了の招待発行を保持した取消中の401でも、取消確認だけ解放し同じ発行要求を手動再試行できることを確認する。条件・期待値・15秒待機/各プロセス120秒上限は緩和しない。


ローカルのPresentation全186件（追加18、失敗/skipなし）、構文検査・XML・構造検査・文書リンク・git diff --checkは成功。Windowsの[Client/Presentation成功ジョブ137168343444](https://github.com/k-o-a-b-c/monetail/actions/runs/45009447116/job/137168343444)でClient全1,210件・Presentation全186件が成功した。以降の両プロジェクトは不変のためCIのfingerprint再利用に従う。変更前はmain `e54a1c3`の[Tests 44972268742](https://github.com/k-o-a-b-c/monetail/actions/runs/44972268742)成功を採用し、API/DB/Docker/旧Windows/Windows実保存等の非変更部分は既存の成功記録を再利用する。構成合計3,871件を今回同時に全件実行した意味ではない。

途中のCIでは、必要時ダイアログのクラス名とx:Nameの衝突、旧行プロパティ参照、移設時のイベント引数型、旧常駐コントロール/閉じたダイアログ/並び替え領域を使い続けたテスト参照が失敗した。現在の所有者を取得し直すよう修正し、非表示と通常解放の完了を分けて待つ。科目Viewerへの降格後にホーム復帰を要求した移設時のテスト変更は取り消し、元の閲覧継続・変更不可の条件へ戻した。ログアウト失敗後にNavigationViewの選択がLogoutへ残る製品不整合も修正した。招待発行Draftを保持した取消中の401のダイアログ参照残りはコードレビューで発見し、取消だけ解放する回帰確認を追加した。追加した実ComboBoxItemの検証は[45008253299](https://github.com/k-o-a-b-c/monetail/actions/runs/45008253299)で失敗し、候補データの可否がUIへ反映されていないことを検出した。Viewが標準ComboBoxItemのIsEnabledへ反映し、候補/選択通知の購読を解放するよう修正した。新しい状態フラグや認可ルールは追加しない。[45008846873](https://github.com/k-o-a-b-c/monetail/actions/runs/45008846873)では支払方法の認証中降格で所有者の表示が本人へ変わる不整合を検出した。選択済み所有者を正本にして現在権限/人物対応で保存可否を判定し、同じEditor・降格・人物対応変更の3ケースを追加した。これらを既知の断続失敗と混同せず、修正後の別ソースで検証する。

[Tests 45007441533](https://github.com/k-o-a-b-c/monetail/actions/runs/45007441533)では変更していない振替候補の実キー入力が失敗した（focused=True、textMatches=False、draftMatches=False、foreground=True）。原因は未特定。次の[45007791390](https://github.com/k-o-a-b-c/monetail/actions/runs/45007791390)では同じ未変更の振替入力シナリオは通過したが、人物削除の解放済みPage取得で全体が失敗したため、元の操作ボタン参照で既存の無効状態を検証するよう修正した。入力試験の期待値/タイムアウト/製品IME処理は変更せず、成功回を原因解消とは扱わない。重複退避フラグ削減後の[45009953783・初回](https://github.com/k-o-a-b-c/monetail/actions/runs/45009953783/attempts/1)では、同じ未変更の振替候補試験のプレビュー表示/業務値分離の確認が別途失敗した。直前成功ソースとの差分は未訪問の管理4Pageだけで、この試験では管理Pageを生成しないことを確認し、条件を変えず失敗Windowsジョブだけ同一ソースで再実行した。[attempt 2](https://github.com/k-o-a-b-c/monetail/actions/runs/45009953783/attempts/2)でも同じ確認が失敗した。因果関係を特定できていないため、追加の4Pageフラグ削減は取り下げ、全37シナリオ成功を確認した製品/テスト内容へ範囲を戻した。実キー未反映とは別の失敗として扱い、原因未特定のままにする。既知の0xC000027B/0xC0000005も未解決のままとする。

移管XAML末尾の空白4行を除去した以外、最終の製品/テスト内容は`80c52726d422693a5104e01e31bdd8e6263a9534`と同一であり、[Tests 45009447116](https://github.com/k-o-a-b-c/monetail/actions/runs/45009447116)で製品/検証用WinUI x64 Release・製品起動・全37シナリオ/939確認、個別3シナリオ・全件照合・撮影・不正指定拒否・計測が成功した。両ビルドは各5件の既存WUI2011警告（ReceiptEditorView）・新規警告/エラーなし。新設management-mvvmの10確認、人物・科目・支払方法・参加者/招待の401/競合/権限、既存レシート/振替の復帰と一覧操作を含む。最終差分で末尾空白以外の製品/テストの同一性を確認し、後続の文書更新・取り下げコミットは既存CI選択/fingerprintの成功結果を再利用する。末尾整形後の最終CI結果は[PR #244](https://github.com/k-o-a-b-c/monetail/pull/244)を参照する。管理標準幅/狭幅/ダークの静止画を確認したが、900×620では一覧の可視領域が小さく、実機操作性は未検証。今回、行高・余白・共通ヘッダーの仕様は変更しない。


### 共通ヘッダーの家計簿切替・未保存順序（PR #244レビュー対応）

管理画面でも家計簿メニューを表示する。[ManagementOrderChangesTests](Monetail.Windows.Presentation.Tests/ManagementOrderChangesTests.cs)の3件で人物/科目/支払方法の開始時ID順との差分、元へ戻す操作、取消/再開始、認証復帰で基準を変更しないことと通知を確認する。[ManagementLedgerSwitchScenario](Monetail.WinUI.Smoke/ManagementLedgerSwitchScenario.cs)の`management-ledger-switch`（38確認）で、管理からメニューを開く/閉じる、現家計簿選択、別家計簿選択時の確認・取消・明示破棄、未変更/元へ戻した順序の確認省略、同一Page/並び順/選択の保持、自動保存なしを確認する。人物編集ダイアログ中/処理中の切替禁止、確認中の別遷移抑止、切替API失敗の保持、家計簿追加の取消、離脱後の古いメニュー非表示も含む。承認仕様の正本は[DEC-348補足](../docs/specs/winui/common/navigation.md#管理画面からの家計簿切替と未保存順序)とする。

ソース`dc660b4`の[Tests 45021485046](https://github.com/k-o-a-b-c/monetail/actions/runs/45021485046)が成功した。Client全1,210件・Presentation全189件（失敗/skipなし）、製品/検証用WinUI x64 Release・製品起動、全38シナリオ/977確認、個別3シナリオ・一覧照合・不正指定拒否・計測/撮影が成功。新シナリオは約5.55秒。両ビルド各5件の既存WUI2011（ReceiptEditorView）、新規警告・エラーなし。ローカルPresentation全189件・構造検査・git diff --checkも成功。新テスト初回は人物対応のfixtureが存在しない人物IDを指して2件失敗し、実Clientの検証に合うfixtureへ修正後3件/全189件が成功した。製品条件・期待値・待機時間は緩和しない。

API/DB等の非変更入力は既存CIの成功fingerprintを再利用する。今回のWindows実行に既知の候補/IMEの断続失敗や0xC000027B/0xC0000005の記録はないが、原因解消とは扱わない。後続の検証文書更新は同一製品/テスト入力の成功を再利用し、最終コミットのCIはPRへ記録する。

WinApp CLIはこのLinux環境にないため未実行。Windows CIの製品/スモークRelease・実起動と自動操作、既存Analyzer/構造検査で検証する。実API/OAuth、実Windowsでの物理IME・マウス/タッチ・高DPI/文字拡大・支援技術の手動操作、ヒープ計測によるGC回収確認は未実施。

## Shell・記録/管理Page境界（Draft PR #231 / PR1）

[WorkspaceViewModelTests](Monetail.Windows.Presentation.Tests/WorkspaceViewModelTests.cs)の追加4件は、既存RecordSearchStateを用いた共通検索/未確定入力/年月検証、選択・表示位置の維持、中断/再開・破棄後の古い応答拒否/二重破棄、Shell承認付きの管理選択をUIなしで確認する。[WorkspacePageScenario](Monetail.WinUI.Smoke/WorkspacePageScenario.cs)を既存connection-flowへ組み込み、未訪問Page未生成、通常離脱時のVM/内容接続解除、再訪時の新Page/同VMと検索下書き・追加GETなしを確認する。

既存36シナリオは維持する。Receipt/TransferNavigationScenarioは、非表示旧PageのNameScopeを検索する代わりに離脱前のリング/通知を捕捉し、Pageが存在しない間は既存VMの行/選択、復帰後は新Pageの実ListViewと縦横位置を検証する。未訪問の非表示ログアウトメニューを直接選ぶ試験は、既存LogoutAsyncによる同じ未保存確認の取消を検証する。アカウント操作可否は編集離脱後に実際の管理Pageで確認する。ReceiptRecoveryScenarioは既存401復帰の同一入力/モデル/コントロール確認に、同じRecordHomePageの保持を加える。全画面の競合・再送・結果不明・管理401・IME/キーボード・保存後focusの条件/タイムアウトは緩和しない。

構成・計測・PR2/3の未実装境界は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#shellpagemvvm統合の3pr計画pr1--draft-pr-231)を参照する。管理詳細/入力Viewと既存ダイアログはWindow所有が残り、全画面の必要時生成/MVVM完了とは扱わない。

ローカルReleaseでClient全1,210件・Presentation全168件（追加4、失敗/skipなし）が成功。Windows上のClient/Presentationは同一fingerprintの[成功ジョブ136970208928](https://github.com/k-o-a-b-c/monetail/actions/runs/44944967852/job/136970208928)を再利用する（当該実行全体は後続のpushで取消されたが、このジョブは完了・成功）。変更前はmain `e74c241`の[Tests 44940338238](https://github.com/k-o-a-b-c/monetail/actions/runs/44940338238)成功を採用し、API/DB/Docker/旧Windows/Windows実保存等の非変更部分はCI選択と成功fingerprintに従う。

最終ソース`b878178`の[Tests 44948027313](https://github.com/k-o-a-b-c/monetail/actions/runs/44948027313)が成功した。製品/検証用WinUI x64 Release（既存WUI2011警告29件ずつ・新規警告/エラーなし）、製品起動、全36シナリオ/923確認（connection-flow168）、個別3シナリオ、全件照合・撮影・不正指定拒否・計測が成功。先行ソース`044d833`の[Tests 44946603397](https://github.com/k-o-a-b-c/monetail/actions/runs/44946603397)も全件成功し、以降の製品差分は移管したC#行と新規スタイル辞書の空行の書式のみで、Roslynトークン列とXMLの要素/属性/値の一致を確認した。成功成果物のホーム・管理標準/狭幅/ダークの撮影を確認した。構造検査・C#構文検査・XML・ベースorigin/mainとの差分全体のgit diff --checkも成功。

途中の失敗は、[初回44943791475](https://github.com/k-o-a-b-c/monetail/actions/runs/44943791475)の振替読込通知の構文漏れ、[44944280939](https://github.com/k-o-a-b-c/monetail/actions/runs/44944280939)のnull参照元に対する一覧接続解除不足、[44945227264](https://github.com/k-o-a-b-c/monetail/actions/runs/44945227264)のnullable通知のx:Bindフォールバック不足だった。Page内で一覧購読を明示解除し、既存共通部品と同じFallbackValueを設定した。新設の再訪試験は[44945695539](https://github.com/k-o-a-b-c/monetail/actions/runs/44945695539)で失敗し、検索入力を標準のTwoWay/PropertyChangedへ統一するとともに、VM反映/Loaded成立を明示して確認した。旧常駐Page/privateフィールドを前提とした試験の参照先漏れも移設先へ修正した。表示/入力/再送の期待値やタイムアウトは緩和していない。

最初のローカルClientコマンドはrestore前のassets欠落とサンドボックスのMSBuild IPC制限によりテスト開始前に停止した。restore/実行条件を整えて上記1,210件が成功した。ローカルのNU1900はNuGet脆弱性メタデータ取得のネットワーク制限であり、Windowsビルドの新規警告ではない。

最終成功実行では既存IME確認も通過し、0xC000027B/0xC0000005の記録はない。既知の断続的ネイティブ停止・IME失敗は原因未特定のままであり、再実行成功を原因解消とは扱わない。WinApp CLIはこの環境にないため未実行。公式Frame/Pageパターン、既存WinUIAnalyzer、Windows CIのビルド/実起動と自動入力で代替検証した。実API/OAuth・実Windows手動操作・物理IME/タッチ・高DPI/文字拡大・スクリーンリーダーは未実施。

## 認証失敗・再試行の所有（PR #230）

[AuthenticationFlowScenario](Monetail.WinUI.Smoke/AuthenticationFlowScenario.cs)へ、管理画面での接続先変更失敗から同じ候補への再試行（旧設定/認証情報保持、専用FailurePage、共通busy、重複拒否、検証後だけ保存/トークン消去、元トークンの非送信）と、OAuth成功後の家計簿取得503から保存認証を再検証して復帰する経路（ブラウザー再起動なし、家計簿再取得、成功後の購読/認証フロー解放）を追加する。既存ConnectionScenario/FailurePageScenario/StartupBoundaryScenarioの起動・通常業務10種類の失敗分類・再試行・取消・10秒期限・通信障害時の認証保持と、全画面の401復帰/未保存保護/遅延応答拒否は維持する。StartupScenarioの未承認失敗画面遷移試験は、削除したReportFailureの代わりに認証実行境界で既存ApiConnectionExceptionを発生させ、元モデル・入力・表示を保持することを確認する。再設定読込試験も認証フローの内部再開を使用する。

ローカルReleaseの関連Client82件（家計簿・セッション・OAuth・保存、失敗/skipなし）、構造検査・git diff --checkは成功。変更前はmain `8fb832d`の[Tests 44903042526](https://github.com/k-o-a-b-c/monetail/actions/runs/44903042526)成功を採用する。非変更のClient/Presentation/API/DB/Docker/旧Windows/Windows実保存等はCI選択・同じfingerprintの成功結果を再利用する。

初回ソース`2329d6f`の[CI 44903905984](https://github.com/k-o-a-b-c/monetail/actions/runs/44903905984)では製品/検証用Releaseビルド（各29件の既存WUI2011警告・0エラー）と接続先候補の追加3確認が成功した後、新規OAuth後の503期待メッセージが誤っていたため失敗した。既存MonetailApiClientはこの家計簿APIの503をApiConnectionExceptionとして扱うため、期待値を従来の接続失敗文言へ訂正した。製品の分類・通知文・認証保持・タイムアウトは変更していない。

ソース`c895074`の[CI 44904312534・初回](https://github.com/k-o-a-b-c/monetail/actions/runs/44904312534/attempts/1)では、両Releaseビルド（各29件の既存WUI2011警告・0エラー）、connection-flow全163確認、先行プロセスの401/編集復帰が成功した。後続の既存レシート一覧試験で0xC000027B（-1073741189）により停止。直前のui-invokeはReceiptViewportScenario:155のReceiptBack（UIスレッド、Loaded/Root/Host/Enabled=True、Size=False、InvokeはReturnedまで記録）、runtime-errorは空だった。原因未特定のため無関係な修正・期待値/タイムアウト変更は行わず、失敗Windowsジョブだけを同一コミットで1回再実行した。新規試験の503文言誤認による失敗とは区別する。

最終ソース`c895074`の[CI 44904312534・再実行](https://github.com/k-o-a-b-c/monetail/actions/runs/44904312534/attempts/2)は成功。製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/905確認（connection-flow163、追加5確認）、個別3シナリオ・全件照合・撮影・不正指定拒否・計測が成功した。成功実行では既存IME確認も通過し、0xC0000005/0xC000027Bは記録されていないが、過去の原因解決とは扱わない。ビルド後のWinUIレビューで、共通catch順・文言・認可反映/401退避とbusy/finally、フローの終了/取消・Page同一性を維持し、ShowError/SetOperationsEnabledの処理本体、API/DB/Client契約を変更していないことを確認した。

責務・コールバック/公開面/状態/コード量と案の比較は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#runasyncと認証失敗の責務pr-230)を参照する。XAML/新しいUI API・外部ライブラリは追加していない。WinApp CLIは環境にないため未実行。実API、実ブラウザーのパスキー、物理Windows手動IME/タッチ・高DPI・スクリーンリーダーは未検証。既存の断続的なIME/ネイティブ停止の原因を解決したとは扱わない。

## ShowPageのホーム復帰Task（PR #229）

[HomeResumeScenario](Monetail.WinUI.Smoke/HomeResumeScenario.cs)を既存のreceipt-navigation/transfer-navigationへ追加した。同一ホームでの重複開始防止、表示前に中止した復帰、連続離脱/復帰、旧取得の遅延成功が最新の所有者・表示行・表示位置復元の保留を変更しないこと、初回/再開時の503と予期しない例外の表示先、即時認証失効後の一覧破棄、Window終了後の遅延失敗を確認する。中断不能な結果はVM取得デリゲートで再現し、認証HTTPの直列化とは分離する。実HTTPの中断/同一条件・カーソル再開、選択/非先頭スクロール維持と重複行なしの既存確認は変更しない。既存401/連続401・元の実コントロール保持・未保存保護・IMEの確認も維持する。

ローカルReleaseの関連Presentation22件とClient474件は成功（失敗/skipなし）。最初のPresentation実行は隔離環境のVSTest IPC拒否で中止したため、同じコードを実行可能な権限で再実行した。ローカル復元のNuGet脆弱性情報取得には接続不能のNU1900が残り、Windows CIのビルド警告とは区別する。構造検査・文書ファイルリンク・git diff --checkは成功。

最終ソース`45eb8e5`の[CI 44895795846](https://github.com/k-o-a-b-c/monetail/actions/runs/44895795846)は初回で成功。製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/900確認（receipt-navigation/transfer-navigation各17確認）、個別3シナリオ・全件照合・撮影・不正指定拒否・計測が成功した。追加確認は計16件。成功実行では既存IME確認も通過し、0xC0000005/0xC000027Bの記録はないが、過去の原因解決とは扱わない。ビルド後のコードレビューで、ShowPageの同期ガード、VMの通常Failure/401経路、取消後の旧UI更新拒否、終了時解放を確認した。RunAsync/ShowError/AuthenticationFlow、API/DB/外部ライブラリは変更していない。

変更前のmain `c6d97ba`の[Tests 44883487959](https://github.com/k-o-a-b-c/monetail/actions/runs/44883487959)は既存receipt-memosで失敗している（ReceiptMemoのIME確定Enter、focus=ReceiptCategoryChoice、composing=False、保存済みメモは不変）。無関係な製品/試験条件やタイムアウトは変更しない。先行PR #228の[成功CI 44872802755](https://github.com/k-o-a-b-c/monetail/actions/runs/44872802755)と区別し、最新mainの全件成功とは扱わない。非変更のClient/Presentation/API/DB/Docker/旧Windows/Windows実保存等はCI選択・同じfingerprintの成功記録を再利用する。

初回ソース`66a789e`の[CI 44893606481](https://github.com/k-o-a-b-c/monetail/actions/runs/44893606481)では製品ビルド成功後、新規試験のDTO名前空間不足でスモークビルドが失敗し、既存Transport名前空間の指定へ修正した。`00cb9b3`の[CI 44893891025](https://github.com/k-o-a-b-c/monetail/actions/runs/44893891025)は両ビルドが成功したが、新規試験が同じClientSessionのHTTPを並列実行できると誤って仮定し、transfer-navigationの再開待機で失敗した。ClientSessionの既存認証ゲートは要求全体を直列化するため、遅延結果の競合だけをVM取得デリゲートで再現する方式へ修正した。製品の認証ゲート、期待値、待機期限は変更しない。途中の試験修正中の旧CIは新コミットにより中止されており、成功として数えない。

ソース`4dc0705`の[CI 44894452227・初回](https://github.com/k-o-a-b-c/monetail/actions/runs/44894452227/attempts/1)は両Releaseビルド（各29件の既存WUI2011警告・0エラー）が成功した後、新規navigation試験の前に既存レシート一覧試験で0xC000027B（-1073741189）により停止した。直前のui-invokeはReceiptViewportScenario:155のReceiptBack（UIスレッド、Loaded/Root/Host/Enabled=True、Size=False、InvokeはReturnedまで記録）で、runtime-errorは空。原因未特定のため、製品/試験条件は変えず失敗Windowsジョブだけを同一コミットで再実行した。この停止と既存IME失敗は、新規試験の不備による失敗と区別する。同じソースの再実行では追加した遅延競合4確認が成功した後、新規503試験が読込中用InitialNoticeを失敗表示と誤認して失敗した。既存XAMLどおりInitialFailureを検証するよう取得先を訂正し、製品表示や期待するエラー状態は変更しない。続く`d34c396`の[CI 44895326713](https://github.com/k-o-a-b-c/monetail/actions/runs/44895326713)では新規競合/503/予期しない例外/即時401の7確認が成功した後、終了試験が閉鎖後に消去されたNameScopeからErrorNoticeを検索して失敗した。終了前に通知コントロールを取得し、同じ参照で表示不変を確認する方式へ訂正した。

WinApp CLIは環境にないため未実行。今回新しいWinUI API/XAMLは追加せず、既存VM/Viewの復帰・標準の.NET Taskを使用する。実API、物理Windowsでの手動IME/タッチ・高DPI・スクリーンリーダーは未検証。過去の断続的IME/ネイティブ停止の原因解決とは扱わない。責務・状態/コード量の比較は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#showpageのホーム復帰taskpr-229)を参照する。

## 起動・認証フローの寿命分離（PR #228）

[AuthenticationFlowScenario](Monetail.WinUI.Smoke/AuthenticationFlowScenario.cs)を既存connection-flowへ追加した。保存認証/OAuthから業務画面への引き渡しで認証フロー・Frame/Page・7購読・取消元/再試行を解除すること、ログアウト後の新規フローと再ログイン、終了済みフローの操作拒否、ブラウザー待機/認証確認中の離脱と遅延結果拒否、接続先保存後の遅い認証確認の取消、認証後の作成Pageが別ホストを使うことを確認する。強制GCによる回収証明ではなく、恒久参照と購読の解除・非同期処理の終了を検証する。既存[StartupScenario](Monetail.WinUI.Smoke/StartupScenario.cs)は未承認の接続設定/ログイン/失敗画面への遷移拒否を維持し、レシート/振替の401マスタ復帰後に認証フローが残らないことも確認する。その他のPage試験は新しい所有者/名前空間へ取得先だけを変更し、既存の表示・操作・認証・編集保持条件を維持する。

ローカルReleaseの関連Client82件（家計簿・セッション・OAuth・保存、失敗/skipなし）、構造検査・git diff --checkは成功。最終ソース`a667711`の[Tests 44872802755](https://github.com/k-o-a-b-c/monetail/actions/runs/44872802755)は初回で成功し、製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/884確認（connection-flow158）、個別3シナリオ・全件照合・撮影・不正指定拒否・計測が成功した。初期ソース`97e71e7`の[Tests 44872241846](https://github.com/k-o-a-b-c/monetail/actions/runs/44872241846)も成功。その後、接続先保存後の認証確認をフローの読取寿命へ統一して回帰試験を追加し、最終ソースを確認した。今回のCIは失敗/再実行なし。

変更前はmain `3c9da94`の[push Tests 44865122243](https://github.com/k-o-a-b-c/monetail/actions/runs/44865122243)成功を採用する。非変更のClient/Presentation/API/DB/Docker/旧Windows/Windows実保存等はCI選択・同じfingerprintの成功結果を再利用し、今回の新規実行件数へ加算しない。責務・状態/依存/コード量と増分の理由は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#起動認証フローの寿命分離pr-228)を参照する。RunAsyncの通常業務エラー分類、OpenDestinationAsyncの家計簿/編集復帰順、Clientの認証/保存形式、API/DB/タイムアウトの契約を維持する。

今回の成功実行では既存IME確認を含めて通過し、0xC0000005/0xC000027Bは記録されていない。過去の断続的なIME/ネイティブ停止の原因解決とは扱わない。WinApp CLIは環境にないため未実行。実API接続、実ブラウザーのパスキー、物理Windowsでの手動IME/タッチ・高DPI・スクリーンリーダーは未検証。既存レシート保存APIの画面接続は未実装のままで、401復帰も今回の画面・合成HTTP経路の確認と区別する。

## 家計簿作成Page・所属更新・ログアウト（PR #227）

[LedgerCreatePageScenario](Monetail.WinUI.Smoke/LedgerCreatePageScenario.cs)を既存connection-flowへ追加し、未訪問Page/旧Grid/内部入力の未生成、所属0件/追加の表示差、名前Enterは作成せずフォーカス移動・Shift+Tab・Tab・Ctrl+Enter、所属確認0件の同一Page/入力/作成draft保持と補足結果、所属確認通信失敗時の認証/入力保持、更新中の二重操作拒否、ログアウト成功/失敗、同名再試行requestId保持と作成後の直接ホーム、更新後1件/複数/有効な最終家計簿への遷移、実メニューからの追加/キャンセル/再訪、更新中のPage離脱/Window終了と遅延応答拒否・4購読/Frame解放を検証する。既存connection-flowの作成入力検証/通信失敗/再試行と、既存36シナリオの401編集復帰・未保存保護・IME確認は維持する。

ローカルReleaseの関連Client77件（家計簿・セッション・OAuth・保存）、XML・構造検査・git diff --checkは成功。訂正ソース`bee2788`の[Tests 44851502962・再実行](https://github.com/k-o-a-b-c/monetail/actions/runs/44851502962/attempts/2)が成功。製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/866確認（connection-flow140、追加21）、個別3シナリオ・全件照合・撮影・不正指定拒否・計測が成功した。変更前はmain `fdcb28a`の[push Tests 44847274137](https://github.com/k-o-a-b-c/monetail/actions/runs/44847274137)成功を採用し、Client/Presentation/API/DB/Docker/旧Windows/Windows実保存等の非変更部分はCI選択・同じfingerprintの成功結果を再利用する。当時の画面契約は[所属0件の作成仕様](https://github.com/k-o-a-b-c/monetail/blob/89381ce9787bb9d9ef535ef8eaefa1192a89f071/docs/specs/winui/features/ledger-onboarding.md#所属0件の家計簿作成画面)、責務・状態/コード量の比較は[WinUI構成](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#家計簿作成pageと所属更新)を参照する。

初回の[Tests 44850991661](https://github.com/k-o-a-b-c/monetail/actions/runs/44850991661)は、新規試験で作成ボタン上のShift+Enterが前の欄へ移動すると誤認し、待機に失敗した。既存FormKeyboardはボタン上のEnterを標準の実行操作へ委ねるため、製品動作は変えず試験をShift+Tabへ訂正した。訂正ソース`bee2788`の[Tests 44851502962・初回](https://github.com/k-o-a-b-c/monetail/actions/runs/44851502962/attempts/1)では追加のPageケースを含むconnection-flow140確認と先行プロセス343確認が成功したが、既存の後続プロセスがレシート一覧試験中に終了コード0xC000027B（-1073741189）で停止した。直前のui-invoke診断はReceiptViewportScenarioのReceiptBack操作（UIスレッド、Loaded/Root/Host/Enabled=True、Size=False、InvokeはReturnedまで記録）で、runtime-errorは空。原因未特定のため無関係な製品・試験条件は変更せず、失敗Windowsジョブだけを同一コミットで1回再実行して成功した。再実行成功だけで原因解決とは扱わない。

ビルド後のWinUIレビューでは、旧作成用5コントロールとWindowからの内部名前参照がなく、Pageの4通知/公開フォーカスメソッドだけを使用すること、既存FormKeyboard・作成draft・LogoutAsync・401保持・API/DB契約を維持していることを確認した。XML・構造検査・文書リンク・git diff --checkも成功。最終成功実行では0xC000027B/0xC0000005は記録されていないが、過去の原因解決とは扱わない。WinApp CLIは環境にないため未実行で、既存のFrame/Page・FormKeyboardと実製品ビルドで代替確認した。実API接続、実Windows手動操作、物理IME/タッチ、高DPI・スクリーンリーダーは未検証。

### PR #227の最終表示・検証仕様

[当時の作成仕様](https://github.com/k-o-a-b-c/monetail/blob/89381ce9787bb9d9ef535ef8eaefa1192a89f071/docs/specs/winui/features/ledger-onboarding.md#所属0件の家計簿作成画面)に合わせ、[LedgerCreatePresentationScenario](Monetail.WinUI.Smoke/LedgerCreatePresentationScenario.cs)を既存作成Page試験へ追加する。確定文言と2モードの表示、空白のみ/101文字の欄下エラーとInfoBar非使用、100文字への修正によるエラー解除・requestId未生成、共通IME合成ガード、狭幅/2倍文字サイズの模擬表示と縦スクロール、入力ラベル/HelpText/LiveSettingを確認する。既存[ConnectionScenario](Monetail.WinUI.Smoke/ConnectionScenario.cs)も欄下エラーを期待し、APIエラーは引き続き共有InfoBarを確認する。[LedgerCreatePageScenario](Monetail.WinUI.Smoke/LedgerCreatePageScenario.cs)は所属確認0件の補足結果、通信失敗/再確認開始時の結果クリア、右上24pxの共通ProgressRing・Page無効化・Page内Ringなしを追加確認する。

[LedgerWorkspaceTests](Monetail.Windows.Client.Tests/LedgerWorkspaceTests.cs)へ純粋な名前検証と既存draftの0/1/100/101文字での一致、Unicode空白/UTF-16境界を追加。入力検証はLedgerCreationDraft.ValidateNameへ一本化し、正規化・メッセージ・requestId・HTTP契約は変更しない。ローカルReleaseの関連Client82件（失敗/skipなし）、XML・構造検査・文書リンク・git diff --checkは成功。最終仕様ソース`f0bed95`の[Tests 44860332070](https://github.com/k-o-a-b-c/monetail/actions/runs/44860332070)は初回で成功。製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/874確認（connection-flow148）、個別3シナリオ・全件照合・撮影・不正指定拒否・計測が成功した。[Client/Presentationジョブ136712050636](https://github.com/k-o-a-b-c/monetail/actions/runs/44860332070/job/136712050636)でClient全1,210件・Presentation全164件が成功した。変更前は仕様文書コミット`422dd6b`の[Tests 44856943175](https://github.com/k-o-a-b-c/monetail/actions/runs/44856943175)成功を採用する。

今回の最終仕様ソースは再実行なし。初期Page実装時の試験不備とネイティブ停止の記録は上記へ残し、原因未特定の停止が解決したとは扱わない。今回の成功実行にIME失敗・0xC000027B/0xC0000005の記録はない。ビルド後レビューで4通知・既存requestId/認証/処理中UI・イベント寿命を維持し、欄下エラーと正常な0件結果だけをPage表示へ追加したことを確認した。API/DB/外部ライブラリ/新規VM・Serviceの変更なし。実API、実Windows手動操作、実OSの文字倍率設定、物理IME/タッチ、高DPI・High Contrast・実スクリーンリーダーは未検証。模擬フォント拡大/共通IMEガード/アクセシビリティメタデータの自動確認と区別する。WinApp CLIは環境にないため未実行。

## 家計簿の明示選択（PR #226）

PR #225統合後の正本に従い、[LedgerWorkspaceTests](Monetail.Windows.Client.Tests/LedgerWorkspaceTests.cs)の履歴なし0/1/複数を更新し、open-last→所属GETだけで行き先情報を返し、自動の開くPOSTや最終選択変更を行わないことを厳密な要求列で検証する。有効な最後の家計簿は追加の一覧/開く要求なしで表示する確認を維持する。無効な前回選択からは現在の所属一覧を返し、明示的なOpenAsyncだけで対象POSTを送る。不要となった自動オープン失敗時の404再取得3ケースを削除し、所属一覧の503/429時の認証保持と、認証失効時に家計簿を開かず失効を返す3ケースを追加した。

[StartupBoundaryScenario](Monetail.WinUI.Smoke/StartupBoundaryScenario.cs)は0件は作成・1件以上は選択を確認し、所属1件でも未選択・開く無効で開始し、選択だけでは通信せず、開くの明示操作で1回だけ送信することを検証する。[LedgerChoiceScenario](Monetail.WinUI.Smoke/LedgerChoiceScenario.cs)の明示オープン404/認証失効を所属1件にも拡張し、404で一覧を自動再取得せず、選択と再操作可能状態を維持する。既存の401編集保持・通信失敗/再試行・10秒期限・Window/Page寿命の確認は維持する。

ローカルReleaseの関連Client77件（家計簿・セッション・OAuth・保存）、構造検査・git diff --checkは成功。ソース`184f871`の[Tests 44844043974・再実行](https://github.com/k-o-a-b-c/monetail/actions/runs/44844043974/attempts/2)が成功。Client全1,205件・Presentation全164件（失敗/skipなし）、製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/845確認（connection-flow119）、個別3シナリオ・全件照合・撮影・不正指定拒否・計測が成功した。変更前はmain `ecbeaaa`の[push Tests 44843593510](https://github.com/k-o-a-b-c/monetail/actions/runs/44843593510)成功を採用する。API/DB/Docker/旧Windows/Windows実保存等の非変更部分はCI選択・同一fingerprintの成功結果を再利用する。当時の選定仕様は[認証後の画面遷移](https://github.com/k-o-a-b-c/monetail/blob/89381ce9787bb9d9ef535ef8eaefa1192a89f071/docs/specs/winui/features/ledger-onboarding.md#認証後の画面遷移)、実装構成は[WinUI構成](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#起動認証復帰の調停と通常業務の失敗通知)を参照する。

[初回のWindows CI](https://github.com/k-o-a-b-c/monetail/actions/runs/44844043974/attempts/1)は、家計簿選択を含むconnection-flow119確認が成功した後、既存receipt-memosのReceiptMemoでIME確定Enter後のフォーカス移動を検出して失敗した（focus=ReceiptCategoryChoice、composing=False、保存済みメモ不変）。同じ診断は過去にも発生しており、今回メモ/IMEの製品・試験コードは変更していない。失敗Windowsジョブだけを同一コミットで1回再実行して成功した。期待値・タイムアウトは変更せず、原因は未特定で、再実行成功だけで解決とは扱わない。

ビルド後のWinUIレビューで、Window/既存View/API/DB/認証処理に製品差分がなく、選択・開く操作・401保持の既存経路を使うことを確認した。XML・文書リンク・構造検査・git diff --checkも成功。最終成功実行に0xC0000005の記録はないが、過去の原因解決とは扱わない。WinApp CLIはこの環境にないため未実行。新しいXAML/UI APIは導入していない。実API接続、実Windows手動操作、物理IME/タッチ、高DPI・スクリーンリーダーは未検証。

## 起動・認証復帰と通常業務の境界整理（PR #224）

[StartupBoundaryScenario](Monetail.WinUI.Smoke/StartupBoundaryScenario.cs)を既存connection-flowへ追加し、履歴なし・所属0/1/複数の行き先と要求順、通常業務の家計簿404/403/429/入力不備・科目/支払方法/人物業務エラー・通信/保存障害が共有通知へ進むこと、認証/家計簿/retryを保持して再送やFailurePage表示を行わないことを確認する。[StartupScenario](Monetail.WinUI.Smoke/StartupScenario.cs)の401レシート/振替復帰では、通常のopen-last/所属一覧より編集復帰が優先される条件も追加した。未保存入力・旧revision・同じモデル/実コントロールの保持、連続401・マスタ再取得・不要な詳細GET/自動保存なしの既存確認は維持する。

PR #224時点の所属1件自動選択・404再取得の3ケースは、PR #225の確定仕様変更により廃止した。現在の[LedgerWorkspaceTests](Monetail.Windows.Client.Tests/LedgerWorkspaceTests.cs)は、下記PR #226の明示選択と取得失敗/認証失効を検証する。

ローカルReleaseの関連Client77件（家計簿・セッション・OAuth・保存）、構造検査・文書リンク・git diff --checkは成功。ソース`6258d73`の[Tests 44829690209](https://github.com/k-o-a-b-c/monetail/actions/runs/44829690209)は初回で成功した。製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/840確認（connection-flow114）、個別3シナリオ・全件照合・撮影・不正指定拒否・計測が成功。ソース`6258d73`の[Client/Presentationジョブ136611302672](https://github.com/k-o-a-b-c/monetail/actions/runs/44829690209/job/136611302672)でClient全1,205件・Presentation全164件が成功（失敗/skipなし）。基点main `5afcee1`の[push Tests 44820225020](https://github.com/k-o-a-b-c/monetail/actions/runs/44820225020)を変更前成功記録として採用し、API/DB/Docker/旧Windows/Windows実保存等の非変更部分はCI選択・同一fingerprintの成功結果を再利用する。責務・依存/メソッド/フィールド/コード量の比較は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#起動認証復帰の調停と通常業務の失敗通知)を参照する。

今回のCIは再実行なし。既存receipt-memosを含むIME確認も成功し、0xC0000005の記録はない。過去の断続的なIME/アクセス違反の原因解決とは扱わず、それらの対策・期待値/タイムアウト変更は混ぜていない。WinUIレビューでは通常業務7 partialの差分が未使用引数の除去のみで処理本体が不変であること、認証/権限のcatch順・通知文・busy/finally・取消/Frame同一性・復帰順と編集保持処理が不変であることを確認した。

WinApp CLIはこの環境にないため未実行。XAML・新しいUI APIは変更/導入していない。実API接続、実Windows手動操作、物理IME/タッチ、高DPI・スクリーンリーダーは未検証。

## 接続失敗画面のPage化（PR #223）

[FailurePageScenario](Monetail.WinUI.Smoke/FailurePageScenario.cs)を既存connection-flowへ追加し、未訪問Page/旧Gridの未生成、表示と3操作/AutomationId、Tab/Shift+Tab、連続失敗と再試行成功、二重再試行防止、接続先変更・取消後の再訪・終了時のイベント/Frame解放、通信失敗時の保存認証保持を検証する。[StartupScenario](Monetail.WinUI.Smoke/StartupScenario.cs)は振替/レシート双方の401退避中に接続失敗を挟み、同一モデル・実コントロール・未確定入力を保って再試行し、マスタ取得後に復帰することと詳細GET/自動保存がないことを確認する。未承認の編集中Page遷移は引き続き拒否する。既存36シナリオ・10秒期限・認証失効/通信障害の区別・401復帰・選択/スクロール・IMEの確認を維持する。責務・状態/直接参照/コード量の比較は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#接続失敗pageの生成解放)を参照する。

ローカルReleaseのOAuth/セッション/保存の関連Client56件、構造検査・XML・git diff --checkは成功。最終ソース`46f05e1`の[Tests 44807453835・再実行](https://github.com/k-o-a-b-c/monetail/actions/runs/44807453835/attempts/2)が成功。製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/827確認（connection-flow101）、個別3シナリオ・全件照合・撮影・不正指定拒否・計測が成功した。基点main `6a6c0c8`の[push Tests 44804115524](https://github.com/k-o-a-b-c/monetail/actions/runs/44804115524)成功を基準とし、非変更のClient全1,202件・Presentation全164件・Windows保存/API/DB等はCIのfingerprintによる成功記録を再利用する。

最終ソースの[初回CI](https://github.com/k-o-a-b-c/monetail/actions/runs/44807453835/attempts/1)は、既存receipt-memosのReceiptMemoで「IME変換確定Enterはフォーカス移動しない」の確認が失敗した（focus=ReceiptCategoryChoice、composing=False、保存済みメモは不変）。同じ実行のFailurePage・401復帰の追加確認は成功している。メモ/IMEの製品・試験コードは変更しておらず、期待値・タイムアウトを緩めない。原因は未特定であり、同一コミットの失敗Windowsジョブ再実行が成功しても原因解決とは扱わない。

最初のソース`94f9735`の[Tests 44806455024](https://github.com/k-o-a-b-c/monetail/actions/runs/44806455024)も全36シナリオ/827確認まで成功した。その後の表示属性（メッセージの16pt・補助文字色）の修正を含む最終ソースでは上記IME失敗が1回発生し、コードを変更せず失敗Windowsジョブだけを1回再実行した。最終成功実行では0xC0000005の記録はないが、過去の原因解決とは扱わない。

WinApp CLIは環境にないため未実行。Microsoft LearnのFrame/PageとSDK 1.8 Control.IsEnabled・実製品ビルドで代替確認した。実API接続、実Windows手動操作、物理IME/タッチ、高DPI・High Contrast・スクリーンリーダーは未検証。

## LoginPage内へのブラウザー認証待ち統合（PR #222）

[LoginPageScenario](Monetail.WinUI.Smoke/LoginPageScenario.cs)と既存connection-flowで、同一Pageの認証前/待機切替、表示対象と待機Tab/Enter、busy中の再オープン/取消、同じ要求URL、二重ログイン防止、取消/OAuth拒否からの再試行、確定中の操作禁止、待機/確定中のWindow終了・取得済み認証保持を確認する。通常離脱では4通知とPage参照を解放し、同じPage内の状態切替では解放しない。旧待機画面/操作列の製品・テスト参照は残っていない。既存36シナリオと401の編集モデル/実コントロール保持を維持する。責務・コード量・状態/依存の比較は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#同一loginpage内のブラウザー認証待ち)を参照する。

ローカルReleaseはOAuth/セッション/保存の関連Client56件が成功。最終ソース`742faa2`の[Tests 44799874018](https://github.com/k-o-a-b-c/monetail/actions/runs/44799874018)が成功した。製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/815確認（connection-flow89）、個別3シナリオ・全件照合・撮影・不正指定拒否・計測が成功。変更前main `2c6cbf7`の[push Tests 44796338522](https://github.com/k-o-a-b-c/monetail/actions/runs/44796338522)成功を基準に、非変更のClient全1,202件・Presentation全164件・Windows保存/API/DB等はCIのfingerprintによる成功記録を再利用する。

最初のWindowsビルドはStackPanel.IsEnabledがWinUI 3にないことを検出し、Page所有の標準Control.IsEnabledへ修正した。後続のDateInputBox型解決診断は一次コンパイル失敗に伴うもので、日付部品は変更していない。次の実行は既存の強制401試験で、未接続の編集View.XamlRootをFocusManagerへ渡すArgumentExceptionを検出した。コントロールのLoaded/XamlRoot接続を確認してから同じ401を発生させるよう試験前提を整えた。期待値/タイムアウトの緩和や製品の認証復帰処理への変更はない。最終実行で0xC0000005は記録されていないが、過去の原因解決とは扱わない。

構造検査・XML・文書リンク・git diff --checkも成功。WinApp CLIは環境にないため未実行で、Microsoft LearnのSDK 1.8 Visibility/Control.IsEnabledと実製品ビルドで確認した。実API接続、実Windows手動操作、物理IME/タッチ、高DPI・スクリーンリーダーは未検証。

## ログイン画面のPage化（PR #221）

[LoginPageScenario](Monetail.WinUI.Smoke/LoginPageScenario.cs)を既存connection-flowへ追加し、未訪問Page/旧Gridの未生成、Activate前の認証なし/通信0、標準Tab/Shift+Tab、通常再訪、共有InfoBar、2通知の購読/解放、認証取消とWindow終了を検証する。[StartupScenario](Monetail.WinUI.Smoke/StartupScenario.cs)の振替/レシート両方へ未承認のPage遷移を拒否する確認を追加した。既存の36シナリオ、ブラウザー成功/失効/ログアウト/接続先変更、同一モデル/コントロールを保つ401復帰と全件照合は維持する。責務・生成/解放・状態/コード量の比較は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#ログインpageと認証前画面の責務)を参照する。

ローカルReleaseはClientの認証/保存43件と接続先設定VM10件が成功。Windowsの最終ソース`07ea78f`の[Tests 44741503496](https://github.com/k-o-a-b-c/monetail/actions/runs/44741503496)も成功した。製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/807確認（connection-flow81）、個別3シナリオ、全件照合・撮影・不正指定拒否・計測が成功。新しい警告・期待値/タイムアウト緩和・テスト削減はない。

途中の失敗は、共通ホストの可視状態だけを待つ旧条件、Pageのビジュアルツリー接続前のリンク検索、新規Tab試験のキー送信直後の即時判定だった。対象Page型とNameScopeで取得し、既存ヘルパーによるLoaded/フォーカス移動の条件待機へそろえた。製品の認証ロジックやキー処理は変更していない。変更前main `52db880`の[push Tests 44735027843](https://github.com/k-o-a-b-c/monetail/actions/runs/44735027843)成功を基準に、Client全1,202件・Presentation全164件・Windows実保存とAPI/DB等の非変更部分はCIのfingerprintによる成功記録を再利用する。

WinUI構造検査・XAML/XML・文書リンク・git diff --checkを確認した。WinApp CLIは環境にないため未実行で、Microsoft LearnのWinUI 3 Frame/Page・SDK 1.8資料と実製品ビルドで確認。実API接続、実Windows手動操作、物理IME/タッチ、高DPI・スクリーンリーダーは未検証。最終実行で0xC0000005は記録されていないが、過去の原因解決とは扱わない。

## 起動Page・保存認証による初回表示（PR #220）

[SessionTests](Monetail.Windows.Client.Tests/SessionTests.cs)へ存在判定の通信なし/有効性と存在の区別/期限切れ/キャッシュなし/外部変更/保存先障害を5ケース、[StorageTests](Monetail.Windows.Client.Tests/StorageTests.cs)へ破損・復号不能・別接続先の保持を3ケース追加した。既存のトークン更新・拒否・失効・通信失敗時の保持は変更しない。ローカルReleaseは関連43件→Client全1,202件・Presentation全164件が成功。通常サンドボックスではMSBuildのIPCが拒否されたため、ローカルテストを追加権限で実行した。ローカルのNuGet脆弱性情報取得は接続不能によるNU1900が残り、Windows CIの復元/ビルド結果と区別する。

[StartupScenario](Monetail.WinUI.Smoke/StartupScenario.cs)を既存connection-flowへ接続し、Activate前の認証なし/通信0/起動Pageなし、期限切れ更新→本人確認→家計簿取得の要求順、初回判定後の認証削除、離脱時のPage解放と遅延応答/保存先障害の拒否、Window終了の取消を追加する。保持中の振替/レシート編集へ接続エラーの再試行から戻る経路でも、同じモデル/未確定日付を保ち、Page解放でマスタ再取得を中断せず、詳細GET・自動保存をしないことを確認する。既存の未設定/初回接続/有効・無効認証/通信失敗/明示再試行/接続先変更/10秒タイムアウト/ブラウザー認証を維持し、承認済みの起動仕様に合わせて1秒遅延の期待値を即時ProgressRingへ置き換えた。Frame/Pageの所有者と通信数・コード/状態比較は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#接続先設定のpageusercontrolmvvm)を参照する。

最初のWindows実行は追加した終了テストで、閉じたWindowから名前検索したことによる取得エラーを検出した。終了前に保持したホスト参照で同じ解放条件を確認するよう修正した。次の実行は既存画面スイートの120秒上限に達した。診断JSONではconnection-flow全62確認を含む26シナリオ/580確認が成功し、合計118,863 msで最後のreceipt-tax-loadingが未実行だった。独立したconnection-flowを先行プロセスへ配分し、2プロセス/36シナリオ・各120秒・全期待値は維持する。カタログ全件照合も引き続きCIで行う。明示Captureでは両プロセスへ撮影指定を渡し、接続画面の画像は先行プロセスの出力先`transfer-editor/`へ保存する。停止/アクセス違反の根本解決と解釈せず、記録された時間超過への検証配分として扱う。

ソース`89e05a9`の[Tests 44721891911](https://github.com/k-o-a-b-c/monetail/actions/runs/44721891911)が成功。製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/793確認（connection-flow67）、個別3シナリオ、全件照合・撮影・不正指定拒否・計測が成功した。追加した復帰試験のレシート科目マスタ合成応答の設定漏れを修正し、最終実行では両方の編集復帰も通過した。最終実行で0xC0000005は記録されていないが、過去の原因解決とは扱わない。Client全1,202件・Presentation全164件は[成功ジョブ136226362679](https://github.com/k-o-a-b-c/monetail/actions/runs/44718009170/job/136226362679)、Windows実DPAPI/保存3件は[成功ジョブ136226362573](https://github.com/k-o-a-b-c/monetail/actions/runs/44718009170/job/136226362573)の同一fingerprintを再利用した。

変更前main `5e5f20a`の[push Tests 44684505764](https://github.com/k-o-a-b-c/monetail/actions/runs/44684505764)成功を基準とする。影響外のAPI/DB/Docker/旧Windows等はCI選択と成功fingerprintに従って再利用する。WinApp CLIは実行環境にないため、Microsoft LearnのWinUI 3 Frame/PageとWindows App SDK 1.8のAPI資料で確認し、Windows製品/スモークビルドで検証する。実Windowsでの手動操作・実API接続・物理IME/タッチ・高DPI・スクリーンリーダーの確認は未実施。

## 接続先設定の共有Page・UserControl・MVVM（PR #218）

[ConnectionSettingsViewModelTests](Monetail.Windows.Presentation.Tests/ConnectionSettingsViewModelTests.cs)の10ケースで、通信しない初期化、既存ApiEndpointと同じ不正URL5種の拒否/原文保持、URL修正、処理状態/Command可否、解析済み候補、明示再試行、キャンセル通知、画面解放/二重破棄/進行中確認の中断を確認する。最小10件→Presentation全164件がローカルReleaseで成功。

既存connection-flowと振替401の参照先を新しい共有View/初回ホストへ変更し、表示判定は祖先の可視状態も確認する。期待値・タイムアウトを緩和せず、Activate前の初回対象/通信なし、管理Viewの必要時生成、双方向URLバインド、通常離脱・再訪、Enter、接続失敗時の設定/認証保持、同じ候補による再試行、変更先へ旧Bearerを送らないこと、キャンセル、Window終了による確認中断を追加する。新旧URLフォームの併存はなく、Window内部参照/寿命は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#接続先設定のpageusercontrolmvvm)を参照する。

基点main ef4f043の[Tests 44656381917](https://github.com/k-o-a-b-c/monetail/actions/runs/44656381917)ではClient等が成功、WinUIは未変更transfer-listの保存行表示待機（TransferViewSimplificationScenario.cs:172）で失敗していた。選択・ロード済みの行が可視領域外で、原因未特定。今回の変更前からの問題として区別し、直前main 85fc7ffの[Tests 44647726436](https://github.com/k-o-a-b-c/monetail/actions/runs/44647726436)成功と影響外のCI成功記録を利用する。

初回ソース89d234eの[Tests 44669237119](https://github.com/k-o-a-b-c/monetail/actions/runs/44669237119)でClient/Presentationが成功。Windowsはx:Bindの変換関数を型修飾なしのstaticで宣言したためCS0176となり、インスタンス関数へ修正した。説明/キャンセル表示もMode=OneWayを明示。構造検査・XML4ファイル・対象C#書式検査・git diff --checkはローカル成功。続くe1220aeの[Tests 44669603110](https://github.com/k-o-a-b-c/monetail/actions/runs/44669603110)で両Releaseビルドが成功（各29件の既存警告/0エラー）。スモークはレシート401のprivate接続メソッド呼出しにCancellationToken引数が不足していたため失敗し、呼出し引数だけを更新した。e204872の[Tests 44670014361](https://github.com/k-o-a-b-c/monetail/actions/runs/44670014361)では新規フローのリンク取得をx:Nameとして検索していたため失敗し、既存AutomationIdでの取得へ修正。手動レビューで共有進捗が新Pageの背後に隠れない配置へ直し、確認中の進捗/Command状態も検証する。0fee342の[Tests 44670553348](https://github.com/k-o-a-b-c/monetail/actions/runs/44670553348)では接続フローが成功した後、人物順序の別接続先再起動の確認が失敗。設定ファイル変更を模擬する既存2試験は通信段階だけでなく設定読込段階も通すよう更新し、認証失敗後の製品再試行も同じ再起動経路へ統一した。別接続先へ未保存入力を引き継がない期待値は維持する。6f94da9の[Tests 44671272233](https://github.com/k-o-a-b-c/monetail/actions/runs/44671272233)と[Windowsジョブ136072620802](https://github.com/k-o-a-b-c/monetail/actions/runs/44671272233/job/136072620802)で製品/検証用x64 Release・製品起動・全36シナリオ/780確認（接続フロー54、15確認追加）・個別3シナリオ/不正指定/計測/スクリーンショットが成功。人物/順序・参加者・科目・支払方法・レシート/振替の401復帰も成功した。製品は既存29警告、スモークは29既存警告に加え新しい起動ヘルパーのnullable警告が出たため、Windowをnull検証したローカル参照で保持するよう修正した。最終CI結果はPRに記録する。Client全1,194件・Presentation全164件は最初の成功と既存fingerprintを再利用する。XML/構造/対象書式/文書ローカルリンク217件・git diff --checkも確認した。

実Windows手動操作、物理IME/タッチ/高DPI/High Contrast/スクリーンリーダー、実API接続は未検証。API/DB・Client契約・外部ライブラリ・他機能の全面Page移行は変更対象外。WinApp CLIは未導入で、公式WinUI 3資料/対象プロジェクトのビルドと既存FormKeyboardを用いる。

## WinUI構造検査（新規違反のみ）

`tests.yml` の全PR・main pushで`.github/scripts/check_winui_structure.py`を実行し、差分内の新しい旧画面切替呼出し・WPF/UWP UI参照と、`MainWindow.xaml`への新規画面/`ContentDialog`先行配置を拒否する。既存構造は移行完了まで許容し、8件のPython単体テストで差分行番号・既存許容・正常な`Frame`追加を確認する。MVVM責務・画面寿命・UI動作はこの静的検査では保証せず、レビューとWinUIスモークで確認する。

## レシート科目・明細のMVVM分離 第2段階（PR #214）

[ReceiptEditorDetailsViewModelTests](Monetail.Windows.Presentation.Tests/ReceiptEditorDetailsViewModelTests.cs)へ11ケースを追加。元Editor/選択キー/Input参照、未反映3択の適用/破棄/取消、不正生入力の保全、Command実行中の二重切替抑止、未変更再選択、並べ替え/流用時のフォーム保持、削除後の選択解除、科目削除の確認取消、人物・税率3状態、税率警告と単価エラーの独立、二重破棄を確認する。既存親VM10件と合わせ、ローカル最小→全Presentation154件が成功した。最終の同一選択ガード追加後も関連11件が成功。

既存WinUIスモークは科目/明細の検索と操作先を同じViewの名前スコープへ変更し、期待値・確認件数・タイムアウトを維持する。401では同じVM/DetailInput/実コントロール、終了時は保持していたVMのInput消去も確認する。MainWindow内部名参照0、移管28要素の配置/AutomationId等の静的属性、XML、対象C#書式検査、git diff --checkを確認した。表示文言/ボタン可否は従来設定値から同じVM投影へ移す。

変更前は基点main `cac9ddd`の[push Tests 44493242124](https://github.com/k-o-a-b-c/monetail/actions/runs/44493242124)成功を採用。初回ソース`d69d879`の[Tests 44517046907](https://github.com/k-o-a-b-c/monetail/actions/runs/44517046907)でClient全1,194件・Presentation全154件が成功。Windowsビルドで移管先のReceiptMemoValue用using不足を修正した。続く`4f67379`の[Tests 44517536277](https://github.com/k-o-a-b-c/monetail/actions/runs/44517536277)は製品Releaseが成功し、スモークに残った旧Windowの科目選択メソッド参照1件を修正。`af7ff1a`の[Tests 44518128989](https://github.com/k-o-a-b-c/monetail/actions/runs/44518128989)は両ビルド成功後、メモ試験の削除済みprivate未保存プロパティ参照で失敗し、製品と同じViewの判定へ変更した。これらは移管時の参照漏れで、期待値/件数/タイムアウトを変えず修正している。`e6c5d8c`の[Tests 44519060370](https://github.com/k-o-a-b-c/monetail/actions/runs/44519060370)では明細の破棄移動後、モデルの選択先変更とViewのフォーム反映の間の非同期境界で既存確認が失敗した。DetailInput変更の同期通知へ切り替え、操作状態や入力のコピーを追加せず修正した。通知時の選択/入力が確定済みであることを既存単体テストへ追加し、関連11件が成功。ローカル再検証ではMSBuildの名前付きパイプがサンドボックスで拒否されたため、許可環境で実行した。`cfd56d6`の[Tests 44520397756・attempt 1](https://github.com/k-o-a-b-c/monetail/actions/runs/44520397756/attempts/1)ではClient/Presentationが成功し、Windowsは未変更の`transfer-suggestions`（TransferSuggestionScenario.cs:43/TypeTransferName）で実キー入力が反映されず失敗した（focused/foreground=True、text/draft一致=False）。振替側のコード・共通入力・テストには変更がなく、原因は未特定。条件/上限を変えず同一ソースの失敗Windowsジョブだけ再実行し、根本解決とは扱わない。同じソースの[attempt 2](https://github.com/k-o-a-b-c/monetail/actions/runs/44520397756/attempts/2)と[Windowsジョブ135549809168](https://github.com/k-o-a-b-c/monetail/actions/runs/44520397756/job/135549809168)で、製品/検証用x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/765確認、個別3シナリオ・不正指定/計測/スクリーンショットが成功。明細33・メモ26・税計算18・レシート401復帰30と、振替/管理画面の既存確認も維持し、Tests全体が成功した。新規警告なし。変更文書のローカルリンク220件・git diff --checkも成功。最後に新規単体テストの複数文ラムダを改行しただけで、期待値/実装は変えていない。影響外のAPI/DB/Docker/旧Windows等は既存CIの選択/fingerprintに従い成功結果を再利用する。

実Windowsの手動操作、物理IME/タッチ/高DPI/スクリーンリーダーと実API接続は未検証。レシート全体の保存API・新しい履歴候補UI・左上［戻る］へのUI変更は追加しない。構造計測・状態の数え方・残るWindow調整は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#レシート親情報のmvvm分離)を参照。

## レシート親情報・画面枠のMVVM分離 第1段階（PR #213）

[ReceiptEditorViewModelTests](Monetail.Windows.Presentation.Tests/ReceiptEditorViewModelTests.cs)へ10ケースを追加。元Editor/Headerの参照・未変更初期値、保存済みID/revision/税由来、同じRadioButton値の手動設定、未確定日時/不正周期の保護、周期なし、所在地のnull/空文字、検証通知、支払方法の順序/期限外・不明選択保持、読み取り専用と2 Command、既存計算結果の表示/null通知を確認する。科目/明細の下書きと既存Clientモデル/検証はそのまま使う。

WinUIでは親情報コントロールの検索を新Viewの名前スコープへ、FormKeyboard/ParentInputの検査を同じ新所有者へ変更する。2確認を追加し、同じEditor・科目/明細Content・余分なTab停止なし・Command接続を確認。連続401では同じViewModel/ParentInputも保持することを既存の同一モデル検証へ加える。既存の期待値/タイムアウトは緩和しない。構造計測・親情報だけに限定した理由・科目/明細の残る依存は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#レシート親情報のmvvm分離)を参照。

基点main `4bfd30e`の[Tests 44483049258](https://github.com/k-o-a-b-c/monetail/actions/runs/44483049258)成功を変更前の根拠に利用。ローカルReleaseはPresentationビルド・追加最小10件→全143件が成功し、計算通知のnull/空文字を旧条件と照合した追加境界も最小10件で確認した。新規C#対象書式検査はネストしたforeachと追加テストのwith式を整え、終了コード0で確認した。XML解析・git diff --checkも確認した。

初回ソース`075b912`の[Tests 44485583848](https://github.com/k-o-a-b-c/monetail/actions/runs/44485583848)は成功。[Clientジョブ135428211417](https://github.com/k-o-a-b-c/monetail/actions/runs/44485583848/job/135428211417)でClient全1,194件・Presentation全143件、[Windowsジョブ135428212248](https://github.com/k-o-a-b-c/monetail/actions/runs/44485583848/job/135428212248)で製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/765確認、個別3シナリオ・選択一覧/不正指定/計測/スクリーンショットが成功した。科目/明細の実装済み機能、親情報操作19・基本編集7・明細33・メモ26・計算18/税取得5、レシート401復帰30と振替/管理画面も含む。保存ボタンは無効のままで、実POST/PUT/DELETEを画面から確認した意味ではない。

最終ソース`5936c83`の[Tests 44486741689・attempt 1](https://github.com/k-o-a-b-c/monetail/actions/runs/44486741689/attempts/1)ではClient全1,194件・Presentation全143件が成功。Windowsは専用9シナリオが成功した後、既存全画面側が120秒上限に達した。アーティファクトの記録済み26シナリオは全成功で、receipt-tax-loading中までUI Invokeが復帰し、app/runtimeエラー記録は空だった。原因は未特定で、上限・期待値・製品コードを変えずWindowsジョブだけを同じソースで再実行した。単に再実行成功を根本解決とは扱わない。

[同runのattempt 2](https://github.com/k-o-a-b-c/monetail/actions/runs/44486741689/attempts/2)は既存`input-controls`（InputScenario.cs:57）で日付正規化が未完了のため失敗した（フォーカスは保存ボタン、保存0回、foreground=True）。レシートViewを使わない独立したWindow/DateInputBox/FormKeyboardの試験で、当該コードと共通入力には変更がない。専用9シナリオは再び成功。原因を確定・修正したとは扱わず、判定を変えずに同じWindowsジョブを再検証した。

同じ最終ソースの[attempt 3](https://github.com/k-o-a-b-c/monetail/actions/runs/44486741689/attempts/3)と[Windowsジョブ135438192776](https://github.com/k-o-a-b-c/monetail/actions/runs/44486741689/job/135438192776)で両x64 Releaseビルド（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/765確認、個別3シナリオ・不正指定/計測/スクリーンショットが成功した。最終ソースのClient/Presentation成功も含めTests全体が成功。新規警告なし、文書ローカルリンク218件・移管32要素の静的属性/AutomationId不変、対象書式検査・git diff --checkも確認した。

実Windowsでの手動操作、物理IME/タッチ/高DPI/スクリーンリーダーと実API接続は未検証。今回の変更にAPI/DB/Client/旧Windows・外部ライブラリ・テスト基盤の変更はなく、影響外はCI選択/fingerprintの成功記録を再利用する。

## 振替編集の書込状態の単一所有 第2段階（PR #212）

[TransferEditorWriteStateTests](Monetail.Windows.Presentation.Tests/TransferEditorWriteStateTests.cs)へ11ケースを追加。保留要求/スナップショットの同一参照、requestId/旧revision、送信中/結果不明/確定401・連続401/明示再試行、確定エラー後の別要求、request_conflictの書込停止、409 latest非自動採用、成功後の一覧調整用値、削除要求、二重破棄、Windowコンテキストによる抑止と状態通知/Command実行可否を確認する。入力値やEditor/Draftをコピーせず、通知/認証復帰だけでは操作要求やAPI読取/送信を発生させない。

既存VM10ケースは書込状態の操作先をVMへ、AvailabilityはWindowコンテキスト5項目へ変更。WinUIの安全性/401復帰/通常離脱では、移管した状態の検査先だけを同じViewModelへ変更し、終了検証では閉じる前に取得したVMの保留要求も消去されることを確認する。既存の判定/件数/待機・タイムアウトは維持し、テスト不安定性の対策は混ぜない。構造計測と残る責務は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#振替編集画面のmvvm分離)を参照する。

ローカルReleaseは既存VM最小10件→新規11件を含む関連21件→Presentation全133件が成功。最初の実行はMSBuildの名前付きパイプがサンドボックスで拒否され、権限付き実行で確認した。追加テストの初回コンパイルではDTO名前空間と既存Draftの書換メソッドを修正した。NuGet監査情報の取得にNU1900が出ており、CI上のビルド警告とは区別する。変更前は最新main `d37e20e`の[Tests 44477879954](https://github.com/k-o-a-b-c/monetail/actions/runs/44477879954)成功を採用する。

ソース`d2ee77f`の[Tests 44480363038](https://github.com/k-o-a-b-c/monetail/actions/runs/44480363038)が成功。[Clientジョブ135410936498](https://github.com/k-o-a-b-c/monetail/actions/runs/44480363038/job/135410936498)でClient全1,194件・Presentation全133件、[Windowsジョブ135410937295](https://github.com/k-o-a-b-c/monetail/actions/runs/44480363038/job/135410937295)で製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/763確認、個別3シナリオと選択一覧/不正指定/計測/スクリーンショットが成功した。振替の連続401を含む復帰70・409競合23・入力18・安全性28・一覧52、レシート復帰30/一覧50と管理画面も含む。既存スモークは件数を維持し、追加の警告はない。非変更のAPI/DB/Docker/旧Windows等はCI選択/fingerprintに従いmainの既存成功を再利用した。

変更対象VM/テストの書式検査、文書ローカルリンク224件、旧Window書込フィールドへの製品/スモーク参照が残らないこと、`git diff --check`も確認。実Windowsの手動操作、物理IME/タッチ/高DPI/スクリーンリーダー、実API接続は未検証。既存のテスト不安定性は今回の変更対象外で、今回の成功を根本解決とは扱わない。

## 振替編集画面のView・Presentation分離 第1段階（PR #211）

[TransferEditorViewModelTests](Monetail.Windows.Presentation.Tests/TransferEditorViewModelTests.cs)の新規10件で、同一Editor/Draft・初期未変更、未確定文字列/旧ID・版、保存可否/同一支払方法エラー、期間/権限付き候補と選択保持、マスタ不在時の入力保護、読み取り専用/競合latest非自動採用、7操作の通知、Window状態のライブ参照を確認する。新規ライブラリ/汎用基盤、Client/API/DBの変更はない。

WinUIは既存期待値を維持し、移管したコントロールの取得を新Viewの名前スコープへ、UI専用のprivate診断と支払方法候補型を新所有者へ変更する。transfer-editorへ名前スコープ/同一正本とCommandの接続の2確認を追加。連続401では同じViewModelも保持すること、終了時には閉じる前に保持した同じViewのVM参照が解除されることを追加検証する。入力・保存・流用・削除・結果不明・409・401・フォーカス/表示位置・IME/Enterの既存シナリオは全件対象のまま。責務・状態・依存/行数と後続範囲は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#振替編集画面のmvvm分離)を参照する。

ローカルReleaseは新規VM10件→Presentation全122件が成功。新規C#の対象書式検査、XAML/XML解析、文書ローカルリンク、`git diff --check`も確認した。Client全1,194件・Presentation全122件は[成功ジョブ135311795904](https://github.com/k-o-a-b-c/monetail/actions/runs/44450117251/job/135311795904)で確認し、以後のWinUI専用変更では同じfingerprintの成功を再利用した（親run全体はWinUIのコンパイル失敗）。非変更のAPI/DB/Docker/旧Windows等もCI選択に従って既存成功を再利用する。

最終ソース`90009df`の[Tests 44470519863](https://github.com/k-o-a-b-c/monetail/actions/runs/44470519863)が成功。製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/763確認（振替401復帰70・競合23・入力18・レシート一覧50・振替一覧52）、個別3シナリオ、不正指定拒否/計測、スクリーンショット取得が成功した。追加警告は残っていない。

途中で列挙型の名前衝突/終了時の旧参照、x:Bind補助関数のFallbackValue、閉鎖済みWindowを検索する追加テストの取得方法を修正した。基点mainの[Tests 44444662278](https://github.com/k-o-a-b-c/monetail/actions/runs/44444662278)は既存スモークが0xC000027Bで異常終了しており、変更前の成功は統合前の[Tests 44442894444](https://github.com/k-o-a-b-c/monetail/actions/runs/44442894444)を参照する。途中の[Tests 44452623688](https://github.com/k-o-a-b-c/monetail/actions/runs/44452623688)では既存の保存行表示待機が一度失敗し、失敗時だけ状態を出す診断を追加した。次の[Tests 44453532291](https://github.com/k-o-a-b-c/monetail/actions/runs/44453532291)では同試験を含む記録済み25シナリオは成功したが、既存の全体120秒上限で終了した。最終実行では両方通過したが、これらの一時失敗の原因は未特定であり、根本解決とは扱わない。検証条件・待機/全体タイムアウトは変更していない。実Windows手動操作、物理IME・タッチ・高DPI・スクリーンリーダーと実API接続は未検証。

## 一覧の破棄統一・旧個別検索の削除（PR #210）

[ListDisposalTests](Monetail.Windows.Presentation.Tests/ListDisposalTests.cs)の新規8ケースで、レシート/振替の初回・追加取得中のDispose、通信取消、同じ行コレクションの消去/選択解除、遅延した成功/失敗、新VM再生成、二重Disposeを確認する。[共通基底](Monetail.Windows.Presentation.Tests/CursorListViewModelTests.cs)へキャンセル通知中に旧応答が完了する1ケースも追加した。既存のSuspend/Resume・失敗後手動再試行・保存行探索/復帰の期待値は維持する。

旧個別検索Command/下書き通知のテストは整理し、共通ApplySharedText→各VM.StartAsyncで確定値・検索中の再検索・旧応答破棄を検証する。Clientの年月/人物/支払方法・保存後条件調整も同じ共通検索で初期設定する。WinUIはVMの削除済みプロパティの代わりに共通キーワードTextBoxと実際のHTTPクエリを使い、各一覧に二重Dispose後の実ListView表示/選択解除の1確認を追加する。構成と変更範囲は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#一覧の破棄と共通検索の入口)を参照する。

基点main `b85fb49`の[push Tests 44440371384](https://github.com/k-o-a-b-c/monetail/actions/runs/44440371384)成功を利用。ローカルReleaseは破棄/共通検索の最小12件→Presentation全111件、Client関連17件、追加したキャンセル通知中の応答完了1件が成功（段階間の重複あり）。新規ファイルの対象書式検査・文書ローカルリンク196件・git diff --checkと、旧個別検索メンバーのコード参照が残っていないことも確認した。

ソース`50a9386`の[Tests 44442894444](https://github.com/k-o-a-b-c/monetail/actions/runs/44442894444)が成功。Client全1,194件・Presentation全112件、Windows実保存、WinUI製品/検証用x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/761確認（receipt-list50・transfer-list52）、個別3シナリオ・全件照合・スクリーンショット・不正指定拒否/計測が成功した。既存401復帰・保存行focus・表示位置復元・IME/キー操作も全件実行に含む。非変更のAPI/DB/Docker/旧Windows等はCI選択/fingerprintによって既存成功を再利用。画面配置・通信契約・外部ライブラリに変更なし。実Windowsでの物理IME・タッチ・高DPI・スクリーンリーダーと実API接続は手動未検証。

## 記録一覧の共通Panel・Footer（PR #209）

[RecordListStateTests](Monetail.Windows.Presentation.Tests/RecordListStateTests.cs)の新規2件で、共通表示契約が既存の両VMそのものを参照し、通知/Command/固有エラー/focusを複製しないことを確認する。[RecordListPanelScenario](Monetail.WinUI.Smoke/RecordListPanelScenario.cs)を既存receipt-listへ接続し、仮の残高表示状態でも初期読込・0件・失敗/再試行・登録可否・編集開始通知・追加読込/失敗/続行、状態参照交換/解除を検証する。ListViewの高さ制約/ItemsStackPanel仮想化とFooterが同じScrollViewer内にあることも確認する。残高のAPI/画面/業務機能は追加しない。

既存レシート・振替スモークの期待値は維持し、共通部品へ移した要素の取得を新NameScope＋元のAutomationId照合へ変更する。既存の100/300件補充・20行先読み、キーボード/IME、保存行focus/先頭復帰、縦横位置復元、401復帰も全件実行の対象。列見出し・型付きDataTemplateの構造/属性/表示内容は基点mainと一致する。構成と行数/公開境界は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#記録一覧の共通表示枠実装済み)を参照する。

基点main `da86c3d`の[push Tests 44430826263](https://github.com/k-o-a-b-c/monetail/actions/runs/44430826263)成功を再利用。ローカルReleaseは既存両VMの最小6件→新規2件込みPresentation全103件が成功した。Client/Presentationが同じ入力の[成功ジョブ135264532911](https://github.com/k-o-a-b-c/monetail/actions/runs/44435860096/job/135264532911)でClient1,194件・Presentation103件を確認し、以後のWinUI専用修正では成功記録を再利用した。Client件数は基点mainも1,194件だったため冒頭の旧記載1,193を訂正した。

最終ソース`969d3e4`の[Tests 44438322161](https://github.com/k-o-a-b-c/monetail/actions/runs/44438322161)が成功。製品/検証用WinUI x64 Release（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/759確認（共通部品の追加11確認込み、receipt-list49・transfer-list51）、個別3シナリオ・全件照合・スクリーンショット・不正指定拒否/計測が成功した。初回のx:Bind補助メソッド宣言と追加テストの名前空間指定を修正し、追加スモークで検出した状態参照null解除時の読込表示残留は明示的なFallbackValueで修正した。状態交換/解除と通知未指定も検証し、期待値・タイムアウトは緩和していない。対象C#書式検査・XAML/XML解析・文書ローカルリンク192件・git diff --checkが成功。非変更のAPI/DB/Docker/旧Windows等はCI選択/fingerprintに従って既存成功を再利用する。実Windowsでの物理IME・タッチ・高DPI・スクリーンリーダーと実API接続は手動未検証。

## レシート・振替一覧の401画面判定とアクセシビリティ（PR #207）

レシート一覧の認証失効通知は振替と同じくホーム表示中に限ってログイン画面へ遷移する。既存のホーム内401復帰に加え、管理画面に切り替えた後のレシート一覧取得が認証コンテキスト失効を返しても画面を横取りしない実WinUIスモーク1確認を追加した。レシート見出しLevel2と0件案内のPolite live regionを実コントロールで検証する1確認も追加。検索、ページング、保存行探索の機能は変更しない。

レシート・振替の登録・編集Commandをともに`AllowConcurrentExecutions=true`へ統一。旧HTTP要求を取り消した後、旧Task完了を待たずに再操作できる。実際の二重起動は引き続き各Window入口の`receiptOpening`/`transferOpening`ガードで防ぐ。レシートの[既存取消後再操作テスト](Monetail.Windows.Presentation.Tests/ReceiptViewModelTests.cs)を維持し、振替の登録・編集の[新規2ケース](Monetail.Windows.Presentation.Tests/TransferPresentationTests.cs)で同じ契約を検証する。

[Tests 44401903671](https://github.com/k-o-a-b-c/monetail/actions/runs/44401903671)でClient1,193件・Presentation101件（新規2件）、WinUI 3製品/スモークReleaseビルド、製品起動と全36シナリオ（アクセシビリティ/画面遷移の追加2確認込み）、シナリオ選択・計測、CI証跡が成功。非変更のAPI等はCIの既存成功結果を再利用。実Windowsでのスクリーンリーダー・物理IME/タッチ・高DPIの手動確認は未実施。

## レシート一覧のfocus取得・保存行探索

[ReceiptListFocusTests](Monetail.Api.Tests/ReceiptListFocusTests.cs)・[安全性/実行計画](Monetail.Api.Tests/ReceiptListFocusSecurityTests.cs)に実HTTP/隔離SQLiteの35ケースを追加。対象自身を含む日時/ID境界と1/99/100/101/200/201件、通常cursorによる続き、全フィルターAND、全ロール、別家計簿/条件外/削除済みの同一404、D形式/重複/cursor併用の400、共有120回、取得途中の認証失効/参加解除/対象削除/保存先障害、DB不変、既存索引/キーセット/101件取得を確認する。既存の振替用クエリ受理範囲を広げず、focusReceiptIdの混入も拒否する。

[Client10件](Monetail.Windows.Client.Tests/ReceiptFocusTests.cs)でfocusのD形式送信・全条件/省略・応答cursor・空ID/cursor併用の拒否・認証更新後の要求不変・型付き400/404/自動再検索なし、focus応答の先頭不一致（空/別ID/2行目だけ一致）の拒否を確認する。[ReceiptSavedListTests](Monetail.Windows.Presentation.Tests/ReceiptSavedListTests.cs)15件と両VMの[キャンセル2件](Monetail.Windows.Presentation.Tests/PagingAdapterTests.cs)を追加し、既存82件を維持。300件内の選択/300件外のfocus、1回だけの404復旧、focus後のcursor/先頭復帰、検索競合、旧応答拒否、中断再開/予算維持、401/通信失敗後の明示再試行とキャンセル後の非反復を検証する。

ローカルReleaseは既存Presentation82件→追加後95件→最終99件、API最小1件→追加35件、Client追加7件→先頭検証込み10件が成功（段階間の重複あり、失敗/skipなし）。[ReceiptSavedRowScenario](Monetail.WinUI.Smoke/ReceiptSavedRowScenario.cs)を既存receipt-listへ接続し、保存行250/450の実選択/可視範囲・要求回数・focus時だけの先頭復帰・404復旧・GETだけの実行を確認する。既存の振替も共通の選択表示経路を使い、同じスモーク条件を維持する。

基点main `098369a`の[push CI 44287377637](https://github.com/k-o-a-b-c/monetail/actions/runs/44287377637)は既存レシートのホイール試験で失敗。前回PR #205の診断により、操作直前からoffset/previousがともにScrollableHeightと一致し、既に最下端だったことを確認した。試験の準備位置を半viewport手前へ変更し、下へ移動できる事前条件を追加した。実ホイール1回で次ページを取得する期待値/タイムアウト・製品ホイール処理は変更していない。これは試験開始条件の修正であり、製品のホイール不具合を修正済みとは扱わない。変更前の関連成功は[PR #205のCI](https://github.com/k-o-a-b-c/monetail/actions/runs/44282081990)を参照する。

API/テストが同じソース`eeb77ea`の[APIジョブ134751871074](https://github.com/k-o-a-b-c/monetail/actions/runs/44289794988/job/134751871074)でAPI2175件（19分24秒）、Node検証・Dockerビルド・既存/サーバー/配布アーカイブの起動・データ保全スモークが成功した。親run全体は既存input-controlsのEnter後フォーカス試験で失敗。API全件を中断/重複実行しないため単独の[WinUI 44290766908](https://github.com/k-o-a-b-c/monetail/actions/runs/44290766908)も実行したが、既存transfer-suggestionsの実キー入力待ちで失敗し、どちらも追加のレシート探索試験には未到達だった。

両既存失敗には、期待値・待機上限・製品入力処理を変えず、失敗時のフォーカス/値一致/前面Windowだけを示す診断を追加した。実データや入力全文は記録しない。これらの原因は未特定であり、再実行成功だけで解決扱いにしない。成功したAPIジョブの完走を待って追加差分をpushし、同じAPI入力の成功記録を再利用した。最終ソース`ad36cde`の[Tests 44293296944](https://github.com/k-o-a-b-c/monetail/actions/runs/44293296944)は成功し、Client1193件・Presentation99件・実DPAPI3件、製品/検証用WinUI x64 Release（各29件の既存WUI2011警告/0エラー）、製品起動、全36シナリオ/745確認が成功。receipt-listは追加8確認込み36確認、transfer-list50確認、レシート/振替401復帰・保存後focus・通常画面回帰を含む。個別3シナリオ・全件照合・PNG4枚・不正指定拒否/計測も成功した。API/Docker/計算照合は同じ入力の先行成功を再利用し、影響外の旧Windows等は既存CIの選択規則に従う。文書ローカルリンク621件とgit diff --checkも確認した。保存UI・保存後条件解除・DB/Migration・外部ライブラリは対象外。実Windows手動操作・物理IME/タッチ/高DPI・実API接続は未検証。構造/計測は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#レシート保存行探索の追加と振替との共通化)を参照する。

最終書式検査で新規APIテスト2行のインデントの取りこぼしが判明し、`43a7147`で先頭空白だけを修正した。コード・文字列・期待値の不変と、対象書式検査の終了コード0を確認。[Tests 44294924196](https://github.com/k-o-a-b-c/monetail/actions/runs/44294924196)でAPI2175件（25分）を再実行して成功し、変更のないClient/WinUI等の成功は再利用した。書式確認を長いCI開始前に完了できなかったため、API全件の追加実行が必要になった。

## レシート・振替ViewModelの共通ページング

既存Presentation73件の期待値・検証条件を維持し、[CursorListViewModelTests](Monetail.Windows.Presentation.Tests/CursorListViewModelTests.cs)6件と[PagingAdapterTests](Monetail.Windows.Presentation.Tests/PagingAdapterTests.cs)3件を追加した。単一の行/選択・100/300/20の境界、予算、Continue/Retry Command、中断したカーソルの再開、旧世代の遅延成功/失敗、1回だけのカーソル復旧、未知例外の伝播、両VMで古い応答を名称投影前に拒否すること、focus後の通常カーソル404の非再検索を検証する。振替の保存行探索/再試行/認証/中断復帰とレシートのページング/中断復帰/破棄は既存テストをそのまま使用する。

ローカルReleaseは最小6件→既存73件→追加9件込みの全82件が成功（段階間の重複あり、失敗/skipなし）。最初の最小実行はサンドボックスのMSBuild名前付きパイプが拒否され、権限付き実行で成功した。ローカルNuGet監査情報の取得にNU1900が出たため、Windows CIの警告と区別する。構造の数え方と共通化しない責務は[構成正本](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#レシート振替のviewmodelページング共通化実装済み)を参照する。

基点main `a7c3dc5`の[push Tests 44279501605](https://github.com/k-o-a-b-c/monetail/actions/runs/44279501605)は既存receipt-listのホイール追加取得待機で失敗し、変更前全件成功とは扱わない。PR #204先端の[Tests 44277468709](https://github.com/k-o-a-b-c/monetail/actions/runs/44277468709)は成功している。共通化ソース`7991449`の[Clientジョブ134721865763](https://github.com/k-o-a-b-c/monetail/actions/runs/44281116739/job/134721865763)でClient1183件・Presentation82件が成功した（親run全体は同じホイール試験で失敗）。失敗時だけ操作直前の位置/可視行/読込状態を出す診断を追加し、期待値・タイムアウト・製品スクロール処理は変更していない。

診断追加後のソース`f84195d`の[Tests 44282081990](https://github.com/k-o-a-b-c/monetail/actions/runs/44282081990)で製品/検証用x64 Releaseビルド（各29件の既存WUI2011警告・0エラー）、製品起動、全36シナリオ/737確認、個別3シナリオ・一覧/全件照合・PNG4枚・不正指定拒否/計測が成功した。receipt-list28確認・transfer-list50確認、レシート401復帰30確認・振替401復帰70確認と競合/保存後focusも含む。Client成功記録は同じ入力の先行ジョブを再利用し、影響外のAPI/Docker/旧Windows等は既存のCI選択/fingerprintに従って再実行していない。ローカルの対象書式検査、文書ローカルリンク176件、git diff --checkも成功した。ホイール試験の一時失敗原因は未特定で、今回の成功を根本解決とは扱わない。実Windows手動操作・物理IME/タッチ/高DPIは未検証。API/DB/Clientの契約とWinUIの表示/入力処理、レシートの未接続保存UI/focus APIは変更していない。

## レシート一覧のPresentation MVVM移行

旧`ReceiptListState`のページング/中断復帰23ケースを[Presentation](Monetail.Windows.Presentation.Tests/ReceiptListViewModelTests.cs)・[ページング](Monetail.Windows.Presentation.Tests/ReceiptPagingTests.cs)・[画面往復](Monetail.Windows.Presentation.Tests/ReceiptNavigationTests.cs)へ移管した。共通検索条件/下書きの7ケースは[Client](Monetail.Windows.Client.Tests/ReceiptSearchStateTests.cs)に残す。移管前後の13 Fact・17 InlineData・144 Assertが一致し、DTO列の比較は同じ投影元DTOを比較する。旧クラスを包むAdapterやClient→Presentation参照は追加しない。

[追加9ケース](Monetail.Windows.Presentation.Tests/ReceiptViewModelTests.cs)は単一コレクション/選択、検索下書きの正本、Command通知/転送/検索競合、エラー/再試行、認証例外の保持、名称だけの再表示、登録入口のWindow所有ガード、破棄時の行/選択クリアと旧応答拒否、表示領域に関係する通知だけを検証する。基点mainの振替Presentationは列挙で41件（旧一覧表の40件を補正）、移管23＋新規9で現在73件。Clientは23件を移して1,183件、削除/緩和ではない。

WinUIは既存の期待値を維持して新NameScope/投影型/VMの取得元だけを変更した。[ReceiptMvvmScenario](Monetail.WinUI.Smoke/ReceiptMvvmScenario.cs)・[ReceiptViewportScenario](Monetail.WinUI.Smoke/ReceiptViewportScenario.cs)は同じ`receipt-list`へ接続する。単一ItemsSource/余分なTab停止なし、実Enter/Tab/Shift+Tab/上下、合成IME抑止、100→300件補充/明示続行/リサイズ、無関係な通知で測定しないこと、Commandの有効状態、実ホイールの1回取得、縦横とも非ゼロの位置から編集取消後の同一VM/行/選択/表示位置へ戻ることを確認する。既存AutomationIdに差分はなく、編集開始待ちUIと入力/認証復帰のコントロールはWindowへ残す。

基点main `f9b40df`の[push Tests 44254478282](https://github.com/k-o-a-b-c/monetail/actions/runs/44254478282)成功を採用。ローカルClient1,183件・Presentation71件、破棄/通知修正後の関連9件が成功。修正後のClient1,183件/Presentation73件は[Tests 44259720815の成功ジョブ](https://github.com/k-o-a-b-c/monetail/actions/runs/44259720815/job/134649938308)で確認し、その実行全体のWinUI失敗を成功とは扱わない。以後のSmoke/文書変更ではこれらとAPI/DB・Docker・旧Windows/性能/計算照合等の同じfingerprintの成功を再利用する。

最終製品/スモークソース`8ab909c`の[Tests 44263469744](https://github.com/k-o-a-b-c/monetail/actions/runs/44263469744)が成功。製品/検証用x64 Release（各29件の既存WUI2011警告/0エラー）・製品起動・全36シナリオ/737確認（従来722＋新15）、単独3シナリオ/選択一覧・計測・不正指定拒否・PNG4枚生成が成功した。レシート一覧は28確認/5.935秒、401復帰30確認、メモ26確認。今回ネイティブアクセス違反は観測していない。対象限定の書式検査と`git diff --check`も成功。橋渡し部分は変更した複数文の行だけを改行し、非空白のトークン列が同じことを照合した。

追加スモークで、VMをnullにするだけではx:Bind先の古い行が残るケースを検出した。旧Windowの行クリアをVM.Disposeへ移し、Suspendによる入力退避/画面往復とは区別した。途中には既存401復帰の縦位置差15px、メモIMEのフォーカス確認でも失敗があり、別実行では通過している。両者の原因は未特定であり、解決済みとはしない。入力値を含めない診断を追加し、既存の判定/タイムアウトは維持した。新しい実入力試験は座標だけで送らずPointerMovedの到達を観測し、ホイールを1回送る。レシート全体の保存UIは未接続・無効のままで、保存ボタンからの実POST/PUT/DELETEを検証済みとは扱わない。Windows CIの自動検証と、未実施の実Windows手動操作（物理IME/実タッチ/高DPI/支援技術）を区別する。構造比較と共通Pager候補/残る差異は[構成資料](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#レシート一覧のmvvm移行実装済み)を参照。

## 振替一覧のPresentation MVVM移行

[TransferListViewModelTests](Monetail.Windows.Presentation.Tests/TransferListViewModelTests.cs)・[TransferPagingTests](Monetail.Windows.Presentation.Tests/TransferPagingTests.cs)・[TransferSavedListTests](Monetail.Windows.Presentation.Tests/TransferSavedListTests.cs)へ旧Clientの表示状態29件を移管した。共通条件/検索下書き/保存後条件調整の契約は[RecordSearchStateTests](Monetail.Windows.Client.Tests/RecordSearchStateTests.cs)とClient側のTransferPaging/TransferSavedListTestsへ残す。旧3ファイルの26テストメソッドの属性・InlineData・Assert数が移管後も維持されることを照合し、カーソル復旧の選択解除は解除前の選択を明示して強化した。

[TransferPresentationTests](Monetail.Windows.Presentation.Tests/TransferPresentationTests.cs)は新規11件。通知/Command、読取専用の唯一の行コレクション・選択、RecordSearchStateへの未確定原文の窓口、外部変更通知、マスタ名称だけの再表示、認証エラーをWindowへ残すこと、保存行探索の明示再試行/同じカーソルからの再開・同期404の1回復旧、検索中の再検索と旧応答破棄を確認する。検索Commandは既存どおり前の取得待ちでも使用でき、実要求の中断/世代検証はVMで行う。

WinUIの既存確認は新ViewのNameScopeとTransferListItemへ取得方法を移し、期待値を維持した。[TransferMvvmScenario](Monetail.WinUI.Smoke/TransferMvvmScenario.cs)を既存`transfer-list`に接続し、同一ItemsSource、余分なTab停止なし、実Enter/Tab/Shift+Tab/上下キー、合成IME中の検索・外側Enter移動の抑止の5確認を追加。製品と同じView XAML/C#をスモークにリンクする。既存の初回/追加中断・復帰、縦横スクロール/選択、保存行探索/フォーカス、編集の連続401/別アカウント/マスタ再取得、409・結果不明・未保存保護も維持する。

```sh
dotnet test tests/Monetail.Windows.Presentation.Tests/Monetail.Windows.Presentation.Tests.csproj -c Release
dotnet test tests/Monetail.Windows.Client.Tests/Monetail.Windows.Client.Tests.csproj -c Release
```

CIは既存`windows-client-tests`内で両プロジェクトを実行する。Presentation製品変更は`windows_client`/`winui`、Presentation試験変更は`windows_client`だけを選び、選択・fingerprintの2回帰試験を追加した。既存のmain未検証検出・未分類ファイルの安全側判定・成功記録の再利用は変更しない。共通の選択定義を変更した初回は既存ルールどおり各検証の指紋が変わるため、API/旧Windows/性能も必須CIで確認する。以降のViewModel/Viewだけの修正は非変更部分の成功を再利用する。

基点main `f7fb0e8`の[push Tests 44204197511](https://github.com/k-o-a-b-c/monetail/actions/runs/44204197511)成功を変更前の根拠とする。ローカルClient1,206件、Presentation40件、Python81件が成功。初回のローカル復元/IPCはサンドボックスで拒否されたため許可された実行で再試行し、通信可能な復元後のログにNU1900等の追加警告はない。初回Windowsビルドはx:Bind関数のstatic呼出不一致で失敗し、インスタンスメソッド化で修正した。Viewの継承メンバーとの同名警告も解消した。

ソース`654306d`の[Tests 44207601522](https://github.com/k-o-a-b-c/monetail/actions/runs/44207601522)で製品/検証用x64 Release・起動・全36シナリオ/702確認（旧697＋新5）と単独3シナリオ/選択一覧/計測/不正指定拒否/PNG4枚生成が成功。両ビルドは各29件の既存WUI2011警告/0エラー、ネイティブアクセス違反は観測していない。保存行探索/検索Commandの境界補足後、MVVM移行時の製品/テストソース`0f19853`の[Tests 44210963664](https://github.com/k-o-a-b-c/monetail/actions/runs/44210963664)も成功。Client1,206件/Presentation40件とWindows全件を再確認し、非変更API/DB・Docker・旧Windows/性能/計算照合は同じ指紋の成功記録を再利用した。前の全体CIではAPI2,140件・Node・Docker/配備スモーク・旧Windows等も成功している。`git diff --check`と対象の書式検査も成功。構造比較は[構成資料](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#実装の所有者と構造比較)を参照する。WinApp CLI/WinUIを実行できないLinuxのためWindows CIを使用し、実Windowsでの物理IME・タッチ・高DPI/支援技術等の手動操作は未検証。

### TransferListViewの観測・表示要求の簡素化

[TransferViewSimplificationScenario.cs](Monetail.WinUI.Smoke/TransferViewSimplificationScenario.cs)を同じ`transfer-list`へ接続し、20確認を追加した。巨大な合成表示領域で100→300件の補充上限/明示続行、Rows/Size変更後の測定、無関係なVM通知での予約なし、復元時の操作意図解除を確認する。実入力用には画面内へ配置を戻し、SendInputによるホイール/標準垂直Thumbのドラッグ/Endキー、合成DirectManipulation開始後の移動で100件ずつ1回だけ追加することを検証する。保存行250件目/450件目の可視範囲表示と探索要求数、標準ButtonのCanExecute通知、権限/編集中の起動待ち/取消後の有効状態も確認する。既存の縦横復元/選択/画面切替/401/IME/Tabの確認は維持した。

基点`b71c7fa`の[Tests 44211936108](https://github.com/k-o-a-b-c/monetail/actions/runs/44211936108)成功を採用。今回のローカルPresentation40件（失敗/skip 0）、対象限定の書式検査、`git diff --check`が成功した。ソース`2e44d43`の[Tests 44242928618](https://github.com/k-o-a-b-c/monetail/actions/runs/44242928618)で製品/検証用x64 Release（各29件の既存WUI2011警告/0エラー）・製品起動・全36シナリオ/722確認が成功。振替一覧は50確認/9.788秒。個別3シナリオ・選択一覧/全件照合・計測・不正指定拒否・PNG4枚生成も成功した。非変更のClient/API/DB/Docker/旧Windows/性能/計算照合等は既存CIの同一fingerprintの成功を再利用した。

自動補充の追加試験で、Loaded時の保持参照が現在のScrollViewerと一致せず監視できない状態を検出し、製品の接続をレイアウト確定後へ変更した。実入力試験は標準垂直Thumbの明示指定、画面内座標の確認、操作間の製品RestorePosition経路、移動も含むSendInputへ修正している。期待件数・既存判定・タイムアウトは緩和していない。途中の[Tests 44240087770 初回](https://github.com/k-o-a-b-c/monetail/actions/runs/44240087770/attempts/1)では、追加試験到達前に既存`input-controls`のEnter後フォーカス確認が1回失敗した。失敗ジョブの再実行と最終全件では通ったが、この一時失敗の原因は未特定であり、解決済みとは扱わない。物理IME/タッチ、高DPI・支援技術等の実Windows手動操作は未検証。タッチ開始は合成呼出であり、実タッチの検証ではない。

## WinUI：科目一覧UserControlの分離

既存[CategoriesScenario.cs](Monetail.WinUI.Smoke/CategoriesScenario.cs)は全確認・期待値を維持し、移管した7コントロールの取得元だけをCategoryListViewのNameScopeへ変更する。既存ソースを正規化して取得元/追加試験呼出以外に差分がないことも確認した。[CategoryListScenario.cs](Monetail.WinUI.Smoke/CategoryListScenario.cs)は同じ`categories`シナリオに接続し、AutomationId・余分なTab停止なし・実Tab/Shift+Tab順・Spaceでの期間切替・選択保持・追加GET/書込なしを確認する。製品と同じView XAML/コードを検証用へリンクする。

基点main `aeb1a18`の[push Tests 44028991687](https://github.com/k-o-a-b-c/monetail/actions/runs/44028991687)成功を変更前の根拠とする。ソース`1c88272`の[Tests 44047430871](https://github.com/k-o-a-b-c/monetail/actions/runs/44047430871)で製品/検証用x64 Release（各29件の既存WUI2011警告/0エラー）、製品起動、全36シナリオ/697確認（今回3確認追加）、単独3シナリオ、一覧/全件照合、PNG4枚生成、不正指定拒否・計測が成功した。科目は48確認/6.894秒で、CRUD・並び順・競合・401復帰を含む。既存の画面遷移・他画面の認証復帰も維持する。

[初回CI 44046570118](https://github.com/k-o-a-b-c/monetail/actions/runs/44046570118)は追加試験の全件数を3件と誤指定して待機失敗した。架空データは4件のため実際の全件数へ修正し、再検証で成功した。製品コード/既存期待値/タイムアウトの変更はない。Client/API/DBなど非変更部分は既存CI選択/fingerprintで成功結果を再利用し、ローカル`git diff --check`も成功。構造の集計条件は[構成資料](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#科目一覧の分離一覧だけ)。LinuxでWinApp CLI/WinUI実行不可のためWindows CIを使い、実Windows手動操作/物理IME/タッチ/高DPI等は未検証。

## WinUI：家計簿選択UserControlの分離

[LedgerChoiceScenario.cs](Monetail.WinUI.Smoke/LedgerChoiceScenario.cs)を既存`connection-flow`へ接続する。未選択/ボタン無効、元のAutomationId/単一選択、一覧クリアと再設定、実上下キー・Tab/Shift+Tab・Enter、ID通知と家計簿openが各1回、同一Window、開く失敗時の選択保持、401時の一覧/選択解除を実Workspace/合成HTTPで確認する。既存の選択→ボタンクリックによる起動も維持する。テストはUserControl自身のNameScopeから内側を取得し、表示確認の型をFrameworkElementへ一般化する（同じVisibility条件を維持）。製品と同じUserControl XAML/コードを検証用プロジェクトへリンクする。

基点main `0e246d2`の[push Tests 44011743170](https://github.com/k-o-a-b-c/monetail/actions/runs/44011743170)成功を変更前の根拠とし、非変更Client/API/DB等は既存CI選択/fingerprintに従って再実行を避ける。ソース`023497b`の[Tests 44015105260](https://github.com/k-o-a-b-c/monetail/actions/runs/44015105260)は初回で成功。製品/検証用x64 Release（各29件の既存WUI2011警告/0エラー）、製品起動、全36シナリオ/694確認（専用入力201＋既存493、今回10確認追加）、単独3シナリオ、一覧/全件照合、PNG4枚生成、不正指定拒否・計測が成功した。`connection-flow`は39確認。既存のレシート/振替401、競合・未保存保護、管理画面の回帰も含む。検証条件/タイムアウトの変更や失敗後の再実行はなく、ローカル`git diff --check`も成功。構造の比較値・集計定義は[構成資料](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/architecture-winui.md#家計簿選択画面の分離第1段階)を参照する。LinuxではWinApp CLI/WinUI実行不可のためWindows CIを使用し、実Windowsの手動操作・物理IME/タッチ/高DPI等は未検証。

## WinUIスモークの選択実行・計測

[run.ps1](Monetail.WinUI.Smoke/run.ps1)は`-Scenario`で1つだけ選択し、`-ListScenarios`で名前とスイートを表示する。指定なしは従来どおり専用入力→既存画面の2プロセスで全件実行し、各120秒の上限・失敗時の非ゼロ終了・`-Capture`による画像と既存ファイル名を維持する。直接exeを起動する場合も、`--scenario`なしでは全件を選ぶ。CIの全件範囲は減らさない。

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
# 既存の撮影・参加者復帰反復も維持する。
& tests/Monetail.WinUI.Smoke/run.ps1 @paths -Capture
& tests/Monetail.WinUI.Smoke/run.ps1 @paths -Scenario participant-authentication-recovery -RepeatParticipantRecovery
```

[App.Scenarios.cs](Monetail.WinUI.Smoke/App.Scenarios.cs)に36シナリオを明示登録する。各シナリオの既存の合成接続/Window初期化を使い、初期ホーム/管理画面と操作ヘルパーの確認は依存があるため`shell`にまとめる。シナリオ内部の確認項目は個別化しない。共通Windowは、単独の入力コントロール試験が自分のWindowを閉じた際に、結果記録前にアプリが正常終了するのを防ぐために保持する。従来の`--transfer-editor-only`とCI用`--existing-only`で2プロセスの分割を維持する。

[SmokeScenarioExecution.cs](Monetail.WinUI.Smoke/SmokeScenarioExecution.cs)は名前の選択と`Stopwatch`計測だけを行う。`smoke-result.json`の既存項目に`scenarios`を追加し、各行に`name`・`suite`・`passed`・`elapsedMilliseconds`・`checks`（このシナリオで成功した確認数）を記録する。実行中は全体`passed:false`で途中結果を保存し、全件成功後だけtrueとする。例外/キャンセルでも失敗行と経過時間を記録して例外を伝播する。ネイティブクラッシュ/強制終了では進行中の完了時間は得られず、最後に書けた結果と既存診断ログを確認する。時間は各シナリオ本体の壁時計経過で、ビルド/製品起動/共通Window準備は含まない。

[verify-scenario-selection.ps1](Monetail.WinUI.Smoke/verify-scenario-selection.ps1)で、一覧と通常全件結果の名前/順序一致、計測と確認数の整合、入力コントロール/振替認証復帰/初期画面の単独起動、初期画面4枚のPNG出力、不正指定の非ゼロ終了と確認未実行をWindows CIで検証する。選択/計測の純粋部分は既存ClientのxUnit構成へ同じソースをリンクして11件検証し、リンク先のCI選択/fingerprintにも回帰2件を追加した。既存製品シナリオの確認条件・期待値、MainWindow、private参照は変更していない。

基点main `d6279d4`の[Tests 43958262780](https://github.com/k-o-a-b-c/monetail/actions/runs/43958262780)成功を変更前の根拠とした。ローカルは選択/計測の11件とPython77件が成功。初回の最小ビルドはテストの`using Xunit`不足で失敗し、補完後の11件で成功した。[初回CI 43976416296](https://github.com/k-o-a-b-c/monetail/actions/runs/43976416296)でClient1234件・API2140件・Node63件・Python77件、旧Windows/実DPAPI/計算照合/性能/Docker/配布スモークも成功。CI選択の共通処理を補足したため初回は全対象を確認し、APIテスト部分は20分8秒だった。

最終ソース`4eb0d3efaec92c0de3200529490168e07886e7ed`の[Tests 43980263516](https://github.com/k-o-a-b-c/monetail/actions/runs/43980263516)はWinUI製品/検証用x64 Release（各30件の既存WUI2011警告/0エラー）・起動・全35シナリオ/646確認（振替163＋既存483）・一覧と全件の照合・単独3シナリオ・shellのPNG4枚・不正指定拒否・計測が成功。追加変更と非関係のClient/API等は先行成功のfingerprintを再利用した。途中のWinUI実行1回は最終ガード反映に伴い自動中断し、成功とは数えていない。既存IME確認の一時失敗は今回再発していないが、原因解決とは扱わない。

| 最終CIの計測対象 | 経過時間 |
| --- | ---: |
| 全35シナリオ本体の合計 | 99.235秒 |
| connection-flow（全件内） | 15.128秒 |
| transfer-reauthentication（全件内） | 7.801秒 |
| input-controls（個別） | 2.577秒 |
| transfer-reauthentication（個別） | 7.703秒 |
| shell（個別・PNG4枚を含む） | 1.714秒 |

この1回のCI環境での参考値であり、性能SLAや一般的な短縮率を示さない。実Windows手動操作/物理IME/タッチ/高DPIや画像の表示品質の手動受入は未実施。製品コード・private参照の整理は対象外。

## WinUI：レシート401認証復帰

[ReceiptRecoveryScenario.cs](Monetail.WinUI.Smoke/ReceiptRecoveryScenario.cs)を`receipt-reauthentication`として追加。既存の2プロセス/各120秒の構成を維持し、専用入力側（互換用suite名`transfer-editor`）で実行する。新規/既存の同一モデル・親入力・未反映下書き・入力コントロール・人物CheckBox・旧版・未確定日時/数値・選択/表示位置、取消/連続401、別本人/接続先、権限喪失、取得失敗→手動再試行、遅延税率応答/終了時破棄、詳細GET/書込なしを確認する。HTTPの401を共通`RunAsync`へ渡す経路であり、**未接続の保存APIから発生する401の実経路や結果不明/409を検証済みとは扱わない**。

基点main `67c4ca1`の[push Tests 44002600030](https://github.com/k-o-a-b-c/monetail/actions/runs/44002600030)成功を変更前の根拠とする。ローカルは保存基準の最小1件と編集モデル/税率/Sessionの関連102件（重複あり）が成功。最初の試行はMSBuildの実行環境制約で停止し、プロセス間通信を許可した実行で成功した。Client全1,235件は[Tests 44006086987のClientジョブ](https://github.com/k-o-a-b-c/monetail/actions/runs/44006086987/job/133781823194)で成功し、以後のWinUI専用変更では再実行せず成功結果を参照した。最終ソース`53ad865`の[Tests 44009865747](https://github.com/k-o-a-b-c/monetail/actions/runs/44009865747)で、製品/検証用x64 Release（各29件の既存WUI2011警告/0エラー）、製品起動、全36シナリオ/684確認（専用入力201＋既存483、新しいレシート復帰30確認）が成功。既存の単独3シナリオ・一覧/全件照合・PNG4枚生成・不正指定拒否・計測も成功した。非変更API/DB等は既存CI選択/fingerprint規則で再利用する。

途中の検証で、新規試験の参照不足、共通操作で無効化した後の位置取得、未実体化入力欄のreadonly設定漏れ、未通知TextChangedによる未保存確認漏れを修正した。コピー試験は既存の振替試験と同じキーイベント処理待ちへ統一した。タイムアウト延長・判定条件の緩和は行っていない。既存IMEの一時失敗・ネイティブアクセス違反は最終CIで再発していないが、過去の原因解決とは扱わない。実APIの保存操作起因401・未完了書込の実経路・物理IME/実Windows手動操作/高DPI等は未検証。

## WinUI：画面表示と編集破棄の分離（第1段階）

[NavigationLifetimeScenario.cs](Monetail.WinUI.Smoke/NavigationLifetimeScenario.cs)を既存`transfer-reauthentication`に接続する。ログイン表示だけでは家計簿/認証コンテキストを変更しないこと、未承認遷移のガード、記録ホーム一覧のリセット/家計簿解除と振替・レシート編集の独立性、同じモデル/入力コントロール/未確定文字列/旧版の保持、明示破棄、詳細GET/保存なしを確認する。レシート401復帰を新規実装するテストではない。

既存の連続401/別本人/別接続先/マスタ失敗と再試行/結果不明/409/通常離脱、および人物・科目・支払方法・参加者の復帰シナリオは削除・緩和しない。基点main `44ebeed`の[push Tests 43984012725](https://github.com/k-o-a-b-c/monetail/actions/runs/43984012725)成功を変更前の根拠とし、非変更Client/API/DB等はCIのfingerprint規則に従って再利用する。ソース`eeac84a`の[Tests 43995028903](https://github.com/k-o-a-b-c/monetail/actions/runs/43995028903)で製品/検証用x64 Releaseビルド（各30件の既存WUI2011警告/0エラー）、製品起動、全35シナリオ/654確認（振替171＋既存483、今回8確認追加）が成功。連続401・通常離脱・結果不明・409・各管理画面の復帰を含む。既存の単独3シナリオ、一覧/全件の照合、PNG4枚生成、不正指定拒否・計測も成功した。再実行はなく、既存IME確認の一時失敗・ネイティブアクセス違反は今回再発していないが、過去の原因解決を意味しない。ローカルは`git diff --check`成功。実Windows手動操作・物理IME/タッチ/高DPI等は未検証。

## WinUI：振替401後の既存画面復元（第4-B）

[TransferRecoveryScenario.cs](Monetail.WinUI.Smoke/TransferRecoveryScenario.cs)を追加。実Workspace/Transport・合成HTTP・実OAuthループバックを使い、新規/更新/流用/削除401、ログイン取消、同じWindow/コントロール/モデル/Draftと不変要求の同一性、同じ本人/接続先だけの復帰、マスタ再取得、詳細GET/自動保存なし、同じJSONの明示再送を確認する。未確定日時/金額・補完由来・文字選択/スクロール、マスタ503→一時readonly→再試行・名称だけ更新、別本人/接続先での破棄、Viewer/人物未対応Editor/保存済み片側が他人所有/参加解除での書込禁止、結果不明再送中401、進行中候補の中断・遅延応答破棄・終了時のメモリ破棄も対象。通常ナビゲーションの未保存保護と第4-A等の既存回帰は省略しない。

PR #187の連続401修正では、人物再取得中の再401を新規/更新/流用/削除で確認し、最初の復帰情報と未完了要求の同一性・入力/選択由来/旧版・同じJSONの明示再送を検証する。支払方法再取得中の再401は、未確定日時/金額・補完由来・元のWindow/コントロールを保持し、最初のフォーカス/文字選択/スクロール位置へ通常復帰する経路と、マスタ503後の手動再試行経路を検証する。ソース`09e665ccb4db708f3f9565fad8aebe458b168554`の[Tests 43954227708](https://github.com/k-o-a-b-c/monetail/actions/runs/43954227708)が成功。製品/検証用x64 Release（各30警告/0エラー）・起動・振替163確認＋既存483確認＝646確認が成功した。既存の409最新採用、ログアウト/家計簿切替保護も含み、既存IME確認の一時失敗は今回は再発しなかった。原因は未特定のままとし、解決済みとは扱わない。Client/API/DB等の非変更部分は従来の成功fingerprintを再利用した。

Clientは既存baselineから保存済みの両支払方法IDを読み取るだけの2プロパティを追加。入力変更/最新採用の前後で権限評価の基準を保つ[回帰1件](Monetail.Windows.Client.Tests/TransferEditorStateTests.cs)が成功した。ローカルReleaseは最小1件→編集/版/キャッシュの関連104件、追加の認証Session20件が成功（最小との重複あり、失敗/skipなし）。変更前のmain `084787d3c9b1bf7ebe3102b4dc5360cc258690f1`の[push Tests 43895342659](https://github.com/k-o-a-b-c/monetail/actions/runs/43895342659)を採用し、非変更部分はCI選択/fingerprintに従って再利用する。

ソース`af2ae3e7456fe5a41af6eb6785d2fd9b8ee0c5d1`の[Tests 43907437675](https://github.com/k-o-a-b-c/monetail/actions/runs/43907437675)が成功。製品/検証用x64 Release（各30警告/0エラー）・製品起動・振替149確認＋既存483確認＝全632確認が成功した。Client全1223件はClient最終変更を含むソース`aef66ce`の[Tests 43902209985・Clientジョブ](https://github.com/k-o-a-b-c/monetail/actions/runs/43902209985/job/133421706208)で成功し、以後のWinUI専用変更では成功fingerprintを再利用した。API/DB/旧Windows/性能等の非変更部分もCI選択条件に従って再利用した。

検証途中、[Tests 43906321524](https://github.com/k-o-a-b-c/monetail/actions/runs/43906321524)の既存レシート科目メモの合成IME Enter確認が1回失敗した。該当する製品/試験コードと判定条件は変更せず、最終CIでは成功したが原因解決とは扱わない。新規試験ではレイアウト確定前の末尾位置を期待していた誤りを途中位置での退避/復帰比較に修正し、終了時の状態破棄は最後のWindow閉鎖による検証プロセスの正常終了と分離して確認する。タイムアウト延長・既存確認の削除/緩和は行っていない。

入力値の復元用コピー/シリアライズ/ディスク保存や振替詳細の追加GETは導入していない。復帰メタデータは本人/家計簿/接続先とフォーカス/文字選択/スクロールのみ。通常のログアウト/家計簿切替は既存離脱保護を通し、401専用の画面切替だけを許可する。DB/API/残高連動/改行貼り付け/外部ライブラリは変更なし。WinAppCLIはLinuxで利用できず、既存標準WinUIコントロールとWindows CIで検証する。実API/NAS・実パスキーブラウザー、物理IME/タッチ、高DPI/ハイコントラスト等の手動受入は未実施。

## WinUI：振替409競合からの復旧（第4-A）

[TransferConflictScenario.cs](Monetail.WinUI.Smoke/TransferConflictScenario.cs)で、PUT/DELETEの409後の2択、旧入力/版/応答latestの保全、初期2択からの採用と警告欄からの採用、破棄確認取消、読み取り専用での実Ctrl+C・スクロール・Ctrl+Enter禁止、8項目の明示採用と追加GETなし、新要求ID/最新revisionでの更新・削除を確認する。合成HTTPは実Workspace/Transportを通し、APIの版照合を模倣して行版が違えば409を返す。request_conflict・403・404・401・結果不明の表示分離と最新採用非表示は[既存の安全性試験](Monetail.WinUI.Smoke/TransferSafetyScenario.cs)でも検証する。通常CRUD・候補/補完・フィルター・レシート等の回帰は省略しない。

既存Clientモデル/DTOは変更せず、ローカルReleaseで最新採用の最小1件と編集モデル/受信revision/権限の関連106件が成功（重複あり、失敗/skipなし）。変更前は基点main `362d31acc5f910bbe6d9ae65ab177bbcecd954cd`の[push Tests 43879330803](https://github.com/k-o-a-b-c/monetail/actions/runs/43879330803)を採用し、Client全件/API/Docker/旧Windows/性能等はCI選択/fingerprintに従って成功結果を再利用する。

第4-A当初ソース`bd1be4f82eac865d87f72704f1c12122050e3b99`の[Tests 43883023127](https://github.com/k-o-a-b-c/monetail/actions/runs/43883023127)が成功。WinUI製品/検証用x64 Releaseビルドは各30警告/0エラー（追加CS8602なし）、製品起動、振替側95確認＋既存483確認＝全578確認が成功した（追加24確認）。初回スモークは競合前の未ロード入力への設定で停止し、最小成立の準備だけ既存のLoaded/フォーカス確認へ合わせた。待機上限・判定条件は緩和していない。既存x:Bind等の警告は残る。

［最新を読み込む］のTab順修正では、PUT/DELETE競合後の実Tab（戻る→警告直後の最新読込→日付）とShift+Tabの逆移動、移動だけでは採用・送信しないことを追加確認する。通常編集・最新採用後は日付→時刻→振替名→元→先→金額→メモ→更新の実Tab順と未変更判定を維持する。ソース`aa9ea172bc90f9abf26ed6056542cafaef660a07`の[Tests 43889435986](https://github.com/k-o-a-b-c/monetail/actions/runs/43889435986)で製品/検証用x64 Release（各30警告/0エラー）・起動・振替99確認＋既存483確認＝全582確認が成功。非変更のClient等は前回成功結果を再利用した。

API/DB/Client契約・外部ライブラリの変更なし。当該第4-Aの対象外だった401後の編集復元は上記第4-Bで接続済み。残高キャッシュ連動は対象外。実API/NAS、物理IME/タッチ、高DPI/ハイコントラスト/スクリーンリーダーの実Windows手動受入は未実施。LinuxでWinAppCLIは利用できず、既存標準Button/ContentDialog/InfoBarとWindows CIで照合する。旧版の競合MessageBox/再読込通知から、新版正本の応答latest採用へ変更する。

## WinUI：振替専用入力・候補補完・保存（第3工程）

[TransferEditorRulesTests.cs](Monetail.Windows.Client.Tests/TransferEditorRulesTests.cs)・[TransferSavedListTests.cs](Monetail.Windows.Client.Tests/TransferSavedListTests.cs)にClient26件を追加。ローカルReleaseは最小2件→追加と既存一覧の関連56件→不一致条件だけの解除1件が成功（段階間に重複あり）。Admin/Editor/Viewer・人物未対応、人物/支払方法の期間両端、入力不変、保存後の共通年月と独立AND/名前条件調整、店名下書き/確定値の保全、先頭300件での発見/未発見とfocus・cursor・先頭復帰・404の1回復旧・旧応答破棄を検証する。Clientソース/テストを含む`10e57346530cf457ba565c388115ea1f1984fe17`の[Tests 43835870141](https://github.com/k-o-a-b-c/monetail/actions/runs/43835870141)で全1218件（失敗/skipなし）が成功。

[入力とCRUD](Monetail.WinUI.Smoke/TransferEditorScenario.cs)・[結果不明/権限/競合](Monetail.WinUI.Smoke/TransferSafetyScenario.cs)・[候補/実キー](Monetail.WinUI.Smoke/TransferSuggestionScenario.cs)・[保存後focus/詳細取得](Monetail.WinUI.Smoke/TransferFocusScenario.cs)を追加。合成HTTPでも実際のWorkspace/Transportを通し、POST/PUT/DELETE、確認取消と警告統合、読み取り専用のコピー/操作非表示、応答喪失後の同一JSON再送と二重登録防止、401/403/404/409の入力/旧版保全、候補プレビュー/Esc/Tab/Enter・IME保護・旧補完破棄、未保存離脱、保存行の途中開始/先頭復帰と詳細GETの二重起動/取消を確認する。

`run.ps1`は製品を一度起動確認し、新しい振替入力と既存全画面を別の検証プロセスで実行する。どちらも従来の120秒上限を維持し、既存回帰を省略しない。実画面試験でスクロール境界のTab順と`TransferWriteUncertainException`受信漏れを修正。合成操作も実フォーカス/入力通知後の状態・Unspecifiedの秒精度日時に整え、既存の判定条件を緩和していない。保存準備では利用者入力の通知を配送してから値を検証し、未確定候補の表示文字列を業務入力へ読み戻さない。

レビュー前ソース`5efc9919f0661e45b44aef3f152740d120cef983`の[Tests 43845775781](https://github.com/k-o-a-b-c/monetail/actions/runs/43845775781)が成功。製品/検証用のWinUI x64 Releaseビルド（30警告/34警告・各0エラー）、製品起動、振替入力57確認＋既存483確認＝全540確認が成功した。当初残っていたnullable参照警告2箇所は下記レビュー対応で解消。本作業の実行で0xC0000005は観測していないが、過去のアクセス違反の根本原因解消を証明するものではない。

変更前は基点main `6958ae9a5ed242fcf6eb3f52111b354ca1e21f70`の[push Tests 43828563302](https://github.com/k-o-a-b-c/monetail/actions/runs/43828563302)成功を採用。Clientと影響外のAPI/Docker/旧Windows/性能等はCIの選択/fingerprintに従って成功記録を再利用し、影響外の全件をローカルで再実行していない。API/DB/Migration・外部ライブラリは変更していない。

実API/NAS、実Windowsの物理IME・タッチ・高DPI/ハイコントラスト等の手動確認は未実施。実キー/マウス注入は合成CIの確認であり、実機手動の受入済みとは扱わない。LinuxではWinAppCLIを使用できず、[公式GalleryのAutoSuggestBox](https://github.com/microsoft/WinUI-Gallery/blob/main/WinUIGallery/Samples/AutoSuggestBox/AutoSuggestBoxPage.xaml.cs)のイベントと既存SDKによるWindowsビルドで照合。残高連動は[実装境界](../docs/specs/winui/screen-inventory.md#記録集計)のとおり次工程。

### PR #185のレビュー対応

同一支払方法のエラーを振替先直下へ分離し、選択保持・指定文言・修正時解除・保存ボタン/Ctrl+Enterの禁止を実画面で検証する。Windowの明示的なnull検証でCS8602を解消し、API正本と旧版比較資料の実装状態を同期した。

メモは実クリップボード/Ctrl+VでCR・LF・CRLFを検証する。当初の全文保持要求に対し、標準1行TextBoxは1行目に切り詰め、Paste捕捉後のText設定でも同じ結果となった（[初回](https://github.com/k-o-a-b-c/monetail/actions/runs/43853482727)、[捕捉後](https://github.com/k-o-a-b-c/monetail/actions/runs/43854108283)の失敗）。2026-11-16の利用者承認に従い独自Paste処理を撤去し、標準動作・元クリップボード不変・貼り付けだけで送信しないこと・全削除時のnullを検証する期待値へ変更した。追加試験は明示破棄で編集離脱を完了し、次の合成Windowへ閉鎖確認を持ち越さない。既存の実ダブルクリック試験はWindowをOSの作業領域内へ配置し、対象の画面座標も確認する（待機上限・成功条件は維持）。TextBox全体の改行除去方式は[保留](../docs/specs/winui/common/input.md#貼り付け時の改行処理保留)。API/Clientへ直接渡す改行入りメモは引き続き拒否する。

Clientには同一IDとCR/LF/CRLFの入力/保存済みID/版の保全4件を追加。ローカルは最小4件と関連144件が成功（重複あり）。Clientソース/テストが同じ`06effd34464062ebb185f42dd8f05371627049e4`の[Clientジョブ133253929662](https://github.com/k-o-a-b-c/monetail/actions/runs/43854108283/job/133253929662)で全1222件が成功（親run全体は当時の貼り付け試験で失敗）。

レビュー修正の最終ソース`0d75d4b84c56f910c71d5b211ed9a148f047ee06`の[Tests 43858400897](https://github.com/k-o-a-b-c/monetail/actions/runs/43858400897)が成功。製品/検証用WinUI x64 Releaseビルドは各30警告/0エラー（対象CS8602は0件）、製品起動と振替入力71確認＋既存483確認＝全554確認が成功した。既存のx:Bind等の警告は残る。実API/NAS・物理IME/タッチ/高DPI/ハイコントラストの手動確認は未実施。

## WinUI：振替一覧・記録ホームの共通フィルター

導入時はClientに新規27件を追加した。現在の表示状態は[TransferListViewModelTests](Monetail.Windows.Presentation.Tests/TransferListViewModelTests.cs)等へ移管し、共通検索契約は[RecordSearchStateTests](Monetail.Windows.Client.Tests/RecordSearchStateTests.cs)等へ残す。共通条件と独立した店名/振替名の下書き、年月境界、0/1/99/100/101/201件、API順/カーソル/選択、300件補充上限・続行、二重取得、手動再試行、invalid_cursorの1回復旧、検索変更・中断/復帰・旧応答破棄を検証する。ローカルReleaseは最小2件→関連30件→追加の旧検索応答1件が成功（段階間に重複あり、失敗/skipなし）。関連検証の初回はコピー元型名が残ったコンパイルエラーで未実行となり、既存共通検索モデルへ修正した。

[TransferListScenario.cs](Monetail.WinUI.Smoke/TransferListScenario.cs)・[TransferNavigationScenario.cs](Monetail.WinUI.Smoke/TransferNavigationScenario.cs)で初期配置、6列表示、共通AND条件、独立した文字列検索、狭幅1行/横スクロール/画面外への標準フォーカス移動・UIA、一覧スクロールとの独立、0件/読込/失敗/再試行、401/404、初回と追加取得の中断・同一条件での復帰/選択/非先頭スクロール保持を追加。振替/残高の登録入口は無効のままで、振替一覧GETだけを呼ぶ。スモーク作成中の失敗は、検証プロジェクトの新規ソース参照漏れ、名前のない既存ボタンの検索方式、通信完了直後の描画未確定での寸法確認を修正した。寸法は`UpdateLayout()`後に確認し、判定条件やタイムアウトは緩和していない。

変更前は基点main `1d35a04a6d4fa030291eeab1bfc7a55aea8d2182`の[push Tests 43776723558](https://github.com/k-o-a-b-c/monetail/actions/runs/43776723558)成功を採用。Clientソース/テスト`d40771254b07e32d457a1e4c538574ff1b596fb0`の[Tests 43816241940](https://github.com/k-o-a-b-c/monetail/actions/runs/43816241940)で全1192件（失敗/skipなし）が成功し、最終ソース`f706ad3a61fa05765fae1844b1bda0c6bb135bb2`の[Tests 43817480270](https://github.com/k-o-a-b-c/monetail/actions/runs/43817480270)でWinUI製品/検証用x64 Releaseビルド・製品起動・既存449確認を含む全483確認が成功。両ビルドは各30警告/0エラー。Client・API・Docker・旧Windows・性能等はCIの選択/fingerprintに従って成功記録を再利用した。API/DB/外部ライブラリは変更せず、実運用データへ操作していない。

実API/NAS接続、実Windowsでのマウス/タッチ/Tab、Light/Dark/ハイコントラスト・高DPIの手動確認は未実施（Darkと標準フォーカス/UIAは合成スモークで確認）。Linux環境にはWinAppCLIがなくWindows用実行物も使用できないため、標準コントロールを既存SDKのWindowsビルド/スモークで検証した。振替入力・保存後focus・残高API・スプリッター/比率保存は後続。

## Windows Client：振替編集状態モデル

PR #182追加修正：空白だけの振替名では補完を開始せず、入力や選択を変更しない。null/空文字・ASCII空白/改行・全角空白・NBSP・EM SPACE/NNBSP・混在空白、文字の前後のUnicode空白を保持する回帰9ケースを追加。ローカルReleaseで編集モデル全94件が成功（失敗/skipなし）。`string.IsNullOrWhiteSpace`を使い、Trimや正規化は追加していない。

修正ソース`22204798f8039e0c114eaf2b56ffd217b9c1e776`の[Tests 43771823054](https://github.com/k-o-a-b-c/monetail/actions/runs/43771823054)でClient全1165件・実DPAPI3件、WinUI製品/検証用Releaseビルド・製品起動・既存449確認が成功。両WinUIビルドは各30警告/0エラー（警告対象のXAML等は未変更）。修正前はPR先端`2d3fd52`の[Tests 43770644447](https://github.com/k-o-a-b-c/monetail/actions/runs/43770644447)成功を採用し、影響外の検証は既存の選択・fingerprintで成功記録を再利用した。API・JSON契約は変更していない。

[新規/既存](Monetail.Windows.Client.Tests/TransferEditorStateTests.cs)・[保存準備/入力保全](Monetail.Windows.Client.Tests/TransferEditorSaveTests.cs)・[補完](Monetail.Windows.Client.Tests/TransferEditorAutofillTests.cs)・[競合/読み取り専用](Monetail.Windows.Client.Tests/TransferEditorConflictTests.cs)に85ケースを追加。6項目/ID/版の保持、未選択、未確定日時/金額の生文字列、メモnull/空文字/空白、値を戻した際の未保存解消と由来だけの変更の除外を確認する。手動/保存済み選択の保護、自動値の再補完/両nullでの解除、条件変更して戻した場合/別モデル/新しい要求文脈の旧応答拒否、関係しない時刻/金額/メモ入力中の保全も検証。登録/更新/流用Snapshot、削除ID/版、日時警告、最新8項目の確認付き採用、403/404から競合採用による書込復帰の禁止、各失敗時の状態保全を確認する。

ローカルReleaseは最小2件→新規84件→追加した未入力保全1件と既存振替書込28件の計29件が成功（段階間に重複あり、失敗/skipなし）。基点main `14062ba0250f558702164d0dacc7b54d17f6cf2f`の[push Tests 43768604262](https://github.com/k-o-a-b-c/monetail/actions/runs/43768604262)成功を変更前の根拠とする。入力検証は既存書込の処理を内部共用し、要求生成・requestId発行はしない。HTTP/保存・認証復帰・UI/入力確定・マスタ取得/残高更新は後続。API/JSON/DB/Migration・WinUI/XAML・外部ライブラリは変更していない。

ソース`47a3d1c538ed11b873d03edb4616de36143200a3`の[Tests 43770181840](https://github.com/k-o-a-b-c/monetail/actions/runs/43770181840)でClient全1156件（失敗/skipなし）・実DPAPI3件・Python75件、WinUI製品/検証用Releaseビルド・製品起動・既存449確認が成功。両WinUIビルドは各30警告/0エラー（警告対象のXAML等は今回未変更）。影響外のAPI/Docker/旧Windows/性能等はCIの選択・fingerprintに従って成功記録を再利用し、ローカル全件検証の重複実行は避けた。変更文書のローカル参照先187件と差分検査も成功。実API/NAS接続・実Windowsの手動操作と、後続の振替WinUIからのモデル接続は未検証。

## Windows Client：振替書込3種類

PR #181の追加修正：[TransferRevisionTests.cs](Monetail.Windows.Client.Tests/TransferRevisionTests.cs)の16ケースで詳細GET・PUT/DELETEの409 latestがUUID v4を受理し、v7/v1・不正variant・空UUIDを拒否すること、振替/支払方法のv7 IDは引き続き受理することを確認。ローカルReleaseで新規16件と既存振替読取/書込273件が成功（失敗/skipなし）。受信revisionの共通検証だけを強化し、API・JSON契約は変更していない。

修正ソース`d4d5aa096e8cc5e8568258393808b0bffd4140bf`の[Tests 43759628036](https://github.com/k-o-a-b-c/monetail/actions/runs/43759628036)でClient全1071件・実DPAPI3件、WinUI製品/検証用Releaseビルド・製品起動・既存449確認が成功。変更前はPR先端`4078950`の[Tests 43758316174](https://github.com/k-o-a-b-c/monetail/actions/runs/43758316174)成功を採用し、影響外のAPI/Docker/旧Windows/性能等は既存CIの選択・fingerprintに従って成功記録を再利用した。両WinUIビルドは各30警告/0エラー（警告対象のXAML等は未変更）。実API/NAS接続・実Windowsの手動操作は未検証。

[基本送信](Monetail.Windows.Client.Tests/TransferWriteTests.cs)・[入力](Monetail.Windows.Client.Tests/TransferWriteInputTests.cs)・[成功/競合/エラー](Monetail.Windows.Client.Tests/TransferWriteResponseTests.cs)・[再送/認証/通信](Monetail.Windows.Client.Tests/TransferWriteRetryTests.cs)に合成HTTPの128ケースを追加。POST/PUT/DELETEのURL/項目/UUID v4、ローカル秒精度・Int32・UTF-16/空白/全改行文字、空本文/201/204とLocationの同一家計簿・D形式・オリジン・生パス検証、固定要求/別操作や家計簿への流用拒否、409最新8項目と必須null/型/対象ID・request_conflict、403/404権限と429/503を確認する。認証更新後の本文不変、アカウント変更/再度401、通信断/タイムアウト/キャンセル/不正成功後の明示再送、振替409を含む64KiB境界のContent-Lengthあり/なしも検証する。

ローカルReleaseは最小2件→追加123件（122成功/Location1件失敗）→修正と強化の関連23件→既存振替読取・レシートを含むClient全1055件が成功（段階間に重複あり、最終の失敗/skipなし）。失敗は通常のLocation読取がURIの`/x/../`を正規化していたため、生ヘッダーを検証して修正した。既存テストの判定は緩和していない。基点main `31d2e2a89091556f7afc05af7e715f8bfe0b75bf`の[push Tests 43756692482](https://github.com/k-o-a-b-c/monetail/actions/runs/43756692482)成功を変更前の根拠とする。API/DB/Migration・WinUI/XAML・外部ライブラリは変更せず、実運用データへ操作していない。実API/NAS接続・実Windows手動操作は未検証。編集モデル・保存後の一覧/残高キャッシュ失効は後続工程。

ソース`30c3f1feef0c83d2cea7c5c6ffcf35d8f6784300`の[Tests 43757927110](https://github.com/k-o-a-b-c/monetail/actions/runs/43757927110)でClient全1055件（失敗/skipなし）、実DPAPI3件、Python75件、WinUI製品/検証用Releaseビルド・製品起動・1シナリオ449確認が成功。両WinUIビルドは各30警告/0エラー（警告対象のXAML等は今回未変更）。API/Docker/旧Windows/性能等は既存の選択・fingerprintに従って成功記録を再利用し、影響外の全件検証は再実行していない。変更文書のローカル参照先161件と差分検査も成功した。

## Windows Client：振替読取4種類

[基本応答](Monetail.Windows.Client.Tests/TransfersWorkspaceTests.cs)・[クエリ](Monetail.Windows.Client.Tests/TransferReadQueryTests.cs)・[厳密JSON/境界](Monetail.Windows.Client.Tests/TransferReadBoundaryTests.cs)・[ストリーム/サイズ](Monetail.Windows.Client.Tests/TransferReadStreamingTests.cs)・[業務エラー](Monetail.Windows.Client.Tests/TransferReadErrorsTests.cs)・[認証/通信](Monetail.Windows.Client.Tests/TransferReadAuthenticationTests.cs)に合成HTTPの145ケースを追加。4種類のURL/省略と空文字/元表記/不透明cursor/focus、7/8項目と必須NULL・不正型/重複プロパティ/ID、ローカル秒精度・Int32/UTF-16境界、100件・元文字列候補と重複・両null補完を検証する。認証更新時の同一GET、別アカウント/家計簿の分離、403/404権限情報と429/503、通信断/実10秒タイムアウト/利用者キャンセルも確認する。64KiB超の一覧/詳細はストリームで成功し、候補/補完/エラーはContent-Lengthあり/なしとも64KiB制限を維持する。

ローカルReleaseは最小2件→追加141件→強化した境界8件→既存レシートを含むClient全927件が成功（段階間に重複あり、最終の失敗/skipなし）。関連試験の初回はテスト準備のJSON文字列のC#構文エラーで未実行となり、JSON生成へ直して実行した。新規ケース数はテスト検出でも145件と照合。既存の件数表778件とは別に、現在の全件実行結果927件で表を更新した。レシートClient・API/DB・WinUIは変更せず、自動再検索/補完適用は追加していない。実API/NAS接続・実Windowsの手動操作は未検証。

基点main `6e27aa9746716723732d842d7d071ca101d34e3a`の[push Tests 43748582010](https://github.com/k-o-a-b-c/monetail/actions/runs/43748582010)成功を変更前の根拠とする。ソース`9c22ff5e6ef6fa3b701bb8733e310dd0efd5731b`の[Tests 43750933370](https://github.com/k-o-a-b-c/monetail/actions/runs/43750933370)でClient全927件・実DPAPI3件・Python75件、WinUI製品/検証用Releaseビルド・製品起動・1シナリオ449確認が成功。両WinUIビルドは各30警告/0エラー（警告対象のXAML等は今回未変更）。API/Docker/旧Windows/性能等は既存の選択・fingerprintに従って再実行せず成功記録を再利用した。変更文書のローカル参照先153件・差分検査も成功。既存のテスト判定・タイムアウトは緩和していない。

## 振替自動補完GET

[基本応答](Monetail.Api.Tests/TransferAutofillTests.cs)・[選択/期間](Monetail.Api.Tests/TransferAutofillSelectionTests.cs)・[入力](Monetail.Api.Tests/TransferAutofillInputTests.cs)・[権限/途中変更](Monetail.Api.Tests/TransferAutofillSecurityTests.cs)・[家計簿分離](Monetail.Api.Tests/TransferAutofillIsolationTests.cs)・[SQL計画](Monetail.Api.Tests/TransferAutofillQueryPlanTests.cs)に実HTTP/本番DI/隔離SQLiteの86件を追加。完全一致/表記ゆれ非一致、更新UTC/IDの順序と取引日時・作成日時・使用回数の非優先、無効履歴のスキップと同一履歴の両側、指定元だけを応答しないこと、両支払方法/所有人物の期間境界、Editorの双方所有、全権限・指定元の403/404/期間外の両null、厳密クエリ/UTF-16/日付/UUIDを確認する。

候補取得後と指定元確認中の役割/人物対応変更、認証失効/参加解除を検証し、書込可能な状態が続いても古い候補を両nullにして再検索しないことをSQL回数でも確認。空履歴・期間外指定元でも最後の権限確認を省略しない。共有120回枠、保存障害の情報非公開、DB/監査/版/再送記録の非変更、他家計簿の同一振替IDと指定元の存在情報非公開を検証する。

1,002履歴（新しい1,001件が使用不可）の実SQLを捕捉し、Admin/Editorと指定元あり/なしの4条件で古い有効な履歴を取得。EXPLAIN QUERY PLANで既存索引のSEARCH・全表SCAN不使用・更新UTC順の一時B-treeを確認する。LIMIT 1は有効条件を適用した後の結果1組だけに使用し、履歴探索の件数上限は追加しない。

ローカルReleaseは最小2件→追加86件→既存振替CRUD/候補/レシート補完・共有権限処理の代表12件が成功（段階間に重複あり、失敗/skipなし）。変更前は基点main `8a6fd1533bb58aa2c7e4be4aacb673b989c038a7`の[push Tests 43708775155](https://github.com/k-o-a-b-c/monetail/actions/runs/43708775155)成功を採用。全APIのローカル重複実行は行わず、影響外のClient/WinUI/旧Windows/性能等はCIの既存選択・fingerprintに従って成功記録を再利用する。DB/索引/Migration・Client/WinUIは変更せず、実運用DBには操作していない。実NAS/実Windows接続・実運用データ規模の性能は未検証。

ソース`cc33f27aa4d28be0373238c60021eeaa1b14afd8`の[Tests 43712768379](https://github.com/k-o-a-b-c/monetail/actions/runs/43712768379)でAPI全2140件（失敗/skipなし）、Node63件、Python75件、旧VB実計算24ケース照合、Dockerビルド/起動/サーバー/配布アーカイブ、更新・DB/PFX等のバックアップ/復元保全が成功。変更文書のローカル参照先ファイル445件・差分検査も成功した。

## 振替名候補GET

[基本応答](Monetail.Api.Tests/TransferSuggestionsTests.cs)・[検索](Monetail.Api.Tests/TransferSuggestionsSearchTests.cs)・[入力](Monetail.Api.Tests/TransferSuggestionsInputTests.cs)・[アクセス](Monetail.Api.Tests/TransferSuggestionsSecurityTests.cs)・[SQL計画](Monetail.Api.Tests/TransferSuggestionsQueryPlanTests.cs)に実HTTP/本番DI/隔離SQLiteの50件を追加。q省略/空/部分一致/0件、100/101候補とhasMore、201同名履歴の重複除去と古い一致の検索、MAX更新UTC/元文字列BINARY順（BMP外文字を含む）、英数字だけの同一視と元表記の保持、かな/記号/互換文字/その他の文字種の非同一視、空白/SQLワイルドカードの文字どおりの検索、UTF-16境界・不正クエリを検証する。全ロール/人物未対応、同一振替IDがある別家計簿、401/404/共有120回枠、取得後の認証/参加/役割/人物対応変化、保存障害、並行検索、DB非変更も確認する。役割/人物対応が変わっても参加・参照権限を維持する場合は200、参加解除は404、認証失効は401とする。

実際にAPIが発行したSQLを捕捉し、1,001振替のqなし/ありの両方でEXPLAIN QUERY PLANを検証。既存`ix_ledger_transfers_transaction`による家計簿検索、GROUP BY/ORDER BYの一時B-tree、集約後のLIMIT 101・OFFSET/COUNT不使用を確認する。新しい索引・列・独自の性能SLAは追加しない。

ローカルReleaseは最小2件→追加50件→既存振替GET/POST/PUT/DELETEとレシート候補の代表5件が成功（段階間に重複あり、失敗/skipなし）。変更前は基点main `b745e047d35ede0181d65d1bbab40e62cac569f0`の[push Tests 43702421867](https://github.com/k-o-a-b-c/monetail/actions/runs/43702421867)成功を採用。全APIのローカル重複実行は追加せず、影響外のClient/WinUI/旧Windows/性能等はCIの既存選択・fingerprintに従って成功記録を再利用する。自動補完・Client/WinUI・DB/索引/Migrationは変更せず、実運用DBには操作していない。実NAS/実Windowsからの接続・実運用データ規模の性能は未検証。

ソース`0b6288e43b6982d5aac9ae77a676bb30bb2553f8`の[Tests 43705873585](https://github.com/k-o-a-b-c/monetail/actions/runs/43705873585)でAPI全2054件（失敗/skipなし）、Node63件、Python75件、旧VB実計算24ケース照合、Dockerビルド/起動/サーバー/配布アーカイブ、更新・DB/PFX等のバックアップ/復元保全が成功。変更文書のローカル参照108件・差分検査も成功した。

## 振替DELETE：削除

[正常系](Monetail.Api.Tests/TransferDeleteTests.cs)・[入力](Monetail.Api.Tests/TransferDeleteInputTests.cs)・[権限](Monetail.Api.Tests/TransferDeleteAccessTests.cs)・[再送](Monetail.Api.Tests/TransferDeleteReplayTests.cs)・[原子性/競合](Monetail.Api.Tests/TransferDeleteSafetyTests.cs)に実HTTP/本番DI/隔離SQLiteの72件を追加。厳密な2項目JSON/UUID v4、全ロール/両所有権/家計簿分離、版競合と最新8項目の公開前権限確認、実DELETE時の原子的版条件、同時DELETE/PUT、同一/異内容/別操作者/操作/対象/版/家計簿の再送、再起動・所有支払方法削除/人物対応解除後の成功再送、両書込段階の失敗・権限/認証/対応/所有権変化での全表rollback、CSRF/Origin/共有20回枠を検証する。削除後の詳細404/一覧除外と、他振替/人物/支払方法/レシート等の保持を確認。未実装ルートの既存試験はDELETEだけを実装済みに変更し、詳細POSTの拒否は維持する。

ローカルReleaseは最小2件→追加72件→対象外振替の保持を強化した正常ケースと既存GET/POST/PUTの代表7件が成功（段階間に重複あり、失敗/skipなし）。全APIのローカル再実行は行わず、下記の最終CIで確認した。影響外のClient/WinUI/旧Windows/性能等は既存の選択・fingerprintに従って成功記録を再利用する。実運用DBには操作していない。実NAS/実Windows接続・実運用データでの検証は未実施。候補/補完・Client/WinUI・DB/索引/Migrationは変更していない。

基点main `4dd0414b8834b2ceafc7f7b6e7f5be305c1bc507`の[push Tests 43697002173](https://github.com/k-o-a-b-c/monetail/actions/runs/43697002173)成功を変更前の根拠とする。ソース`0e3b0bc4d3e13be047ae760a2ae06955cbcbd89a`の[Tests 43697845272](https://github.com/k-o-a-b-c/monetail/actions/runs/43697845272)でAPI全2004件（失敗/skipなし）、Node63件、Python75件、旧VB実計算24ケース照合、Dockerビルド/起動/サーバー/配布アーカイブ、更新・DB/PFX等のバックアップ/復元保全が成功。変更文書のローカル参照129件と差分検査も成功した。

## 振替PUT：更新

[TransferUpdateTests.cs](Monetail.Api.Tests/TransferUpdateTests.cs)・[入力](Monetail.Api.Tests/TransferUpdateInputTests.cs)・[権限](Monetail.Api.Tests/TransferUpdateAccessTests.cs)・[安全性](Monetail.Api.Tests/TransferUpdateSafetyTests.cs)・[再送](Monetail.Api.Tests/TransferUpdateReplayTests.cs)に102件を追加。既存の本番DI/実HTTP/隔離SQLite fixtureを使い、8項目の厳密JSON、UUID v4/UTF-16/ローカル日時/金額/メモ、変更前後4か所の所有権、各ロール、別家計簿、両マスタの期間端点を検証する。通常更新の監査2項目変更/作成監査保持、別操作者、無変更時の振替UPDATE禁止・空文字/null同値、原子的な旧版条件、最新8項目、競合時の非公開、並行保存/同時再送、異内容/版/対象/操作者/操作の要求ID競合、再起動後再送、権限/認証/人物対応/所有権/期間変化と途中失敗の全表ロールバック、既存20回共有枠・CSRF/Originを確認する。未実装ルート保護の当時の試験はPUTだけを実装済みに変更した。DELETE実装後は上記の削除試験へ置き換え、詳細POSTの拒否を維持する。

ローカルReleaseは最小2件→追加85件（83成功/2失敗）→失敗2件と新規17件（18成功/1失敗）→該当1件成功。初回2失敗は試験準備の人物作成応答参照を既存の一覧形式へ修正。次の1失敗は旧空文字メモの模擬値が現行CHECKで拒否されたため、既存GET試験と同じくテスト準備専用接続だけでCHECKを一時無効化し、API接続では制約を維持した。製品側の条件や既存試験は緩和していない。段階間には重複があり、既存POST/詳細GET/未実装ルート保護の代表7件も成功。全APIのローカル再実行は行わない。

ソース`508664dfc1e64747ec0dd8b96da5280200acd303`の[Tests 43692823414](https://github.com/k-o-a-b-c/monetail/actions/runs/43692823414)でAPI全1932件（失敗/skipなし）、Node63件、Python75件、旧VB実計算24ケース照合が成功。Dockerビルド/起動/サーバー/配布アーカイブ、更新・DB/PFX等のバックアップ/復元保全も成功。変更文書のローカル参照122件・差分検査を確認した。

変更前は基点main `4b3eb60c9833603eff7213274c71eacd96a5a0a2`の[push Tests 43691688172](https://github.com/k-o-a-b-c/monetail/actions/runs/43691688172)成功を採用。影響外のClient/WinUI/旧Windows/性能等はCIの既存選択・fingerprintによる成功記録再利用に従う。実運用DBは変更せず、実NAS/実Windowsからの接続・実運用データでの検証は未実施。DELETE/候補/補完・Client/WinUI・DB/索引/Migrationは変更していない。

## 振替POST（新規登録）

実HTTP/本番DI/Identity/隔離SQLiteの123件を追加。[正常系/権限/期間](Monetail.Api.Tests/TransferCreateTests.cs)で201/空本文/D形式Location・UUID v7/v4・監査4列・ローカル秒精度・GET結果と、全ロール/双方所有、双方の支払方法/人物の期間両端、UTF-16/Unicode空白/全改行文字・元文字列保持を確認する。[JSON](Monetail.Api.Tests/TransferCreateInputTests.cs)は整数/型/UUID v4/必須7項目/未知/重複/不正本文を検証。[再送/原子性](Monetail.Api.Tests/TransferCreateSafetyTests.cs)は同一成功/異内容/異操作者/異操作/別家計簿、同時送信、再起動/削除済み結果、両INSERT失敗・各保存段階の認証/役割/人物対応/所有権/期間変化での全表rollbackを確認する。所有者変更の模擬はテストの同一Tx内だけで禁止トリガーを外し、rollbackでDDL/データが復元することも確認。本番の制約は維持する。[認証境界](Monetail.Api.Tests/TransferCreateBoundaryTests.cs)は別家計簿・401/404/CSRF/Origin・共有20回制限を検証する。

ローカルReleaseは最小2件→入力/権限/期間等81件が成功。安全性42件の初回は41件成功、所有者変更模擬の1件が既存の同名制約にも衝突して503となった。模擬データの名前だけを重複しない値に修正し、当該ケースと既存の詳細GET/レシート再送/同時登録を含む関連32件が成功（段階間に重複あり）。製品制約/判定は緩和していない。基点main `b37462be32d09b1bd84733b5f1526ab1b9f555a1`の[push Tests 43687665857](https://github.com/k-o-a-b-c/monetail/actions/runs/43687665857)成功を変更前の根拠にする。

ソース`73ce624d7906235963ebbc3958852898a8e043a9`の[Tests 43689887463](https://github.com/k-o-a-b-c/monetail/actions/runs/43689887463)でAPI全1830件（失敗/skipなし）、Node63件、Python75件、旧VB実計算24ケース照合、Dockerビルド/起動/サーバー/配布アーカイブ（更新・DB/PFX等のバックアップ/復元保全を含む）が成功。文書ローカル参照114件・差分検査も成功。影響外のClient/WinUI/旧Windows/性能等は既存の選択・成功記録を再利用し、全APIのローカル重複実行は行わない。実運用DB変更は行わず、実NAS/実Windows接続・実運用データ性能は未検証。PUT/DELETE・候補/補完・Client/WinUI・DB/索引/Migrationは変更していない。

## 振替一覧のfocusTransferId（DEC-279）

[フォーカス取得](Monetail.Api.Tests/TransferListFocusTests.cs)27件と[権限/取得途中の変化/実SQL](Monetail.Api.Tests/TransferListFocusSecurityTests.cs)8件の計35件を追加。D形式（大文字許可、小文字応答）・前後空白/N形式/空UUID/重複/cursor併用の400、全検索条件・日時優先・同日時ID BINARY降順・対象先頭・100/101/201件境界、フォーカスなしの通常cursor継続を検証する。不存在/削除済み/別家計簿/各条件外は同じ404本文とし、全ロール・401/404/429/503・全表非変更、対象確認後の参加解除/認証失効/対象削除での非公開/rollback、既存索引と包括的キーセット境界/OFFSET未使用も確認。レシートAPIはfocus指定を引き続き不正クエリとして拒否する。旧一覧の未対応focus拒否ケースは今回の対象拡張に合わせ、不正D形式拒否へ更新した。

ローカルReleaseは最小2件→focus27件→新規セキュリティと既存一覧/詳細を含む関連98件→日時とIDの大小が逆になる順序1件が成功（段階間に重複あり）。関連試験の初回は新規テスト補助のDbCommandパラメーター追加のコンパイルエラーで未実行。プロバイダー共通APIへ直した後に関連98件が成功し、製品制約/判定を緩和していない。基点main `04d8fde86e6bae57dbe3e11fdc5eee7c5fe81868`の[push Tests 43684311319](https://github.com/k-o-a-b-c/monetail/actions/runs/43684311319)成功を変更前の根拠にする。

ソース`3b97cf6b43f906f90d2f7143e5bda44ed81e7a4d`の[Tests 43685670397](https://github.com/k-o-a-b-c/monetail/actions/runs/43685670397)でAPI全1707件（失敗/skipなし）、Node63件、Python75件、旧VB実計算24ケース照合、Dockerビルド/起動/サーバー/配布アーカイブ（更新・DB/PFX等のバックアップ/復元保全を含む）が成功。文書ローカル参照413件・差分検査も成功。影響外のClient/WinUI/旧Windows/性能等は既存の選択・成功記録を再利用し、全APIのローカル重複実行は行わない。実NAS/実Windows接続・実運用データの性能、将来WinUIの404復帰は未検証。レシートAPI/書込API・Client/WinUI実装・DB/索引/Migrationは変更しない。

## 振替一覧GET

実HTTP/本番DI/Identity/隔離SQLiteの63件を追加。[一覧/検索](Monetail.Api.Tests/TransferListTests.cs)は0/1/99/100/101/200/201件、同日時ID降順、ページ間重複/欠落なし、月末/年末/閏日、元/先をまたぐ人物・支払方法の独立AND、全履歴への検索、英数字だけの全角/半角・大小文字同一視、かな/記号/互換文字の区別、7項目・UUID D/ローカル秒/空文字メモnull・全表非変更を確認する。[カーソル](Monetail.Api.Tests/TransferListCursorTests.cs)は条件/家計簿/SHA-256・q省略/空文字の区別、改ざん/不正payload/別鍵/レシートpurpose拒否、再起動・境界行削除を検証。[権限](Monetail.Api.Tests/TransferListSecurityTests.cs)は全ロール/人物未対応、401/404/429/503・取得後の認証/参加再検証、家計簿間の同一ID/別所有者を含む分離を確認する。`focusTransferId`は400 invalid_inputで拒否する。

[実SQLの計画](Monetail.Api.Tests/TransferListQueryPlanTests.cs)は1,001件の架空データでHTTPから実際のSQL/パラメーターを捕捉し、LIMIT 101・日時/IDのキーセット条件、OFFSET/COUNT未使用、既存一覧索引のSEARCH・一時ソート不要、データ非変更を検証。索引/DB変更・独自SLAは追加しない。既存詳細GETテストの「一覧未追加」確認は今回の実装に合わせて更新し、書込ルート未追加の確認を維持した。

ローカルReleaseは最小2件→一覧63件→実SQL計画と既存振替詳細/レシートの関連44件→同一支払方法IDの別家計簿所有者を加えて強化した分離1件が成功（段階間に重複あり、失敗/skipなし）。基点main `3a6513f8d064ede09cef4d3884dd4ff38f9a6c16`の[push Tests 43680516482](https://github.com/k-o-a-b-c/monetail/actions/runs/43680516482)成功を変更前の根拠にする。全APIは最終CIに集約し、影響外のClient/WinUI/旧Windows/性能等は既存の選択・成功記録を再利用する。

ソース`c4b4c65ca4de95a50378b99e5cb3052672cae785`の[Tests 43681600036](https://github.com/k-o-a-b-c/monetail/actions/runs/43681600036)でAPI全1672件（失敗/skipなし）、Node63件、Python75件、旧VB実計算24ケース照合、Dockerビルド/起動/サーバー/配布アーカイブ（更新・DB/PFX等のバックアップ/復元保全を含む）が成功。追加件数63はソースとテスト検出でも照合した。文書ローカル参照102件・差分検査も成功。実NAS/実Windows接続・実運用データでの性能は未検証。`focusTransferId`・候補/補完/書込API・Client/WinUI・DB/Migrationは変更しない。

## 振替詳細GET

[TransferApiTests.cs](Monetail.Api.Tests/TransferApiTests.cs)に実HTTP/本番DI/Identity/隔離SQLiteの26件を追加。既存`ReceiptApiTests`のfixtureを共用し、8項目のみ・外側ラッパーなし・UUID小文字D形式・ローカル秒精度・Int32整数・監査情報非公開、NULL/旧空文字メモのnull応答と空白保持、全ロール/人物未対応/他人所有の閲覧、同一IDの家計簿別分離を確認する。不正ID400/field、非参加/不存在404（全体Adminも参加必須）、匿名/期限切れ/失効401、取得途中の参加解除/認証失効/保存障害、共有120回枠429・既存GETのOrigin境界、全表非変更、一覧/書込ルートを追加していないことを検証する。

ローカルReleaseの最小1件が成功。追加26件の初回は25件成功/1件失敗で、別家計簿のテスト準備SQLに必須`display_order`指定が漏れていた。準備SQLだけを修正し、当該ケースと既存読取/DB/認証/初期化関連164件が成功（段階間に重複あり、最終関連検証の失敗/skipなし）。製品制約/テスト判定は緩和していない。基点main `883a374c61cfeaf13567e2032af2cba2302655e9`の[push Tests 43672912611](https://github.com/k-o-a-b-c/monetail/actions/runs/43672912611)成功を変更前の根拠にする。最終全API検証はCIに集約し、未変更のClient/WinUI/旧Windows/性能等は既存の選択・成功記録を再利用する。

ソース`63dd42bf67e161b3214b7ae39f236ab5a4a2f186`の[Tests 43673646591](https://github.com/k-o-a-b-c/monetail/actions/runs/43673646591)でAPI全1609件（失敗/skipなし）、Node63件、Python75件、旧VB実計算24ケース照合、Dockerビルド/起動/サーバー/配布アーカイブの検証が成功。文書内ローカル参照97件・差分検査も成功。実運用DB/NAS・実Windowsからの接続は未検証。振替一覧/候補/補完/書込API・Client/WinUI・DB/Migrationは変更していない。

## 振替DB：確定範囲の実装

[TransferSchemaTests.cs](Monetail.Api.Tests/TransferSchemaTests.cs)に53件を追加し、既存`ReceiptSchemaTests`の本番DI/Identity/家計簿fixtureを共用する。新規SQLiteの13列の型/NULL/既定値・複合PK・5本のRESTRICT FK・4 CHECK・一覧索引を検証。別家計簿だけの支払方法/存在しない参照、双方の参照削除制限、同じ振替IDの家計簿別独立性、同名許可、金額の1/Int32最大/範囲外/保存型、名前/メモの端点・空文字/空白/CR・LF・元文字列保持を確認する。SQLiteのコードポイント/ASCII空白/CR・LF限定という文字列検証の限界も固定し、APIの厳密検証が実装済みとは扱わない。

一覧索引のBINARY降順キーセット走査と一時ソート不要、EFでのローカル秒精度/監査値/更新版の往復、失敗時の全表不変・明示トランザクションのrollback、既存認証/レシートを含む初期化再実行/同時実行のno-op、表/索引がない旧構造の初期化/通常API拒否を検証。UUID/版の発行・原子的版照合・成功再送記録の同時確定は後続APIの検証対象であり、本工程には含めない。

ローカルReleaseは最小2件→振替51件→追加2件を含むDB/認証/レシート関連158件が成功（段階間に重複あり、失敗/skipなし）。基点main `62ddff27cfba097f28b910c1b4cd7ca1d68b1a41`の[push Tests 43668559578](https://github.com/k-o-a-b-c/monetail/actions/runs/43668559578)成功を変更前の根拠にする。影響外のClient/WinUI/旧Windows/性能等は既存CIの選択・成功記録再利用に従い、全APIのローカル重複実行は追加しない。

ソース`cb2e63e3aa350a04e11c7565a4c70a9a64a68b4f`の[Tests 43670354764](https://github.com/k-o-a-b-c/monetail/actions/runs/43670354764)でAPI全1583件（失敗/skipなし）・Node63件・Python75件・旧VB実計算24ケース照合・Dockerビルド/起動/サーバー/配布アーカイブの検証が成功。コンテナでの初期化拒否・更新・DB/PFX等のバックアップ/復元保全も確認した。文書内ローカル参照71件・差分検査が成功。実運用DB/NAS・将来の振替API/画面・旧DB移行は未検証。Migration/実データ変更は行っていない。

## PR #160レビュー修正：税率警告と一般入力エラーの分離

旧「税率履歴は未接続」説明を削除し、その他の未実装表示が現在の実装と整合することを確認。既存の税率警告/一般エラー領域を使用し、新しい表示コンポーネントは追加しない。Client2件・WinUI内の確認を追加し、税率不一致と単価不正の同時表示・独立解消、数量の追加/更新検証エラーと修正後の解消、入力文字列/下書き/選択/フォーカス・ID/版・未保存判定・保存済み明細/正式結果の非変更を検証する。`ValidateDraft`は既存追加/更新の検証だけを再利用し、反映しない。

ローカルReleaseは新規2件→関連85件→Client全778件が成功（段階間に重複あり、失敗/skipなし）。XAML XML構造と差分を確認した。変更前はPR先端`ccc5019`の[Tests 43413565094](https://github.com/k-o-a-b-c/monetail/actions/runs/43413565094)成功と、[WinUI既存438確認の成功](https://github.com/k-o-a-b-c/monetail/actions/runs/43412822117)を採用する。未変更API/DB/共通計算/Docker/旧版等はCIのfingerprintで成功結果を再利用する。

修正ソース`dd4f593cc09b01e1d7a2919189aa11460e37dcb4`の[Tests 43418945076](https://github.com/k-o-a-b-c/monetail/actions/runs/43418945076)でClient全778件・実DPAPI・WinUI製品/検証用Releaseビルド（警告/エラー0）・製品起動・既存438+追加6の計444確認が成功。2種類のエラーの同時表示と独立解消、追加/更新の検証エラー解消、値/下書き/選択/フォーカス/正式結果の保持を実画面で確認した。API等の未変更部分は成功記録を再利用し、判定条件やタイムアウトは緩和していない。実Windowsの人手操作・実IME/高DPI/ARM64・実API/NASは未検証。


## 工程6-D4-C：WinUIの税率・正式計算表示

Client17件とWinUI内の税率/金額確認を追加。税率候補/初期値は空履歴・NULL行/欠落・0%・同率別区分・期間端点を検証し、日付変更でも保存済み/流用/手動税率を保持する。反映済み専用の計算を従来`FromEditor`の未反映拒否と分け、正負・複数税率・値引・税込/税抜・floor/half_up、会計と参考額の粒度差、Int32/Decimal超過、不正/未確定/空グループの未計算表示を確認。再計算でID/版/選択/下書き/未保存判定を変えない。WinUIは実画面で候補/初期値・末尾ゼロ省略・0%/非課税、税設定切替、行/科目/会計合計、日付変更/不正文字列保持・再選択、キャッシュヒット/追加GETなし、取得失敗/明示再試行/401/取消後の旧応答、狭幅・保存ボタン無効/保存API未呼出を検証する。既存の3択・キーボード/IME・人物/管理画面も維持する。

ローカルReleaseは関連14件→編集/キャッシュ/計算関連103件→Client全773件、その後追加3件が成功（段階間に重複あり）。保存済み状態試験の初回1失敗は、元データの8%を試験履歴に明示して修正し、条件を緩和せず再確認した。WinUI初回は検証用csprojへの新partialファイルの登録漏れ、次は既存0%復元試験の履歴前提不足を修正。既存の復元条件を保ち、有効な0%履歴を追加し、値引/正負の正式額も固定期待値で強化した。追加画面試験はTextChangedの処理完了前に候補を確認していたため、モデル日付/判定表示の更新後に同じ条件を検証するようにした。タイムアウト延長/判定条件の緩和はしていない。文書ローカルリンク135件・XAML XML構造・差分検査も成功。

基点main `e271cd66de49081785dd4a8788e743b8f0c5544e`の[push Tests 43396015844](https://github.com/k-o-a-b-c/monetail/actions/runs/43396015844)成功を変更前の根拠にし、未変更API全1520件/共通計算/旧VB24ケース照合/Docker/旧Windows/性能はCIのfingerprintに従って成功結果を再利用する。Client全776件は[Tests 43410885872](https://github.com/k-o-a-b-c/monetail/actions/runs/43410885872)の成功ジョブを採用し、その実行全体のWinUI失敗を成功とは扱わない。

ソース`bf70c8f8000734e4212b657cfdab8045f2f5535e`の[Tests 43412822117](https://github.com/k-o-a-b-c/monetail/actions/runs/43412822117)でWinUI製品/検証用Releaseビルド（警告/エラー0）・製品起動・既存420+追加18の計438確認が成功。未変更Client/実DPAPIおよびAPI/旧版等は同一入力の成功記録を再利用し、全API/影響外のローカル重複実行は追加していない。`0xC0000005`は今回再発していないが、過去の原因解決とは扱わない。

実Windowsの人手操作・実IME/高DPI/複数モニター/ARM64、実API/NAS/実データは未検証。全体保存・競合/認証復帰UI・履歴候補UI・人物按分は未接続。API/DB/税率CLI/GET/キャッシュ保存方式/共通計算式は変更していない。

## 工程6-D4-B：正式レシート計算の共通化

API7件・Client11件・Python2件を追加。既存計算/入力検証113件を維持し、計算/入力/解析/結果/例外を`Monetail.Calculations`へ集約した。API/Clientが同じDLL・共通型を参照すること、BCL以外の製品依存がないこと、基本/マスタ検証の競合時もfield・メッセージ・順序が維持されることを確認する。Clientは同じ旧VB照合24ケースから期待入力を直接構成して変換後の全フィールドと照合し、共通計算の全結果、固定期待値による正負・NULL/0%・複数税率・会計/参考額の粒度差・Decimal/Int32超過を検証する。編集元のID/版/選択/下書き/未保存状態は変更せず、未反映入力を適用/破棄しない。共通ソース変更時のAPI/Client/Docker/Windows保存/WinUI選択・成功指紋と、API条件での旧VB照合起動も検証する。

ローカルReleaseは既存計算/検証113件→新規Client11件→保存API/検証関連364件・Client全759件が成功（段階間は重複あり、失敗/skipなし）。期待入力との完全一致へ強化したClientの24ケース照合1件も成功。Python全75件、変更文書のローカルリンク139件と差分検査も成功。基点main `bdfe1486bb950d46fb5c11fd56dd13f3731f7fd3`の[push Tests 43361651616](https://github.com/k-o-a-b-c/monetail/actions/runs/43361651616)を変更前の成功根拠にした。

ソース`701a792f42291b51d060ef1259655f1e6c6f2c40`の[Tests 43372294747](https://github.com/k-o-a-b-c/monetail/actions/runs/43372294747)でAPI全1520件（失敗/skipなし）、Node・Dockerビルド/起動/サーバー/配布アーカイブ、Windows上のClient759件・実DPAPI、旧VBの実出力24ケースと共通計算の照合、旧計算35件・SQLite移行10件、WinUI製品/検証用Releaseビルド（警告/エラー0）・製品起動・420確認が成功。APIと共通計算のソース差分を確認し、namespace/検証入口以外の計算本体は一致している。`0xC0000005`は今回再発していないが、過去の原因解決とは扱わない。共通CI選択スクリプト変更時の安全側判定を維持し、今回は影響外を含む必須対象も実行した（旧Windows98件・既存ビルド/読取性能も成功）。表のPython件数は税率JSON等を含む全discoverの実測値へ合わせた。

WinUIの金額/税率候補表示・保存ボタンは未接続（D4-C以降）。実Windows手動操作・高DPI/IME/ARM64・実NAS/実データは未検証。人物按分の最終端数等の未決定部分には踏み込まず、既存の監査上の差異を維持する。

## 工程6-D4-CLI：税率履歴の全履歴同期管理コマンド

実CLIプロセス/隔離SQLiteの57件を追加。引数・終了0/1・標準出力/標準エラー・Web非待受、厳密な4項目JSON・日付/Decimal/NULLと課税0%、全履歴差分・決定的な順序・空配列、dry-runの全表非変更、ID/更新版/保存文字列を保持する再適用、区間短縮＋追加、率だけの更新、削除ガードと明示許可、更新/挿入途中の例外による全件ロールバック、不正DB値の拒否、書込ロック失敗・同時適用の直列化、CLI反映後の既存GETと認証/家計簿等の非変更を確認する。`initialize-db`は履歴0件で、通常起動/初期化/再実行でJSONを自動投入しない。

ローカルReleaseは最小1件→関連54件→不正保存値3件が成功（最小は関連54件に含む、失敗/skipなし）。変更前main `a3dbad3ccfbda13dd7c1a9fd56a18eb801fe7e29`の[push Tests 43347266205](https://github.com/k-o-a-b-c/monetail/actions/runs/43347266205)成功を基準とし、影響外のClient/実DPAPI/WinUI/旧Windows/性能はCIのfingerprintに従って再利用する。変更文書のローカルリンク77件・Bash例の構文・差分検査も成功。

ソース`7bc877cc65131d6395aca2a7ef0e77ccb3408208`の[Tests 43349662264](https://github.com/k-o-a-b-c/monetail/actions/runs/43349662264)でAPI全1513件（失敗/skipなし、テスト実行12分6秒）、Node、APIのDockerビルド・起動/サーバー/リリースアーカイブのスモーク、旧VBとの実計算照合が成功。Client/実DPAPI/WinUI/旧Windows/性能は未変更のため成功記録を再利用し、全件のローカル重複実行は追加していない。初回Draft CIは追修正のpushで中断し、その実行を成功とは扱わない。

実運用DB・登録用`config/tax-history.json`への適用は行っていない。実NASの権限/マウント、実データでの同期、Tailscale経由のGETは未検証。D4-A・DB構造/Migration・D4-B/C・WinUIは変更しない。

## 工程6-D4-A：共通税率履歴の全件GET・Clientキャッシュ

新規API10件・Client33件とWinUI内4確認を追加。実HTTP/隔離SQLiteで全区分・過去/将来・空履歴・同率の別区分、4項目だけのJSON・Decimal文字列/NULL・課税0%、Admin/Editor/Viewer・未参加/匿名、取得中の参加解除/認証失効・保存障害の非公開/rollback、共有読取120回、既存GET/書込のOrigin境界を確認する。Clientは期間両端・終了なし、64KiB超の全履歴、厳密な型/日付/Decimal、認証更新、別アカウントの検出、再ログイン/ログアウトと失敗時、同時取得・明示再試行、コンテキスト破棄後の旧応答拒否を検証。接続先変更/Disposeも実際のClientConnectionで確認する。CLI・計算共有・候補/金額表示・DB/Migration・自動投入は追加していない。

ローカルは最小API1件/Client2件→関連API10件/Client33件→Client全748件が成功。新規API試験の初回4失敗は、既存GETのOrigin契約とHTTPSのテスト用Client構成へ合わせて修正した。精度試験はDecimalで正確に表せる小数の文字列一致へ強化し、最終CIで確認した。ローカルAPI全件は実行中の環境再起動後に完了結果を取得できず、不採用（追加の精度テスト実行も中断）。同じ出力先でのビルド競合を避け、再起動後に全件を繰り返さずCIの正常終了結果を採用する。

ソース`51126c02153577471d23ddecc4bae5f2c7728875`の[Tests 43322696503](https://github.com/k-o-a-b-c/monetail/actions/runs/43322696503)でAPI全1456件（失敗/skipなし）、Node、APIのDockerビルド・起動/サーバー/リリースアーカイブのスモーク、旧VBと新版APIの実計算照合が成功。税率JSON/DBの自動投入・既存データ書換えは行わない。ソース`cd207f25de4eab432f8a77fb17136629adfb7fe2`の[Tests 43321885948](https://github.com/k-o-a-b-c/monetail/actions/runs/43321885948)の成功ジョブでClient/実DPAPI、WinUI製品/検証用Releaseビルド（警告・エラー0）・製品起動・既存を含む420確認を確認し、以後同じ指紋の成功記録を再利用した。実行全体の中断を成功とは扱わない。未変更の旧Windows/性能等も既存CIの判定を維持する。

基点main `d84fd20b881173acdc300e49f4ae2ea2d541b1bb`の[push Tests 43318967258](https://github.com/k-o-a-b-c/monetail/actions/runs/43318967258)はClient/実DPAPI成功、WinUIは既存ReceiptCategoryMemoの合成IME確認で失敗していた。本PRでは再現しなかったが、その原因解消とは扱わず、当該テストの判定やタイムアウトも変更していない。今回`0xC0000005`は再発していないが過去の原因解決とはしない。実API+Windowsの人手操作、実NAS/認証器、実IME/高DPI/ARM64は未検証。

## 旧VBと新版APIの計算結果の直接照合（PR #154）

[共通24ケース](fixtures/receipt-parity-cases.json)を`tests/CalculationTests/LegacyParityExporter.vb`で**旧VBの本物の計算コード**へ流し、JSONで金額を出力する。別プロセスの`tests/Monetail.Api.Tests/ReceiptParityTests.cs`が、同じ各グループ・明細の値を新版`ReceiptCalculator`へ流し、**会計合計・収入・支出・グループ参考額・明細参考額・値引後額**を突き合わせる。共通JSONを一方で別の計算式に写経して比べる方式ではない。

CIの`receipt-calculation-parity`ジョブは、APIまたは旧計算のコードに変更があったら実行する。[成功実行](https://github.com/k-o-a-b-c/monetail/actions/runs/43187316579)で、旧VBから24件出力、比較xUnitは**1件成功・失敗0**。通常のAPIテストでは旧結果ファイルが存在しないため、入力JSONの基本検査のみ実行し、**対照比較を済ませたとみなさない**。

ローカルでも.NET 11 SDKがあれば、旧版の結果を生成してから新APIのテストを絞って実行できる：

```bash
dotnet run --project tests/CalculationTests/CalculationTests.vbproj --configuration Release -- --export-parity /tmp/receipt-parity.json
MONETAIL_LEGACY_PARITY_RESULTS=/tmp/receipt-parity.json dotnet test tests/Monetail.Api.Tests/Monetail.Api.Tests.csproj --configuration Release --filter 'FullyQualifiedName~ReceiptParityTests'
```

この比較は**正常値24ケースの金額**に限定する。実際の旧DB内容、日付文字列表現、NULL保存額、対象人物按分、保存時マスタ期間検証、エラー境界や例外種類の完全一致は**未検証**。[照合と移行時の論点](../docs/migration/data-calculation-audit.md)を参照する。

## 工程6-D3：レシート明細フォーム・一覧

Clientへ23ケースを追加（入力文字列18・費用区分5）。新規/復元時の未変更、値戻し、整数式の優先順位・Int32上下限/途中オーバーフロー、無効文字列の保持と原子的な下書き反映、Decimalの暗黙丸め拒否、税率3状態・人物コピー、支出の3費用区分/収入の対象外限定を確認する。ローカルReleaseは最小23件、関連63件、最終Client全714件が成功。最初のコンパイルでは例外のnamespace参照不足を修正した。既存テストの削除・判定緩和なし。

WinUI合成ケースを追加し、新規/既存のフォーム・6列表示、追加/更新/流用/削除/上下移動、既存ID/版/期限外人物、値戻し、別明細/科目切替/科目追加/削除前の3択、取消/不正入力/連続削除/フォーム維持、Enter/Shift+Enter・Alt+Enter・Ctrl+Enter抑止、人物の上下/Space/Tab、一覧の上下/Enterを検証対象とした。IMEは共通ヘルパーの合成状態を確認する方式で、実IME操作を検証済みとは扱わない。初期化済みの実UIが使えることを待つ既存ヘルパーを使用し、待機上限は延長しない。

ソース`73bc16df54c8bdbb9ca6958259da663dd40f4c47`の[Tests 43114978800](https://github.com/k-o-a-b-c/monetail/actions/runs/43114978800)で、WinUI製品/検証用Releaseビルド（警告・エラー0）・製品起動・既存を含む416確認が成功。メモ3欄の追修正は21確認で、標準1行/高さ指定なし、入力反映、Enter/Shift+Enterと追加/更新の非実行、合成IME中/変換終了直後の移動抑止、値戻し、改行を含む保存済み文字列の保持、他項目変更/再描画、明細メモからのAlt+Enterを確認した。共通FormKeyboardを変更せず、入力前の実際のLoaded/レイアウト/フォーカスとTextChangedの反映を観測する。

実行開始後に判明した、Grid.IsEnabled参照・テストの名前空間不足・TextBlockをGridとして検索する不備・合成税率のnullable警告を修正。行選択でItemsSourceを作り直してフォーカスを失う問題は、選択時に既存コンテナーを保持する修正と実キー試験で確認した。明示的な編集終了でテスト間を分離し、入力値を出力しない状態/解析診断を加えた。既存の判定条件と15秒/全体120秒の待機上限は維持する。今回`0xC0000005`は再発していないが、過去の原因解決とは扱わない。

変更前main `0492c30f2612f9444e2cf625ed5b9e90b7fe839e`のpush CIは当初キュー待ちだったため、統合済みPR #146の[WinUI353確認](https://github.com/k-o-a-b-c/monetail/actions/runs/43021712671)と[Client/実DPAPI](https://github.com/k-o-a-b-c/monetail/actions/runs/43017415753)の成功を基準にした。Clientは本PRの[Tests 43110323133](https://github.com/k-o-a-b-c/monetail/actions/runs/43110323133)の成功ジョブ、実DPAPIは[Tests 43110484224](https://github.com/k-o-a-b-c/monetail/actions/runs/43110484224)の成功ジョブを以後のCIで再利用（各実行全体の中断/失敗を成功とは扱わない）。API/Docker/旧Windows/性能等も未変更部分のfingerprintに従って再利用し、修正ごとのClient全件・影響外検証は追加実行していない。

税率履歴の正式取得経路と正式計算のWinUI接続は未整備。新規税率は未選択、参考額・合計は未計算とし、保存済みの非課税/課税0%等は維持する。全体保存ボタンは無効で書込APIを呼ばない。実API接続、実Windowsの人手/IME/高DPI/複数モニター/ARM64は未検証。API・DB・Migration・外部ライブラリの変更なし。

## 工程6-D2：WinUIレシート基本入力

既存の1シナリオへ34確認を追加（合計332確認）。新規のローカル本日/00:00:00・空欄/未選択/周期なしと未変更判定、親情報4行/日本語税設定のAPI値対応、共通日付/時刻補完、狭幅の縦積み、科目の共通順/重複拒否/メモ/フォーカスと確定の分離/削除確認と選択解除、無効な保存操作を検証する。既存詳細の全階層/ID/税率/NULL/日時/周期保持、NULLメモを元に戻した場合の変更解消、未確定日付を含む離脱取消・管理画面/家計簿切替入口の保護も対象。単一選択で詳細GETなし、二重起動拒否、失敗時の手動再試行、中断とリング停止、遅延応答の破棄、別レシートの再起動、401のログイン遷移、追加GETなしの一覧検索/選択/非先頭スクロール復帰を確認する。

最小の新規表示・離脱保護が[Tests 43000058981](https://github.com/k-o-a-b-c/monetail/actions/runs/43000058981)で成立後、上記の関連確認へ拡張した。途中で入力通知前の離脱判定、名前空間衝突、合成応答の日時/Decimal形式、標準ListViewの操作準備とClientSession直列化の試験前提を修正した。既存日付試験は連続Focusの前後で実際のフォーカスとLostFocus完了を観測するようにし、期待値・待機上限・UI Automation共通ヘルパーを緩和していない。

ソース`dccc7b85cf0821fa6ee06a0d9a06fe7022ab7d3d`の[Tests 43005054668](https://github.com/k-o-a-b-c/monetail/actions/runs/43005054668)でWinUI製品/検証用Releaseビルド（警告・エラー0）・製品起動・既存を含む332確認が成功。基点main `9e85648b4ed7461d3015125e97b4069505ae672d`の[push Tests 42991325636](https://github.com/k-o-a-b-c/monetail/actions/runs/42991325636)を変更前の根拠とし、未変更のClient675件・実DPAPI3件・API/Docker/旧Windows/性能等はCIのfingerprintで成功記録を再利用した。ローカルはXAMLのXML構造・文書リンク・差分を確認。LinuxでWinUIビルド/画面を実行したものではない。今回`0xC0000005`は再発していないが、過去の原因解決とは扱わない。

明細フォーム/一覧・API保存・計算・競合/結果不明/編集認証復帰・履歴候補/自動補完UIは未実装。物理ダブルクリック/キー/IME・各DPI/複数モニター・実API接続と保存・ARM64実機の手動確認は未検証。合成画面は同じ製品XAML・イベント/共通入口・標準コントロールを使用し、物理操作と区別する。API・DB・Migration・ClientSession/DTO・外部ライブラリの変更なし。

### PR #146：親情報RadioButton・手動保護・周期入力の追修正

新規は税込/切り捨てを選択済みにし、周期CheckBoxを削除、間隔空欄・表示月と保存用の両列NULLを分離した。Clientへ由来管理/補完保護と周期解析の16ケースを追加（全691件）。同値再選択の手動保護、項目別の補完可否、保存済み値の保護、値を戻した場合の変更解消、空欄/不正/Int32境界を確認する。ローカルの関連16件・Client全691件と、ソース`df178991548e177f186c4e7384c434dc5d8326c9`の[Tests 43017415753](https://github.com/k-o-a-b-c/monetail/actions/runs/43017415753)でWindows Client691件・実DPAPI3件が成功。

既存WinUIケースは期待値を新仕様へ同期し、入力保持・一覧復帰・離脱保護の判定は維持した。初期値/既存復元、同値再クリック/別値選択、手動フラグだけでは未変更、プログラムのIsChecked/自動値/再描画は非手動、周期解除/不正文字列/モデル未変更時の不正入力離脱を追加確認。標準RadioButtonはSpaceで選択し、Enterを独自の選択キーへ変更しない。実キー試験で誤って前提にしたEnter選択と、マウス試験のクライアント/画面座標の不一致を修正し、判定・待機上限は緩めていない。

ソース`b1ec3d1e3ea1010831402ea1869577b62cdf90c7`の[Tests 43021712671](https://github.com/k-o-a-b-c/monetail/actions/runs/43021712671)でWinUI製品/検証用Releaseビルド（警告・エラー0）・製品起動・既存を含む353確認が成功（追修正で21確認追加）。テスト専用のSendInputでマウス押下/解放とSpaceを送り、標準Clickの発火・手動状態を確認する。製品へ入力注入や独自キー処理を追加しない。テストのクリック位置は標準レイアウト変換・実倍率・ClientToScreenで取得し、データ/認証情報を診断へ記録しない。今回`0xC0000005`は再発していないが、過去の原因解決とは扱わない。

基点PR先端`549893c`の[Tests 43005713485](https://github.com/k-o-a-b-c/monetail/actions/runs/43005713485)を変更前の根拠とし、API/Docker/旧Windows/性能等はCIのfingerprintで成功記録を再利用。テストだけの追修正でも成功済みClient/Storageを再利用した。実APIの履歴補完は未接続で、API/DB/Migration/ClientSession/DTO/外部ライブラリは変更しない。実機の人手操作・IME・各DPI/複数モニター・ARM64は未検証。

## 工程6-D1：レシート編集状態モデル

40ケースを追加。新規／既存編集、同じ現在値からの更新・流用登録準備、変更なしの流用登録、親/子IDの維持・除外と安定した画面内キー、科目重複・メモ・削除・再追加、明細の追加/更新/流用/削除/上下移動、対象人物引継ぎ、税率未選択/非課税/0%、初期値の明示更新を確認する。未反映フォームと未保存モデルの分離・元に戻した時の変更解消、切替3択・取消・検証/初期値取得失敗時のデータ保持、未反映入力/空グループの保存準備拒否、入力元・表示コピー・保存用配列とベースラインの分離も対象。既存テストは緩和していない。

ローカルReleaseは最小3件→関連30件→新規40件→最終Client全675件が成功（段階間は重複あり、失敗/skipなし）。ソース`e2e278f2a5cd2f2895e0eab6e0882fa486434fc7`の[Tests 42963348653](https://github.com/k-o-a-b-c/monetail/actions/runs/42963348653)でWindows上のClient675件・実DPAPI3件・WinUI製品/検証用Releaseビルド（警告・エラー0）・製品起動・既存画面298確認が成功。今回`0xC0000005`は再発していないが、過去の原因解決とは扱わない。変更前main `199a3ae53c0f82c7507da50b27c1a1a1ac4f122a`の[push Tests 42957830084](https://github.com/k-o-a-b-c/monetail/actions/runs/42957830084)成功を基準とし、影響外のAPI/Docker/旧Windows/性能はCIのfingerprintによる成功記録を再利用した。文書のローカルリンク・差分検査も成功。

WinUI入力・ダブルクリック・保存ボタン・流用確認・要求保持/結果不明/競合/認証復帰の画面処理は未実装。モデルはHTTP・requestId生成・時計・税計算を持たず、金額/マスタの検証フックを用意する。実APIへの保存/流用登録・実Windowsでの入力手動操作は後続工程で確認する。API・DB・Migration・外部ライブラリの変更なし。

## 工程6-C：レシート保存・削除Client

65ケースを追加。本文なし201/204と不正成功応答、POST/PUT/DELETEの全階層、Decimal文字列/整数/NULL、ローカル秒精度と地域設定、既存ID維持/新規ID省略、入力配列変更後も固定した本文/requestId/revisionの再送、操作/家計簿の分離を確認する。認証更新・別アカウント変更・失効、入力不正/field/master_changed、403/404の権限情報・非公開latest非参照、429/503、結果不明の通信/タイムアウト/不正応答、利用者キャンセルも検証する。PUT/DELETEの64KiB超409は既知長/分割ストリーム双方で詳細GETと同じ全階層検証を通し、他ステータスと既存APIの上限を維持する。

ローカルReleaseは最小3件、再送/大きな競合8件、関連58件、最終Client全627件が成功（途中は重複あり）。ソース`ac752f5895afd46214e9e2307cc2a293786798d2`の[Tests 42947354570](https://github.com/k-o-a-b-c/monetail/actions/runs/42947354570)でClient全627件・実DPAPI3件、WinUI製品/検証用Releaseビルド（警告・エラー0）、製品起動、既存画面298確認が成功。今回`0xC0000005`は再発していないが、過去の原因解決とは扱わない。変更前main `fe04f10cfcbad61e6f8bd5bd9dbe5867ba8d5d97`の[push Tests 42944222522](https://github.com/k-o-a-b-c/monetail/actions/runs/42944222522)成功を基準にし、API/Docker/旧Windows/性能の成功結果はCIのfingerprintで再利用した。

409共通エラー形式の追修正は、`LedgerApiFault.Body`のcode/message/field/latest/permissions（NULLを含む）と同じ構成で8ケースを追加（累計73件）。初回の簡略応答では未検証だった共通項目を受理し、message/409のpermissionsは破棄、fieldは保持する。修正前の最小3件でrequest_conflictが結果不明へ誤分類されることを再現し、修正後の関連24件・Client全635件がローカルで成功。大きな409と不正latestの既存テストも実形式へ変更し、判定を維持した。ソース`ff3236dd62db95347010570c73959678e4cb0f51`の[Tests 42954346851](https://github.com/k-o-a-b-c/monetail/actions/runs/42954346851)でClient635件・実DPAPI3件・両WinUI Releaseビルド（警告・エラー0）・製品起動・既存298確認が成功。変更前のPR先端`8e73899`の[Tests 42948052120](https://github.com/k-o-a-b-c/monetail/actions/runs/42948052120)成功を基準に、非変更部分は成功記録を再利用した。

API・DB・Migration・WinUI画面・外部ライブラリは変更しない。書込は合成HTTPでの検証であり、実APIへの保存/削除、実Windowsでの新規入力・結果不明/競合/再認証の手動操作は未検証/後続工程。

## 工程6-B：レシート一覧とマスタキャッシュ

検索・ページング・キャッシュのClient回帰34ケースを追加（全562件）。年月/店名の下書き分離、月末/年境界、0/1/100/101/201件、20行先読み、初回300件上限と明示続行・補充中断/カーソル復旧後の上限維持、表示領域充足後のボタン非表示、二重要求、選択保持、古い応答、初回/後続失敗と明示再試行、invalid_cursorの一度だけの自動復旧、キャンセル/タイムアウトを検証する。キャッシュは初回取得共有・全期間保持・家計簿分離・破棄後の旧応答拒否・管理画面更新優先・本人IDによる表示名を確認する。

WinUIの同じ製品XAML/コードを用いるシナリオへ、0件、確定/未確定検索、不正年月で無通信、追加読込と選択維持、保存済み額/日時/NULL、期間外の名称、管理画面からのキャッシュ更新、初回エラー/再試行、ログアウト破棄、初回/追加読込中の画面切替と復帰（リング停止・同条件/カーソル再開・先頭以外のスクロール/選択保持）を追加。既存の管理画面の通信件数は起動時マスタ取得1回を区別して厳密比較し、追加GET禁止の検証は維持する。画面のスクロール実観測と物理キー/IME/タッチの手動検証は区別する。

画面切替・復帰の追修正は、変更前PR先端`4378c00`の[Tests 42940005898](https://github.com/k-o-a-b-c/monetail/actions/runs/42940005898)成功を基準とする。新規Client6件とレシート関連128件（重複あり）がローカルで成功。ソース`dcafb8b73a21d6e789f09ba8588b4cf6c4768318`の[Tests 42942577862](https://github.com/k-o-a-b-c/monetail/actions/runs/42942577862)でClient全562件・実DPAPI3件、製品/検証用Releaseビルド（両方とも警告・エラー0）、製品起動、既存画面を含む1シナリオ298確認が成功。初回/追加要求の中断と同条件再開、重複再開/旧応答の拒否、補充回数の維持、再開後の通信エラーは手動再試行のみであることを確認した。WinUIでは非先頭の実ScrollViewer位置を復帰中/成功後にも比較する。今回の画面実行で`0xC0000005`は再発していないが、過去の原因解決とは扱わない。テスト判定・タイムアウト・既存UI Automationヘルパーは緩和していない。

変更前はmain `82a1eefce6d625b92877533cee8db99972a311bf`の[Tests 42916955384](https://github.com/k-o-a-b-c/monetail/actions/runs/42916955384)成功を採用。変更対象外のAPI/Node/Docker/旧Windows/性能はCIのfingerprint判定に従い既存成功を再利用する。実API接続、Windows 11実機の高DPI/モニター移動、物理キー/IME、ホイール/タッチの体感と実ユーザーデータは未検証。過去の`0xC0000005`は今回再発しなかった場合も原因解決とみなさない。

## 検証する範囲

- Clientは合成HTTPと一時保存先を使う。接続確認、OAuth/ループバック、セッション復元、更新と失効、別プロセスの認証変更、設定/トークン保存、家計簿の起動先・作成・切替、人物のCRUD/順保存/競合/再送を確認する。日付・時刻は補完期間・世紀選択・空欄・不正入力・全角・区切り・地域設定を検証する。
- StorageはWindowsのCurrentUser DPAPIを実際に使い、暗号化保存と新しいStoreでの復元、破損時の認証破棄と接続設定保持、平文の拒否を確認する。UIへの依存はない。
- WinUI 3は製品EXEを起動し、同じMainWindowのXAML・各partial・ClientConnection・PersonRowを使う別のスモークAppで合成データを検証する。ホーム、左右の人物管理、リサイズとテーマに加え、接続設定・ブラウザー起動の失敗と再開・認証キャンセル・実ループバックからの合成認可応答・保存ログインの確認と失効・家計簿作成の再送と選択・接続先変更・ログアウト成功／失敗を1シナリオとして確認する。製品Appから起動時の接続・復元を開始し、遅い接続での同じWindow内の待機表示・完了後の停止・タイムアウトも確認する。実データや保存済みの接続先/トークンは使用しない。 人物の削除確認では参照拒否・競合・通信失敗/応答喪失・降格/除外・認証失効を確認する。人物編集では保存・再送・競合・権限喪失・ContentDialogの保存／取消と背後の移動抑止、同一アカウントの再ログイン後の入力/版/要求IDの復元、別アカウント・別APIへの非引継ぎも検証する。参加者の役割/人物対応・除外/競合/権限喪失と、家計簿招待の発行/再送/コピー/取消も同じ画面の実コントロールで検証する。入力部品は同じハンドラーと実コントロールのフォーカスで確認し、物理キー注入や実IME変換の検証とは区別する。
- 科目画面は同じ合成HTTP/WinUIシナリオ内で、基本の一覧・作成・削除を先に確認し、期間フィルター/日本語名/入力初期値/部分編集/作成応答喪失の同一要求ID再送/近傍エラー/参照拒否/全項目競合/全件順の競合/権限/認証復帰を確認する。人物フィルターではNULL・境界日・開始前/終了後・非表示本人・選択解除・全件共通順と保存応答の本人先頭を確認し、表示切替で追加GET・書込しないことを検証する。
- APIは実HTTP・合成アカウント・隔離SQLiteを使い、認証・現在の参加/役割・保存失敗の巻き戻し・同時操作・FK・再送・競合・招待の状態と消費・共有回数枠を検証する。CookieとWindows Bearerを区別する。
- 匿名自己登録は実IdentityのWebAuthn検証、保存各段階とコミットの巻き戻し、同時登録・重複鍵、移動窓・容量・信頼済みIP、再起動／認証リセット、DB初期化と再実行時のデータ保持を確認する。登録後の通常ログイン、Bearerでも自己登録のOrigin・CSRFが必要なこと、招待登録を成功数へ含めないことも対象とする。
- 全体AdminのWeb管理はHTML/JS/一覧/更新の権限、登録状態と招待用途の分離、メモ保存/初期化再実行/再送/ロールバック、画面内再認証と入力保持、五十音の安定順・URL破棄を対象とする。
- 招待はURL初回発行・7日/30分/CLI復旧10分・ハッシュ保存・取消/再発行（CLI復旧・未知用途は取消対象外）・未登録/利用中/鍵残存へのCLI復旧拒否・二重消費・旧方式拒否・管理者権限変更とロールバック・CLI復旧のID/名前/ロール保持を確認する。画面は製品JSをNodeのvmで実行し、フラグメント除去、保存先の制約、キャンセル/通信失敗の再試行、明示ログイン、OAuth戻り先制限を検証する。実ブラウザーの検証とは区別する。
- Dockerは既存の起動確認に加え、Dockerサーバー用Composeのhostネットワーク・loopback限定待受・外部プロキシ非同梱、隔離bridgeでの秘密ファイル読込・非root起動・PFX再生成拒否・DB/管理者/PFXの保持・転送HTTPSとHost境界を確認する。実際の外部HTTPS終端へは接続しない。
- 旧VB.NET版の計算・DB・画面・移行・性能は既存のテスト構成を維持する。実データ・利用者環境への適用を自動検証済みとは扱わない。

## 登録モード設定の追加検証

`RegistrationSettingsTests` の13ケースは、既定招待制・有効値・不正値・通常API起動時の設定固定・不正値の起動拒否・DB非初期化を対象とする。追加時のPR #101単独の[CI 41644938668](https://github.com/k-o-a-b-c/monetail/actions/runs/41644938668)は成功。これらは下記の自己登録API回帰にも含め、未設定で自己登録を403にすることも確認した。

## 採用結果

レシート工程6-AはClient読取99ケースを実検出。一覧5条件/7項目/0・100件/nextCursor、詳細全階層/ローカル秒精度/JSON整数/Decimal文字列/非課税null・課税0%、候補3種/補完NULL、型付き400/invalid_cursor/403/404/429/503、認証更新/別アカウント/通信失敗/キャンセルを確認する。最小3件成功後、境界/共通Transport73件は71件成功・2件がテストJSONのPascalCase誤生成で失敗したためcamelCaseへ修正。新規91件とClient全520件、最後に追加した不正JSON/補完正常値/整数・Decimal境界8件が成功。既存テストの削除/判定緩和なし。64KiB超の100件をContent-Length有無の両方で読み、100,000文字メモ/150明細も切り捨てず取得する。一覧/詳細成功だけ逐次読取、候補/補完/エラー/既存APIの64KiBは維持。基点main `b29a1c9`の[push Tests 42907167596](https://github.com/k-o-a-b-c/monetail/actions/runs/42907167596)は成功。ソース`8fa8aa682e5249c9302da53cc65daba2db71436d`の[CI 42914258440](https://github.com/k-o-a-b-c/monetail/actions/runs/42914258440)でClient全528件・Windows実DPAPI3件（失敗/skipなし）、WinUI製品/スモークのReleaseビルド（警告/エラー0）・製品起動・既存画面スモークが成功。API/Docker/旧版等の非変更範囲は基点mainと成功記録を再利用した。実API接続/実Windows手動操作/大規模な実運用データは未検証。DB/外部依存・WinUI・書込・画面キャッシュ・下書き変更なし。

レシート工程5は新規96ケースを実際に検出。候補3種/空条件/0・100・101件/全履歴/元文字列重複/UTF-8 BINARY順/親更新UTC/正規化と完全一致スコープ、本人所有/両有効期間/保存ロール/人物未対応の補完、DEC-274の取得中変更12通り、入力・401/404/429/503・家計簿分離・並行要求を対象とする。最小3件→機能51件→権限/入力等55件（既存税率履歴11件を含む）→初回性能1件→計画見直し後の関連24件→既存一覧/詳細GET3件が成功。基点main `f0646c0`の[push Tests 42897073557](https://github.com/k-o-a-b-c/monetail/actions/runs/42897073557)は成功。ソース`3f12982d32354f32ffa7b6f3357034d9c6275166`の[CI 42900968012](https://github.com/k-o-a-b-c/monetail/actions/runs/42900968012)で全API1444件（失敗/skipなし）・Node63件・CI選択検証・Dockerビルドと通常/server/配布アーカイブの起動・永続化検証が成功。全APIのローカル重複実行は避け、非変更範囲の成功記録を再利用した。文書リンク・差分検査も成功。

架空1万レシート/10万明細の実HTTPを各条件5回計測（中央値/標本p95、n=5の参考値、SLAではない）：店名空12.9/13.8ms・店名検索20.6/26.6ms・所在地空10.5/12.9ms・所在地検索9.0/11.2ms・品名空9.0/9.6ms・品名不一致10.2/10.3ms・自動補完9.7/10.2ms。初回の品名不一致242.2/286.1msは明細からの走査だったため、CROSS JOINで店名/科目を先に既存索引で絞る計画へ修正（結果も再検証）。実SQLのEXPLAINは家計簿索引→グループの科目UNIQUE索引→明細のgroup索引を確認し、集約・整列にはSQLite内部の一時B-treeを使う。新索引・DBモデル/初期化/Migration・検索キー保存列・集約表・依存追加なし。空白候補の除外案・URL全体のバイト長・性能SLAは未確定のまま。実運用DB/実NAS/WinUIは未検証。

レシート工程4は実HTTPの一覧71ケースを追加。0/1/99/100/101/200/201件、同日時BINARY ID降順/日時境界、月末/年末/全期間、所有者/支払方法/正規化店名のAND、7フィールド/NULL/保存額、カーソルの条件・家計簿束縛/改ざん/再起動、認証/参加の取得後再検証、共有参照枠を検証する。最小3件→検索/カーソル60件→権限/性能9件→追加境界2件が成功。月のInvariant表現・既存詳細GET・取得後のアクセス再検証の最終11件も成功。10万件の隔離SQLite/実HTTPで先頭23.7ms、深い同日時キーセット31.0ms、月15.8ms、所有者16.9ms、支払方法15.7ms、正規化検索の全件不一致245.2msを計測（当実行環境での単発値、性能保証ではない）。全条件で既存日時索引を使い、一時ソートなし。追加索引・DBモデル/初期化/Migration変更なし。基点main `5f61a48`の[push Tests 42887074931](https://github.com/k-o-a-b-c/monetail/actions/runs/42887074931)は成功。ソース`9458ca74f9ec60b0ad73597708a43d5552bdd14c`の[CI 42889329526](https://github.com/k-o-a-b-c/monetail/actions/runs/42889329526)で全API1348件（失敗/skipなし）・Node63件・CI選択検証・Dockerビルドと通常/server/配布アーカイブの起動・永続化検証が成功。全APIのローカル重複実行は避け、影響外の成功記録を再利用した。文書リンク・差分検査も成功。実NAS/実運用DBは未検証。

レシート工程3は`ReceiptApiTests`の実HTTPケース121件を追加。詳細の全階層/NULL/配列/UUID/順序、本文なし201/204、子ID維持/移動/差分削除、無変更PUTの親書込なし、POST/PUT/DELETE再送/操作者/現在ロール/内容衝突、版CAS/同時保存、master_changedの24通り、全階層/操作記録の障害ロールバック、保存/競合情報取得後の権限・本人対応・認証再検証、共有回数枠、マスタ期間と使用済み科目の保護を対象とする。最小3件成功後、基本57件、重点32件が成功。計算を含む関連231件の初回は230件成功し、重複JSONテストの生成がUnicodeエスケープで一致しない1件を補正した。既存の科目/支払方法を含む回帰279件と最終重点5件は成功。監査日時を新規時に同値へ固定した後の最小3件も成功。ソース`0478aff916eb363418a9128b80ab0beae79ae315`の[CI 42823947462](https://github.com/k-o-a-b-c/monetail/actions/runs/42823947462)で全API1277件（失敗/skipなし）・Node・CI選択検証・Dockerビルドと通常/server/配布アーカイブの起動・永続化検証が成功。全APIのローカル重複実行は避け、影響外は基点main `01a8ba4`の[push Tests 42815233196](https://github.com/k-o-a-b-c/monetail/actions/runs/42815233196)と成功記録を再利用した。DBモデル/初期化/Migrationの変更なし。実運用DB/実Windows/実NAS/実パスキー端末は未検証。

レシート工程2は計算/検証113ケースを追加。Decimalの値引Ceiling・税込/税抜・正負・floor/half_up・税率別会計合計・グループ/明細参考額・非課税NULL/課税0%、Int32境界/相殺/Decimalオーバーフロー、数量/率/日時/UTF-16長/周期、科目別費用区分、取引日税率/期間端/空白期間/履歴削除を固定値で確認する。初回最小3件成功後に拡張し、関連195件（新規112＋既存DB83）と、マスタ未取得ガード追加後の新規113件が成功。入力・マスタを自動補正/保存せず、人物按分の最終端数は未実装。ソース`569f6f055a92e1ffd08d43fc21212ff395942d63`の[CI 42811307085](https://github.com/k-o-a-b-c/monetail/actions/runs/42811307085)で全API・Node・CI選択検証・Dockerビルドと通常/server/配布アーカイブの起動・永続化検証が成功。全APIのローカル重複実行は行わず、影響外は基点main `c12a262`の[push Tests 42808134892](https://github.com/k-o-a-b-c/monetail/actions/runs/42808134892)と成功記録を再利用した。文書リンク・差分検査も成功。実API接続/実Windows/実運用DBは未検証。

PR #137のInt32制約補強は、`display_order`を整数0〜2,147,483,647、非NULLの`recurrence_interval`を整数1〜2,147,483,647に限定した。追加16ケースで、小数/文字列/BLOB/上限超過/NULLの拒否、下限・上限のEF読込、周期2列のNULL一致・全単位の維持、拒否時のDB不変、旧CHECKの初期化/通常利用時の拒否を確認する。ローカルの重点32件と、レシート80件を含む初期化・構造の関連105件が成功。既存ケースの判定は維持し、構造改変テストだけ新しいCHECKの式に追随させた。ソース`3ba012047a61f8eb33353639e52b542d0a0fcb34`の[CI 42796001100](https://github.com/k-o-a-b-c/monetail/actions/runs/42796001100)で全API・Node・CI選択検証・Dockerビルドと通常/server/配布アーカイブの起動・永続化検証が成功。全APIのローカル重複実行は行わず、影響外は修正前PR先端`a633164`の成功記録を再利用した。初期化方針・Migrationなしの境界は変更しない。

レシートDB基盤は`ReceiptSchemaTests`の追加64ケースで、新規ファイルの現行モデル初期化、4表の列/複合PK/FK/RESTRICT/UNIQUE/CHECK/索引、同じIDの別家計簿利用と家計簿間参照拒否、金額・数量・日時・周期・列挙値の境界、Decimal TEXT精度と非課税NULL/課税0%、監査アカウント保護、子先行削除、親更新版競合、初期化再実行/同時実行、旧構造/制約/索引改変と参照破損の拒否・データ不変、全体ロールバック、キーセット用索引の逆走査を確認する。既存の旧科目スキーマ拒否テストは、参照先として実際の複合PKを再現するよう補正し、拒否・DB不変・通常API拒否の判定は維持した。ローカルの重点67件（新規64件＋既存構造3件）とAPI全1027件が成功。ソース`01762e1ef70f82aac3d7baed8fc87a1ec3a317a2`の[CI 42791719303](https://github.com/k-o-a-b-c/monetail/actions/runs/42791719303)でAPI全件・Node・CI選択検証・Dockerビルド・通常/server/配布アーカイブの起動と永続化検証が成功。影響外は基点main `81ff287`の[push Tests 42789683243](https://github.com/k-o-a-b-c/monetail/actions/runs/42789683243)と成功記録を再利用し、WinUI/Client/旧版/性能等は再実行していない。文書のローカルリンク・差分検査も成功。工程1のDB基盤だけを対象とし、計算・業務保存API・WinUI・実データ移行は未実装。実NAS・実運用DBは未検証。

パスキー自動命名/名前変更（DEC-143）は追加API53ケース（構成963件）とWeb10ケース（構成63件）。既存共有フレームワークのCBOR解析、9 AAGUID・ネットワーク順/混在順・未知/ゼロ/未設定/解析失敗・不定長/入れ子/重複/末尾データ、初回/公開/追加/復旧の実Identity検証後の命名、正常な登録を妨げないフォールバック、名前変更の本人/CSRF/Origin/直近5分境界/入力/同名/再保存/共通回数枠、保存失敗/途中認証変更の全体ロールバック、アカウント/全鍵メタデータ/セッションの保持、実署名カウンター更新との並行保存、改名後の同じ鍵でのログインを確認する。途中でUserManagerのアカウント更新が停止状態を戻すケースを検出し、名前保存を既存パスキーストアだけへ限定した。Webは現在名/最後の鍵/Trim/UTF-16/HTTP失敗の入力保持/同じダイアログでの再確認/明示保存/取消を確認する。ローカルの最終関連51件とNode63件が成功。ソース`15820400eec61178404e8261735f74b6a7be18c7`の[CI 42448809239](https://github.com/k-o-a-b-c/monetail/actions/runs/42448809239)でAPI全963件・Node63件・Dockerビルド・通常/server/配布アーカイブの起動と永続化検証が成功。変更前と影響外は基点main `1bf4507`の[push Tests 42443999636](https://github.com/k-o-a-b-c/monetail/actions/runs/42443999636)とCIの成功記録を再利用し、Client/WinUI/旧版/性能等は再実行していない。構成合計1671件を全件実行した意味ではない。DBモデル/初期化/Migration・IdentityのWebAuthn検証・外部ライブラリの変更なし。MITの出典/ライセンスをpublishへ同梱する。実ブラウザー/実認証器/実NASと保存先UIでの操作は未検証。

PR #133のInvoke調査では、失敗[42437180469](https://github.com/k-o-a-b-c/monetail/actions/runs/42437180469)のUIスレッド上で未接続（Loaded=False/Root=True）のButtonをUIAへ渡した記録を確認した。テスト基盤の未接続/非表示ボタン操作を修正したが、**元の0xC0000005のネイティブ原因・因果関係は未特定**。製品/API/Client/DBは変更しない。`InvokeAsync`は毎回現在の対象を取得し、UIスレッド・Loaded・XamlRoot/host・有効/可視状態の確認と、Peer→Invokeパターン→実行を同じUIターンで行う。待機時間/上限は変更せず、操作を再送しない。無効ボタンの読み取り検証と押下を区別し、人物削除後の再表示も実際に見える戻るボタンを経由する。診断は対象識別子・状態・スレッド・呼出箇所・各ネイティブ段階・ダイアログ開閉だけとし、Content/Tag/Text・HTTP本文・接続先・認証情報を記録しない。

調査中の参加者認証復帰は[42441799329](https://github.com/k-o-a-b-c/monetail/actions/runs/42441799329)で5セット、[42442464782](https://github.com/k-o-a-b-c/monetail/actions/runs/42442464782)で5セット、[42442825873](https://github.com/k-o-a-b-c/monetail/actions/runs/42442825873)で通常1セット、最終で1セットの**計12セット（各セットに同一/別アカウントの2経路）**が通過し、0xC0000005は再現せず。前3実行は後続の別のテストで失敗したため全体成功とは扱わない。初回[42441556316](https://github.com/k-o-a-b-c/monetail/actions/runs/42441556316)はUIAに不要な寸法条件の拒否、[42442246317](https://github.com/k-o-a-b-c/monetail/actions/runs/42442246317)は非同期置換のビルドエラーで、参加者反復を実行していない。最終ソース`255f4bb98c3ff80e80858c7dc7ba46a1515ad6f6`の[CI 42443115034](https://github.com/k-o-a-b-c/monetail/actions/runs/42443115034)は両Releaseビルド・製品起動・全画面275確認が成功。331件のネイティブInvokeは全件復帰し、6件の意図的な不正対象（未接続・別スレッド・非表示・無効・閉鎖後2件）をPeer作成前に拒否。参加者では前回Closed前のOpenedを検出しなかった。過去のネイティブ故障箇所を確定するダンプはなく、根本解消とは扱わない。Windows x64 CI以外の実機/手動/IME/DPIは未検証。影響外はPR先端の[Tests 42437796915](https://github.com/k-o-a-b-c/monetail/actions/runs/42437796915)の成功記録を再利用し、API/Client/旧版/性能を再実行していない。

科目管理と人物期間フィルター（DEC-142）はソース`0a1e172305680acc836158e5a6952ce5fe54fc14`の[CI 42437515048](https://github.com/k-o-a-b-c/monetail/actions/runs/42437515048)で、WinUI製品/検証用Releaseビルド・製品起動・新旧画面の合成HTTPシナリオ1件（270確認）が成功。ローカルでは既存の科目Client関連106件と差分検査が成功した。API/Client/DB/旧版は変更せず、基点main `8c073c2`の[push Tests 42430919394](https://github.com/k-o-a-b-c/monetail/actions/runs/42430919394)とCI判定の成功記録を変更前・影響外の根拠として再利用した。構成合計1608件を全件再実行した意味ではない。初回[42436823052](https://github.com/k-o-a-b-c/monetail/actions/runs/42436823052)はケース追加に伴い全体60秒で打切り、待機上限を120秒へ変更した（各条件15秒・検証項目/判定は維持）。次の[42437180469](https://github.com/k-o-a-b-c/monetail/actions/runs/42437180469)では既知の0xC0000005が参加者認証復帰のInvoke中に再発し、直前ボタンはLoaded=False/Root=True。参加者テストも表示済みボタンの選択/Loaded待機へ揃え、最終実行では再発なし。ネイティブ層の根本原因は未解決。実API・実Windows手動操作・実IME/物理キー・125/150/200%/モニター間DPI・ARM64は未検証。

初期マスタの固定設定検証を32ケース追加。税区分4件のコード/正式名称、Windows OAuthのClientId/種別/ConsentType/秘密・鍵・個別Settings/リダイレクト/権限/PKCE要件、JSONの不正値・集合の過不足を検証する。配列の順序/書式/重複を変えた正常系と、ConcurrencyToken・表示名/翻訳・Properties等の運用値変更も確認し、再初期化と通常APIでDB不変・不一致時の拒否を確認。ローカルの対象34件（既存正常系2件を含む）と既存初期化/構造25件が成功。ソース`8617c5a8201d8ed702f1f4d15e2817922b0f0239`の[CI 42427632942](https://github.com/k-o-a-b-c/monetail/actions/runs/42427632942)でAPI全910件・Node/Python・Dockerビルドと通常/server/配布アーカイブ起動が成功。変更前の成功根拠は[CI 42384924696](https://github.com/k-o-a-b-c/monetail/actions/runs/42384924696)と、その製品検証元[CI 42383801568](https://github.com/k-o-a-b-c/monetail/actions/runs/42383801568)。Client/WinUI・Windows保存・旧版/性能は未変更の成功記録を再利用。API契約・科目仕様・EFモデル・外部ライブラリは変更せず、実DBは変更していない。

現行モデルによるDB初期化・科目期間/収支編集は、ソース`b732021f2aba03ec8f36a02968078f909a47bc88`の[CI 42383801568](https://github.com/k-o-a-b-c/monetail/actions/runs/42383801568)でAPI全878件・Client全429件・Windows保存3件・WinUI製品/検証用ビルドと既存画面・Node・Python・Dockerビルド/通常/server/配布アーカイブ起動が成功。段階別Migration/Up-Downテストを、新規初期化/全表・PK/FK/UNIQUE/CHECK/索引/3トリガー/初期値の照合、再実行・同時実行、旧形式/欠損/参照破損/不正ファイルの拒否、失敗時の全体ロールバック、登録済み認証・各マスタ/税履歴/版の不変へ置換した。期間の両端・同日・省略/null・使用済み収支変更・期間を含む再送とClient DTO/認証再試行も確認。ローカルは影響対象247件、追加/CLI等51件、最終重点6件、Client102件と追加/重点13件が成功（重複あり）。基点main `b584cca865596e781068660b475d669a5c6790c0`の[CI 42373904027](https://github.com/k-o-a-b-c/monetail/actions/runs/42373904027)を変更前の根拠とし、未変更の旧Windows・計算/移行SQL・性能は成功記録を再利用。構成合計1576件を全件再実行した意味ではない。旧API DBの変換機能はなく、実DBの初期化・変更は行っていない。実NAS/実ブラウザー・新しい科目操作の実Windows手動確認は未実施。

科目Clientに合成HTTPの98ケースを追加。5操作/全コード/有効状態/空配列/UTF-16/部分更新/行版と順序版、通信再試行とrequestId、全操作の認証更新と本文保持、更新中の配列変更/別アカウント変更、2形式の409と対象ID、403/404の権限情報と非公開latest非参照、503を含む業務エラーと不正応答、認証失効/再ログイン/取消を確認する。ローカルReleaseは初回の新規97件と追加・重点を含む関連104件（重複あり）が成功。ソース`522c368be36303ac34d610b2d54988b94ffb9a83`の[CI 42372634577](https://github.com/k-o-a-b-c/monetail/actions/runs/42372634577)でClient全421件、Windows保存3件、WinUI製品/検証用ビルドと既存画面の起動・操作、Pythonが成功。基点main `64a159ca6f112668f42f247241df63d038c762f1`（PR #129マージ）の[CI 42371937136](https://github.com/k-o-a-b-c/monetail/actions/runs/42371937136)成功を変更前の根拠とし、API/Docker・旧版・性能の成功記録は再利用。構成合計1548件を全件再実行した意味ではない。API/DB/Migration・WinUI画面・外部ライブラリの変更なし。科目画面は未実装で、実API接続・実Windowsでの科目操作は未検証。

科目並び替えAPIに実HTTP/隔離SQLiteの61ケースを追加。無効科目・収支混在・欠番/同順位からの再採番、0件/1件/同順保存時の新版、家計簿Admin限定と全体権限の分離、入力/家計簿境界、全行属性/他の更新版の保持、旧版/同時保存/追加削除との競合、DB条件付きUPDATE、途中障害・降格/除外/認証失効の全体ロールバック、競合情報の保護と共有書込枠を確認する。ローカルReleaseで新規61件と既存の科目CRUD/支払方法並び替え147件が成功。ソース`95993d19b911c225732fe7375718cecfcf588ab8`の[CI 42369954389](https://github.com/k-o-a-b-c/monetail/actions/runs/42369954389)でAPI全858件・Node・Python、Dockerビルドと通常/server/配布アーカイブの起動検証が成功。基点main `a24574d20f6d09d23b88adf6fed23dd45a7729e8`（PR #128マージ）の[CI 42366871026](https://github.com/k-o-a-b-c/monetail/actions/runs/42366871026)成功を変更前の根拠として再利用し、変更前の全件確認と影響のないWindows系・旧版・性能テストは再実行していない。構成合計1450件を全件再実行した意味ではない。DB/Migration・CRUD仕様・Client/WinUI・レシート・既存税計算の変更なし。実運用DB・実Windowsからの操作は未検証。

科目CRUD APIに実HTTP/隔離SQLiteの108ケースを追加（構成API797件）。参加者の閲覧/家計簿Adminのみ更新・全体Adminとの分離、家計簿境界、正規化/UTF-16/無効科目の重複、収支/税区分/boolean/JSON/更新版入力、同時作成/再送/行更新、作成後の改名・削除と再送、RESTRICTと想定外DBエラー分類、独立した順序版、保存前/確定前の降格・除外・認証失効とロールバック、競合情報の失効後非公開、既存20/120回枠の共有を検証する。将来の取引参照はテスト専用FK表のみで再現し、改名時のJOIN表示と保存済み税区分/率の非更新を確認する。対象をローカルで確認し、ソース`684367bba852badcc809cafff8cc962231c4eaa4`の[CI 42361091410](https://github.com/k-o-a-b-c/monetail/actions/runs/42361091410)でAPI全797件・Node・Python、Dockerビルドと通常/server/配布アーカイブ起動検証が成功。影響のないClient/WinUI・旧版・性能テストは再実行していない。DBモデル/Migration・Client/WinUI・レシート・既存税計算は変更していない。基点main `92cab63`の[CI 42354526041](https://github.com/k-o-a-b-c/monetail/actions/runs/42354526041)成功を変更前の根拠とする。

科目設定の移設（DEC-139）は科目/税DB対象48ケースがローカルで成功。旧仕様の費用・発生区分/周期の組合せ20ケースを、新仕様の収支区分INSERT/UPDATE8ケースと、8列/モデル/Designer一致・DB上の収支変更可能性・適用済み旧構造の非自動変換3ケースへ置換したため、API構成は698→689件。名称・家計簿分離・参照・版・税区分/税率履歴・移行往復/全経路の既存検証は維持している。同じMigration IDが記録済みの隔離DBでは、Migrateしても旧11列・税履歴/科目/版が変わらず、initialize-dbの構造照合が拒否することを確認した。実DBは変更・初期化していない。ソース`3e7fbd6e0cecafdc1fc157685034a54524de33d0`の[CI 42351364987](https://github.com/k-o-a-b-c/monetail/actions/runs/42351364987)でAPI全689件・Node・Python、Dockerビルドと起動検証が成功。影響のないClient/WinUI・旧版・性能テストは再実行していない。変更前の根拠はmain `bfb9ce13563e4a74781b40bd44b1f310304d6d61`の[CI 42313249586](https://github.com/k-o-a-b-c/monetail/actions/runs/42313249586)成功を採用する。

科目・共通税区分/税率履歴のDB基盤（DEC-137・138）に57ケースを追加。API全697件の実行と、追加した初期API DB→最新版の全経路保持1件、Node53件、Python判定69件がローカルで成功（現構成API698件）。Nodeは作業環境で子プロセスの集計がファイル単位になったため`--test-isolation=none`で全53ケースを確認した。新規/既存API DB、旧列・認証/パスキー・人物・支払方法の保持、MigrationのUp→Down→Upと再適用、FK/UNIQUE/CHECK・無効科目の重複・将来の複合FK参照、初期値の組合せ、UTF-16境界、行版と家計簿版の独立、Decimal精度、期間両端・終了なし・全重複形・更新・同時挿入・トランザクション破棄を検証する。過去Migrationのテストは対象Migrationを明示し、人物表等を比較から除外せずに保持検証する形へ変更した。加えて初期API DBから最新版までの全経路でも、認証・パスキー・全体権限・家計簿参加/人物対応と全旧列の保持を確認する。最終ソース`3e9487f29a70879c5882c0337e2044f48d580014`の[CI 42294710994](https://github.com/k-o-a-b-c/monetail/actions/runs/42294710994)でAPI全698件・Node・Pythonが成功。Docker/起動検証は製品入力が同じ初回ソース`1a364d3`の[CI 42293545583](https://github.com/k-o-a-b-c/monetail/actions/runs/42293545583)の成功記録を再利用した。基点main `c0f6fee8581707b9806d302cb7811188d29b5acd`の[CI 42233302048](https://github.com/k-o-a-b-c/monetail/actions/runs/42233302048)ではAPI/Dockerが成功し、WinUI起動検証は既存の失敗。本変更でWinUI・旧版・税計算は変更しない。科目API・WinUI・取引テーブル・実データ移行、税履歴の実データ投入と管理運用は未実装。実運用DBへの適用は未検証。

配備用の名称をNAS固有からDockerサーバー用へ変更し、共通要件とTailscale構成例を分離した。旧リリースのアーカイブ名はそのまま保持し、新リリースで`monetail-docker-api-vX.Y.Z.tar.gz`を使用する。実装と配布構成の検証結果はPR #125のCIで確認する。

過去のPR #124ではNAS配布を既存のhostネットワークTailscaleコンテナ前提へ変更した。配布物とComposeからTailscale service・Serve設定・認証キー・state管理を削除し、APIのloopback待受と設定・データ保持を検証する。従前の検証結果は当時の構成の履歴として残す。

GHCR専用スクリプトのCI選択を最適化し、回帰8件を追加。Python全68件と差分検査がローカルで成功した。対象2ファイルの単独・混在変更、追加/変更/実行属性/削除での製品fingerprint維持、例外外への改名と共通/新規スクリプトの安全側判定、mainの成功記録再利用・記録欠落・過去の未検証API変更を確認する。変更前の根拠は基点main `ca21a81d6345eae2003efad69f53f580b1d065fa`の[Tests 42179499790](https://github.com/k-o-a-b-c/monetail/actions/runs/42179499790)成功を再利用する。

初回GHCR配布失敗の修正では、Registry検証13件を追加し、判定・配布条件の全60件とactionlintがローカルで成功。単一manifest/OCI index/provenance、固定参照・digest・platform不一致、既存タグ、404のRegistryエラー種別、401/403/429/500・redirect・通信断・タイムアウトと認証先制限を確認する。失敗実行[42174933547](https://github.com/k-o-a-b-c/monetail/actions/runs/42174933547)はamd64のpush成功後、ローカル`RepoDigests[0]`の形式検証で停止していた（その取得値自体はログになく断定しない）。公開済みの作業用イメージを読み取り、修正スクリプトでamd64のprovenance付きindexとarm64の単一manifestからpushログと一致するdigestを取得し、既存タグ・CPU誤指定の拒否と未公開版の404も確認した。両イメージのmanifest統合は`imagetools create --dry-run`で検証した。新しいタグでの実push・最終manifest公開・Releases作成はマージ後に未検証として残し、`api-v0.1.0`は変更していない。API本体・Dockerfile・NAS構成は未変更で、基点mainの[Tests 42173513238](https://github.com/k-o-a-b-c/monetail/actions/runs/42173513238)成功を変更前の根拠として再利用する。

GHCR/NAS配布はmainの同一SHAのpush Tests成功だけを採用し、PR/fork/別ブランチ/別SHA/失敗・取消の結果と不正バージョンを拒否する。新規5件を含む判定47件、actionlint、Bash構文、開発/NAS/配布用Composeがローカルで成功。最新APIのDockerビルドと通常/NAS/配布アーカイブ起動を確認し、初回再実行拒否、ソースなし配置、コンテナ再作成・停止バックアップ・隔離復元後のDB/DPキー/PFX/Tailscale state用ファイルのSHA256一致と管理者の保持が成功。環境の公開プロキシCAは一時DockerfileのBuildKit secretでビルド時だけ渡し、製品Dockerfileは変更していない。ソース`a2654e8a5896f4aa8f7336011bfce68bc24efc84`の[CI 42165673600](https://github.com/k-o-a-b-c/monetail/actions/runs/42165673600)で判定47件・API641件・Node53件・Client323件・Storage3件・旧版の計算/移行/保存/画面/ビルド/性能・WinUI製品/検証用ビルドと既存画面が成功。Docker/NAS/配布アーカイブ検証も成功し、今回はCI判定の変更に伴い全対象を実行した。GHCRへの実push・GitHub Releasesの実公開/匿名pull・ARM64ネイティブ実行はタグ配布後の確認が必要。実NAS・tailnet/Serve・実Windowsログイン・実バックアップ復元は未検証。

DEC-136の支払方法画面はソース`8c35292d8fa10cfb3f9d05b08f05272fadd15e6b`の[CI 42032155217](https://github.com/k-o-a-b-c/monetail/actions/runs/42032155217)でWinUI製品/検証用Releaseビルドと既存・新規画面1シナリオが成功。人物別グループ/本人優先/本日両端/全期間切替/空見出し除外、Admin/Editor/未対応Editor/Viewer、ダイアログ入力/作成再送/削除/行競合、全件並び替え/未知の追加行を含む409/取消/メニュー移動、認証復帰/降格/別アカウント非引継ぎ、Enter移動/900pxリサイズを合成HTTPで確認した。並び替え409への対象人物全行の追加は承認済みのAPI変更で、Clientに不整合応答の拒否3件を追加。API全641件・Client全323件・Storage3件・Node53件・Dockerビルド/既存/NAS起動は[CI 42029128688](https://github.com/k-o-a-b-c/monetail/actions/runs/42029128688)の成功ジョブを再利用（この実行全体は下記WinUI異常で失敗）。ローカルClient323件・API並び替え39件・差分検査も成功。構成合計1206件を全件再実行した意味ではない。DB/Migration・外部ライブラリ変更なし。CIのDPIは100%。実API接続・実Windows手動操作・実IME/物理キー・125/150/200%やモニター間DPI移動は未検証。

**既存ネイティブ異常の再発：** [CI 42029128688](https://github.com/k-o-a-b-c/monetail/actions/runs/42029128688)と[CI 42030851084](https://github.com/k-o-a-b-c/monetail/actions/runs/42030851084)で、PR #118と同じ人物再ログイン確認のAutomation Invoke中に0xC0000005が再発。後者の`ui-invoke.txt`では直前の保存ボタンがLoaded=False/Root=Trueだった。人物ダイアログのLoaded/操作可能状態を待機し、表示済みボタンを優先して取得するよう検証基盤を補強した。テスト項目・判定・UI Automation操作は維持し、診断ログも保存する。最終CIでは再発しなかったが、ネイティブ層の根本原因・再発可能性まで解決したとは扱わない。

支払方法Clientは新規67件で5操作のHTTP契約、作成下書きの正規化/requestId維持、全操作の認証更新、部分更新の省略/null、全期間と空所有者の版・同順位/欠番の保持、3形式の409最新情報、権限表示/最新権限/回数制限、入力・不正応答/競合対象の拒否、別アカウント検知/認証失効/取消を確認する。ローカルReleaseでClient全320件・差分検査が成功。API/DB/Migration/WinUI画面・外部ライブラリは変更していない。ソース`876bd41c3819fa66d9aa08b4ba539c74de23b67f`の[CI 42001480827](https://github.com/k-o-a-b-c/monetail/actions/runs/42001480827)でClient320件・Storage3件・WinUI製品/検証用ビルドと既存画面1シナリオが成功。初回の未変更の人物再ログイン画面確認でボタンInvoke時にネイティブアクセス違反0xC0000005が発生し、失敗ジョブだけを同一ソースで再実行して成功した（原因未特定、コード/テストの緩和なし）。未変更のAPI等は成功結果を再利用し、構成合計1203件を全件再実行した意味ではない。実Windowsの支払方法画面・実API接続は未検証（今回は合成HTTP）。

DEC-132支払方法並び替えAPIに39ケースを追加。権限/本人対応/認証境界、他家計簿/所有者/配列/UUID検証、有効期間外を含む全件再採番、所有者間の独立性、0件/1件/同順再保存の新版、対象人物のみの409最新順、同時保存、DB条件付き版更新、2行目の保存失敗・降格/対応変更/除外/認証失効の全体ロールバックを検証する。ソース`aa2209c8e533bf6bbd48bb7210d7442dade7e81f`の[CI 41978635513](https://github.com/k-o-a-b-c/monetail/actions/runs/41978635513)でAPI全641件・Node53件・Dockerビルド・既存/NAS起動確認が成功。ローカルReleaseの追加39件・Node53件・差分検査も成功。未変更のWindows系・旧版は既存成功結果を再利用し、構成合計1136件を全件再実行した意味ではない。DB/Migration・外部ライブラリ・WinUIの変更なし。実運用DBへの適用は未検証。

PR #116レビュー修正は、所有者の人物削除後の作成再送409・異内容再送409・新規要求の所有者必須400、現在のViewer/人物未対応Editor/除外済みの再送拒否とDB不変を確認する4ケース、APIの所有者UUID順・人物共通順・本人位置が異なる一覧を本人対応あり/なしで確認する2ケースを追加。ローカルReleaseでAPI全602件・Node53件・差分検査が成功。GET配列順は変更せず、表示側で本人優先・人物共通順にする契約を正本へ明記した。DB/Migration・画面の変更はない。関連CIはpush後に確認する。

DEC-135支払方法CRUDはソース`11762d6ce7039e183dd919234d0bd7a0256f1700`の[CI 41964968258](https://github.com/k-o-a-b-c/monetail/actions/runs/41964968258)でAPI596件・Node53件、Dockerビルドと既存/NASスモークが成功。新規API44ケースで全期間/空所有者の一覧、Admin/Editor/Viewerと現在の人物対応、名前/UTF-16/日付/部分更新、他家計簿、同時再送、旧版での並行編集/削除、DB条件付き更新の拒否、保存直後の権限/対応/認証変化と全体ロールバックを確認。参照拒否はテスト専用複合RESTRICT FKで409と順序版維持を検証し、本番の業務表は作成していない。ローカル新規44件・最終重点3件（重複あり）とReleaseビルド/差分検査も成功。PR #115はマージ済みで最新main79ba6dcを基点とし、DB/Migration/外部ライブラリ変更なし。未変更対象は既存成功を再利用し、構成合計1091件を全件再実行した意味ではない。将来の取引表追加時には参照FKと期間検証の接続が必要。WinUI・並び替えPUT・旧版データ移行・ポイントは対象外。実運用DBへの配備は未検証。

PR #115の支払方法Migrationテストは、既存人物の家計簿ID/人物ID・名前・有効期間・表示順・人物編集revisionを旧列のまま比較し、人物以外の既存表（認証情報・パスキーを含む）も比較する。支払方法の有無2ケースで実IMigratorによるUp→Down→Up、旧DDL/データの保持、再Upの全DDL一致・FK/UNIQUE/CHECK/所有者固定・UUID v4の個別再生成・再初期化での版維持・モデル一致を確認した。ローカルReleaseの関連移行25件、最終の往復2件と差分検査が成功。追加の往復2ケースにより、PRのAPI構成は既存3ケースを含め552件、全体1047件（全件実行の結果ではない）。本番コードは変更していない。

**Downのデータ消失リスク：** `AddLedgerPaymentMethods.Down`は支払方法表を削除するため、データがあっても全支払方法が失われる。再Upしても復元されず、人物の支払方法順序版も新UUIDになる。既存人物の旧列・認証データは保持されるが、この往復はバックアップ復元の代わりにならない。実データがあるDBでDownする前には、支払方法データを含むバックアップと復元手順が必要。これは現在のDownの挙動を検証・記録するもので、本番DBで実行したものではない。

PR #111の招待エラー文言を正本どおりに修正し、既存4ケースで表示全文の一致を検証した。ローカルNode53件・差分検査が成功。件数の増加やAPI/DB変更はない。

PR #111レビュー修正はソース`bf7d5e44de1902808a0f070803e61522e74d22a0`の[CI 41806291878](https://github.com/k-o-a-b-c/monetail/actions/runs/41806291878)でAPI547件・Node53件、Dockerビルドと既存/NASスモークが成功。追加8ケースでログイン状態別の暫定戻る文言/遷移、一時情報削除、終端エラーの操作非表示、通常通信失敗の導線維持、別アカウント→明示ログアウト/再ログインの間の記録保持・元の本人だけの明示GET再開を確認した。既存OAuthの回帰も成功。ローカルNode53件・差分検査も成功。業務API/DB/外部ライブラリは変更せず、未変更対象は以前の成功を再利用。構成合計1042件を一度に再実行した意味ではない。実ブラウザー・実パスキー端末・実NASは未検証。

DEC-117のWeb家計簿招待受領はソース`f6647b8a7690b404e413bf5ca778453c966b1d15`の[CI 41799288188](https://github.com/k-o-a-b-c/monetail/actions/runs/41799288188)でAPI547件・Node45件、Dockerビルドと既存/NASスモークが成功。追加HTTP2件・JS17件で匿名ページのHTTPS/CSP/no-store、明示参加・参加済み/利用不可、ログイン復帰とOAuth維持、応答喪失・再読み込み・404未確認・同じ本人の明示GET・別アカウント拒否・保存不能・トークン削除を確認した。ローカルもHTTP2件・Node45件が成功。業務API/DBの契約は変更せず未変更対象は既存成功を再利用。構成合計1034件を同時再実行した意味ではない。実ブラウザーのsessionStorage/履歴・Cookie・パスキー端末・実NASは未検証。Webレシート一覧とWindows招待受信は対象外。

DEC-116のWinUI 3参加者・家計簿招待管理はソース`81b33682d0a615648c65691de4c28e8280095d81`の[CI 41785660852（attempt 2）](https://github.com/k-o-a-b-c/monetail/actions/runs/41785660852/attempts/2)で成功。製品/スモークのReleaseビルドは警告・エラー0、製品起動と実コントロールの1シナリオ174確認が成功（合成HTTP・データ、RasterizationScale=1、撮影なし）。API順の維持・内部ID非表示、本人の役割/除外禁止と人物対応保存、候補の無効化、競合の入力/版保持と明示切替、除外確認、403後の入場制限、招待の新しい発行順・実クリップボードコピー・取消・応答喪失時の同一要求ID、成功応答一覧の利用、同じ本人の認証復帰と別アカウントへの非引継ぎを確認した。Client253件・DPAPI3件は[CI 41784414918](https://github.com/k-o-a-b-c/monetail/actions/runs/41784414918)の各成功ジョブを再利用し、以後Clientソースは不変。ローカルは新規Client27件、Releaseビルド、文書リンク/差分検査が成功。初期のPopup配置とスモークの仮想化行待ちを修正した。最終ソースのattempt 1では既存の人物再認証のAutomationPeer.Invoke中に単発のネイティブクラッシュ（0xC0000005）があり、WinUIジョブだけの同一ソース再実行は成功、原因は未特定。API/DBは変更せず、未変更対象も既存成功を再利用するため、構成合計1015件を同時に再実行した意味ではない。Windows 11実機の高DPI/モニター間移動、物理キー/IME、実サーバーの認証・招待運用は未検証。ブラウザーの家計簿参加画面は未実装。

DEC-115の全体Admin向けWebアカウント管理はソース`c785125d661b87f2ba7ccae300cb7b928bdeb6c1`の[CI 41769793422](https://github.com/k-o-a-b-c/monetail/actions/runs/41769793422)でAPI545件・Node28件・判定42件、Dockerビルドと既存/NASスモークが成功。追加35 APIケースと13 JSケースでHTML/JS/APIの権限、登録方式2種類・状態4種類、履歴/CLI復旧との分離、メモの上限/空欄/非公開/重複、移行による全既存表の保持・モデル一致、保存中の権限失効と原子性、5分境界と画面内再認証、要求ID再送・五十音/欠損/ID順・ダイアログ/URL破棄を確認した。既存の初期Admin・招待/緊急復旧・通常ログイン・Windows OAuthも回帰成功。初回CIは新設メモ表を含む既存スナップショット期待値1件が失敗し、更新後に成功した。ローカルは重点62件・モデル一致1件・保存/登録34件（対象の重複あり）とNode28件、文書リンク・差分検査が成功。未変更のWindows等は既存CI成功を再利用し、当時の構成合計988件を全件再実行した意味ではない。実ブラウザー・実パスキーデバイス・実NASは未検証。全体ロール変更・停止/削除・Web復旧は未実装。

PR #105の追加修正はソース`30f223183a2f7eb8aebbb4247284087633dc5942`の[CI 41747788416](https://github.com/k-o-a-b-c/monetail/actions/runs/41747788416)でAPI510件・Node15件・判定42件、Dockerビルドと既存/NASスモークが成功。追加8ケースで通常/初期管理者招待だけの取消、CLI復旧リンクと未知用途の不変、取消後の復旧WebAuthn成功、未登録の一般/初期管理者と利用中/鍵残存へのCLI復旧発行拒否・DB不変を確認した。ローカルは対象44件＋追加2件が成功。既存の緊急復旧・再登録・ログイン・Windows OAuthもAPI回帰に含む。未変更対象は以前のCI成功を再利用し、当時の構成合計940件を全件再実行した意味ではない。DBスキーマの追加変更はなく、実端末/実NASは未検証。

DEC-050・113の招待リンク/登録画面と利用者確認済みのCLI緊急復旧（DEC-114）は、ソース`429010cb0646a6f1b6a110c3b23860ee599ed5d3`の[CI 41744295834](https://github.com/k-o-a-b-c/monetail/actions/runs/41744295834)でAPI502件・Node15件・判定42件、Dockerビルドと既存/NASスモークが成功。復旧ではNULLを含む表示名と認証ID・ロールを保ち、自動ログインしない。初回ソース`dda6882`の[CI 41742917219](https://github.com/k-o-a-b-c/monetail/actions/runs/41742917219)は共通CIへNode検証を追加したため当時の全構成930件と旧版ビルド/性能・Compose・WinUIも成功し、後続では変更のない対象の成功を再利用した。同時点の932件は追加2ケース込みの構成合計で、最終回に全件を再実行した意味ではない。ローカルでも既存API484件・対象37件・最終の保持/取消3件とNode15件、actionlint・JS構文・文書リンク・差分検査が成功。実ブラウザー・実パスキーデバイス・実NAS配備は未検証。Web家計簿画面への遷移、CAPTCHA、退会、本人向けの自己復旧は未実装。

DEC-112自己登録はソース`e64a7164acccccc1a791eddd4ea77315530f76b1`の[CI 41731192843](https://github.com/k-o-a-b-c/monetail/actions/runs/41731192843)でAPI484件・判定42件が成功した。新規38ケースに加え、既存の招待登録・管理CLI・ログイン・Windows OAuth・家計簿APIを回帰確認した。製品APIは先行ソース`46ad9b6`と同一で、Dockerビルド・既存/NASスモークは[CI 41730305252](https://github.com/k-o-a-b-c/monetail/actions/runs/41730305252)の成功を再利用した。ローカルは新規37件、全API483件、その後追加したBearer境界と既存テストの補強を含む重点15件が成功。APIのReleaseビルド、文書リンクと差分検査も成功した。旧版・Client・Storage・WinUI等は変更がなく再実行していない。899件は構成合計であり今回の実行件数とは区別する。実ブラウザー・実パスキーデバイス・実配備は未検証。登録画面・CAPTCHA・退会・全パスキー喪失時の自己復旧は未実装のまま。

Docker NAS配備はソース`3f5bd7d249d70580e5d2de7464b3dcbe7c364a81`の[CI 41643374059](https://github.com/k-o-a-b-c/monetail/actions/runs/41643374059)で、構成848件、Compose設定、APIのDockerビルドと既存/NASスモーク、旧版ビルド・性能計測が成功した。今回は共通CIと判定処理の変更に伴い全対象を実行した。ローカルでもAPI433件・判定42件・Compose・actionlint・Bash構文と両Dockerスモークが成功。ローカルのDockerビルドには作業環境の公開プロキシCAをBuildKit secretでビルド段階だけへ渡したが、配布用Dockerfileは変更せず、CIではそのまま成功した。Tailscale公式イメージv1.104.4の取得とCLIも確認した。実NAS、実tailnet/Serveの証明書取得更新、実パスキー/Windows接続、実バックアップ復元は未検証。[NAS手順](../docs/deployment/docker-tailscale.md)の実機確認を行う。

人物の共通順設定と認証後の復元はソース`de2e0aebec793c5d8f5d60e90c69295bedf217e2`を[CI 41605779743](https://github.com/k-o-a-b-c/monetail/actions/runs/41605779743)で確認。判定41件とWinUIスモーク1シナリオが成功し、製品/スモークのReleaseビルドは警告・エラー0。共通順と通常の本人先頭表示、移動と取消の通信なし、全IDの一括保存、競合時の最新一覧への直接置換、通信失敗/応答喪失、権限変更を検証した。さらに同じ本人での再ログイン後の未保存順・元の全体版の維持と非自動保存、認証待ち中の人物増減、降格/除外後の保存禁止、未参加時のGET抑止、別アカウント/接続先への非引き継ぎも成功。API・Client・Storage・旧版等は変更がなく再実行していない。構成合計847件は変わらず、スモーク内の確認項目を個別のテスト件数に加算しない。実キー・IME・実端末DPI・実ブラウザーのパスキーは未検証。

### 過去の確認（索引）

以下は**当時の個別検証**であり、現在のテスト件数や全機能の成功を意味しない。コミットの完全なSHA、再実行の範囲、失敗・未検証事項を含む原文は[過去のCI検証記録](ci-verification-records.md)に保持する。

| 対象・詳細 | 当時のソース | CI | 特記事項 |
| --- | --- | --- | --- |
| [人物の共通順（初期操作）](ci-verification-records.md#ci-41598552778) | `04c962a1b3` | [41598552778](https://github.com/k-o-a-b-c/monetail/actions/runs/41598552778) | 当時は並び順保存中の認証失効後復帰が未実装（後続で実装） |
| [人物削除のWindows画面](ci-verification-records.md#ci-41593840818) | `1e320297c3` | [41593840818](https://github.com/k-o-a-b-c/monetail/actions/runs/41593840818) | 人物削除・競合・権限変化のスモーク確認 |
| [NuGetキャッシュと復元](ci-verification-records.md#ci-41586922999) | `c44a148d49` | [41586922999](https://github.com/k-o-a-b-c/monetail/actions/runs/41586922999) | 復元ヒット・再テスト抑制の実測、時間短縮率は保証しない |
| [WinUI構成整理前・画面撮影](ci-verification-records.md#ci-41418236183) | `c44a148d49` | [41418236183](https://github.com/k-o-a-b-c/monetail/actions/runs/41418236183)・[41418289696](https://github.com/k-o-a-b-c/monetail/actions/runs/41418289696) | 撮影は96DPI・合成データ |
| [WinUI構成整理・全体検証](ci-verification-records.md#ci-41424095869) | `8592ed02b4` | [41424095869](https://github.com/k-o-a-b-c/monetail/actions/runs/41424095869)・[41424095689](https://github.com/k-o-a-b-c/monetail/actions/runs/41424095689) | 当時の構成815件 |
| [ホーム上部1行化](ci-verification-records.md#ci-41433846188) | `3b61079676` | [41433846188](https://github.com/k-o-a-b-c/monetail/actions/runs/41433846188)・[41433992670](https://github.com/k-o-a-b-c/monetail/actions/runs/41433992670) | 1行ヘッダーと単発撮影 |
| [ホームの表示・ボタン調整](ci-verification-records.md#ci-41513466165) | `21d3925fb4` | [41513466165](https://github.com/k-o-a-b-c/monetail/actions/runs/41513466165)・[41513601351](https://github.com/k-o-a-b-c/monetail/actions/runs/41513601351) | ライト／ダークと登録表記 |
| [接続・認証・家計簿操作画面](ci-verification-records.md#ci-41519000314) | `b11ecc5b81` | [41519000314](https://github.com/k-o-a-b-c/monetail/actions/runs/41519000314) | 当時は製品起動からの自動復元が未接続 |
| [起動・ログイン復元・待機表示](ci-verification-records.md#ci-41521479704) | `1386b5e460` | [41521479704](https://github.com/k-o-a-b-c/monetail/actions/runs/41521479704)・[41522184140](https://github.com/k-o-a-b-c/monetail/actions/runs/41522184140) | 製品起動、待機表示、タイムアウト、撮影 |
| [人物追加・編集・入力・認証復帰](ci-verification-records.md#ci-41532331268) | `41193cdd94` | [41532331268](https://github.com/k-o-a-b-c/monetail/actions/runs/41532331268)・[41532322990](https://github.com/k-o-a-b-c/monetail/actions/runs/41532322990) | 当時の構成826件、更新後一覧と入力復元 |
| [人物画面の単発撮影](ci-verification-records.md#ci-41532325889) | `41193cdd94` | [41532325889](https://github.com/k-o-a-b-c/monetail/actions/runs/41532325889) | 96DPI画像で表示領域を確認 |
| [人物追加・編集のContentDialog化](ci-verification-records.md#ci-41541869671) | `eeea52d32a` | [41541869671](https://github.com/k-o-a-b-c/monetail/actions/runs/41541869671)・[41541869672](https://github.com/k-o-a-b-c/monetail/actions/runs/41541869672) | ContentDialogの操作・保存・復帰 |
| [ContentDialogの単発撮影](ci-verification-records.md#ci-41541866024) | `eeea52d32a` | [41541866024](https://github.com/k-o-a-b-c/monetail/actions/runs/41541866024) | RenderTargetBitmap撮影（背後は画像外） |
| [CIの選択・成功記録再利用](ci-verification-records.md#ci-41581065430) | `8b82a4ae61` | [41581065430](https://github.com/k-o-a-b-c/monetail/actions/runs/41581065430) | 構成847件をCIで確認 |
| [CIの手動撮影](ci-verification-records.md#ci-41581145112) | `8b82a4ae61` | [41581145112](https://github.com/k-o-a-b-c/monetail/actions/runs/41581145112) | 撮影専用で成功記録を保存しない |
| [成功記録11種類の照合](ci-verification-records.md#ci-41582333257) | `a8b256e852` | [41582333257](https://github.com/k-o-a-b-c/monetail/actions/runs/41582333257) | 判定41件のみ再実行、他は成功記録を再利用 |

## 実行方法（リポジトリ直下）

ブラウザーのスクリプト検証はNode.jsで`node --test tests/Monetail.Api.Tests/registration-ui.test.js`を実行する。DOM・WebAuthn・通信だけを合成し、製品のスクリプト本体を実行する。CIではAPIテストと同じ検証入力に含める。API全件・Node検証・旧VB実計算照合と、同じAPI検証ジョブで必要になったDocker/Compose検証の成功後にだけ、api成功記録を保存する。旧VB実計算照合の入力もapiの指紋に含める。

```sh
# .NET 11 / LinuxまたはWindows
dotnet test tests/Monetail.Api.Tests/Monetail.Api.Tests.csproj --configuration Release
dotnet test tests/Monetail.Windows.Client.Tests/Monetail.Windows.Client.Tests.csproj --configuration Release
# .NET 10 / Windows
dotnet test tests/Monetail.Windows.Storage.Tests/Monetail.Windows.Storage.Tests.csproj --configuration Release
dotnet build src/Monetail.WinUI/Monetail.WinUI.csproj --configuration Release --runtime win-x64 -p:Platform=x64
# 旧版の計算検証（.NET 11 SDK）
dotnet run --project tests/CalculationTests/CalculationTests.vbproj
python3 -m unittest discover -s tests -p 'test_*migration.py' -v
# CI選択
python3 -m unittest discover -s .github/scripts -p 'test_*.py' -v
```

APIのレシート・振替・マスタ期間のHTTPテストは12の機能別クラスで実行する。各ケースが独立した`RecordApiFixture`でDB・ホスト・認証状態を準備する。xUnitはクラス間で最大2並列とし、レシート一覧・履歴の性能計測2件は専用collectionで他のテストと並行させない。

CIでは[固定分割表](Monetail.Api.Tests/api-shards.json)からフィルターを作り、4ジョブを別runnerで実行する。新しいAPIテストクラスを追加する場合は、実測時間を目安に分割表のいずれか1か所へ追記する。分割1がフィルターなしで全ケースを列挙し、分割ごとの`api-test-results-1`～`api-test-results-4`成果物に固有のTRXを保存する。`api-success`は全必須ジョブが成功し、4分割の実行結果が列挙と一致した場合だけ、APIの成功記録を保存する。同じ表示名のTheoryも出現回数で照合する。API検証が不要な場合と成功記録を再利用する場合は分割・集計を省略する。

実行概要に分割別件数・経過時間と、クラス別の累積時間・最遅20ケースを表示する。ローカルでも `--logger "trx;LogFileName=api.trx" --results-directory /tmp/monetail-api-tests` をAPIテストコマンドに追加し、`python3 .github/scripts/api_test_results.py summary /tmp/monetail-api-tests/api.trx` で集計できる。ケース時間の合計、各ジョブの経過時間、CI全体の経過時間は区別する。

失敗ジョブの再実行では、再実行した分割の成果物だけを同名で上書きする。`api-success`は再実行で得たTRXと、再実行が不要だった分割のTRXを使って全ケースを照合する。

### 認証・全体アカウント管理APIの文書照合

[認証APIの実装台帳](../docs/specs/api/implementation/auth.md#auth-implementation)で、確定契約と現行コード・関連テストを照合した。文書整理時の基点は `96a26a6`。同じ製品・テストソースの既存OAuth再利用テストと管理メモ再送テストを再実行し、2件が成功した。実Identity・隔離SQLiteを使う追加の手元HTTP確認では、OpenIddict 7.10.0の既定設定で最初の更新と直後の旧更新トークンの再利用がいずれも200。既存テストで確認した1分後の拒否と区別する。0秒への変更は後続の実装・回帰検証で扱う。

### APIのHTTP圧縮

[DesktopOAuthCompressionTests.cs](Monetail.Api.Tests/DesktopOAuthCompressionTests.cs)で、既存のOAuth経路から取得したBearerと隔離SQLiteを使用する。zstdと非圧縮の応答選択、q値と重複、対象外の通信、415の受理形式通知、エラーの優先順位、受信・展開後の64 KiBと最大8 MiBウィンドウ、破損・途中切断を確認する。406における家計簿・順序版・成功再送記録の非変更、圧縮／非圧縮をまたぐ再送、201／204本文なし成功も検証する。Kestrelでは直接HTTPSと、信頼プロキシからのHTTPS転送ヘッダーを通す場合を確認する。

追加の回帰テストで、同じ優先度の既知長1,023／1,024バイトと長さ不明、実ルーティング上の全44業務ルートの圧縮メタデータ、招待参加・取消の406と全DB非変更を確認する。境界の403・404、および本文なしの404は状態を維持し、本文付き業務403・404は受理可能な形式がなければ本文なし406になる。[圧縮境界テスト](Monetail.Api.Tests/DesktopOAuthCompressionBoundaryTests.cs)・[招待の回帰テスト](Monetail.Api.Tests/LedgerManagementTests.cs)を参照。

応答と同じzstd設定の合成データを、Linux x64上の.NET 11.0.0で8 KiBずつ展開した。フレームの宣言ウィンドウは8 MiB。展開量4／16／64 MiBに対し、独立プロセスのピークRSS増分は5,000／9,352／9,384 KiBで、計測区間のマネージド割当は各67,960バイトだった。RSSにはネイティブとランタイムのメモリを含む。64 MiBはメモリ計測用の合成入力で、Clientの受信上限を示す値ではない。

合成JSONを対象に、.NET 11のzstd（品質1・最大8 MiB）で各400回計測した。圧縮後はレシート明細約14%、残高の想定データ約21%、マスタ約20%。1回あたりの経過時間はそれぞれ約0.8 ms、0.09 ms、0.22 ms、プロセスCPU時間は約0.9 ms、0.09 ms、0.22 ms。JSON整形・DB・HTTP転送を含まないローカルの参考値。

### APIテスト分割のCI計測

[第1段階のCI](https://github.com/k-o-a-b-c/monetail/actions/runs/46150146246)のクラス別TRX時間を使い、固定4ジョブへ配分した。[第2段階のCI](https://github.com/k-o-a-b-c/monetail/actions/runs/46186609179)で全2,204ケースが第1段階の列挙・今回の全件列挙・4つのTRXの間で一致し、すべて成功した。照合はその実行の列挙結果を使い、2,204を固定の成功条件にしない。分割1の性能計測2件は、同じrunnerの他ケースと実行時間が重ならなかった。CI回帰99件も成功した。

| 分割 | ケース数 | テストステップ | ジョブ全体 |
| --- | ---: | ---: | ---: |
| 1 | 574 | 3分49秒 | 4分32秒 |
| 2 | 552 | 4分09秒 | 4分47秒 |
| 3 | 614 | 3分50秒 | 4分34秒 |
| 4 | 464 | 4分11秒 | 4分48秒 |

API経路は、CI開始からAPI成功記録まで24分57秒→5分21秒。API関連の合計runner時間は25分50秒→20分52秒。今回はワークフロー変更に伴う全製品再検証からAPI経路を切り出した計測で、API変更だけの独立実行とは区別する。全体の初回は9分36秒・37分05秒 runnerだったが、WinUIの振替一覧復帰アサーションで失敗した。WinUIのみ同一コミットで再実行して成功し、全成功までの経過は15分53秒、再実行も含む合計runner時間は42分28秒。第1段階の全体は24分57秒・44分41秒 runnerだった。

WinUI 3の製品起動と画面スモークは[専用ワークフロー](../.github/workflows/winui.yml)と[run.ps1](Monetail.WinUI.Smoke/run.ps1)で確認する。通常CIでは画像を取らない。撮影はActionsの「WinUI 3 foundation」を手動実行し、対象ブランチと`capture=true`を指定する。撮影専用ブランチへのpushは不要。 参加者の認証復帰だけを5回反復する調査は、Windowsで`run.ps1`へ`-RepeatParticipantRecovery`を指定する（検証用Appの`--repeat-participant-recovery`）。全画面を反復せず、通常CIは1セットとする。`ui-invoke.txt`の同じinvoke番号で`target/create_peer/get_pattern/invoke_provider/returned`を追跡し、ダイアログのOpened/Closing/Closedと照合する。Invoke方式は[公式のButtonAutomationPeer](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.automation.peers.buttonautomationpeer?view=windows-app-sdk-1.8)のInvokeパターンを使用する。

旧Windowsでは`dotnet run --project tests/PersistenceTests/PersistenceTests.vbproj`で画面・実SQLiteを確認する。性能計測は同コマンドに`--measure-receipt-reads CSVのパス`を渡し、通常テストと区別する（[測定条件](../docs/legacy/receipt-read-performance.md)）。APIのDocker確認は[起動・運用](../docs/deployment/api-operations.md)を参照する。

NAS構成の確認はLinux上のDocker・Bash・OpenSSL・Python 3・curlを使い、APIイメージをビルドしてから`bash tests/Monetail.Api.Tests/nas-smoke.sh monetail-api:ci`を実行する。隔離したDB・秘密ファイルとComposeプロジェクトは終了時に削除し、実Tailscaleサービスは起動しない。

## 必要なCIだけを実行する

自動起動はPRの作成・更新と`main`へのpushだけとする。作業ブランチのpushとPRで同じ検証を二重起動しない。WinUI 3の通常検証も[Tests](../.github/workflows/tests.yml)から[再利用ワークフロー](../.github/workflows/winui.yml)を呼び出し、独立したpush/PR起動は行わない。PR更新時は同じPRの古い実行を中止する。

[select_tests.py](../.github/scripts/select_tests.py)が変更と参照プロジェクトから検証対象を選び、[ci_plan.py](../.github/scripts/ci_plan.py)が同じ入力の成功記録を確認する。PRは分岐点以降の全差分を対象にし、最後のコミットが文書だけでも、PR内の未検証・失敗した変更を取り落とさない。改名・削除も扱い、未分類の変更は失敗させる。

| 変更 | 確認対象（同じ入力の成功記録があれば再利用） |
| --- | --- |
| 文書だけ | 軽量なCI判定。PR内に未検証・失敗した変更が残る場合は、その検証を実行 |
| APIソース／テスト | API、製品ソースではDockerも確認 |
| Clientソース | Client・Windowsの実DPAPI・WinUI 3 |
| Clientテストだけ | Client |
| Storageテストだけ | Windowsの実DPAPI |
| WinUI 3／スモーク | WinUI 3のビルド・製品起動・画面スモーク |
| Dockerfile等／Compose／NAS配備 | Dockerfile等はDocker、Compose・NAS配備はDocker＋Compose |
| 旧Windows・計算・SQL等 | 依存するテスト、ビルド、必要なら性能計測 |
| GHCR専用の`registry_image.py`・`test_registry_image.py` | 常時実行するPython検証のみ。製品テストの指紋にも含めない |
| 共通CI・判定処理・SDK／ビルド設定 | 全対象。WinUI専用ワークフローの変更はWinUIのみ |

GHCRの例外は`.github/scripts/registry_image.py`・`.github/scripts/test_registry_image.py`の完全一致だけに限定する。他の新しいスクリプト、選択・成功記録の共通処理やそのテストは従来どおり全対象へ影響する。Python検証は毎回実行するため、この2ファイルを製品の指紋から除いても検証を省略しない。`main`ではGHCRだけのpushでも全入力の成功記録を照合し、未検証の製品変更や記録欠落があれば必要な検証を実行する。

再利用には、各検証に影響するファイルのパス・Gitオブジェクト・実行属性から求めた指紋を使う。製品だけでなくテスト、参照先、CI定義、共通ビルド設定を含め、チェックアウトしたPRのマージ後ツリーで照合する。入力が変われば別の記録となる。既存の未分類ファイルは指紋から黙って落とさず、保守的に全検証へ含める。

[成功記録用アクション](../.github/actions/ci-proof/action.yml)は、各検証が成功した後にだけ、指紋と元のCIへのリンクをActions cacheへ保存する。中断・失敗を成功として保存しない。復元は完全一致だけとし、記録なし・不一致・破損・キャッシュ障害は再実行する。Windowsで保存した記録もLinuxの判定ジョブで照合する。キャッシュは最適化であり、GitHub側で消去されたら検証し直す。再利用の有無と元の成功CIは実行概要へ表示し、再実行していないものを今回の検証件数へ加算しない。

`main`では現在の全対象の成功記録を確認し、以前のpushが未検証でも次のpushで取り落とさない。PR専用キャッシュを`main`の成功記録として流用せず、GitHubのキャッシュ公開範囲に従う。main取り込み後の確認はPRとの二重起動とは区別する。

NuGetパッケージは[共通アクション](../.github/actions/nuget-cache/action.yml)でキャッシュする。OS・アーキテクチャ・ジョブ・実SDK版・プロジェクト/依存設定でキーを分け、並列ジョブが部分的なパッケージ群を同じキーへ保存しないようにする。旧版の`packages.config`用フォルダーも含める。依存設定が変わった場合は既存パッケージを種として復元できるが、NuGetの依存解決とテスト/ビルドは省略しない。成功結果の再利用とは別の仕組みで、キャッシュ障害時も通常の復元へ戻る。

撮影は必要時の手動実行だけで行い、撮影結果を通常検証の成功記録として登録しない。全検証をやり直したい場合はActionsの「Tests」を`force=true`で手動実行する。成功済みの入力でも再実行できる。

## 新版Windowsの手動確認（未実施）

製品起動から接続・ログイン復元・家計簿の行き先へ進む処理を画面へ接続した。人物・科目・支払方法の追加・編集・削除確認・日付入力と共通Enter操作は接続済み。共通順の設定と同一アカウントでの認証後復元も接続済み。時刻入力はレシート・振替の入力画面へ接続済み。実機では[認証API](../docs/specs/api/README.md#auth-api)・[文書の入口](../docs/INDEX.md#新版の仕様)・[入力コントロール設計](../docs/specs/winui/common/input.md)の契約に沿って確認する。ARM64、100／125／150／200%の物理端末、モニター間移動・ハイコントラスト・日本語IME・実キー入力、実ブラウザーのパスキー、本番配備・実DB移行は未検証。

## 旧Windowsで画面を手動確認する手順（利用者環境では未実施）

手順は[旧Windows版の手動確認チェックリスト](legacy-manual-checks.md)を参照する。**利用者環境での実施は未確認**。必ずDBのバックアップ・テスト用コピーを使い、旧アプリと新アプリで同じDBを同時利用しない。
