# APIの起動・設定・運用

起動・配備設定・管理コマンドの正本。認証仕様は[認証API](../specs/api/README.md#auth-api)、家計簿の外部契約は[家計簿API](../specs/api/features/ledgers.md)、検証結果は[tests/README.md](../../tests/README.md)を参照する。

## 実装した範囲

同じリポジトリの`src/Monetail.Api/`に、C#／ASP.NET Core／.NET 11の独立したAPIを置く。DEC-394に基づく移行で、[公式サポート方針](https://dotnet.microsoft.com/en-us/platform/support/policy)のSTSを採用する。

旧Windows版はVB／WinForms／.NET Framework 4.8と直接SQLite接続を維持する。APIは既存Windowsプロジェクトを参照せず、起動やテストに実データを必要としない。新規API用SQLiteの初期設定を明示コマンドで行い、通常起動では既存DBの構造と初期データを検証するが、作成・移行は行わない。リポジトリ直下に`global.json`を置かず、既存の.NET 8テスト用CIからAPI用の.NET 11 SDKを分けている。

| 対象 | 内容 |
| --- | --- |
| API | `src/Monetail.Api/Monetail.Api.csproj`、`Program.cs` |
| 稼働確認 | ASP.NET Core標準のHealth Checksを`/health`に公開 |
| 応答 | HTTP 200、`text/plain`、本文`Healthy`、キャッシュ抑止の`no-store` |
| API統合テスト | `tests/Monetail.Api.Tests/`。本番モードで応答を確認 |
| コンテナ | ルートの`Dockerfile`でRelease発行し、ASP.NETランタイム上の非rootユーザーで8080番を待受け |
| 起動設定 | ルートの`compose.yaml`から`127.0.0.1:8080`へ公開 |
| CI | `api-tests`でAPI統合テスト、`api-foundation`でWebのJavaScriptテスト、Compose設定、Dockerビルド、起動・配布スモークを確認 |

`/health`はプロセスがHTTPに応答できることを確認する。DBのヘルスチェックは登録していないため、DB接続や業務機能が正常であることを示すものではない。

## ローカル起動

.NET 11 SDKを用意し、下記の[必須設定](#認証の必須設定)を外部設定で指定してから、リポジトリ直下で実行する。

```sh
dotnet run --project src/Monetail.Api --urls http://127.0.0.1:5080
```

別のターミナルで確認する。本文は`Healthy`になる。終了は起動したターミナルでCtrl+C。

```sh
curl http://127.0.0.1:5080/health
```

APIテストだけを実行する場合:

```sh
dotnet test tests/Monetail.Api.Tests --configuration Release
```

## Dockerで起動

配備環境に依存しない通信・認証・永続化・更新の条件は[共通配備要件](README.md)を参照する。具体的なGHCRイメージ配備は[Docker構成例](docker-tailscale.md)に分離した。以下のルートComposeは開発用build構成。

DockerとComposeを用意する。既定の`compose.yaml`には認証設定や永続化領域を含めないため、そのままでは起動しない。環境ごとのCompose overrideで下記の[必須設定](#認証の必須設定)を環境変数へ渡し、DBの親フォルダ・Data Protectionキー・OAuth証明書をマウントしてから実行する。証明書は読取専用にする。ビルドコンテキストはリポジトリ直下だが、`.dockerignore`でAPIソースを中心に送信対象を限定し、`.env`やSQLite等を除外する。

```sh
docker compose up --build -d
curl http://127.0.0.1:8080/health
docker compose down
```

既定の公開先は同じ端末からの確認または将来のリバースプロキシ向けであり、この設定では他端末からLAN経由で接続できない。登録時の固定HTTPS・既知プロキシ設定は[認証契約](../specs/api/README.md#auth-api)を参照する。現在のAPIとの差分は[認証の実装台帳](../specs/api/README.md#auth-implementation)を参照する。実環境のLAN公開・HTTPS終端は未実施。

CIでは変更対象に応じてAPIテスト・Compose設定・Dockerビルドと起動を選択する。APIテストだけの変更ではDockerをビルドせず、Markdownだけの変更ではこれらを省略する。選択規則は[自動テスト](../../tests/README.md)を参照する。

CIと同じコンテナ起動確認は次のとおり。スクリプトはループバックの空きポートを使い、終了時に確認用コンテナを削除する。

```sh
docker build --tag monetail-api:ci .
bash tests/Monetail.Api.Tests/docker-smoke.sh monetail-api:ci
```

## 認証の必須設定

通常のAPI起動ではCookie認証とWindows版向けOAuthを常に公開する。`ConnectionStrings:Monetail`・次の`Passkeys`設定・下記の`DesktopOAuth`証明書設定が必須で、不足・不正なら起動を拒否する。管理コマンドはWeb認証設定・OAuth証明書なしで実行できる。環境変数では区切りを`__`にする。実接続先・秘密・実データはコミットしない。

| 設定 | 条件 |
| --- | --- |
| `Passkeys:Origin` | 固定HTTPSオリジン。パス・クエリ・資格情報なし |
| `Passkeys:RpId` | Originと同じDNSホスト名 |
| `Passkeys:DataProtectionKeysPath` | 永続化するキー保存先の絶対パス |
| `Passkeys:TrustedProxies` | 信頼するプロキシIPの配列。未指定なら転送ヘッダーを信用しない |
| `Registration:Mode` | 任意。`InvitationOnly`（既定）または`Public`。空文字・未知の値は通常API起動を拒否。`Public`は匿名自己登録APIを有効にする |
| `ConnectionStrings:Monetail` | 永続SQLiteファイル。通常接続はReadWrite・Foreign Keys=True、新規作成はinitialize-dbだけ。接続プール・接続／コマンドのタイムアウトは採用プロバイダーの既定値を基本とする。ジャーナルと同期設定は下記の[SQLite接続・耐障害性](#sqlite接続耐障害性)に従う |
| `TZ` | Dockerの既定はEtc/UTC。Composeで変更し、.NETが解決した地域を起動ログで確認 |

Docker Composeの`Registration__Mode: "InvitationOnly"`は維持する。`Public`へ変更してAPIコンテナを再作成すると、匿名自己登録APIが直ちに有効になる。停止時は`InvitationOnly`へ戻して再作成し、未完了チャレンジを破棄する。設定を変更できる権限は運営者に限定する。登録画面は実装済み。CAPTCHA・退会・全パスキー喪失時の自己復旧は未実装であり、不特定多数への本番一般公開を開始しない。登録モードの契約は[登録API](../specs/api/auth/registration.md#登録モード)を参照する。

チャレンジとIP単位の回数枠をプロセス内で管理する構成は単一APIプロセスを前提とする。複数プロセス・複数ホストでの共有制御は別途設計する。CLIは登録モードの検証を要求しない。

固定HTTPS・証明書・HTTPS終端とサーバー上の実配置は運用で用意する。既定のComposeはループバック公開用で、認証設定・DBマウント・HTTPSを自動準備しない。DBの親フォルダとData Protectionキーを永続化する。

### Windows版向けOAuthの有効化

`Passkeys`の固定HTTPS設定に加え、通常起動では次のファイルを必ず準備する。OAuthを無効にする設定は設けない。

| 設定 | 条件 |
| --- | --- |
| `DesktopOAuth:SigningCertificatePath` | 秘密鍵付きRSA署名証明書のPFX。絶対パス |
| `DesktopOAuth:EncryptionCertificatePath` | 別の秘密鍵付きRSA暗号化証明書のPFX。絶対パス |
| `DesktopOAuth:SigningCertificatePassword` | 署名PFXをパスワード保護した場合の読込用秘密値 |
| `DesktopOAuth:EncryptionCertificatePassword` | 暗号化PFXをパスワード保護した場合の読込用秘密値 |

証明書はRSA 2048ビット以上、署名と暗号化で別々の鍵とする。HTTPS用証明書とは別に用意し、OpenIddict公式の[証明書生成例](https://documentation.openiddict.com/configuration/encryption-and-signing-credentials.html#registering-a-certificate-recommended-for-production)を参考にできる。自己署名でもよく、認証サーバー用の鍵として外部の永続化領域へ保存する。非rootアプリだけが読めるファイル権限にし、秘密鍵・パスワードをGitや通常ログへ残さない。証明書が不備なら起動時に拒否する。

DB・Data Protectionキーと併せて、この2つのPFXもバックアップ・再起動後の復元対象とする。単一の署名／暗号化鍵を別の鍵へ置き換える場合、以前のWindows用トークンを検証できなくなるため再取得が必要。HTTPの期限・失効・コールバック等の契約は[OAuth API](../specs/api/auth/oauth.md)を参照する。新版Windowsの接続・認証基盤は[構成](../architecture/winui.md#新版windows版の構成)の独立プロジェクトで扱い、既存Windows版のSQLite接続は維持する。

<a id="db移行登録復旧コマンド"></a>

### SQLite接続・耐障害性

新規API用DBは `journal_mode=WAL` とし、新規初期化時にSQLite/EF Core標準機能で設定する。ジャーナルモード設定はDDL・初期データ作成のトランザクションの外で行い、実際の設定値を確認する。既存の非空DBを初期化・通常起動時に自動変換しない。認証・業務APIと管理CLIの書込接続では `synchronous=FULL` を用い、接続ごとに有効であることを保証する。採用プロバイダーの既定値で満たせる場合は冗長な設定を追加しない。チェックポイントはSQLite標準の自動処理に委ね、独自の定期処理を設けない。

DBファイルはAPIと同一ホストのSQLiteがサポートするローカルファイルシステムに配置する。SMB/NFS等のネットワークファイルシステム上でWAL DBを開かない。NASをAPIホストとして使用する場合も同じ条件を適用する。詳細は[SQLite WAL](https://www.sqlite.org/wal.html)・[PRAGMA synchronous](https://www.sqlite.org/pragma.html#pragma_synchronous)を参照する。

## DB初期化・登録・復旧コマンド

**初回の正式リリース準備に着手するまでは、API用DBを現在のEFモデルから新規作成する（DEC-141・DEC-511）。** `initialize-db`で空の新規DBにその時点の最新スキーマを一括生成し、既存API用DBは通常起動や初期化コマンドで追加移行・自動変換しない。旧Windows版DBとその業務データの移行は別工程。

**Migrationの準備・運用境界（DEC-511）**

ここでいう「正式リリース時」は、初回の正式リリースに向けた準備工程で最終モデルを確定し、初回Migrationを導入する段階を指す。それ以前の通常開発と区別する。

- 通常のリリース前開発で、採用EF Coreの版に揃えたリポジトリローカルの `dotnet-ef` と開発時用の `Microsoft.EntityFrameworkCore.Design`、設計時の業務ホストDbContext生成経路を整備する。実行時と同一のモデル・プロバイダー設定を再利用し、標準の設計時生成で足りない場合のみ `IDesignTimeDbContextFactory<TContext>` を用いる。設計時のモデル参照は本番設定・秘密情報・既存DBの接続や更新を必要としない。独自Migration機構や専用プロジェクトは設けない。
- 初回の正式リリース準備に着手するまではMigrationファイル（Designerを含む）・Model Snapshotを生成せず、Migrationを適用しない。Migration履歴表 `__EFMigrationsHistory` も作成しない。ツールの準備によって `initialize-db`、起動時検証、既存DBの非変更契約を変えない。
- 正式リリース時に確定したEFモデルから初回Migrationを生成し、新規DB作成をMigration管理に切り替える。以降の変更はMigrationで管理し、既存DBへの適用は明示的な運用操作に限る。API起動時の自動Migrationは行わない。開発用DBは新規DB作成を基本とし、既存DBを無断で削除・上書きしない。初回切替、既存データを引き継ぐ場合の手順、バックアップ・アップグレード・ロールバック、生成物の検査と適用方法はリリース準備時に確定する。現行モデルによる初期化とMigrationを同じDBで無計画に併用しない。

公式資料：[EF Core CLI](https://learn.microsoft.com/en-us/ef/core/cli/dotnet)・[設計時DbContext](https://learn.microsoft.com/en-us/ef/core/cli/dbcontext-creation)・[初期化とMigrationの境界](https://learn.microsoft.com/en-us/ef/core/managing-schemas/ensure-created)・[Migrationの適用](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying)。

新規導入は空または未存在のSQLiteファイルを指定する。親ディレクトリを事前に用意し、APIを停止して実行する。**既存形式・旧API用・別用途・不正構造のDBは拒否し、初期化・修復・削除しない。** 旧DBとバックアップを保持し、別の新規ファイル/保存先で準備する。履歴表や列を手で消して検査を回避しない。今回は旧API用DBのデータ移行を提供しない。旧Windows版の将来の引継ぎ方針は[文書の入口](../migration/legacy-database.md#新規利用と既存dbの境界)を参照する。

```sh
dotnet run --project src/Monetail.Api -- initialize-db
dotnet run --project src/Monetail.Api -- initialize-admin
dotnet run --project src/Monetail.Api -- issue-enrollment-invitation --account-id ACCOUNT_ID
# 全失効・復元リセット後の対象に、緊急復旧リンクを明示発行する。
dotnet run --project src/Monetail.Api -- issue-recovery-link --account-id ACCOUNT_ID
dotnet run --project src/Monetail.Api -- revoke-account --account-id ACCOUNT_ID
# 最後の管理者も全失効させる必要がある紛失復旧時だけ明示する。
dotnet run --project src/Monetail.Api -- revoke-account --account-id ACCOUNT_ID --emergency-recovery
# バックアップ復元後、サービスを停止した状態で実行する。
dotnet run --project src/Monetail.Api -- reset-authentication --after-restore
# サービス停止・バックアップ後に、全履歴JSONとの差分を確認して明示適用する。
dotnet run --project src/Monetail.Api -- sync-tax-rates --file /path/to/tax-history.json --dry-run
dotnet run --project src/Monetail.Api -- sync-tax-rates --file /path/to/tax-history.json --apply
```

- `initialize-db`は空のDBにだけ、`ApiDbContext`の現行モデルからEF Core標準のスキーマ生成機能を用いて表・NOT NULL/CHECK/FK/UNIQUE・索引・モデルの初期データを生成する。生成DDLの独自書換や[独自トリガー](../specs/db/common.md#独自トリガー)の追加は行わない。全DDL・初期データ・確定前の検証は1つのSQLite書込トランザクションで扱い、失敗時はロールバックする。`EnsureCreatedAsync`等の標準機能を用いる場合も、既存DBの検証を代替できるとはみなさず、既存の非変更・原子性・直列化の契約を維持する。
- 初期値は全家計簿共通の税区分4件とWindows OAuth公開クライアント。税率履歴・管理者・登録リンク・家計簿・人物・科目は自動生成しない。パスキーを含む実行時のIdentity設定を使ったEFモデルを構造照合にも使用する。
- 既存ファイルは書込前にReadOnlyで、現行モデルのDDL・初期マスタ・FK整合性を照合する。正しければ保存値・更新版・認証情報を変更せず終了。不足/余分な表・列・索引・トリガー、旧履歴表や不整合は明確なエラーで拒否する。
- 初期マスタは既存モデルの`HasData`を期待値とし、税区分4件のコード/正式名称、Windows OAuth公開クライアントのClientId・種別・ConsentType・秘密/クライアント鍵/個別Settingsの不在・リダイレクト先・権限・PKCE要件を照合する。JSON配列は順序/重複を無視した集合の完全一致、nullの任意配列は空集合として扱う。ConcurrencyToken・表示名/翻訳・運用Propertiesや認証状態は固定比較しない。通常APIの準備検証でも同じ照合を行い、不一致は書込・正規化・修復せず拒否する。
- 同時初期化はSQLite標準の書込トランザクションによって直列化し、独自ロックファイルは作成しない。新規作成が必要な場合は書込権を確保した後に空/正規構造を再確認し、空の場合だけDDL・初期データを作成する。先行処理によって既に正規構造が作成された場合は検証のみで終了する。作成途中の失敗は全体をロールバックし、空DBなら再実行できる。残った旧管理表・不明な構造を削除して再開する動作はない。DBと親ディレクトリへの書込権限が必要で、実ファイルや親ディレクトリを自動削除・置換しない。
- `initialize-admin`は人物指定なしで初期管理者を作り、30分のリンクを発行する。管理者が既にいれば変更せず、標準エラーに既存IDと案内だけを出し、URLを再表示しない。
- `issue-enrollment-invitation --account-id ID`は無効・鍵なし・未登録の対象だけ。一般は7日、未登録の初期管理者は30分。登録済み停止者へのWeb/API再発行は拒否する。
- `issue-recovery-link --account-id ID`は、運営者が全失効または復元後リセット済みの登録済み・無効・鍵なしの対象に明示する緊急復旧。未登録者への発行は拒否し、`issue-enrollment-invitation`を使用する。**既存の10分間を暫定維持**し、認証ID・表示名・ロールを変えず、パスキー再登録と明示ログインを要求する。新アカウントを作成しない。本人向けの自己復旧・一般公開の本人確認条件は未実装。
- URL発行コマンドは`Passkeys:Origin`だけを必須のWeb設定とし、正しい固定HTTPS Originがなければ状態を変更せず失敗する。RpId・Data Protection・OAuth証明書等の通常API設定はCLI発行には要求しない。DB初期化・全失効・復元リセットにはOriginを要求しない。
- `revoke-account` は同じ認証IDを停止し、パスキー・全セッション・未使用登録リンクを一括で失効させる。認証ID・表示名・ロール、人物・家計簿・業務値は保持する。最後にログインできる全体管理者の通常停止は拒否し、必要な緊急復旧時だけ `--emergency-recovery` を明示する。成功によって復旧リンクを自動発行しない。
- `reset-authentication` は復元後の全アカウントを対象に既存の認証情報を失効させる。DB構成や永続化の条件は[認証DB](../specs/db/README.md#認証db)を参照する。
- 発行成功時の標準出力は`https://固定ホスト/auth/enroll#token=...`の1行だけ。診断・監査は標準エラーへ出し、URL・生トークンをログへ含めない。URL出力は管理者だけの一時端末で扱い、共有ログ・teeへ流さない。旧`issue-enrollment-code`は受け付けない。
- `sync-tax-rates`の操作・検証・書込条件は[税率履歴の全履歴同期CLI](#税率履歴の全履歴同期cli)に従う。Origin/OAuth証明書等のWeb設定を要求しない。
- 管理コマンドはWeb待受けを行わず、成功0・失敗1。30秒でキャンセルを要求する。管理CLIでは対象DBに必要な現行構造・初期マスタの検証を維持する。更新・復元で`initialize-db`を追加移行として使わない。
- 通常API起動時はHTTP待受けの開始前に、既存DBの現行モデルに必要な構造・初期マスタ（OAuth公開クライアントの固定設定を含む）を一度検証する。未存在・未初期化・不適合・接続失敗の場合は起動を拒否し、DBを作成・修復・更新しない。認証API・業務APIの要求ごとや稼働中の定期的な構造検証は行わない。初期化コマンドの厳密な構造・FK整合性の検証は維持する。DBファイルの交換・構造変更・初期マスタの管理作業はAPIを停止して行い、再起動時に検証する。稼働中の手動変更を即時検出することは保証しない。認証・認可・セッション・業務整合性・通常のDB障害応答は各API契約に従う。


バックアップは停止・全接続終了後のコピー、またはSQLiteのBackup APIで取得する。停止コピーでは残存するWAL/SHM等の関連ファイルも一緒に保全し、WALを手動削除しない。稼働中のDB本体だけをコピーしない。復元後の全体リセットは手動で行い、まず管理者、次に他利用者へ`issue-recovery-link`で復旧リンクを発行する。バックアップ取得だけではリセットしない。同じRP ID・DB・Data Protectionキーを保つ通常移設は再登録不要。RP ID変更時は再登録を計画する。DB自体の暗号化は今回対象外。

## 税率履歴の全履歴同期CLI

- `sync-tax-rates --file PATH --dry-run`で希望状態とDB現状の差分を検証・表示し、**DBを変更しない**。実際の更新は`sync-tax-rates --file PATH --apply`を明示する。運営者がAPIサービスを停止し、SQLiteの正しいバックアップを取得した上で実行する。既存DB接続設定を使用し、コマンドから新規DBを作成しない。
- 入力JSONは[共通税区分・税率履歴API第5節](../specs/api/features/tax-rates.md#5-成功応答並び順)のGET成功応答と同じ項目・型で、全税区分・全期間の**希望する完全な履歴集合**を指定する。抜粋ファイルを部分追加の指示と扱わない。 `Exempt`の率はnull必須、他の3区分のnullも有効。率nullは削除ではない。
- 同一税区分の期間重複・無効日付・数値書式・区分外コード・NULL規則を検証してから反映する。既存行は`(taxCategoryCode,validFrom)`を基準に照合し、値が不変ならID・revisionを維持、終了日・率の変更時だけ更新、新しい開始日は行を追加する。存在しなくなった行は削除候補とし、**通常の`--apply`は削除候補があれば拒否**。削除を許す場合のみ`--apply --allow-delete`を明示する。
- `--apply`時も最新DBを**書込トランザクション内で再照合**して同じ入力ファイルの全差分を検証する。削除許可の有無・期間重複などを判定した後、必要な削除・保持行の更新・新規追加を同一トランザクションで処理する。全件成功時だけコミット、失敗時はロールバック。変更のない再適用はID・revision・保存値を変更しない。
- 実装は`TaxRateSyncCommand`/`TaxRateSync`。引数は上記の操作オプションだけを受け付け、DB接続は他の管理CLIと同じ設定ファイル/環境変数を使用する。未知・重複・矛盾オプション、必須項目の欠落、余分/重複JSONプロパティ、不正なDecimalの丸めを拒否する。空の`rates`も完全な希望状態であり、既存行は全件削除候補となる。
- dry-runはSQLiteのReadOnly接続、applyはReadWrite接続の`BEGIN IMMEDIATE`で書込権を確保してから現行構造/初期マスタ・全履歴・差分を読み直す。削除・保持行の更新・新規行の追加を原子的に処理し、確定状態で期間の重複がないことを保証する。開始日は照合キーとして不変のため、保持行間で開始日をまたぐ拡張は希望状態の重複検証で拒否される。Decimalの数値が同じ表記差だけでは更新せず、保存済み文字列も保持する。
- 差分は区分コードのOrdinal昇順・開始日昇順で、追加/変更/削除件数と行ごとの終了日/率の変更前後を標準出力へ表示する。失敗は標準エラーと終了1、成功は0。DB接続文字列や秘密は出力しない。運用手順は[Docker/Tailscale構成例](docker-tailscale.md#税率履歴の手動同期d4-cli実装済み)を参照。
- `initialize-db`は履歴0件のまま。正式リリース前にMigrationや既存スキーマの自動変換を行わない。DB制約緩和後の最新スキーマで新規DBを作成する。CLIによる履歴変更は保存済みレシートを自動書換えしない。

### 登録用の税率履歴JSON

全期間の希望状態を記述した初期データの管理元は、リポジトリの[`config/tax-history.json`](../../config/tax-history.json)とする。**これは運営者が内容を確認し、D4-CLIで明示実行するためのデータファイルであり、DBの初期シード・APIビルド時の埋込み・自動配備ではない。** レートは国税と地方消費税を含む合計の百分率。

- `Standard`は**1989-03-31までNULL、1989-04-01から3%、1997-04-01から5%、2014-04-01から8%、2019-10-01から10%**。2019-10-01以降は終了日を設けず、後の法改正時にJSONを改定する。
- `ReducedFood`・`ReducedNewspaper`は、**2019-09-30以前にはMonetailの科目初期値として同日の標準税率を採用**する。2019-10-01以降は8%。軽減税率制度そのものは2019-10-01導入であり、それ以前に法律上の軽減区分があったという意味ではない。取引の個別例外は実税率を手動選択する。
- `Exempt`は最初の日付`0001-01-01`から終了なし、`rate:null`の1行。過去の消費税未導入期間は他の3区分でも`rate:null`を登録するため、履歴の欠落と区別できる。
- **2027-04-01から食品1%を2年間とする法案は、2026-11-12時点で衆院通過・参院審議中（未成立）**。確定した施行データではないのでファイルに反映しない。法律が成立して改定内容と日付を確認した後、JSONをPRで更新し、CLIのdry-run→明示applyを行う。ファイル変更だけではDB値は変わらない。

照合資料：[国税庁：消費税と地方消費税の税率](https://www.nta.go.jp/taxes/shiraberu/taxanswer/shohi/6303.htm)、[財務省：軽減税率制度](https://www.mof.go.jp/tax_information/qanda023.html)、[国立国会図書館レファレンス：1989～2019年の税率変遷](https://crd.ndl.go.jp/reference/entry/index.php?id=1000339322&page=ref_view)、[衆議院：2027年食品税率引下げ法案の審議経過](https://www.shugiin.go.jp/internet/itdb_gian.nsf/html/gian/keika/1DE342E.htm)。**将来の適用前には改めて法令・附則・経過措置を確認する。** サーバー側の配置例は[Dockerサーバー配備例](docker-tailscale.md#税率履歴の手動同期d4-cli実装済み)を参照。

回帰検証は[テスト台帳](../../tests/README.md#レシート税率履歴の後続回帰検証)を参照する。
