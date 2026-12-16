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

## 別アプリで行うこと

- **起動前**: ホストで `AuthDbContext` の派生型とSQLite接続を登録し、`AddAuthenticationStores()` を呼びます。招待運用なら、DBの初期化後に管理用コマンドから `AdminProvisioningService.InitializeAdminAsync()` を呼んで初回の招待を発行します。
- **起動時**: [Program.cs](Program.cs) のとおり、固定HTTPSオリジン、RP ID、データ保護キーの保存先、アプリの識別情報を指定し、`AddAuthenticationWeb(..., enableDesktopOAuth: false)` と `MapAuthenticationWeb("/sample")` を呼びます。`/sample` はこのホストのAPI経路を共通のHTTP境界に含めるための指定です。標準ログイン画面を使う場合だけ `MapDefaultPasskeyLoginPage()` を追加します。
- **リクエスト時**: ホストはエンドポイントに `RequireAuthorization()` を指定します。Cookieの検証はライブラリが行うので、APIでは `http.GetCurrentSession()` で検証済みの利用者を取得します。

この例はlocalhost専用です。`.local/` のSQLite DBとデータ保護キーはサンプル専用で、Gitには含めません。`initialize` を再実行しても既存管理者を変更したり、リンクを再発行したりしません。最初からやり直す場合はサーバーを止め、**サンプルのデータを破棄してよいときだけ** `.local/` を削除してから再実行してください。`EnsureCreatedAsync()` は新規サンプルDBの作成用で、既存DBへのスキーマ更新や本番DBの検証は行いません。
