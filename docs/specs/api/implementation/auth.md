# API実装台帳：認証・全体アカウント管理

[API仕様・実装台帳の入口](../README.md#3-機能別の実装状況契約参照先)。本書は現行実装との差分・検証事項を管理する。外部契約はリンク先の正本を参照し、未確認事項は実装済みと扱わない。 共通変更は[HTTP境界・通信](http.md)と[JSON・業務契約・再送](contracts.md)の対象箇所を確認する。 業務API固有の再送・認可契約を認証へ適用しない。

## 現行実装の概要

- **認証・セッション・パスキー・OAuth**：工程2-A〜2-Cで共通HTTP境界、認証JSON、チャレンジ、登録・パスキーの確定条件、自己登録枠と認証IDを整合。工程2-E・2-FでClientの更新排他とOAuth更新の再利用猶予廃止を実装。保存障害等の未検証事項は下記台帳で管理
- **全体アカウント管理**：一覧・作成・招待再発行・取消・管理メモあり。初回入力ハッシュによる再送照合に対応。全失効・緊急復旧はCLI

内部の責務分担は[認証機能内の責務](../../../architecture/api.md#認証機能内の責務)にまとめる。既存の認証経路・保存形式・外部応答の契約は機能別の正本を参照する。

## 実装差分・検証事項

<a id="auth-implementation"></a>

### 認証・全体アカウント管理の実装台帳

以下は確定契約と現行コード・既存テストの照合。状態はサーバーAPIの実装に対するものとし、Client・Webの差分は別記する。

| 契約 | 現行と未対応差分 | 後続の検証 |
| --- | --- | --- |
| [認証方式とHTTP境界](../auth/security.md) | 工程2-AでCookie専用・ブラウザー専用・両対応を分離。ヘッダーが空の場合を含む方式選択、両対応の401とBearerチャレンジ、Cookie専用の未認証401・権限拒否403を区別。JSONはSystem.Text.Jsonのリーダーで一度だけ走査し、UTF-8は標準検証を使う。短文の有界読取・実64 KiB判定・チャレンジ単回消費は維持。認証障害は永続・内部障害の500と、確認できる一時障害の503を区別。クロスオリジン判定は標準 `ICsrfProtection` に集約し、`IAntiforgery` と併用。認証共通IP枠に `Retry-After` を付与 | [工程2-Aの検証](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#認証apiの共通http境界工程2-a) |
| [独自JSON・本文](../auth/security.md#本文と入力) | 工程2-Bで認証のJSON本文を厳密に検証し、Content-Typeの415、PATCHの `Accept-Patch`、エンコーディング・JSON不正の400、Problem Detailsを接続。本文不要操作はDEC-442・520に従う。表示名・パスキー名・管理メモにDEC-383を適用 | `AuthJsonBoundaryTests`、`PasskeyRenameTests`、`PasskeyEnrollmentTests`、`WebAdminAccountTests` と [検証方針](../../../../tests/README.md#認証apiのjson境界とチャレンジ工程2-b)。業務API側は[HTTP境界](http.md)の別差分 |
| [Webセキュリティヘッダー](../auth/security.md#webセキュリティヘッダー) | 工程2-Aで固定HTTPSオリジンのHSTSを標準機能で追加。ホストの保護対象に `/tax-rates` を含め、5ヘッダーを既存の保護経路と共通化。税率の新ルート自体は[共通税率の差分](masters.md#共通税区分税率履歴の確定契約と現行との差分)で扱う | 固定HTTPS、信頼プロキシ、HTTP/HTTPSのhealth、保護経路の成功・失敗を自動検証。実配備先の確認は未実施。 |
| [ログイン・本人再確認・チャレンジ](../auth/sessions.md) | 工程2-Bで用途別の `PasskeyChallenges<T>` に5分・各1,024件・単回消費を集約。事前拒否では保持し、検証開始後はJSON不正や保存障害でも復元しない。ログイン・招待登録・自己登録では有効セッションを409で保護する。自己登録のモード拒否は先行。標準Identityの理由を区別できない検証失敗は400。標準ストアで既存の対象鍵の公開鍵が欠落・空、または保存値の復元不能を確認した場合は500。一時的な保存先の競合は503。既知の保存障害がIdentityの検証結果に包まれても原因に応じて分類する。例外のStackTraceや文言による推測・追加のDB照会は行わず、標準の処理順と検証開始済みチャレンジの消費を維持する | `AuthJsonBoundaryTests` と `Passkey*Tests`、`SelfRegistrationTests`。認証器の実機検証は未実施 |
| [招待・自己登録](../auth/registration.md) | 工程2-Cで自己登録開始を標準のIP別固定10分5回・待ち行列なしに置き換え、認証共通枠と独立させた。拒否時には標準リースの残り時間を `Retry-After` で返す。永続24時間成功枠と専用表を廃止した（DEC-455・456・465）。緊急復旧リンクは `/auth/recover` を使用し、既存の登録APIで保存済み表示名を維持する。Webの発行は起動時に固定したOriginを使い、リンク発行CLIはWebの追加設定なしでOriginを検証する。初回登録・復旧の招待消費と自己登録の原子的な保存を維持。既定SQLiteストアでは保存されたパスキー行の有無を直接照会し、破損行を「鍵なし」と扱わない | [工程2-Cの検証](../../../../tests/README.md#認証apiの登録条件と認証id工程2-c) |
| [パスキー管理](../auth/passkeys.md) | 工程2-Cで開始・保存時の20個上限、上限超過409、同登録日時の資格情報IDによる序数昇順を実装。登録ではIdentity標準の全アカウント重複検証とSQLite書込トランザクションを使用。自己登録は書込権取得後にも資格情報IDを再照合する。最後の鍵の削除拒否、削除時の全セッション失効、Identityの公開AAGUIDによる登録時の初期名を維持し、attestationの再解析や読取時の名前補完を行わない。一覧と個別資格情報の操作にはIdentityの経路を使い、一覧では3項目だけを返す。既定ストアの登録数・存在確認はIdentityの永続化と同じScoped DbContextで `COUNT`／`EXISTS` を使う。ホストがストアまたはUserManagerを差し替えた場合は従来のIdentityによる件数・存在確認を使用 | `PasskeyManagementTests`・`PasskeyEnrollmentTests`・`SelfRegistrationTests`・`AuthLibraryTests` |
| [全体アカウント管理](../auth/accounts.md) | 工程2-Dで作成の `Idempotency-Key`、初回正規化済み入力による照合、同一再送200と不一致再使用422を実装した（DEC-445・446）。認証専用の成功記録、確定前の管理者権限・本人確認、初回だけのURL公開を維持する。対象認証IDは工程2-CのUUIDルート制約と値照合に従う（DEC-480）。 | `AdminAccountCreationTests`、`WebAdminAccountTests`、[工程2-Dの検証](../../../../tests/README.md#全体アカウント作成の再送工程2-d) |
| [OAuth](../auth/oauth.md) | 公開クライアント、S256、ループバック、独立セッション、固定期限、認可コードと更新トークンのローテーションは実装済み。工程2-FでOpenIddict 7.10.1の標準設定 `SetRefreshTokenReuseLeeway(null)` で猶予を無効化した（DEC-475）。認可・トークンのDB照合と標準失効処理を維持する（DEC-474・538）。独自のトークン管理・HTTP応答補正・Clientの自動再送は追加しない。 | `DesktopOAuthTests.RefreshTokenReuseRevokesTheAuthorizationWithoutSigningOutTheBrowser` を拡張し、使用直後・30秒・60秒の拒否、同じ認可の失効、元ブラウザー・別Windowsセッションの維持、再認可を検証対象とする。コード再利用時の関連トークン失効・他セッション保持、更新後の認証成功、再起動相当ホストでの旧・新アクセストークン拒否も回帰対象とする。通常の並行更新要求と、実Kestrel HTTPSで更新成功応答の送信直前に接続が切れた場合の再認可も回帰対象とする。[検証の範囲](../../../../tests/README.md#oauth標準設定工程2-f)。 |

**OAuth保存障害（DEC-538）**。[失敗応答](../auth/oauth.md#失敗応答)・[再利用時の失効](../auth/oauth.md#再利用時の失効)は標準動作を維持する。[更新障害の隔離回帰](../../../../tests/Monetail.Api.Tests/DesktopOAuthRecoveryTests.cs)に、既知のセッション読込障害の500・503、実SQLiteの書込競合中に別々のセッションから並行送信した通常更新の標準400を含む。どちらの障害でもトークンを発行せず、競合解除後は同じDB・鍵の新しいテストホストで既存Cookieによる再認可と、影響を受けない別セッションでの本人取得を確認する。旧途中切断試験はリポジトリに取り込まれておらず、当時の断続失敗の原因は未特定。現行試験は送信直前に同期して切断する。並行処理の全順序、複合障害で失効を永続化できなかった場合の復旧・再起動、実配備の中継経路は未検証。永続化不能時を含めたRFC 9700 §4.14.2適合を確認したものではない。

**開発期間中の認証互換処理（DEC-435）**。工程2-Cで、初回登録で保存した表示名の有無を登録済み判定に使用する。招待・セッションの履歴による補完と、パスキーの読取時の名前補完を廃止した。本人情報の非null表示名、停止・復旧時の表示名保持、未登録アカウントのnullを維持する。Windows Clientで欠落・nullの本人表示名を拒否し、WinUIは検証済みの値を表示する。参加者については[参加者APIの実装台帳](ledger-management.md#参加者apiの未対応差分)を参照する。

**認証ID（DEC-515）**。工程2-Cで全発行経路をUUID v4に統一した。Identity文字列キーは採用版のSQLite Guidバインドと同じ大文字D形式、APIの認証IDは小文字D形式。OAuthの主体、WebAuthn user handle、セッション・家計簿の参照には同じ保存表記を使う。招待トークンのプリミティブ共通化は家計簿招待の工程で行う。

**Windows Client**。工程2-Eで、保存先単位のプロセス間排他と保存前後の照合を追加した。ログイン・復元・失効・ログアウト・破損削除・接続先保存が同じ排他を使う。更新成功時の新トークンを必須とし、旧値と同一の更新トークン、不正値、重複JSONキーを拒否する。[Clientの正本](../../../architecture/windows-authentication.md)・[工程2-Eの検証](../../../../tests/README.md#windows-clientの認証更新と排他工程2-e)を参照。工程2-Fでサーバー側の再利用猶予を廃止し、Clientの契約を維持した。Windowsの接続・セッション・保存は [`Monetail.Windows.Authentication`](../../../architecture/windows-authentication.md#ライブラリとホスト) に分離し、業務APIと税率履歴は業務Clientに配置する。

**Web画面の差分**。[Web画面台帳](../../web/screen-inventory.md#認証アカウント管理)を参照する。

**未決定事項**。利用者自身の全鍵紛失からの復旧、退会と共有家計簿の管理者・履歴、全体のロール変更や停止・削除のHTTP経路、一般公開時の追加濫用対策と複数プロセスでのチャレンジ／IP枠は別設計。運営者のCLI復旧と区別する。

### 認証仕様の外部標準との照合

- **規範要件**。[RFC 9110 §§12.5.3、15.5.2](https://www.rfc-editor.org/rfc/rfc9110.html)・[RFC 6750 §3](https://www.rfc-editor.org/rfc/rfc6750.html#section-3) の415／401通知を該当するHTTP境界に適用。[RFC 8259 §§4、8](https://www.rfc-editor.org/rfc/rfc8259.html#section-8) はUTF-8・送信時のBOM禁止を規定し、重複拒否・大小文字の区別・受信BOMの拒否はMonetailの明示契約。OAuthフォームへ独自JSON検証を適用しない。
- **WebAuthn・OAuth**。[WebAuthn Level 3 §§7.1、7.2](https://www.w3.org/TR/2026/REC-webauthn-3-20260825/#sctn-registering-a-new-credential) と [ASP.NET Core 11 Identityのパスキー](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/passkeys?view=aspnetcore-11.0) で、チャレンジ、Origin／RP ID、UV、標準の作成・検証の境界を照合。資格情報IDの重複拒否はWebAuthn Level 3 §7.1の推奨事項をMonetailの契約として採用する。[RFC 8252 §§7.3、8.1](https://www.rfc-editor.org/rfc/rfc8252.html#section-7.3)、[RFC 7636 §4](https://www.rfc-editor.org/rfc/rfc7636.html#section-4)、[RFC 6749 §§4.1、5、6](https://www.rfc-editor.org/rfc/rfc6749.html#section-4.1)、[RFC 9700 §4.14.2](https://www.rfc-editor.org/rfc/rfc9700.html#section-4.14.2) に照らし、ループバックのポート例外、S256、標準エラー、固定期限とローテーションを確認。認可コードの再利用時の関連トークン失効はRFC 6749 §4.1.2の推奨に従う（DEC-474）。更新トークンは再利用猶予なしとする（DEC-475）。いずれもOpenIddict標準処理を使用する。工程2-Fの実行検証と保存障害時の制約は上記台帳を参照。
- **設計上の参照**。[Microsoft API設計指針](https://learn.microsoft.com/en-us/azure/architecture/best-practices/api-design) のHTTP状態と操作境界、[ASP.NET Core 11 CSRF対策](https://learn.microsoft.com/en-us/aspnet/core/security/anti-request-forgery?view=aspnetcore-11.0) のCookie＋ヘッダー検証を確認。業務APIの再送・エラー形式を認証に一律適用しない。
- **セキュリティ評価**。[OWASP API Security Top 10 2023](https://github.com/OWASP/API-Security/blob/master/editions/2023/en/0x11-t10.md) のAPI1・API2・API4・API5を、鍵の所有者、認証、制限、全体Adminの境界に対応付けた。ASVS **5.0.0**はLevel 2を目安とし、[V2 2.2.1](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x11-V2-Validation-and-Business-Logic.md)（入力）、[V3 3.3.1–3.3.4・3.5.1](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x12-V3-Web-Frontend-Security.md)（Cookie・CSRF）、[V7 7.2.1・7.3.2・7.4.1–7.4.2・7.5.1](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x16-V7-Session-Management.md)（サーバー照合・固定期限・失効・本人再確認）、[V10 10.1.2・10.2.1・10.4.1–10.4.6・10.4.8](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x19-V10-OAuth-and-OIDC.md)（相関、復帰先、コード、再利用、PKCE、固定期限）を仕様・現行コード・参照テストで点検した。7.3.1の無操作タイムアウトはDEC-433の確定方針と異なり、適合とは扱わない。7.5.2の個別セッション一覧・選択失効は本契約外。[V3 3.4.1・3.4.3–3.4.6](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x12-V3-Web-Frontend-Security.md) について、HSTSはDEC-477の365日で3.4.1の期間要件に合わせるが、Level 2以上のサブドメイン適用とは異なる。既存ヘッダーは保護経路を対象とし、全応答への適用やCSPの要件を含む完全適合は未確認。実機の認証器構成、実配備のTLS設定・ログ、全ASVS要件の実証は対象外であり、全面適合を示さない。

### 認証完了の成功応答（DEC-467）

工程2-Bで全5経路のverify成功を204・本文なしへ移行した。開始オプション、本人情報、一覧、招待発行、OAuthのデータ付き応答は維持する。標準のパスキー検証と登録後の明示ログインも維持する。[セッション](../auth/sessions.md)・[登録](../auth/registration.md)・[パスキー](../auth/passkeys.md)を参照。

### DB構造検証の実行時点

構造と初期マスタは、ホストの待受け前と管理CLIで[現行EFモデルに照合](../../db/implementation/auth.md#構造検証の実行時点)する。稼働中の認証・認可・セッション・操作確定前の固有照合とDB障害時の応答は各操作が担当する。認証ライブラリの配置は[構成正本](../../../architecture/api.md#認証ライブラリとdb)を参照。
