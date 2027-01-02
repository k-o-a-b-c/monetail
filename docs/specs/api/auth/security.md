# 認証・全体アカウント管理APIの共通セキュリティ

[API仕様の入口](../README.md) · [配備・運用](../../../deployment/api-operations.md#認証の必須設定)

**認証・全体アカウント管理APIの共通契約の正本。**

## 認証方式と適用範囲

認証・全体アカウント管理は家計簿の認可から独立する。アカウント登録、ログイン、復旧に人物や家計簿との対応を要求しない。認証ID、セッション、パスキーの所有関係から本人を確認する。表示名や人物名を本人確認、ロール判定、自動対応付けに使わない。初回登録成功時に本人の表示名を確定し、登録済みアカウントは停止中も含め必ず有効な表示名を持つ。未登録アカウントだけ表示名がnullとなる。家計簿の参加・ロール・人物対応は[業務APIのHTTP境界](../common/http.md#共通http境界認可)に従う。

| 経路 | 利用できる認証 |
| --- | --- |
| 本人情報、ログアウト | CookieまたはBearer |
| 本人再確認、パスキー管理、全体アカウント管理 | Cookieのみ |
| `GET /admin/account-management`、`GET /admin/account-management.js` | 有効なCookieセッションと現在の全体Adminのみ |
| CSRF取得、ログイン開始・完了、招待登録開始・完了、自己登録開始・完了 | ログイン前にブラウザーから利用可能 |
| 家計簿の業務API | CookieまたはBearer。家計簿ごとの認可を別に確認 |
| OAuth認可・交換・メタデータ | [OAuth固有の契約](oauth.md) |

- 保護要求では有効なセッション・アカウントと現在の全体ロールを確認する。
  Cookie専用APIと管理HTML・JSでは未認証、期限切れ、失効、利用停止を本文なし401で返し、権限不足、直近本人確認不足、不許可のAuthorizationヘッダーは403とする。
  管理HTML・JSの参照には直近本人確認を要求せず、拒否時に管理画面・スクリプト・画面データを返さない。
  ログイン前に使うブラウザー専用APIもAuthorizationヘッダーがあれば403とする。値が無効でもCookieへ切り替えない。
  認証保存先の障害は[共通区分](#検証順序とエラー応答)に従い500または503とする。
  画面の操作は[全体アカウント管理画面](../../web/features/admin-accounts.md)に従う。
- Cookie・Bearer両対応の経路ではAuthorizationヘッダーの存在（空の値を含む）によってBearerの経路を選び、認証失敗からCookieに切り替えない。未認証・期限切れ・失効・利用停止は401、権限不足は403、認証保存先の障害は[共通区分](#検証順序とエラー応答)に従い500または503。APIの認証拒否をログインHTMLへのリダイレクトに変換しない。
- Windows版からCookie専用の管理機能を使う場合は外部ブラウザーを使う。

### 401応答の認証ヘッダー

両方式に対応する保護APIの401では、[RFC 9110 §15.5.2](https://www.rfc-editor.org/rfc/rfc9110.html#section-15.5.2)・[RFC 6750 §3](https://www.rfc-editor.org/rfc/rfc6750.html#section-3)に従い、本文を省略する場合も `WWW-Authenticate` を付ける。

| 401の原因 | `WWW-Authenticate` |
| --- | --- |
| 認証情報なし、Cookieの期限切れ・失効・その他のCookie認証失敗、空のAuthorizationヘッダー、未対応の認証方式 | `Bearer` |
| 送信されたBearerトークンの無効・期限切れ・失効。対応セッションの失効や利用停止を含む | `Bearer error="invalid_token"` |

403の権限不足、500・503の認証障害、OAuth固有のエラー応答にこのヘッダー契約を適用しない。
Cookie専用経路はASP.NET CoreのCookie API応答に合わせ、401にも `WWW-Authenticate` を付けない。
これは401に適用可能なチャレンジを要求するRFC 9110 §15.5.2とは異なるが、Cookie専用経路に適用不能なBearerを広告せず、独自HTTP認証スキームも設けない。

## HTTPS・Origin・CSRF

- 固定HTTPSオリジンとHostを検証し、信頼するプロキシの転送情報だけを使用する。応答のセキュリティヘッダーは[下記の共通契約](#webセキュリティヘッダー)に従う。資格情報付きの任意CORSは許可しない。
- Cookieで実行するPOST・PATCH・PUT・DELETEと、ログイン前に使うブラウザー専用POSTは、ASP.NET Core標準のクロスオリジンCSRF保護（`ICsrfProtection`）とCSRFトークン検証（`IAntiforgery`）の両方を通過する必要がある。クロスオリジン保護の不許可は403、CSRFトークン不正は400。有効なBearerの両対応APIではCookie用の両検証を行わない。OAuthのトークン交換は[標準の検証](oauth.md#トークン交換)を使用する。
- クロスオリジン判定は[ASP.NET Core 11.0.0の標準実装](https://github.com/dotnet/aspnetcore/blob/v11.0.0/src/DefaultBuilder/src/Internal/DefaultCsrfProtection.cs)に従う。`Sec-Fetch-Site` を優先し、`same-origin` または `none` は許可、その他の非空値は原則拒否する。ヘッダーがなければ `Origin` と要求のscheme・Hostを照合し、両ヘッダーがなければ許可する。これらの許可はCSRFトークン検証や認証・認可を省略する理由としない。CSRFトークンは `X-CSRF-TOKEN` ヘッダーから検証し、フォーム本文からは取得しない。資格情報付きクロスオリジンCORSの信頼先は追加しない。固定HTTPS・Host検証とWebAuthn固有のOrigin／RP ID検証は別の境界として維持する。
- セッションCookieは `__Host-Monetail.Session`。Secure、HttpOnly、SameSite=Lax、Path=/、Domainなしとし、[固定期限](sessions.md#固定期限と失効)で失効する。一時チャレンジも用途ごとに独立した `__Host-`・Secure・HttpOnly・SameSite=Lax・Path=/・DomainなしのCookieで結び付ける。
- 生トークン、Cookie、WebAuthn応答を通常ログ・監査ログ・エラーに出さない。利用者に秘密鍵・生体情報・端末のPINを送信させない。

### Webセキュリティヘッダー

固定HTTPSオリジンの全応答（HTTPSの `/health` を含む）にHSTSを適用する。HTTPの `/health` は引き続き利用可能とし、HSTSを付けない。`Strict-Transport-Security: max-age=31536000`（365日）とし、`includeSubDomains`・`preload` は付けない。信頼するプロキシ経由のHTTPS終端にも適用する。[配備・運用](../../../deployment/README.md#通信認証)を参照。

認証・全体アカウント管理APIおよびWeb画面、全業務API（共通税区分・税率履歴の `/tax-rates` を含む）、招待画面、OAuth・Discoveryでは、成功・失敗を問わず次の5ヘッダーを返す。`/health` にはこの5ヘッダーを要求しない。

| ヘッダー | 値 |
| --- | --- |
| `Cache-Control` | `no-store` |
| `Referrer-Policy` | `no-referrer` |
| `X-Content-Type-Options` | `nosniff` |
| `Content-Security-Policy` | `default-src 'none'; script-src 'self'; connect-src 'self'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'` |
| `Permissions-Policy` | `publickey-credentials-create=(self), publickey-credentials-get=(self)` |

### CSRFトークン取得

`GET /auth/csrf` は同一Originのブラウザー向け。操作用クエリと要求本文は不要。成功200ではCSRF Cookie `__Host-Monetail.Csrf` を必要に応じて設定し、必須・非nullの文字列 `token` をJSONで返す。同じ要求でCookieセッションが検証済みなら、`GET /auth/me` と同じ小文字D形式の `authUserId` も返す。検証済みセッションがなければ `authUserId` は省略し、ログイン前と同じ `{"token":"…"}` 形式を保つ。ブラウザーは対応するCookieと `X-CSRF-TOKEN` ヘッダーを後続の要求に送る。Authorizationヘッダーがあれば403。

## 本文と入力

- Monetail独自のJSON要求は `application/json`、BOMなしUTF-8。charsetは省略またはUTF-8。文字コード・Unicodeの受付条件は[共通JSONの形式](../common/validation.md#jsonクエリ)に従い、認証固有の検証順序を適用する。キーの大小文字を区別し、未知キー、重複キー、不正な型、必須キーの欠落、不正なUnicode（単独サロゲートを含む）は400。項目ごとのnull・省略は個別仕様に従う。JSON本文を要求する操作ではContent-Typeの欠落・未対応のメディアタイプはHTTP境界で415とする。PATCHのメディアタイプ不適合による415では[共通の対応形式通知](../common/http.md#patchの対応形式通知)を適用する。メディアタイプが適合していても、UTF-8以外のcharset指定、BOM付き本文、不正なUTF-8、JSON構文不正は入力不正として400とする。不正文字の置換・文字コード変換は行わない。
- 本文不要の操作ではClientは要求本文を送信せず、APIは本文を解析・検証・使用しない。本文の存在だけを理由に拒否せず、未読本文の処理はHTTPサーバーの標準機能に委ねる。HTTP境界の不正要求・認証・認可・回数制限・圧縮制限は維持する。POST・PATCH・DELETEの上限は64 KiBで、超過は413。本文不要の操作では `Content-Length` で64 KiB超過が判明する場合に413とし、長さが不明な本文は標準HTTPサーバーの未読処理に委ねる。上限確認だけを目的に本文を読み捨てない。OAuthのフォームは個別契約に従う。
- 圧縮の適用対象外となる経路、拒否状態・通知ヘッダー、HTTP境界エラー相互の優先順位は[共通HTTPの圧縮境界](../common/http.md#http本文の圧縮)に従う。
- `displayName`、パスキーの `name`、`adminNote` の保存用正規化は[DEC-383のフリーテキスト契約](../common/validation.md#正規化と文字数)に従う。トークン・識別子・地域ID・WebAuthn資格情報は対象外。

### JSON応答とクエリ

- Monetail独自JSON応答の呼出側は[Clientの応答検証](../common/validation.md#clientの応答検証)に従い未知項目を無視し、必須項目・既知の型・認証状態等に必要な検証を維持する。OAuth・WebAuthn固有の応答契約とセキュリティ検証は変更しない。

- Monetail独自の認証ID・要求IDのUUID入出力形式と値照合は[共通UUID契約](../common/validation.md#uuid)に従う。アカウント作成の要求IDは[Idempotency-Keyヘッダー](../common/retries.md#idempotency-keyヘッダー)で送信する。認証固有の検証順序・失敗応答・OAuth／WebAuthnの値の形式は各固有契約に従う。

- Monetail独自の成功JSONでは、各機能別の応答項目を返す。nullableと明記した項目はnullで返せる。文字列・真偽値・整数・オブジェクト・配列はJSONの型として区別する。
- 成功時の案内文は画面側で管理する。成功ステータス・本文の有無・Cookieの発行等は各操作の契約に従う。
- `Utc` が付く日時のJSON項目は[共通UTC日時形式](../common/validation.md#日付日時)に従う。期限・回数等の判定精度と認証固有の検証・失敗応答は変更しない。
- OAuth以外の認証・全体アカウント管理APIでは操作入力としてクエリを使用しない。送られたクエリ値は処理に使用せず、特に本人・認可対象の切替には用いない。OAuth標準エンドポイントとWeb画面のクエリはそれぞれの契約に従う。

## WebAuthnとチャレンジ

[WebAuthn Level 3](https://www.w3.org/TR/webauthn-3/)とASP.NET Core Identity標準の検証を使う。登録はdiscoverable credential（ResidentKey=Required）、登録と認証はUserVerification=Required。署名、チャレンジ、固定OriginとRP ID、本人確認、資格情報の所有者を該当フローで検証する。パスワードへの代替や端末側の同期保証は設けない。登録オプションのattestation指定は `none`。Monetail独自のJSON境界は外側の項目に適用し、`credential` 内の標準フィールドは標準と採用ライブラリで検証する。開始応答はいずれも標準のWebAuthnオプションを直接返す。

登録（初回招待・初期管理者・CLI復旧・自己登録・追加）では、同一アカウントか他のアカウントかを問わず、既に登録済みの資格情報IDを拒否する。保存確定時にも一意性を保証し、既存の資格情報・所有者・登録情報を上書きしない。検証失敗として400を返し、所有者や登録済みかどうかの詳細は開示しない。根拠は[WebAuthn Level 3 §7.1](https://www.w3.org/TR/webauthn-3/#sctn-registering-a-new-credential)。

チャレンジは全用途で5分、同時保持容量は各用途1,024件とする。容量は用途間で共有しない。Cookieは開始時に設定し、完了では同じ用途のCookieを使用する。

| 用途 | Cookie名 |
| --- | --- |
| ログイン | `__Host-Monetail.Login` |
| 本人再確認 | `__Host-Monetail.Reauthentication` |
| パスキー追加 | `__Host-Monetail.PasskeyAddition` |
| 招待登録 | `__Host-Monetail.Enrollment` |
| 自己登録 | `__Host-Monetail.SelfRegistration` |

- 同じブラウザーと用途に固定する。同じブラウザー・用途の再開始では要求のCookieに対応する旧チャレンジを無効化し、再起動で未完了分を破棄する。同時開始で複数のチャレンジが一時的に保持されることは許容し、新たなブラウザー識別子は設けない。本人再確認・パスキー追加はアカウントと開始セッションにも固定する。招待登録は対象アカウントと招待、自己登録は候補アカウントと表示名に結び付ける。
- 検証に入ると原子的に単回消費する。成功、WebAuthn検証失敗、文字エンコーディング・JSON構文・資格情報の形式不正、検証開始後の保存先障害でも再利用を認めない。Content-Typeの欠落・未対応のメディアタイプによる415、その他のHTTP境界、認証・認可（直近本人確認を含む）、クロスオリジンCSRF保護・CSRFトークン検証、回数制限、ログイン済み状態・登録モードによる事前拒否では消費しない。これらの事前条件を満たしてチャレンジ検証に進んだ後は、成否にかかわらず再利用を認めない。検証を再試行する場合は新しいチャレンジを取得する。
- 期限切れ・再利用・不一致は400。保持容量超過はすべて429。チャレンジの消費と、招待トークンの登録成功時の消費は別に扱う。

## 回数制限

IP単位で固定1分20回の共通枠を使い、待ち行列なしで超過を429にする。

| 対象 | 操作 |
| --- | --- |
| 共通枠を使う | ログイン、招待登録、自己登録、本人再確認、パスキー追加・改名・削除、全体アカウント管理の書込、OAuth認可・トークン交換 |
| 共通枠を使わない | ログアウト、本人情報、一覧、CSRF取得、OAuthメタデータ |

[自己登録の追加枠](registration.md#自己登録の追加制限dec-112)と[業務APIのアカウント単位枠](../common/http.md#アカウント単位の回数制限)は独立する。

### Retry-After

認証のIP共通枠（OAuth認可・トークン交換を含む）と自己登録開始のIP追加枠による429は、[業務APIと同じRetry-After契約](../common/http.md#retry-after)に従い、拒否した回数枠の制限解除までの残り秒数（非負整数・端数切り上げ）を本文の有無にかかわらず通知する。チャレンジ保持容量超過による429、認証の500・503には付与しない。通知を理由とするClientの自動再送は行わない。OAuth固有のエラー形式・既存の回数枠と検証順序は維持する。

## 検証順序とエラー応答

- HTTP・認証／認可・クロスオリジンCSRF保護・CSRFトークン・回数の事前検証を通してから、各操作の入力と状態を検証する。チャレンジ検証処理では、上記の事前拒否条件を検証し、チャレンジの単回消費を済ませてから文字エンコーディング・JSON・資格情報を検証する。書込操作は必要な認証・認可・直近本人確認と対象の状態を確定前にも照合し、失敗時に書込を確定しない。
- 操作別の検証と確定条件は各機能別仕様の表に従う。表の流れは上記の共通事前検証を通過した後を表し、同一段階内の未規定の順序を新設しない。
- 認証・全体アカウント管理APIの独自JSONエラーは[Problem Detailsの共通構造](../common/errors.md#problem-detailsの共通構造)に従う。個別の問題種別を必要としないため `type` は `about:blank`、`title` はHTTP状態に対応する短い説明とする。業務API固有の問題種別・`field`・`latest` は適用しない。安全に項目を特定できない場合は `errors` を省略する。列挙・検証内容の推測に使える詳細は返さない。HTTP境界および個別契約の本文なし拒否は維持する。呼出側はHTTPステータスを使用し、独自JSONエラー本文の妥当性は[Clientの応答検証](../common/validation.md#clientの応答検証)に従って確認する。HTTP境界等で本文が要求されない拒否は、本文の省略だけを理由に応答異常としない。復帰・入力保持は[Web画面の契約](../../web/common/errors.md#cookie専用apiの403からの復帰)および[Windows Clientの認証契約](../../../architecture/windows-authentication.md)に従う。成功応答は各操作の契約、OAuthは[標準エラー形式](oauth.md#失敗応答)に従う。

| HTTP | 共通の区分 |
| --- | --- |
| 400 | 入力不正、CSRF不正、チャレンジ不成立、パスキー検証失敗 |
| 401 | 保護経路で認証不成立 |
| 403 | 許可されない認証方式、権限・本人確認不足・処理中の条件喪失、クロスオリジンCSRF保護の不許可 |
| 404／409 | 対象・状態の区分は個別契約に従う |
| 422 | 成功記録のあるアカウント作成要求IDの不一致再使用 |
| 413／415 | 本文上限・未対応の本文形式 |
| 429 | IP回数、チャレンジ保持容量、自己登録の個別枠の超過 |
| 500 | 永続データの破損・不整合など、時間をおいても解消しない保存先障害、または予期しない内部障害（[RFC 9110 §15.6.1](https://www.rfc-editor.org/rfc/rfc9110.html#section-15.6.1)） |
| 503 | 一時的な利用不能と確認できる障害（SQLiteの `SQLITE_BUSY`・`SQLITE_LOCKED`。 [RFC 9110 §15.6.4](https://www.rfc-editor.org/rfc/rfc9110.html#section-15.6.4)） |

原因を判別できる場合は、ストアやUserManagerの種類だけで同じ原因のHTTP状態を変えない。標準Identityが保存先障害と区別できない検証失敗を返した場合は、理由を推測せず400とする。標準ストアで対象鍵を読み取る際、保存値を復元できないことや、既存レコードに必要な公開鍵が欠けていること・空であることを確認した場合は500とする。鍵の存在・件数の確認だけを行う処理では、保存内容の検証を追加しない。照会と標準検証はIdentityの処理順を維持する。たとえば対象鍵の照会に進んだ要求で、公開鍵が空で、かつチャレンジが不正な場合は、先に判明する保存障害により500となる。いずれの応答にも、資格情報や保存値・例外の詳細を含めない。OAuth固有の応答は[OAuthの失敗応答](oauth.md#失敗応答)に従う。認証の500・503ではHTTP要求によるDB作成・修復やClientの自動再送を行わない。既存の本文なし拒否とチャレンジ消費順序を維持する。
