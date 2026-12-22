# ブラウザー専用の認証サンプル

`Monetail.Authentication` を別のASP.NET Coreアプリに組み込む最小例です。パスキーとCookieを使い、デスクトップOAuthの設定・証明書や、Monetail API・家計簿DBは使いません。

## ローカルで試す

.NET 11 SDKとパスキー対応ブラウザーを用意し、リポジトリのルートから実行します。

```sh
cd samples/Authentication.Browser
dotnet dev-certs https --trust
dotnet run -- initialize
dotnet run
```

1. `initialize` が作る登録リンクを控え、サーバー起動後に同じPCのブラウザーで開きます。リンクは30分間のみ有効で、管理者登録に使えるため共有しないでください。
2. 表示名を入力してパスキーを登録します。「ログイン」を押してパスキーで本人確認します。ログイン画面は [https://localhost:7443/auth/login](https://localhost:7443/auth/login) です。
3. **同じブラウザー**で [https://localhost:7443/sample/whoami](https://localhost:7443/sample/whoami) を開くと、認証IDと表示名がJSONで返ります。ログイン前やログアウト後は `401 Unauthorized` になります。

ブラウザーが開発用証明書を信頼していることを確認してください。URLには `localhost` を使い、`127.0.0.1` に置き換えないでください。固定オリジンとパスキーのRP IDが一致する必要があります。

## ブラウザーテストを実行する

Linuxで .NET 11 SDK、Bash、curl、Node.js 22以降、WebAuthnのJSON変換に対応したChromium系ブラウザーを用意します。サンプルが停止していること（ポート7443が空いていること）を確認し、リポジトリのルートから実行します。

```sh
dotnet build -c Release samples/Authentication.Browser
bash tests/Monetail.Api.Tests/browser-authentication-sample-smoke.sh --browser
```

既定では `chromium` を起動します。インストール済みのMicrosoft Edgeで実行するには `CHROMIUM=microsoft-edge bash tests/Monetail.Api.Tests/browser-authentication-sample-smoke.sh --browser` を使います。ほかのChromium系ブラウザーは同じ環境変数に実行ファイルを指定します。

実ブラウザーと[DevToolsの仮想認証器](https://developer.chrome.com/docs/devtools/webauthn/)で、新規招待からのパスキー登録、ログイン、本人再確認、2本目のパスキー追加、ログアウトを通します。本人確認日時が新しくなってもセッションの期限は延びず、同じアカウントの画面にパスキーが2本表示されることを確認します。1本目の仮想認証器を外したまま、ログアウト後に2本目だけで同じアカウントへ再ログインします。続けて、管理画面で新規招待のメモを入力中にログアウトし、同じ画面で同じ管理者として再ログインするとメモが復元され、招待は自動送信されないことを確認します。保護API `/sample/whoami` は順に401・200・401・200・401・200・401になることを検証します。DB・証明書・ブラウザープロファイルは一時ディレクトリに作成し、普段のブラウザーやサンプルの `.local/` は使いません。認証ライブラリ・サンプル・テストなどの変更時には、独立した非必須の [Authentication Browser CI](../../.github/workflows/authentication-browser.yml) では、Ubuntu 24.04のGoogle ChromeとWindows Server 2025のMicrosoft Edgeで同じフローを実行します。幅320 CSS pxでの一覧・ダイアログと標準キー操作を確認し、履歴復帰がキャッシュ復元か新規文書かをログで区別します。仮想認証器とDevToolsで送るキーイベントを使い、物理認証器・端末・OSのキー入力・拡大表示は検証しません。

## 別アプリで行うこと

この組み込み方では、ライブラリが[ホスト全体の認証・セキュリティ設定](../../docs/architecture/api.md#認証ライブラリとdb)を担当します。既定の認証方式や公開ルートの扱い、CSRF、Data Protection、転送ヘッダーの設定に関わるため、既存の認証を持つホストへそのまま追加する使い方は対象外です。公開する経路は明示して `AllowAnonymous()` を指定します。

- **起動前**: ホストで `AuthDbContext` の派生型とSQLite接続を登録し、`AddAuthenticationStores()` を呼びます。招待運用なら、DBの初期化後に管理用コマンドから `AdminProvisioningService.InitializeAdminAsync()` を呼んで初回の招待を発行します。
- **起動時**: [Program.cs](Program.cs) のとおり、固定HTTPSオリジン、RP ID、データ保護キーの保存先、アプリの識別情報を指定し、`AddAuthenticationWeb(..., enableDesktopOAuth: false)` と `MapAuthenticationWeb(additionalProtectedPaths: ["/sample"])` を呼びます。`/sample` はこのホストのAPI経路を共通のHTTP境界に含めるための指定です。標準ログイン画面を使う場合だけ `MapDefaultPasskeyLoginPage()` を追加します。
- **アプリ識別**: `AuthApplication.Identifier` はCookie名に使える値、`DataProtectionName` はそのアプリ専用の名前、`SessionClaim` は他の認証Claimと重ならない名前を指定します。空欄や形式に合わない値はWeb起動時に分かります。画面表示名の変更だけなら、これらの識別値や既存の鍵・DBを変える必要はありません。
- **リクエスト時**: ホストはエンドポイントに `RequireAuthorization()` を指定します。Cookieの検証はライブラリが行うので、APIでは `http.GetCurrentSession()` で検証済みの利用者を取得します。

### 登録画面を差し替える場合

標準の登録画面を使わない場合は、もとの `MapAuthenticationWeb(additionalProtectedPaths: ["/sample"])` を次の呼び出しに置き換えます。

```csharp
app.MapAuthenticationWeb(mapDefaultEnrollmentPages: false, additionalProtectedPaths: ["/sample"]);
app.MapGet("/auth/enroll", RenderEnrollmentPage).AllowAnonymous();
```

`RenderEnrollmentPage` はホスト側で用意します。既存の招待リンクは引き続き `/auth/enroll#token=…` を指すので、独自画面でもトークンをフラグメントから読み取り、後続の処理に先立ってURLから除去してください。緊急復旧を利用する場合は、表示名を求めない `/auth/recover` もホスト側で登録します。公開自己登録を有効にして独自画面を使う場合は `/auth/register` もホスト側で登録します。標準の `/auth/enroll.js` は配信されませんが、共通の `/auth/passkey-client.js` と[登録API](../../docs/specs/api/auth/registration.md)は引き続き利用できます。標準のログイン画面や管理画面の登録には影響しません。

### 標準の管理画面を省く場合

管理をCLIや別の管理ツールで行うホストは、標準の管理画面を省けます。

```csharp
app.MapAuthenticationWeb(mapDefaultEnrollmentPages: true, mapDefaultAccountManagementPage: false,
    additionalProtectedPaths: ["/sample"]);
```

省略されるのは管理画面のHTML・専用JSと標準ログイン画面内の管理リンクだけです。管理APIとその管理者権限、CLIは変更されません。登録画面も差し替える場合は `mapDefaultEnrollmentPages: false` を指定します。

この例はlocalhost専用です。`.local/` のSQLite DBとデータ保護キーはサンプル専用で、Gitには含めません。`initialize` を再実行しても既存管理者を変更したり、リンクを再発行したりしません。最初からやり直す場合はサーバーを止め、**サンプルのデータを破棄してよいときだけ** `.local/` を削除してから再実行してください。`EnsureCreatedAsync()` は新規サンプルDBの作成用で、既存DBへのスキーマ更新や本番DBの検証は行いません。
