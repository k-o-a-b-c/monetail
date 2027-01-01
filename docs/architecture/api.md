# APIの構成・責務と依存

[← 全体構成の入口](../INDEX.md#新版のアーキテクチャ)

同じリポジトリの`src/Monetail.Api/`にC#／ASP.NET Core／.NET 11 STSの独立プロジェクトを置く。Windows版のプロジェクト・モデルは参照しない。既存Windows版DBの一度きりのSQL引継ぎは[旧DBの引継ぎ](../migration/legacy-database.md)、Windows版を先にAPIへ接続する方針は[ロードマップ](../INDEX.md#ロードマップ)を参照する。リポジトリ直下の`global.json`はテストランナーを選択し、SDKの版は固定しない。新版のAPI・Windows Client・WinUIのCIは.NET 11 SDKを使う。旧版の検証環境は[テストの実行手順](../../tests/README.md#実行方法リポジトリ直下)を参照する。認証の現行契約は[認証API](../specs/api/README.md#auth-api)、起動・DB準備は[API起動・運用](../deployment/api-operations.md)を正本とする。

## 業務型・共通計算の参照関係

```mermaid
flowchart LR
  UI[Monetail.WinUI] --> Client[Monetail.Windows.Client]
  Client --> Calc[Monetail.Domain / net11.0]
  API[Monetail.Api] --> Calc
```

`Monetail.Domain`はAPIとClientで共有する業務ルールのプロジェクト。レシート・振替・マスタ・権限・テキストの確定済みの純粋処理を保持する。BCL以外のパッケージやAPI/Client/DB/認証/HTTP/WinUIへの依存を持たない。APIとClientは同じプロジェクトを参照し、計算式を複製しない。計算契約は[レシート業務仕様](../specs/business/features/receipts.md#5-計算集計)を参照。

[残高](../specs/business/features/balances.md)は、入力だけから保存意図を決める `BalanceRegistration.Decide` と、保存行の期間・評価額属性の検証を分ける。無変更更新でも保存時は最新マスタを照合する。期間は既存の `PaymentMethodAvailability.IsActiveOn`、評価額は `BalanceRegistration.CanRecordValuation` で独立に判定する。削除・無操作にこの2判定は適用しない。残高推算ではSQLiteの読取が基準残高・対象期間・取引順を確定し、支払方法ごとの `BalanceEstimateCalculator.Apply` が順に加減算して途中の範囲超過を検出する。

[集計・分析](../specs/business/features/analytics.md)では、`DetailPersonFilter` が科目別集計の人物条件と1人分の適用可否を判定し、`BalanceReportValue` が1つの支払方法の月末値・前年12月基準と、表全体の共通比較月末を選ぶ。個別の前年比と、月別・前年比それぞれの対象行の完全な合計を算出する。対象支払方法・期間・列で事前に絞った登録候補と必要な推算結果を使え、共通月の選定に必要なのは対象年で月末値のある月末日（最大12種類）だけ。`PersonShareAmount` は選択した人物の按分額を実税率別にまとめ、個別グループ表示には親の端数方式を、期間集計には未丸めの税込相当額を使う。`CategoryReportAmount` は人物条件に一致した明細の値引後金額と実税率から通常の科目別金額を計算する。全科目の計では通常はそのレシート別科目額を、1人分は未丸め参考額を合算する。`CashFlowReport` は1レシート分の科目区分・実税率・値引後金額から収支を求め、その結果を `CashFlowPeriod` で月別・年別に逐次合算し、収入・支出・差引を個別に範囲判定する。

[年次収支](../specs/api/features/cash-flow.md)と[科目別集計](../specs/api/features/category-report.md)は、家計簿の所属確認と同じ読取スナップショットで年・支払者に一致する明細を読み、`ReceiptCalculator.NetAmount` と各Domain計算を使う。科目別では対象年の有効科目をマスタ順に取得し、対象人物との左外部結合の結果を明細ごとにまとめる。全対象人数を確定してからグループ額を算出し、`CategoryReportYear` で科目行と全科目の計へそれぞれ直接加算する。

[年次残高集計](../specs/api/features/balance-report.md)は、所属確認と同じスナップショットで有効期間の重なる所有人物・支払方法と対象期間の登録履歴を読み、推算に必要な取引を時系列で処理する。集計の専用保存表やClient側の再計算は設けない。

[支払メモ](../specs/business/features/payment-memos.md)は、`SavedText` で正規化・検証した任意メモと確認日を `PaymentMemoRegistration.Decide` に渡し、実際の保存値と比較して保存・削除・無変更を決める。登録残高・一括推算・支払メモのDB／業務APIは接続済み。Windowsの残高入力は登録残高・一括推算へ接続済み。支払メモのWindows接続も[実装済み](../specs/api/implementation/balances.md)。マスタの同名判定はEFの存在照会とDBの一意制約を使い、Domainへ照合用の全行を読み込まない。

家計簿ロール、収支区分、税込／税抜、税端数、周期単位、費用区分、発生区分のCLR列挙型はDomainが所有する。APIのHTTP入出力とEFの列対応はAPIに置く。Windows Clientは応答・送信境界で現行の値を変換し、画面入力と表示はPresentation・WinUIが扱う。レシートの再送照合は業務値の変換前に、既存の正規化済みHTTP表現で行う。税区分コードは既存の文字列を使う。

支払方法の所有人物に基づく書込可否と人物名変更の可否は、取得済みのロール・本人対応を渡して `LedgerWriteRules` で判定する。[支払方法](../specs/business/features/payment-methods.md#3-権限)・[人物](../specs/business/features/persons.md#3-権限)のルールをWindowsの操作可否とも共有する。参加・所有者・現在の権限の照合、再送の許可とトランザクションはAPI、一覧・画面の操作状態はWindowsが扱う。

APIはJSONの数値文字列をデコードし、値引率は必須のDecimal、税率は非課税のnullまたはDecimalとしてDomainへ渡す。`ReceiptValidation.Parse` が入力項目を検証して作る `ParsedReceipt` は外から読み取り専用とし、認可・更新版・DB照合が済んだことは表さない。APIは書込トランザクション内で科目区分・税率履歴を取得する。更新時はその取得前に版を照合する。`ReceiptMasterData.Validate` はその情報と解析済みレシートを照合する。検証と金額計算には同じ解析済み明細を使い、確定直前にマスタを再取得しない。APIがDB上の実在・所属・期間・認可・版・エラー応答を扱い、Windowsの編集中の金額はマスタ照合を追加せず共通の `ReceiptCalculator` で計算する。

## パスキー表示名の保守

Identityの登録検証成功時に公開される `UserPasskeyInfo.Aaguid`（ネットワーク順の16バイト）から初期名を決める。
attestationのCBORは命名処理で再解析しない。
表示用の[対応表](../../src/Monetail.Authentication/PasskeyNames.cs)と[同梱NOTICE・ライセンス](../../src/Monetail.Authentication/PasskeyNames.NOTICE)を同時に保守する。対応表はMITの `passwordless-id/webauthn` の固定コミットから抽出している。更新時は出典・ライセンス、既知・未知・バイト順のテストを確認する。実行時に外部照会は行わない。初期名の外部契約は[パスキーAPI](../specs/api/auth/passkeys.md#初期名と改名)を参照する。

## HTTP圧縮の実現方針

外部契約は[HTTP本文の圧縮](../specs/api/common/http.md#http本文の圧縮)を正本とする。DEC-394のHTTP圧縮は共通HTTP境界で扱う。.NET 11のASP.NET Core標準の[要求圧縮解除](https://learn.microsoft.com/ja-jp/aspnet/core/fundamentals/middleware/request-decompression?view=aspnetcore-11.0)・[応答圧縮](https://learn.microsoft.com/ja-jp/aspnet/core/performance/response-compression?view=aspnetcore-11.0)を使用し、zstdのみを有効にする。圧縮形式の制限・適用範囲・展開上限・必要なエラー変換を通信境界で扱う。Clientは.NET標準のZstandard圧縮・HTTP展開機能を利用し、圧縮レベルはAPI・Clientともに`CompressionLevel.Fastest`とする。追加の外部ライブラリ・機能別圧縮処理・独自圧縮プロトコルは設けない。HTTPS圧縮の安全性は対象を限定して確保する。圧縮は有効なBearerで秘密の招待情報を含まない業務APIに限定する。要求の受信・展開はそれぞれサイズを制限し、応答はストリーム出力する。応答圧縮の形式選択は標準ミドルウェアに委ね、Accept-Encodingに起因する独自の応答可否チェックを業務トランザクションに組み込まない（確定方針・未対応差分は[HTTP実装台帳](../specs/api/implementation/http.md)）。業務サービスはヘッダーを参照しない。Windows Clientは家計簿一覧GET・作成POSTで応答圧縮に対応済み。他の対象APIと要求圧縮は[HTTP実装台帳](../specs/api/implementation/http.md#clientの通信制限dec-398)を参照。

## APIの責務と依存

**工程1-Aで認証・全体アカウント管理の独立化を実装した。業務API内の機能別再編は後続工程。** 具体的な実装規約・レビューは[内部設計Skill](../../.agents/skills/monetail-api-architecture/SKILL.md)、外部契約は[API仕様](../specs/api/README.md)、検証は[テスト台帳](../../tests/README.md#apiの構造変更と検証)を参照する。内部構造の再編を理由に確定済みのHTTP・JSON・認証・DB・業務契約を変更しない。

<a id="後続の責務分離案未了承未実装"></a>

### プロジェクトと機能の目標構成

```mermaid
flowchart LR
  Api[Monetail.Api] --> Auth[Monetail.Authentication / net11.0]
  Api --> Calc[Monetail.Domain]
  Client[Monetail.Windows.Client] --> Calc
  Other[他アプリ API] --> Auth
  Auth --> Standard[ASP.NET Core Identity / OpenIddict / EF Core]
```

業務APIは単一プロジェクトの機能別構成とする。認証・全体アカウント管理は再利用のための独立クラスライブラリとする。別認証サーバー、SSO、業務機能ごとのプロジェクトやDB分離は採用しない。共通認証はリポジトリ内の Monetail.Authentication プロジェクトとして配布成果物に含める。NuGet化・別リポジトリ化は必要時に検討する。

| 配置（目標） | 責務 |
| --- | --- |
| Monetail.Authentication | パスキー、ログイン・登録・管理画面、OAuth/PKCE、Cookie/Bearer、セッション、全体アカウント管理・復旧・認証用保存モデル・認証固有のセキュリティ |
| `Monetail.Api/Features/Monetail` | 家計簿・参加者・招待・人物・科目・支払方法・税率・レシート・振替・残高・推算残高・支払メモ・集計等を機能別に配置する |
| `Features/Monetail/Operations` 等の業務共通処理 | 家計簿単位の認可・トランザクション調停・業務再送など必要な共通処理。認証ライブラリには置かない |
| `Monetail.Api/Http` | 業務APIの共通HTTP境界、エラー変換・本文処理等 |
| `Monetail.Api/Persistence` | 業務DbContext、全体のモデル構成・明示的DB初期化・構造検証 |
| `Monetail.Api/Pages` | 家計簿招待等の業務固有Web画面 |
| `Monetail.Api/Program.cs` | アプリ固有設定、登録・起動・管理コマンドの組み立て |

機能内のEndpoint・Service/Handler・DTO・Entityの分割は複雑さに応じて行う。機能間の依存ルールは内部設計Skillを参照する。上表は目標の責務を示すもので、未実装機能のクラス名・ファイル数を確定するものではない。

### 認証ライブラリとDB

- 共通認証はMonetailのプロジェクト、業務モデル、家計簿用の認可・エラー・HTTP処理を参照しない。参加・招待・家計簿内の役割・人物対応・最終家計簿選択は業務側に残す。業務側は検証済みアカウント情報を利用する。
- 認証API・Web画面・全体アカウント管理・認証固有ルールはライブラリが提供し、アプリ名・画面名称、Cookie名、RP ID・Origin、Data Protectionのアプリ識別子、DB接続・業務モデル等、アプリによって異なる必要がある値はホスト側から指定する。将来用途のためだけの設定項目は増やさない。認証鍵・アカウント・セッション・DBはアプリごとに独立させる。
- 認証ライブラリに認証用DbContext基底 `AuthDbContext` を置き、各アプリの業務DbContextが継承する。Monetailは単一SQLite DBと単一Scoped DbContext実体を共有し、認証・業務の外部キー制約と、各操作に必要なDB整合性・原子性を維持する。DbContextの共有を理由に業務処理中の認証再検証を追加しない。認可の確認時点は[共通HTTP境界・認可](../specs/api/common/http.md#共通http境界認可)、認証固有の確定前照合は[認証共通契約](../specs/api/auth/security.md#検証順序とエラー応答)に従う。
- 認証側のEFモデル設定とホスト側の業務モデル設定を合成し、ホストの実体をIdentity・OpenIddict・認証サービス・業務サービスが使用する。初期化と構造検証はアプリ全体のモデルに対して行う。DB初期化・Migrationの準備と運用境界は[起動・DB準備](../deployment/api-operations.md#db初期化登録復旧コマンド)に従う。
- ホストは `AddDbContext<AuthDbContext, ApiDbContext>` で単一Scoped実体を登録する。IdentityとOpenIddictは基底型で同じ実体を解決する。`ApiDbContext` が同じEFモデルに業務テーブルと公開OAuthクライアントの初期データを加える。`DatabaseInitializer` が待受け前に読取専用接続で構造と初期マスタを確認し、管理CLIは対象DBを操作前に検証する。稼働中のDB障害への応答は各操作で扱う。
- `AuthApplication` はアプリ名、Cookie・認証スキームの識別子、Data Protection識別子、セッションクレーム、OAuthスコープとホスト固有の固定戻り先を受け取る。認証画面・JSは認証アセンブリの埋め込みリソースから配信し、家計簿招待のHTML・JSはAPI側から配信する。ホスト側で業務の保護経路を加え、業務HTTP境界が既存の応答整形を担当する。家計簿招待画面は認証JSのCSRF付き送信を使い、返された業務応答は招待画面で解釈する。

### 認証機能内の責務

- Webホストは `AddAuthenticationWeb(configuration, application)` に構成とアプリ識別情報を渡す。デスクトップOAuthは既定で有効とし、ブラウザー専用ホストは `enableDesktopOAuth: false` を指定し、OAuthの証明書・スコープ・認可・トークン・メタデータ経路を使用しない。Authorization付きの要求をCookie認証に切り替えない。登録方式・パスキー・デスクトップOAuthの設定の読み込みは認証ライブラリにまとめる。登録方式とデスクトップOAuthの設定型は内部に置き、ホストは個別の設定オブジェクトを組み立てない。管理CLIの認証ストア登録と、招待リンク生成用の固定Origin読み込みはWeb認証の組み立てから独立させる。
- この構成は認証ライブラリがホストの既定認証方式・既定の認可方針・Data Protection・CSRF・リバースプロキシなどの共通設定を担当する前提で、既存認証との共存を提供しない。`AuthApplication` のCookie名用識別子、Data Protectionのアプリ名、セッション用Claim名はWeb認証の登録時に検証する。デスクトップOAuthを有効にする場合、トークン発行でOpenIddictが扱う標準Claim名と予約接頭辞 `oi_` はセッション用に使えない。ブラウザー専用構成にはこのOAuth固有の制限を適用しない。アプリ間で認証情報を共有せず、既存アプリの識別値を表示名変更に合わせて変更しない。
- パスキー設定からホストに公開するのは固定HTTPSオリジンだけとする。WebホストはDIから取得した `PasskeySettings.Origin` をリンク生成に使い、管理CLIは `PasskeySettings.ReadOrigin()` でオリジンだけを検証できる。RP ID、鍵の保存先、信頼するプロキシの詳細は認証ライブラリの内部に置く。
- ブラウザー用の標準WebAuthn変換と本人情報の応答検証は、認証ライブラリが配信する `PasskeyClient.js` に置く。認証画面とホスト側の家計簿招待画面で共用する。画面は本人確認完了後に元の操作へ戻り、書込は利用者の明示操作から開始する。対応状況は[Web画面台帳](../specs/web/screen-inventory.md)を参照する。
- 業務APIは認証済みセッションを `http.GetCurrentSession()` で取得し、認証前・未認証も扱う回数制限などでは `http.TryGetCurrentSession(out …)` を使う。どちらも認証処理がその要求で検証した結果を読み、トークンやDBを再検証しない。`CurrentSession` が公開する認証情報は読み取り専用の `AuthUserId` と `DisplayName` のみで、保存用の `AuthSession` と `AuthDbContext.Sessions` は認証ライブラリの内部に置く。エンドポイントの認証要求と、家計簿への参加・権限判定は従来どおり各ルートと業務側で行う。
- ホストは保護ルートに `RequireCookieCsrfProtection()` を指定し、認証・認可と業務応答の整形はホスト側に残す。業務HTTP境界が本文の拒否・展開より先に検証する場合は `CheckCookieCsrfBeforeBodyAsync()` を使う。両方で同じ検証結果を再利用し、フィルターの型は認証ライブラリの内部に置く。
- 認証・管理・OAuth経路の本文上限は認証ライブラリが持つ。Monetailの業務HTTP境界は自身の上限を `MapAuthenticationWeb()` に渡し、非圧縮の書込要求には従来と同じ箇所で適用する。業務の圧縮要求では受信・展開後とも同じ業務上限を適用する。数値と拒否順は[共通HTTP契約](../specs/api/common/http.md)のままとする。
- 直近のパスキー本人確認が必要なルートは `RequireAuthorization(PasskeyWeb.RecentPasskeyPolicyName)` を指定する。認証ライブラリはポリシー名だけを公開し、判定と判定用の型は内部で管理する。
- 認証APIと標準ログイン画面は別々に登録する。Monetailは共通認証の `MapAuthenticationWeb` に加え、`MapDefaultPasskeyLoginPage` で `GET /auth/login` と `GET /auth/login.js` を登録する。独自画面を使うホストは後者を省き、既存画面からのリンクとOAuthの戻り先を受けられるよう、同じ `GET /auth/login` に画面を登録し、既存の `returnUrl` の検証を維持する。標準の招待・自己登録画面は既定で登録する。ホストは `MapAuthenticationWeb(mapDefaultEnrollmentPages: false, ...)` で画面だけを省略し、必要な固定URLに自分の画面を登録できる。`mapDefaultAccountManagementPage: false` を指定すると標準の管理画面と画面専用JSを省き、標準ログイン画面にも管理リンクを出さない。登録API、登録モード、管理API・CLIとその権限、管理・招待画面も使う `/auth/passkey-client.js` は画面の有無に依存しない。
- `SessionValidator` は有効なアカウント・表示名・セッションを照合し、操作に応じて直近本人確認と全体管理者権限を確認する。認証・全体アカウント管理の操作で確定前照合が必要な場合は、現在のDB値を追跡なしで取得する。`SessionService` はセッション識別子の生成・ハッシュ化とセッションの作成・失効を担当し、固定期限の計算は `SessionLifetime` が担う。
- `EnrollmentInvitationService` はCLIとWebに共通する登録招待の対象・用途・期限・失効・発行を担当する内部サービス。ホストは `AddAuthenticationStores()` で登録された `AdminProvisioningService` と `AuthenticationRevocationService` をDIから取得する。保存用の `EnrollmentCode` と `AuthDbContext.EnrollmentCodes` は認証ライブラリの内部に置き、初期管理者作成などを行うホストには発行結果の `IssuedEnrollmentInvitation` を返す。操作単位の認可、再送、トランザクション、確定は機能Serviceに置く。
- 認証Endpointは入力、認証ポリシー、検証済み本人の受け渡し、チャレンジ／セッションCookie、応答を担当する。パスキーの署名・証明検証はIdentityへ委譲し、そこで必要なHTTPコンテキストを渡す。保存先障害の分類を共用し、OAuth・認証API・業務APIは各HTTP境界で既存形式へ変換する。

### 認証APIの適合順序

認証APIの確定契約への適合は、次の作業単位で進める（DEC-515）。外部契約は[認証API](../specs/api/README.md#auth-api)、進捗・実装差分は[実装台帳](../specs/api/implementation/auth.md)を参照する。

| 工程 | 責務と依存関係 |
| --- | --- |
| 2-A | 認証方式別のHTTP境界、標準CSRF保護、セキュリティヘッダー、認証共通IP枠、Webの403復帰 |
| 2-B | 2-Aの境界の内側で、本文・応答の契約とWebAuthnチャレンジの消費を整える |
| 2-C | 登録・パスキーの確定条件、自己登録制限と専用表の整理、認証IDの統一、旧認証データ向け互換処理の整理 |
| 2-D | 共通の入力検証と認証IDの統一を用い、認証専用の作成再送を全体アカウント管理に適用 |
| 2-E | Windows Clientで同一認証情報の更新のプロセス内・プロセス間排他と、更新応答の検証を整える |
| 2-F | 2-Eの完了後、OpenIddict標準設定でOAuth更新トークンの再利用猶予を廃止し、関連する失効を検証 |

ホストは転送ヘッダーを適用後、ルーティング前に `AuthHttpBoundary` で固定HTTPS・Host、保護対象のヘッダー、書込要求のクロスオリジン判定と非圧縮本文の上限を扱う。`PasskeyWeb` は各処理を従来の順で組み立てる。認証ライブラリはCookie専用の認可ポリシーとブラウザー専用のルートメタデータを持ち、両対応ではAuthorizationヘッダーの有無で方式を選ぶ。クロスオリジン判定は標準の `ICsrfProtection`、CSRFトークンは `IAntiforgery` が検証する。OAuthの処理は固有のプロトコル境界に委ねる。 認証共通IP枠の対象はルートのメタデータで示し、OAuthの早期応答も数えるため認証前に適用する。アカウント単位の業務枠は認証後に標準ミドルウェアで適用する。認証と家計簿招待は認証ライブラリの `InvitationToken` で秘密値の生成・ハッシュ計算のみを共用し、用途別の状態や保存先を共有しない。

### 現行実装との差分

業務側の `Features/Monetail/Ledgers` の `LedgerManagementService` は複数機能の業務処理と共通処理を持つ。レシート・振替等はEndpointやモデルの一部が別フォルダにある。振替詳細GETでは、読取と応答データへの変換を `Transfers` に置き、既存の参加・権限確認と未検出時のエラーは `LedgerManagementService` に残す。振替の版競合は詳細データへ変換せず通知する。機能単位のService/Handlerと共通処理への再編は後続工程で扱う。外部契約の未対応差分は[API実装台帳](../specs/api/README.md)、物理DBの差分は[DB実装台帳](../specs/db/README.md)で管理する。

## 一覧カーソルの保護

外部契約は[共通ページング](../specs/api/common/pagination.md)を正本とする。現行レシート・振替と同じASP.NET Core Data ProtectionのProtect／Unprotectを利用し、継続位置・家計簿・検索条件を保護する。機能ごとにpurposeを分離する。レシート・振替は検索条件のフィンガープリントを照合し、自由入力の検索語がない残高一覧は家計簿・所有人物・支払方法のUUIDをpurposeに含める。独自暗号化・カーソル単位のDB保存は不要。独自有効期限は設けず、既存の永続Data Protectionキーを利用する。鍵が失われた場合など復号・検証できないカーソルは個別契約に従い拒否する。キーの配備は[配備](../deployment/README.md)に従う。
