# 家計簿招待DB

[共通DB](../common.md) · [業務仕様](../../business/features/invitations.md) · [招待API](../../api/features/invitations.md) · [家計簿DB](ledgers.md) · [参加者DB](members.md) · [業務DB実装台帳](../implementation/business.md)

## ledger_invitations

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `id` | TEXT | 不可 | サーバー生成の招待UUID・PK |
| `ledger_id` | TEXT | 不可 | 参加先の家計簿ID |
| `token_hash` | BLOB | 不可 | トークン文字列のSHA-256ハッシュ |
| `created_by_auth_user_id` | TEXT | 不可 | 発行者の認証アカウントID |
| `created_at_utc` | TEXT | 不可 | 発行UTC日時 |
| `expires_at_utc` | TEXT | 不可 | 有効期限UTC日時 |
| `used_by_auth_user_id` | TEXT | 可 | 使用者の認証アカウントID |
| `used_at_utc` | TEXT | 可 | 使用UTC日時 |
| `revoked_at_utc` | TEXT | 可 | 取消UTC日時 |

- FK: `ledger_id` → `ledgers(id)`、ON DELETE RESTRICT。
- FK: `created_by_auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- FK: `used_by_auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- UNIQUE: `(token_hash)`。
- 索引: `(ledger_id, expires_at_utc)`。

## 保存・削除時の整合性

ハッシュは[共通DB](../common.md#ハッシュの保存)に従う。トークン文字列は変換・トリムせずハッシュ化し、照合にはその値を用いる。平文・復元可能な暗号文を保存しない。アカウント登録招待とは別の表で管理する。

未使用時はused_by_auth_user_id・used_at_utcをともにNULLとし、招待消費時に参加者追加と同じ書込トランザクションで設定する。招待の状態は使用・取消日時と現在のUTC日時から判定し、行の保持は[招待の業務仕様](../../business/features/invitations.md#4-業務ルール)に従う。家計簿自体の削除は[家計簿API](../../api/features/ledgers.md)に従う。発行・再発行と[業務成功再送記録](operations.md)を原子的に確定する。発行成功記録の操作種別は `ledger-invitation.create` とする。
