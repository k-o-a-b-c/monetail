# 認証DBの実装差分

[DB仕様の入口](../README.md#認証db) · [認証API実装台帳](../../api/implementation/auth.md) · [テスト台帳](../../../../tests/README.md)

本書は現在の物理実装との差分・検証事項・未決定事項を扱う。外部APIの実装差分は認証API実装台帳を参照する。

| 対象 | 静的照合結果・未対応事項 |
| --- | --- |
| アカウント・ロール・パスキー | ApiDbContextがIdentityDbContextを継承し、IsEnabled既定false、DisplayNameの長さ設定を持つ。標準表の全列・索引・実生成スキーマは未照合。 |
| セッション・登録コード | AuthSession / EnrollmentCode / ApiDbContextで表名、キー、必須性、削除制限、登録コードの部分一意索引を照合。実DBの物理列・索引の実行検証は未実施。 |
| OAuth | DesktopOAuthModelのUseOpenIddictと公開クライアントの初期データ設定を照合。標準表の全列・索引・実生成スキーマは未照合。 |
| 管理メモ・作成再送 | AccountAdminNote / AccountCreationRequest / ApiDbContextの既存列・キー・削除動作・作成先IDの一意性を照合。初回入力ハッシュが未実装。 |
| 自己登録成功件数 | DEC-456で永続成功件数枠・専用表の廃止が確定しているが、現行SelfRegistrationCompletionとApiDbContextにauth_self_registration_completionsが残る。空DBの初期化・構造検証から除外する実装が必要。 |

## 未決定事項

- アカウント作成再送記録の初回入力ハッシュの物理列名・型・格納表記（業務再送記録の既存SHA-256/TEXT方式との統一を含めて検討）。ハッシュを保存する外部契約は確定済み。未決定の物理定義を正本に追加しない。

参照コード: [ApiDbContext](../../../../src/Monetail.Api/Persistence/ApiDbContext.cs)、[認証モデル](../../../../src/Monetail.Api/Authentication)、[管理メモ](../../../../src/Monetail.Api/Features/Accounts/AccountAdminNote.cs)。認証ライブラリへの移行は[API構成](../../../architecture-api.md#認証ライブラリとdb)を参照する。実DBの生成・検査・テストは本整理では未実施。
