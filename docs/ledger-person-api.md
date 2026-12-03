# 人物管理API・DBと共通再送

[文書INDEX](INDEX.md)

<a id="人物管理apidbの具体案一部確認済み未実装"></a>

この文書は人物管理API・DBの**分野別入口**です。APIパス・DTO・保存構成・再送・競合の正本を分離しました。Codexは担当機能に必要なファイルだけを読んでください。旧見出しリンクはこの場所から各正本へ辿れます。

## 分野別の正本

| 参照対象 | 正本 |
| --- | --- |
| 人物5操作のHTTP・JSON・業務制約・競合・再送 | [人物API](specs/api/features/persons.md) |
| 参加者3操作のHTTP・JSON・競合 | [参加者API](specs/api/features/members.md) |
| 人物・参加者のSQLiteテーブル、制約、更新版、UUID | [人物DB](specs/db/features/persons.md)・[参加者DB](specs/db/features/members.md) |
| 共通の作成要求、再送と保存構成 | [共通再送](specs/api/common/retries.md)・[再送DB](specs/db/features/operations.md) |
| 同時編集・権限喪失・対象不在 | [人物画面](ledger-persons.md)・[管理画面の共通処理](specs/winui/common/management-errors.md) |

## 旧見出しの案内

<a id="人物管理apidb実装済み"></a>

[人物管理API](specs/api/features/persons.md)・[人物DB](specs/db/features/persons.md)・[実装台帳](specs/api/implementation/masters.md)
