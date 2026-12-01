# 認証・全体アカウント管理の物理DB

[API契約](specs/api/README.md#auth-api) · [初期化・復元と運用](42-api-foundation.md#db初期化登録復旧コマンド)

認証・全体アカウント管理はAPI専用SQLiteを使用する。認証ストアから家計簿・人物への外部キーは持たない。認証ID、パスキー、ロールはASP.NET Core Identity、OAuthはOpenIddictの標準モデルを使用する。登録時に利用者のパスワード・メールアドレスを要求しない。

| 保存先 | 列・キーと制約 |
| --- | --- |
| Identity標準表 | `AspNetUsers` の `Id` を認証IDとし、`IsEnabled`（既定false）とnullableな `DisplayName` を保持。未登録時はnull、初回登録成功時に非nullの表示名を保存し停止・復旧でも保持する。ロール・パスキーは標準のアカウント参照で保持し、登録済みパスキーの名前は非null |
| `auth_sessions` | PK `IdHash`（セッション識別子のハッシュ）、`AuthUserId`（必須FK、削除制限）、`CreatedAtUtc`、`ExpiresAtUtc`、`VerifiedAtUtc`、nullableな `RevokedAtUtc`。地域IDは保存しない |
| `auth_enrollment_codes` | PK `CodeHash`（SHA-256）、`AuthUserId`（必須FK、削除制限）、必須 `Purpose`、`CreatedAtUtc`、`ExpiresAtUtc`、nullableな `ConsumedAtUtc` と `RevokedAtUtc`。`AuthUserId` の部分一意索引は消費・失効の両方がnullの行を対象とする |
| `auth_account_admin_notes` | `AuthUserId` がPK・FK（アカウント削除に連動）、nullableな `AdminNote`。行がなければ未設定 |
| `auth_account_creation_requests` | PK `RequestId`、`CreatedByAuthUserId` と `AuthUserId` の各FK（削除制限）、`CreatedAtUtc`。作成先の `AuthUserId` は一意。初回の正規化済み入力の比較用ハッシュをこの成功記録に保持する |
| `auth_self_registration_completions` | 自動採番PK `Id`、`CompletedAtUtc` と日時索引。IP・表示名・鍵を保存せず、アカウントFKも持たない。認証リセットで削除しない |
| OpenIddict標準表 | `OpenIddictApplications`、`OpenIddictAuthorizations`、`OpenIddictScopes`、`OpenIddictTokens`。公開Windowsクライアントの登録を初期データに含む |

SQLiteでは認証ID・要求ID・用途・文字列とUTC日時をTEXT、既存のセッション識別子・招待トークンのハッシュをBLOB、成功記録の採番IDをINTEGERで保存する。各表で明記したnullable項目以外は必須。表示名と管理メモの長さはAPIで検証する。

招待用途は `passkey-invitation`（通常）、`passkey-initial-admin`（初期管理者）、`passkey-recovery`（復旧）。生トークンは認証DBに保存しない。アカウント作成の成功記録は業務側の再送記録と分ける。作成要求の入力比較用ハッシュの物理列名・型・格納方式は採用するEFモデルの設計で扱う。現行の物理モデルは[ApiDbContext](../src/Monetail.Api/Persistence/ApiDbContext.cs)、承認済み契約との差分は[実装台帳](specs/api/README.md#auth-implementation)を参照する。

Data ProtectionキーはDB外の永続化フォルダーに置き、アプリ識別子を固定する。OAuth署名・暗号化鍵の保管、読み取り権限、バックアップは[配備](42-api-foundation.md#windows版向けoauthの有効化)に従う。正式リリース前はEF Core Migrationを使用せず、空DBを現行EFモデルから初期化する。既存DBを通常起動で変更しない。旧Windowsの業務データ引継ぎは[別の移行計画](ledger-core-transition.md#新規利用と既存dbの境界)に従う。
