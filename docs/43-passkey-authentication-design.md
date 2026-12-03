# 43 パスキー認証の設計

- [認証APIの6正本](specs/api/README.md#auth-api)
- [認証DB](specs/db/README.md#認証db)
- [Windows Clientの認証](auth-windows-oauth.md)
- [Webの登録・ログイン](ledger-onboarding.md)
- [CLI・配備](42-api-foundation.md)

## 旧見出しの参照先

<a id="43-パスキー認証の設計"></a>
<a id="実装と導入の境界"></a>
<a id="api契約"></a>
[認証APIの入口](specs/api/README.md#auth-api)

<a id="アカウントと人物"></a>
<a id="運用と家計簿の境界"></a>
[認証方式と適用範囲](specs/api/auth/security.md#認証方式と適用範囲)

<a id="認証コードの境界"></a>
[API構成](architecture-api.md#apiの責務と依存)

<a id="普段のログイン"></a>
[セッション](specs/api/auth/sessions.md)

<a id="登録コードと全失効"></a>
[管理コマンド](42-api-foundation.md#db初期化登録復旧コマンド)

<a id="アカウント登録の招待リンクdec-050未実装"></a>
[招待リンクと登録](specs/api/auth/registration.md#招待リンクと登録)

<a id="保存と移行"></a>
[認証DB](specs/db/README.md#認証db)

<a id="セッションとhttpの境界"></a>
[認証共通セキュリティ](specs/api/auth/security.md)

<a id="windows版のoauth認証dec-051"></a>
[OAuth](specs/api/auth/oauth.md)

<a id="windows版の認証情報保存"></a>
[Windows Clientの認証情報保存](auth-windows-oauth.md#windows版の認証情報保存)

<a id="管理apiの再送と対象条件"></a>
[作成・再送・招待管理](specs/api/auth/accounts.md#作成再送と招待管理)

<a id="根拠"></a>
[外部標準との照合](specs/api/README.md#認証仕様の外部標準との照合)
