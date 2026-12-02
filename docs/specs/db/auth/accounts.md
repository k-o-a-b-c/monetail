# 全体アカウント管理DB

[共通DB](../common.md) · [全体アカウント管理API](../../api/auth/accounts.md)

## auth_account_admin_notes

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `AuthUserId` | TEXT | 不可 | PK・認証ID |
| `AdminNote` | TEXT | 可 | 管理者用メモ |

FK: AuthUserId → AspNetUsers(Id)、ON DELETE CASCADE。行がなければ未設定。メモの長さ・正規化はAPIで検証する。

## auth_account_creation_requests

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `RequestId` | TEXT | 不可 | 要求ID・PK |
| `CreatedByAuthUserId` | TEXT | 不可 | 作成した管理者ID |
| `AuthUserId` | TEXT | 不可 | 作成された認証ID |
| `RequestHash` | BLOB | 不可 | 初回の正規化済み入力のSHA-256ハッシュ（[共通DB](../common.md#ハッシュの保存)） |
| `CreatedAtUtc` | TEXT | 不可 | 成功記録UTC日時 |

CreatedByAuthUserId、AuthUserIdはそれぞれAspNetUsers(Id)へのRESTRICT FK。AuthUserIdは一意。初回の正規化済み入力の比較用ハッシュを同じ成功記録に保持する。記録の保持・照合・書込の原子性は[アカウント作成・再送](../../api/auth/accounts.md#作成再送と招待管理)に従う。業務の再送記録とは分離する。
