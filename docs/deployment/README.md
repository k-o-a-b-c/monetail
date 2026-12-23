# APIの配備・運用（共通要件）

monetail APIは特定のVPN、DNSサービス、サーバー製品、コンテナ構成に依存しない。接続手段は運用環境で選択する。APIの起動設定と管理コマンドの正本は[APIの起動・設定・運用](https://github.com/k-o-a-b-c/monetail/blob/main/docs/deployment/api-operations.md)、認証仕様は[認証・パスキー](https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/README.md#auth-api)および[Windows OAuth](https://github.com/k-o-a-b-c/monetail/blob/main/docs/architecture/windows-authentication.md)を参照する。

## 通信・認証

```text
Windows / ブラウザー / 将来のスマートフォン
           │ HTTPS（固定オリジン）
           ▼
    HTTPS終端（リバースプロキシ等）
           │ HTTP（アクセス制限された経路）
           ▼
       monetail API
           │
           ▼
       永続データベース
```

これは構成の一例であり、API自身にHTTPSを終端させる構成も妨げない。**クライアントとの認証通信はHTTPS**とし、公開するURLを`Passkeys:Origin`に固定、`Passkeys:RpId`にはそのDNSホスト名を指定する。WinUIの接続先も同じHTTPSオリジンにする。

- リバースプロキシを使う場合、`Passkeys:TrustedProxies`には**実際の直前のプロキシIPだけ**を指定する。未知の転送元からの`X-Forwarded-*`ヘッダーを信用しない。HTTPS終端で必要なホスト・プロトコル情報が正しくAPIへ渡ることを確認する。
- HTTPで待ち受けるAPIポートは、信頼するプロキシだけが到達できるようにする。同一ホストの場合は`127.0.0.1`へのバインドやループバック限定のポート公開を利用できる。他ホスト・別Dockerネットワークの場合は接続元と公開範囲を個別に設計する。`0.0.0.0`への無条件公開はしない。
- TLS証明書の発行・更新、DNS、VPNやファイアウォールは配備環境側で管理する。特定のVPN製品やクラウドサービスはアプリの必須条件ではない。
- HTTPS終端がAPIの外にある場合も、[Webセキュリティヘッダー](https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/auth/security.md#webセキュリティヘッダー)を公開先で維持し、プロキシで削除・矛盾する値の重複付与をしない。
- 認証・アカウント権限はネットワークアクセス制御とは別に必須。匿名登録の公開可否や運用条件は認証仕様に従う。

HTTP圧縮は[業務APIの共通HTTP契約](https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/http.md#http本文の圧縮)に従い、APIとClientが処理する。リバースプロキシを必須とせず、利用する場合も業務通信の圧縮・展開をプロキシ側で追加・重複実行しない。標準の圧縮関連ヘッダーと本文を透過させ、API側の圧縮除外・本文上限・認証等を維持する。

## 永続化・初期化・更新

- SQLiteのDB、Data Protectionキー、OAuthの署名・暗号化PFXと読込設定をコンテナ外に永続化し、秘密値をリポジトリや通常ログへ入れない。SQLiteファイルにはロック可能なローカルストレージを使う。
- `initialize-db`は**空の新規API用DBの初回作成時に明示実行**する。正しい現行DBの再実行は検証のみで、旧DBの追加移行は行わない。通常のAPI起動でDBを自動作成・変更しない。`initialize-admin`は初回管理者の作成時だけ実行する。
- SQLiteの配置・WAL・同期設定は[SQLite接続・耐障害性](https://github.com/k-o-a-b-c/monetail/blob/main/docs/deployment/api-operations.md#sqlite接続耐障害性)に従う。
- 更新前はAPIを停止してDB・キー・PFXを一貫してバックアップする。更新先イメージが既存DB形式に対応することを確認する。旧API用DBの自動変換はなく、新規導入は旧データを残した別保存先で行う。復元にはバックアップのDB形式に対応する固定イメージを使う。
- `GET /health`の`200 Healthy`はHTTP応答の確認にとどまる。HTTPSの認証メタデータ、パスキー登録・ログイン、WinUIのOAuth接続、データ保持は別途検証する。

## 配備前の認証点検記録

対象環境ごとに次表をコピーし、日付・構成の版・結果（合格／不合格／未確認）を記録する。CIの隔離環境の結果は転記しない。実際の資格情報・Cookie・招待URL・鍵・ログ本文は記録に含めない。

| 対象 | 合格条件 | 実環境での結果 |
| --- | --- | --- |
| HTTPSと経路 | 固定Originで証明書を検証でき、保護経路のヘッダーを公開先でも維持。許可したホスト・ネットワークの外からAPIの内部HTTPポートに直接到達できず、転送ヘッダーは信頼した直前のプロキシからだけ受け付ける（APIで直接HTTPS終端する構成なら不要なHTTP公開がない）。 | 未確認 |
| 永続領域・ログ | DB、Data Protectionキー、PFX・設定、バックアップの保管先で必要な主体だけが読み書きできる。試験用アカウントで通常操作を行い、APIと中継側のログに認証情報や秘密URLの値が残らない。 | 未確認 |
| 再起動・復元 | 通常再起動では同じ永続領域を使い、期限内の試験セッションを引き続き利用できる。これとは別に、バックアップからの[停止中の全失効・復元](docker-tailscale.md#過去のバックアップから復元)を確認する。隔離した復元先で旧セッションが利用できず、登録状態に合った手段でアクセスを回復できる。 | 未確認 |

## 配備例

- [Dockerサーバー + 別管理のTailscale Serve](docker-tailscale.md)：既存の同一サーバー上のHTTPS転送を使い、GHCRのAPIイメージを配備する**具体例**。Tailscaleはmonetailの必須要件ではなく、別のHTTPS終端を採用してもよい。

配備例の`127.0.0.1:8080`、Docker hostネットワーク、固定ディレクトリは**その環境に固有の値**。別のネットワーク構成へ流用するときは、転送元IP・待受アドレス・秘密ファイル権限を再評価する。
