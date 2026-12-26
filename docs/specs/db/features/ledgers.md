# 家計簿DB

[共通DB](../common.md) · [業務仕様](../../business/features/ledgers.md) · [家計簿API](../../api/features/ledgers.md) · [参加者DB](members.md) · [業務DB実装台帳](../implementation/business.md)

## ledgers

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `id` | TEXT | 不可 | 家計簿ID・PK |
| `name` | TEXT | 不可 | 家計簿名。同名を許容 |
| `revision` | TEXT | 不可 | 家計簿属性の更新版 |
| `people_order_revision` | TEXT | 不可 | 人物一覧の構成・順序版 |
| `category_order_revision` | TEXT | 不可 | 科目一覧の構成・順序版 |
| `created_by_auth_user_id` | TEXT | 不可 | 作成者の認証アカウントID |
| `created_at_utc` | TEXT | 不可 | 作成UTC日時 |

- FK: `created_by_auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。

家計簿IDはサーバー生成UUID。各版は独立したUUIDとし、新規作成時に初期化する。生成版は[共通UUID契約](../../api/common/validation.md#uuid)に従う。人物・科目が0件でもそれぞれの順序版を保持する。版の照合・更新条件は[共通DB](../common.md#更新版順序版の生成と照合)と各APIに従う。

## ledger_account_state

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `auth_user_id` | TEXT | 不可 | 認証アカウントID・PK |
| `last_opened_ledger_id` | TEXT | 可 | 最後に開いた家計簿ID |
| `order_revision` | TEXT | 不可 | アカウント別家計簿一覧の構成・順序版 |

- FK: `auth_user_id` → `AspNetUsers(Id)`、ON DELETE RESTRICT。
- FK: `last_opened_ledger_id` → `ledgers(id)`、ON DELETE RESTRICT。

最終選択から参加行へのFKは設けない。

- 認証アカウント作成時には管理行を生成せず、家計簿側で最初に必要になった処理（初回一覧GETを含む）で初期順序版・最終選択NULLを設定する。同時初期化ではPKとトランザクションにより一つの管理行・初期版に収束させる。参加0件でも保持する。
- アカウント別の家計簿順位は[参加者DB](members.md)の参加行に保持する。順位の採番・更新・保持は[共通DB](../common.md#表示順管理)に従う。
- 参加構成・順序の変更と順序版の更新を原子的に確定する。通常の参加解除では最終選択を維持する。家計簿自体の削除時は対象を指す最終選択をNULLにし、管理行は保持する。最終選択の取得・更新条件は家計簿APIを参照する。

## 保存・削除時の整合性

新規家計簿、作成者のAdmin参加、一覧順序版、[業務成功再送記録](operations.md)を同じ書込トランザクションで確定する。家計簿削除の可否・削除範囲・保持対象は[業務仕様](../../business/features/ledgers.md#5-データ整合性)に従う。関連する行・最終選択・一覧順序版を家計簿APIに従って原子的に処理し、RESTRICTの参照整合性を維持する。削除済みIDは再利用しない。
