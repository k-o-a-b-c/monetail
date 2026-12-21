# Windows向けOAuth認可・トークン交換・失効

[認証共通セキュリティ](security.md) · [Windows Clientの認証情報管理](../../../architecture/windows-authentication.md) · [証明書と配備](../../../deployment/api-operations.md#windows版向けoauthの有効化)

**Windows向けOAuth APIの外部契約の正本。**

## 対象・関連契約

対象はWindows向けの公開クライアントの認可、認可コード交換・更新、Discovery、現在のWindowsセッションの失効。WebAuthnログインとClientの保存・排他は関連正本に従う。

## エンドポイント

| メソッド・パス | 条件・応答 |
| --- | --- |
| `GET /.well-known/openid-configuration` | 公開。200、標準の認可サーバーメタデータ |
| `GET /.well-known/oauth-authorization-server` | 公開。200、同じ認可サーバーの標準メタデータ |
| `GET /.well-known/jwks` | 公開。200、標準の公開署名鍵セット |
| `GET /connect/authorize` | 登録済み公開クライアント。ブラウザーのCookieで本人を確認し、認可結果へ302 |
| `POST /connect/token` | 公開クライアントのコード交換／更新。標準フォームを検証し、成功200でトークンを返す |
| `POST /auth/logout` | [本人のログアウト](sessions.md#エンドポイント)。Windows側は現在のBearerセッションを失効 |

メタデータは固定HTTPSの `issuer`、認可・トークンエンドポイント、`jwks_uri`、対応方式・スコープ等を標準フィールドで通知する。公開鍵セットは `keys` に公開鍵情報を含む。メタデータ・公開鍵・要求の細部は[認可サーバーメタデータの標準](https://www.rfc-editor.org/rfc/rfc8414.html#section-2)と[JWK](https://www.rfc-editor.org/rfc/rfc7517.html)に従う。

## 認可

OAuthのネイティブ公開クライアントとして、[RFC 8252 §7.3・§8.1](https://www.rfc-editor.org/rfc/rfc8252.html#section-7.3)と[RFC 7636 §4](https://www.rfc-editor.org/rfc/rfc7636.html#section-4)に従う。外部ブラウザーを使い、クライアント秘密鍵を配布しない。

| クエリ | 型・条件 |
| --- | --- |
| `client_id` | 必須文字列、`monetail-windows` |
| `response_type` | 必須文字列、`code` |
| `redirect_uri` | 必須URI文字列、`http://127.0.0.1:<ポート>/callback/`。実行時のポートを認め、別ホスト・別パスは不可 |
| `scope` | 必須の空白区切り文字列。`monetail-api` を必須とし、更新を使う場合は `offline_access` も要求 |
| `code_challenge` | 必須文字列、標準PKCEのチャレンジ |
| `code_challenge_method` | 必須文字列、`S256` |
| `state` | 任意の標準文字列。Windows Clientは要求ごとに生成し、返却値を照合 |
| `response_mode` | 省略可。指定時は `query` |

要求本文は不要。標準検証後、有効なブラウザーセッションがあれば再度のパスキー操作を要求しない。未ログインなら同一Origin内の `/auth/login` を経由し、元の認可要求へ戻す。復帰先を外部の任意URLに差し替えない。認可の確定前に元セッションを再確認し、独立したWindowsセッションに元の固定UTC期限と直近本人確認日時を引き継ぐ。

認可成功は検証済みループバックURIへの302で、クエリに単回の `code`、要求で指定された場合は `state` を含む。コードは発行から1分有効。HTTPSの例外はこのローカルのループバック復帰のみ。使用するAPIスコープは上記の範囲とし、ID tokenを使わない。

## トークン交換

UTF-8の `application/x-www-form-urlencoded` を使用する。トークン交換の成否は標準のコード／PKCE・更新トークン検証と現在のセッションで決まる。ブラウザーCookie・クロスオリジンCSRF保護・CSRFトークンに依存しない。

| グラント | 必須のフォーム値 |
| --- | --- |
| 認可コード | `grant_type=authorization_code`、`client_id=monetail-windows`、単回の `code`、認可要求と同じ `redirect_uri`、対応する `code_verifier` |
| 更新 | `grant_type=refresh_token`、`client_id=monetail-windows`、有効な `refresh_token` |

各値は文字列。任意の標準項目の扱いは[RFC 6749 §§4.1.3、6](https://www.rfc-editor.org/rfc/rfc6749.html#section-4.1.3)に従う。更新で元の許可範囲は拡張しない。

| 200のJSONキー | 型・条件 |
| --- | --- |
| `access_token` | 必須・非nullの文字列 |
| `token_type` | 必須文字列、`Bearer` |
| `expires_in` | 必須整数、有効秒数。最大900秒、固定期限の残り時間を超えない |
| `refresh_token` | 非nullの文字列。認可コード交換では更新の許可を得た場合に返す。更新成功では新しい値が必須 |
| `scope` | 標準の空白区切り文字列。元の要求と差がある場合は通知し、同じ場合は省略可 |

トークンを含む応答に `Cache-Control: no-store` と `Pragma: no-cache` を付ける（[RFC 6749 §5.1](https://www.rfc-editor.org/rfc/rfc6749.html#section-5.1)）。署名・暗号化したトークンの標準検証後もDBで期限・失効・アカウントの利用可否を確認する。Bearerによる業務要求は最新の家計簿の権限で認可する。

### 認可コードの再利用

使用済みの認可コードの再利用を検出した場合は[共通の再利用時失効](#再利用時の失効)を適用する。[RFC 6749 §4.1.2](https://www.rfc-editor.org/rfc/rfc6749.html#section-4.1.2)に従う。

### 更新トークンのローテーション

更新成功ごとに新しい更新トークンを発行する。使用済みの更新トークンの再利用猶予は0秒とする。再利用を検出した場合は[共通の再利用時失効](#再利用時の失効)を適用する。更新で固定期限・本人確認日時は延長しない。新しい更新トークンが欠落または使用済みの値と同じ応答は成功として扱わない。更新応答喪失後は新たな認可が必要になる場合がある。[RFC 9700 §4.14.2](https://www.rfc-editor.org/rfc/rfc9700.html#section-4.14.2)のローテーションを使用する。

### 再利用時の失効

使用済みの認可コードまたは更新トークンの再利用を検出した場合は400 `invalid_grant` で拒否し、同じ認可に関連するアクセス・更新トークンをすべて失効させる。以後のアクセス・更新を拒否し、元のブラウザーや別のWindowsセッションに波及させない。失効の判定は関連トークンの利用可否を基準とし、全トークン行の状態を同一にすることは要求しない。

保存障害時はOpenIddictの標準失効処理に従う。失効情報を永続化できなかった場合、障害復旧・再起動後の関連トークンの利用不能までは保証しない。新たな認可の成立は旧認可の失効確認を意味しない。

## 失敗応答

認可要求の失敗は[RFC 6749 §4.1.2.1](https://www.rfc-editor.org/rfc/rfc6749.html#section-4.1.2.1)に従う。検証できた復帰先だけに `error`、必要に応じて `error_description`・`error_uri`、要求にあれば `state` を返す。復帰先そのものが無効なら転送しない。交換の不正は原則400で[RFC 6749 §5.2](https://www.rfc-editor.org/rfc/rfc6749.html#section-5.2)のJSON（`error` は必須文字列、`error_description`・`error_uri` は任意文字列）。期限切れ・失効・使用済みのグラントは `invalid_grant`。認証状態や失効原因の詳細は開示しない。

認可・交換は[認証のIP共通枠](security.md#回数制限)を共有し、超過は429。HTTP境界で識別できる認証・保存先障害は[共通区分](security.md#検証順序とエラー応答)に従い500または503。トークン交換の保存障害がOpenIddict内部で標準の400 `invalid_grant` に変換された場合はその応答を使用し、独自の変換を行わない。Clientは[認証情報管理](../../../architecture/windows-authentication.md#復元失効と排他)に従うため、一時的な保存障害でも再認証が必要になる場合がある。Monetail固有の認証JSONエラー形式をOAuthに適用しない。

## 操作別の検証・確定条件

| 操作 | 検証・処理 |
| --- | --- |
| Discovery・公開鍵 | 標準メタデータ・公開鍵セットを返す |
| 認可 | 標準の認可要求検証 → ブラウザーの本人確認・元セッションの再確認 → 独立したWindowsセッションと認可コードの発行 → 検証済み復帰先へ転送 |
| コード交換 | 標準フォーム・コード・復帰先・PKCE・現在セッションの検証 → 再利用拒否・関連トークン失効、またはコード単回使用・トークン発行 → 応答 |
| 更新 | 標準フォーム・更新トークン・現在セッションの検証 → 再利用拒否・関連トークン失効、または新しいトークンの発行 → 応答 |
| ログアウト | [セッションの契約](sessions.md#固定期限と失効)に従う |

OAuth固有の検証順序とエラーは標準プロトコルに従い、独自の検証段階を追加しない。
