# OAuth標準ストア

[共通DB](../common.md) · [OAuth API](../../api/auth/oauth.md) · [起動・運用](../../../deployment/api-operations.md#windows版向けoauthの有効化) · [認証DB実装台帳](../implementation/auth.md)

採用版のOpenIddict標準モデルを使用する。

| 標準テーブル | 用途 |
| --- | --- |
| `OpenIddictApplications` | クライアント登録 |
| `OpenIddictAuthorizations` | 認可 |
| `OpenIddictScopes` | スコープ |
| `OpenIddictTokens` | トークン |

Monetailの公開Windowsクライアント登録を初期データに含める。OAuthのプロトコル設定は[OAuth API](../../api/auth/oauth.md)、鍵・Data Protectionの永続化は[起動・運用](../../../deployment/api-operations.md#windows版向けoauthの有効化)に従う。Data ProtectionキーはDB外に保存する。標準モデルの列・キー・索引は採用版の定義を使用する。
