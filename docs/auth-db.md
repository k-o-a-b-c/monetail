# 認証・全体アカウント管理の物理DB（参照先）

認証DBの正本は[DB仕様の入口：認証DB](specs/db/README.md#認証db)へ移行した。

| 対象 | 正本 |
| --- | --- |
| アカウント・ロール・パスキー | [Identity](specs/db/auth/identity.md) |
| セッション | [セッション](specs/db/auth/sessions.md) |
| 招待登録・復旧用コード | [登録コード](specs/db/auth/enrollment.md) |
| OAuth | [OpenIddict](specs/db/auth/oauth.md) |
| 全体アカウント管理 | [管理メモ・作成再送](specs/db/auth/accounts.md) |

[共通DB仕様](specs/db/common.md) · [認証DB実装台帳](specs/db/implementation/auth.md) · [認証API契約](specs/api/README.md#auth-api) · [初期化・運用](42-api-foundation.md#db初期化登録復旧コマンド)
