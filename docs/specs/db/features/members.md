# 参加者DB

[共通DB](../common.md) · [業務仕様](../../business/features/members.md) · [参加者API](../../api/features/members.md) · [家計簿DB](ledgers.md) · [人物DB](persons.md) · [業務DB実装台帳](../implementation/business.md)

## ledger_members

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `ledger_id` | TEXT | 不可 | 家計簿ID |
| `auth_user_id` | TEXT | 不可 | 参加アカウントの認証アカウントID |
| `display_order` | INTEGER | 不可 | 参加アカウントの家計簿一覧における当該家計簿の表示順（Int32） |
| `role` | TEXT | 不可 | 家計簿内の役割 |
| `person_id` | TEXT | 可 | 同一家計簿の対応人物ID |
| `joined_at_utc` | TEXT | 不可 | 参加UTC日時 |
| `revision` | TEXT | 不可 | 参加者属性の更新版 |

- PK: `(ledger_id, auth_user_id)`。
- FK: `ledger_id` → `ledgers(id)`、ON DELETE RESTRICT。
- FK: `auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- FK: `(ledger_id, person_id)` → `ledger_people(ledger_id, id)`、ON DELETE RESTRICT。
- UNIQUE: `(ledger_id, person_id)`。NULLの人物未対応行は複数許容する。
- CHECK: `role IN ('Viewer', 'Editor', 'Admin')`。
- 索引: `(auth_user_id, ledger_id)`。

## 保存・削除時の整合性

[参加者の業務仕様](../../business/features/members.md)に従い、人物と参加は独立し、対応は参加者行のperson_idのみで保持する。参加者の除外・役割変更・人物対応変更は参加者APIに従う。

順位の採番・更新・保持は[表示順管理](../common.md#表示順管理)に従い、一覧の順序版は[ledger_account_state](ledgers.md#ledger_account_state)に保持する。参加の追加・除外と一覧順序版の更新は同一書込トランザクションで確定する。役割・人物対応の変更だけでは一覧順序版・人物の行版・人物順序版・家計簿編集版を変更しない。認可はAPIが担当する。
