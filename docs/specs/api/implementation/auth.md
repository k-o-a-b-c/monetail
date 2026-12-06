# API実装台帳：認証・全体アカウント管理

[API仕様・実装台帳の入口](../README.md#3-機能別の実装状況契約参照先)。本書は現行実装との差分・検証事項を管理する。外部契約はリンク先の正本を参照し、未確認事項は実装済みと扱わない。 共通変更は[HTTP境界・通信](http.md)と[JSON・業務契約・再送](contracts.md)の対象箇所を確認する。 業務API固有の再送・認可契約を認証へ適用しない。

## 現行実装の概要

- **認証・セッション・パスキー・OAuth**：共通HTTP境界・認証JSON・チャレンジ管理は工程2-A／2-Bで対応。登録・パスキーの確定条件、認証ID、OAuth更新に差分
- **全体アカウント管理**：一覧・作成・招待再発行・取消・管理メモあり。初回入力ハッシュによる再送照合に差分。全失効・緊急復旧はCLI

## 実装差分・検証事項

<a id="auth-implementation"></a>

### 認証・全体アカウント管理の実装台帳

以下は確定契約と現行コード・既存テストの照合。状態はサーバーAPIの実装に対するものとし、Client・Webの差分は別記する。

| 契約 | 現行と未対応差分 | 後続の検証 |
| --- | --- | --- |
| [認証方式とHTTP境界](../auth/security.md) | 工程2-AでCookie専用・ブラウザー専用・両対応を分離。ヘッダーが空の場合を含む方式選択、401のBearerチャレンジ、Cookie専用の403、認証DB障害の503を整合。クロスオリジン判定は標準 `ICsrfProtection` に集約し、`IAntiforgery` と併用。認証共通IP枠に `Retry-After` を付与 | [工程2-Aの検証](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#認証apiの共通http境界工程2-a)。自己登録開始の追加枠は2-Cで標準固定窓と通知に揃える。 |
| [独自JSON・本文](../auth/security.md#本文と入力) | 工程2-Bで認証のJSON本文を厳密に検証し、Content-Typeの415、PATCHの `Accept-Patch`、エンコーディング・JSON不正の400、Problem Detailsを接続。本文不要操作はDEC-442・520に従う。表示名・パスキー名・管理メモにDEC-383を適用 | `AuthJsonBoundaryTests`、`PasskeyRenameTests`、`PasskeyEnrollmentTests`、`WebAdminAccountTests` と [検証方針](../../../../tests/README.md#認証apiのjson境界とチャレンジ工程2-b)。業務API側は[HTTP境界](http.md)の別差分 |
| [Webセキュリティヘッダー](../auth/security.md#webセキュリティヘッダー) | 工程2-Aで固定HTTPSオリジンのHSTSを標準機能で追加。ホストの保護対象に `/tax-rates` を含め、5ヘッダーを既存の保護経路と共通化。税率の新ルート自体は[共通税率の差分](masters.md#共通税区分税率履歴の確定契約と現行との差分)で扱う | 固定HTTPS、信頼プロキシ、HTTP/HTTPSのhealth、保護経路の成功・失敗を自動検証。実配備先の確認は未実施。 |
| [ログイン・本人再確認・チャレンジ](../auth/sessions.md) | 工程2-Bで用途別の `PasskeyChallenges<T>` に5分・各1,024件・単回消費を集約。事前拒否では保持し、検証開始後はJSON不正や保存障害でも復元しない。ログイン・招待登録・自己登録では有効セッションを409で保護する。自己登録のモード拒否は先行 | `AuthJsonBoundaryTests` と `Passkey*Tests`、`SelfRegistrationTests`。認証器の実機検証は未実施 |
| [招待・自己登録](../auth/registration.md) | 2モード、招待の用途・期限・成功時の消費、復旧時の認証ID／表示名／ロール保持、登録成功後の明示ログイン、自己登録の原子的な保存は実装済み。DEC-456により現行の永続24時間成功枠と専用DB表を廃止する必要がある。自己登録開始IP枠は現行の直近10分5回・4,096キーの独自管理から、DEC-455の固定10分5回・標準のIP別状態管理へ置き換える必要がある。表示名未設定の登録済みアカウント向け復旧分岐を除去する | 既存の `SelfRegistrationStorageTests`・`PasskeyEnrollmentTests`・`AuthenticationRevocationTests` の隔離DB・ロールバック検証を利用し、本文の厳密化と新エラー区分を追加。自己登録の開始・完了ともに招待制かつログイン済みでは403、公開制かつログイン済みでは409となり、現在のセッションとDBを変更しないことを検証する。`SelfRegistrationAttemptLimiter` を .NET 標準の `PartitionedRateLimiter`／`FixedWindowRateLimiter`（[Microsoft ASP.NET Core 11：固定窓・パーティション](https://learn.microsoft.com/aspnet/core/performance/rate-limit?view=aspnetcore-11.0)）に置き換え、`SelfRegistrationEndpoints.Boundary` 等での既存の事前判定・モデル結合前の計数を維持する。独自のIP保持上限・掃除処理は除去し、状態管理を標準機能に委ねる。`SelfRegistrationTests` 等で5回許可・6回目429・窓更新・IP分離・入力不正の計数・完了の非計数・既存の認証共通20回枠との独立・登録モードとOriginの拒否・再起動・チャレンジ契約の非変更を検証する。DEC-456では `SelfRegistrationService` の24時間件数判定・48時間経過行削除・成功記録追加と `SelfRegistrationCompletion`・`ApiDbContext` の専用表／DbSet／索引を除去する。新規DBに専用表がないこと、他のアカウント作成・業務再送記録が維持されること、旧全体件数枠で拒否されないことを確認し、アカウント・パスキー・有効化の原子性、単回チャレンジ、並行登録・重複鍵の拒否、認可・既存IP枠・保存障害時503の回帰検証を維持する。`SelfRegistrationStorageTests`・`SelfRegistrationTests`・`SelfRegistrationTestApp` と、`DesktopOAuthTests`・`PasskeyEnrollmentTests` の専用表依存を整理し、廃止契約のテストのみ除去または置換する。標準の時間管理に合わせて既存テストを整合させる。Migrationは追加しない。実行検証未実施 |
| [パスキー管理](../auth/passkeys.md) | 一覧、追加・改名・削除、最後の鍵の削除拒否、削除時の全セッション失効、AAGUIDによる初期名は実装済み。一覧の同一登録日時での資格情報IDによる第2ソートキー、20個の上限、開始・確定時の上限検証、上限超過の409は未対応。名前のない既存パスキーの読取時補完や表示名未設定の登録済みアカウント向けの追加拒否分岐は現行契約の正常データに不要。現在名と同一の改名はDB非変更を既存テストで確認。資格情報IDの重複拒否・確定時の一意性は全登録経路での適合を要確認 | 登録日時が同じ鍵の安定したID順、19→20、20での追加拒否、並行追加、上限での改名・削除、同一名改名のDB非変更、全登録経路での同一・別アカウントの資格情報ID重複と並行登録の拒否。既存根拠は `PasskeyManagementTests`・`PasskeyRenameTests`・`PasskeyNamingFlowTests` |
| [全体アカウント管理](../auth/accounts.md) | Cookie専用化は工程2-Aで実装済み。一覧・登録状態4種類、招待の再発行・取消、メモ、作成での二重保存防止と初回だけのURL公開は実装済み。同一管理者の異なるメモでも現行200を返す。認証用成功記録に初回入力ハッシュがなく、同一管理者・同一入力のみ200とする照合および不一致再使用の422（DEC-445）は未対応。別管理者の不一致再使用は現行409であり、422へ変更する必要がある。管理APIの対象認証IDは現行の文字列パスから標準UUIDルート制約とUUID値照合に変更する（DEC-480）。招待取消は対象アカウントの存在確認を行わず該当する招待だけを失効する現行処理を維持（DEC-481） | UUIDの受理形式・表記差・形式不正パス404・全桁ゼロの通常処理、既存の認証・認可・各操作の存在確認とDB非変更、招待取消の有効招待あり／なし・アカウント不存在・形式不正パス・全桁ゼロ・再取消、CLI緊急復旧リンクの維持、正規化等価、異内容・別管理者の422、メモ編集後の元の入力による再送、権限の喪失、同時実行とDB非変更。DEC-487の無期限保持について、経過時間・招待期限切れ・再発行・取消・停止・復旧・再起動で成功記録を自動削除せず、現在の管理権限等を満たす同一要求が再送契約に従うこと、認証と業務の記録分離を確認する。既存の保持処理との適合確認・実行検証は未実施。根拠は `AccountCreationRequest`・`AdminAccountProvisioningService`、`AdminAccountCreationTests` と `WebAdminAccountTests.CreationReplayDoesNotOverwriteNoteOrRedisplayUrlAndRejectsOversizedNote` |
| [OAuth](../auth/oauth.md) | 公開クライアント、S256、ループバック、独立セッション、固定期限、認可コードと更新トークンのローテーションは実装済み。OpenIddict 7.10.0は使用済み更新トークンに既定30秒の猶予を持つ。Monetailは既定値を上書きしていない。隔離HTTP確認でも更新直後の旧トークンが200になったため、DEC-475の猶予なし契約への変更が必要。認可コードの再利用および更新トークンの現行猶予外再利用では標準処理が認可と関連トークンを失効させる。認可・トークンのDB照合は有効化済み。出典は [7.10.0の設定](https://github.com/openiddict/openiddict-core/blob/7.10.0/src/OpenIddict.Server/OpenIddictServerOptions.cs#L298-L302)・[標準検証ハンドラー](https://github.com/openiddict/openiddict-core/blob/7.10.0/src/OpenIddict.Server/OpenIddictServerHandlers.Protection.cs#L1249-L1295)・`DesktopOAuth.cs` | `DesktopOAuthTests.RefreshTokenReuseRevokesTheAuthorizationWithoutSigningOutTheBrowser` は1分経過後の拒否・同じ認可の失効と元ブラウザー維持を確認。`DesktopOAuthTests.WrongVerifierAndCodeReplayAreRejectedByStandardOAuthValidation` はコードの再利用拒否までを確認。コード再利用時の400 `invalid_grant`、発行済みアクセス・更新トークンの拒否、元ブラウザー・別Windowsセッションの保持を追加検証する（DEC-474）。`DesktopOAuth.cs` のOpenIddict標準設定 `SetRefreshTokenReuseLeeway(null)` で猶予を無効化する（DEC-475）。正常な更新と新トークン発行、使用直後を含む再利用拒否と関連認可・トークン失効、同時要求、別Windowsセッションの保持、固定期限の維持、更新応答喪失からの再認可を追加検証する。独自のトークン管理やClientの自動再送は追加しない。コード変更・追加実行検証は未実施 |

**開発期間中の認証互換処理（DEC-435）**。登録済みアカウントの表示名は必須、未登録アカウントだけnullとする。`SessionValidator`、`/auth/me` のDTO、`AdminProvisioningService.RegisteredAccounts` の履歴依存判定、復旧時の表示名null分岐、パスキー名の読取補完、Client・Webの旧認証データ向け表示・受信処理と関連テストを最終契約に整合させる。初回登録、停止、復旧、管理一覧、本人情報、家計簿参加で正常な状態を検証する。現行コードは未変更。旧Windows版の業務データ引継ぎ、既存ファイルの安全な拒否、運用中の停止・復旧は別契約として維持する。

**認証ID（DEC-515）**。現行の自己登録は乱数のBase64URL、初期管理者と管理者発行はN形式のUUIDを使用する。全発行経路のUUID v4とD形式のDB保存・共通UUID入出力は2-Cで整合させる。招待トークンのプリミティブ共通化は家計簿招待の工程で行う。

**Windows Clientの別差分**。[Clientの正本](../../../architecture/windows-authentication.md)に対し、`ClientSession` にインスタンス内の排他、保存値の照合、DPAPIファイルの原子的置換がある。プロセス間を含めた同一認証情報の排他は未対応。現行の更新処理は新しい更新トークンの欠落時に旧トークンを引き継ぎ、使用済みと同一の値を拒否しない。プロセス間の競合、置換・失効時の再照合、欠落・同一値の拒否を工程2-Eで検証し、その後2-Fでサーバー側の再利用猶予を廃止する。

**Web画面の差分**。[Cookie専用APIの403からの復帰](../../web/onboarding.md#cookie専用apiの403からの復帰)を工程2-Aで接続した。本人情報の読取りで失効、別アカウント、権限不足、本人確認期限、通信障害を区別し、再確認操作から書込を自動送信しない。工程2-Bで本文不要の送信と204・HTTP状態による処理を整合した。アカウント作成の422・要求IDヘッダーへの切替は2-Dで扱う。実機のブラウザー・認証器での確認は未実施。

**未決定事項**。利用者自身の全鍵紛失からの復旧、退会と共有家計簿の管理者・履歴、全体のロール変更や停止・削除のHTTP経路、一般公開時の追加濫用対策と複数プロセスでのチャレンジ／IP枠は別設計。運営者のCLI復旧と区別する。

### 認証仕様の外部標準との照合

- **規範要件**。[RFC 9110 §§12.5.3、15.5.2](https://www.rfc-editor.org/rfc/rfc9110.html)・[RFC 6750 §3](https://www.rfc-editor.org/rfc/rfc6750.html#section-3) の415／401通知を該当するHTTP境界に適用。[RFC 8259 §§4、8](https://www.rfc-editor.org/rfc/rfc8259.html#section-8) はUTF-8・送信時のBOM禁止を規定し、重複拒否・大小文字の区別・受信BOMの拒否はMonetailの明示契約。OAuthフォームへ独自JSON検証を適用しない。
- **WebAuthn・OAuth**。[WebAuthn Level 3 §§7.1、7.2](https://www.w3.org/TR/2026/REC-webauthn-3-20260825/#sctn-registering-a-new-credential) と [ASP.NET Core 11 Identityのパスキー](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/passkeys?view=aspnetcore-11.0) で、チャレンジ、Origin／RP ID、UV、標準の作成・検証の境界を照合。資格情報IDの重複拒否はWebAuthn Level 3 §7.1の推奨事項をMonetailの契約として採用する。[RFC 8252 §§7.3、8.1](https://www.rfc-editor.org/rfc/rfc8252.html#section-7.3)、[RFC 7636 §4](https://www.rfc-editor.org/rfc/rfc7636.html#section-4)、[RFC 6749 §§4.1、5、6](https://www.rfc-editor.org/rfc/rfc6749.html#section-4.1)、[RFC 9700 §4.14.2](https://www.rfc-editor.org/rfc/rfc9700.html#section-4.14.2) に照らし、ループバックのポート例外、S256、標準エラー、固定期限とローテーションを確認。認可コードの再利用時の関連トークン失効はRFC 6749 §4.1.2の推奨に従う（DEC-474）。更新トークンは再利用猶予なしとする（DEC-475）。いずれもOpenIddict標準処理を使用する。新契約の実行検証は未実施。
- **設計上の参照**。[Microsoft API設計指針](https://learn.microsoft.com/en-us/azure/architecture/best-practices/api-design) のHTTP状態と操作境界、[ASP.NET Core 11 CSRF対策](https://learn.microsoft.com/en-us/aspnet/core/security/anti-request-forgery?view=aspnetcore-11.0) のCookie＋ヘッダー検証を確認。業務APIの再送・エラー形式を認証に一律適用しない。
- **セキュリティ評価**。[OWASP API Security Top 10 2023](https://github.com/OWASP/API-Security/blob/master/editions/2023/en/0x11-t10.md) のAPI1・API2・API4・API5を、鍵の所有者、認証、制限、全体Adminの境界に対応付けた。ASVS **5.0.0**はLevel 2を目安とし、[V2 2.2.1](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x11-V2-Validation-and-Business-Logic.md)（入力）、[V3 3.3.1–3.3.4・3.5.1](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x12-V3-Web-Frontend-Security.md)（Cookie・CSRF）、[V7 7.2.1・7.3.2・7.4.1–7.4.2・7.5.1](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x16-V7-Session-Management.md)（サーバー照合・固定期限・失効・本人再確認）、[V10 10.1.2・10.2.1・10.4.1–10.4.6・10.4.8](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x19-V10-OAuth-and-OIDC.md)（相関、復帰先、コード、再利用、PKCE、固定期限）を仕様・現行コード・参照テストで点検した。7.3.1の無操作タイムアウトはDEC-433の確定方針と異なり、適合とは扱わない。7.5.2の個別セッション一覧・選択失効は本契約外。[V3 3.4.1・3.4.3–3.4.6](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x12-V3-Web-Frontend-Security.md) について、HSTSはDEC-477の365日で3.4.1の期間要件に合わせるが、Level 2以上のサブドメイン適用とは異なる。既存ヘッダーは保護経路を対象とし、全応答への適用やCSPの要件を含む完全適合は未確認。実機の認証器構成、実配備のTLS設定・ログ、全ASVS要件の実証は対象外であり、全面適合を示さない。

### 認証完了の成功応答（DEC-467）

工程2-Bで全5経路のverify成功を204・本文なしへ移行した。開始オプション、本人情報、一覧、招待発行、OAuthのデータ付き応答は維持する。標準のパスキー検証と登録後の明示ログインも維持する。[セッション](../auth/sessions.md)・[登録](../auth/registration.md)・[パスキー](../auth/passkeys.md)を参照。

### DB構造検証の実行時点

工程1-Aで、構造と初期マスタの検証をホストの待受け前と管理CLIへ集約した。稼働中の認証・認可・セッション・操作確定前の固有照合とDB障害時の応答は各操作が担当する。認証ライブラリの配置は[構成正本](../../../architecture/api.md#認証ライブラリとdb)、実行結果は[テスト台帳](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#認証ライブラリの独立化工程1-a)を参照。
