# セッションDB

[共通DB](../common.md) · [セッションAPI](../../api/auth/sessions.md) · [認証DB実装台帳](../implementation/auth.md)

## auth_sessions

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `id_hash` | BLOB | 不可 | セッション識別子のハッシュ・PK |
| `auth_user_id` | TEXT | 不可 | 認証アカウントID |
| `created_at_utc` | TEXT | 不可 | 作成UTC日時 |
| `expires_at_utc` | TEXT | 不可 | 固定期限UTC日時 |
| `verified_at_utc` | TEXT | 不可 | 本人確認UTC日時 |
| `revoked_at_utc` | TEXT | 可 | 失効UTC日時 |

- FK: `auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。

地域IDは保存しない。期限・本人再確認・ログアウト・失効の契約は[セッションAPI](../../api/auth/sessions.md)に従う。
