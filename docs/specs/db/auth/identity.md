# アカウント・ロール・パスキーDB

[共通DB](../common.md) · [登録API](../../api/auth/registration.md) · [パスキーAPI](../../api/auth/passkeys.md) · [認証DB実装台帳](../implementation/auth.md)

## 標準モデルと独自拡張

認証ID・ロール・パスキーはASP.NET Core Identity標準モデルを使用する。認証ストアから家計簿・人物への外部キーを設けない。標準の表・列・関連と文字列型のIdentityキーは採用版のモデルに従う。認証IDは[共通UUID契約](../../api/common/validation.md#uuid)に従って発行し、参照列と合わせて[標準D形式で保存](../common.md#uuidの保存)する（DEC-514）。

| 列 | SQLite型 | NULL | 用途 |
| --- | --- | --- | --- |
| `AspNetUsers.Id` | TEXT | 不可 | 認証アカウントID・PK |
| `AspNetUsers.is_enabled` | INTEGER | 不可 | 利用可否。C#のbool初期値false、DB `DEFAULT 0` |
| `AspNetUsers.display_name` | TEXT | 可 | 初回登録成功時に保存する本人表示名 |

ロール・パスキーは標準のアカウント参照で保持する。登録済みパスキーの名前は非NULLとする。登録・利用停止・復旧における表示名と認証IDの保持条件は[登録API](../../api/auth/registration.md)、パスキー数・所有者・確定前照合は[パスキーAPI](../../api/auth/passkeys.md)に従う。表示名・鍵名の検証はAPIが担当する。
