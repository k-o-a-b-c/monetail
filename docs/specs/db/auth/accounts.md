# 全体アカウント管理DB

[共通DB](../common.md) · [全体アカウント管理API](../../api/auth/accounts.md) · [認証DB実装台帳](../implementation/auth.md)

## auth_account_admin_notes

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `auth_user_id` | TEXT | 不可 | 認証アカウントID・PK |
| `admin_note` | TEXT | 可 | 管理者用メモ |

- FK: `auth_user_id` → `AspNetUsers(Id)`、ON DELETE CASCADE。

行がなければ未設定。メモの長さ・正規化はAPIで検証する。

## auth_account_creation_requests

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `request_id` | TEXT | 不可 | 要求ID・PK |
| `auth_user_id` | TEXT | 不可 | 作成された認証アカウントID |
| `request_hash` | BLOB | 不可 | 初回の正規化済み入力のSHA-256ハッシュ（[共通DB](../common.md#ハッシュの保存)） |
| `created_by_auth_user_id` | TEXT | 不可 | 作成した管理者の認証アカウントID |
| `created_at_utc` | TEXT | 不可 | 成功記録UTC日時 |

- FK: `created_by_auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- FK: `auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- UNIQUE: `(auth_user_id)`。

初回の正規化済み管理メモのUTF-8バイト列をSHA-256でハッシュ化し、同じ成功記録に保持する。値なしは空のバイト列で表す。記録の保持・照合・書込の原子性は[アカウント作成・再送](../../api/auth/accounts.md#作成再送と招待管理)に従う。業務の再送記録とは分離する。
