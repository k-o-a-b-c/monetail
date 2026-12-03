# 招待登録・復旧用コードDB

[共通DB](../common.md) · [登録API](../../api/auth/registration.md) · [運用CLI](../../../deployment/api-operations.md#db初期化登録復旧コマンド) · [認証DB実装台帳](../implementation/auth.md)

## auth_enrollment_codes

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `code_hash` | BLOB | 不可 | SHA-256ハッシュ・PK |
| `auth_user_id` | TEXT | 不可 | 認証アカウントID |
| `purpose` | TEXT | 不可 | 用途 |
| `created_at_utc` | TEXT | 不可 | 発行UTC日時 |
| `expires_at_utc` | TEXT | 不可 | 期限UTC日時 |
| `consumed_at_utc` | TEXT | 可 | 消費UTC日時 |
| `revoked_at_utc` | TEXT | 可 | 失効UTC日時 |

- FK: `auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- 索引: `(auth_user_id)`（部分一意、`consumed_at_utc IS NULL AND revoked_at_utc IS NULL`）。

用途は `passkey-invitation`（通常）、`passkey-initial-admin`（初期管理者）、`passkey-recovery`（復旧）。生トークンを保存しない。発行・消費・失効・復旧の条件は登録API・運用CLIを参照する。自己登録の成功時はアカウント・パスキー・有効化を一括保存する。
