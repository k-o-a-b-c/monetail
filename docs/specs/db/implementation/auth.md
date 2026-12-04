# 認証DBの実装差分

[DB仕様の入口](../README.md#認証db) · [認証API実装台帳](../../api/implementation/auth.md) · [テスト台帳](../../../../tests/README.md)

本書は現在の物理実装との差分・検証事項・未決定事項を扱う。外部APIの実装差分は認証API実装台帳を参照する。

| 対象 | 静的照合結果・未対応事項 |
| --- | --- |
| アカウント・ロール・パスキー | ApiDbContextが認証ライブラリのAuthDbContextを通してIdentityDbContextを継承し、IsEnabled既定false、DisplayNameの長さ設定を持つ。標準表の全列・索引・実生成スキーマは未照合。 |
| セッション・登録コード | AuthSession / EnrollmentCode / AuthDbContextで表名、キー、必須性、削除制限、登録コードの部分一意索引を照合。実DBの物理列・索引の実行検証は未実施。 |
| OAuth | AuthDbContextのUseOpenIddictとホストのDesktopOAuthModelの公開クライアント初期データ設定を照合。標準表の全列・索引・実生成スキーマは未照合。 |
| 管理メモ・作成再送 | AccountAdminNote / AccountCreationRequest / AuthDbContextの既存列・キー・削除動作・作成先IDの一意性を照合。初回入力ハッシュ `RequestHash`（BLOB）が未実装。認証・業務で共通の32バイト形式を使用し、初回入力の正規化・再送照合、成功記録の原子性を検証する。 |
| 自己登録成功件数 | DEC-456で永続成功件数枠・専用表の廃止が確定しているが、現行SelfRegistrationCompletionとAuthDbContextにauth_self_registration_completionsが残る。空DBの初期化・構造検証から除外する実装が必要。 |


## 命名規則

[共通DB仕様](../common.md#命名規則)に従い、現行の独自認証表のPascalCase列をsnake_caseに揃える。AspNetUsersの標準列は維持し、Monetail拡張のIsEnabled・DisplayNameのみ `is_enabled`・`display_name` にマッピングする。独自表のキー・参照先・部分一意索引（現在のConsumedAtUtc・RevokedAtUtcのフィルターを含む）、生SQL、初期化・構造検証・認証関連テストを新しい物理名に整合させる。C#名やAPI名、用途・値の意味、認証・認可契約は変更しない。既存DBの自動変換は行わない。実生成スキーマと動作の検証は未実施。

明示的な制約名・索引名は[共通DB仕様](../common.md#制約名索引名トリガー名)に従う。標準認証モデル・EF Coreの自動生成名は維持し、初期化・構造検証・テストと照合する。制約内容は変更しない。

## DB初期化・接続設定

工程1-B1で実装。空／未存在のファイルに対し、EF Coreの `IRelationalDatabaseCreator.CreateTablesAsync` で表・制約・索引と `HasData` の初期データを同じトランザクションに作成し、構造・初期マスタ・外部キーの確定前検証後にコミットする。検証用の期待構造も同じ標準APIで作る。認証のIdentity・OpenIddictと業務モデルは単一の `ApiDbContext` を使用する。DDL書換・独自トリガーを生成していた `DatabaseSchema` は廃止した。既存非空DBは読取専用で検証し、旧DDL・不足・不正・余分な構造を修復または変換しない。[運用仕様](../../../deployment/api-operations.md#db初期化登録復旧コマンド)

## Migrationの設計時実行環境（認証・業務共通）

[DB初期化・Migration](../../../deployment/api-operations.md#db初期化登録復旧コマンド)に従い、業務ホストの単一DbContextに対する設計時実行環境を整備する。現行Monetail.Api.csprojはEF Core Sqliteを参照するがDesignパッケージの参照がなく、リポジトリのツールマニフェストも未整備。同正本の設計時実行環境を整備する。Design参照はPrivateAssets等で開発時依存に限定する。認証・業務のモデル構成と実行時設定の一致を確認する。`dotnet tool restore`、`dotnet ef dbcontext info` 等で生成経路を確認し、実DBへ接続・書込せずにモデルを参照できること、Migrationファイル・Snapshot・履歴表が生成されないこと、通常起動・初期化・Docker配布の契約が変わらないことを検証する。Migrationの生成・適用・初回切替手順の実装は対象外。コード変更・実行検証は未実施。

## ジャーナルモード・同期設定

工程1-B1で実装。空DBへのWAL設定はDDLトランザクション外で行い、設定結果を検証する。既存非空DBのモードは変更しない。採用SQLiteの書込接続は既定の `synchronous=FULL` を用い、通常の接続設定・自動チェックポイントを維持する。実ストレージでの停電・クラッシュ耐久性は未検証。[SQLite接続・耐障害性](../../../deployment/api-operations.md#sqlite接続耐障害性)

## 初期化の排他制御

工程1-B1で実装。初期化専用の非プール接続でSQLiteの書込権を確保し、空／既存を再判定する。WALへの切替が必要な場合は、WAL設定とDDLの間も同じ接続が排他ロックを保持する。WAL設定済みの空DBは通常の書込トランザクションで再初期化できる。いずれも成功・失敗・取消でロックを解放する。通常の認証・業務接続は従来どおりのReadWrite・外部キー有効で開く。空DBへの初期化に失敗した場合はDDL・初期データをロールバックし、WAL設定を保持した空DBを再初期化できる。SQLiteのネイティブなロック待ちはプロバイダーのタイムアウトで戻り、取消はその後も判定する。利用者のDBファイル・親ディレクトリの削除や、独自ロックファイルの作成は行わない。[検証](../../../../tests/README.md#db共通基盤の標準化工程1-b1)

## 構造検証の実行時点

工程1-Aで集約。工程1-B1では標準のホスト起動処理から `DatabaseInitializer.ValidateStartupAsync` を実行し、読み取り専用接続で必要な構造・初期マスタをHTTP待受け前に検証する。管理CLIの準備検証と `initialize-db` の厳密検証を維持する。認証ルートの要求内構造照会を廃止し、認証・認可・DB障害時の操作別応答を維持する。確認内容は[テスト台帳](../../../../tests/README.md#認証ライブラリの独立化工程1-a)を参照。

## 既定値と初期値

[共通DB仕様](../common.md#既定値と初期値)に従い、AuthUser.IsEnabledのbool初期値falseとAuthDbContextの `HasDefaultValue(false)` を維持し、物理名を `is_enabled` に揃える。未指定のアカウントが無効状態で保存されること、登録完了等の承認済み有効化処理が正しく保存されることを生成スキーマ・実SQLiteで確認する。その他の独自列の初期値はC#側で設定し、標準認証モデルの既定値・初期データは維持する。実DB検証は未実施。

## 索引の構成

[共通DB仕様](../common.md#索引の構成)に従い、標準認証モデルの索引を維持する。独自認証表のPK・FK・一意索引と実際の検索条件を生成スキーマで照合し、特に登録コードの部分一意索引が未消費・未取消の行だけに適用され、全行のFK検索や失効処理に必要な索引を誤って重複扱いしないことを確認する。自己登録成功件数専用表の廃止に伴う索引の除去は既存の確定差分に従う。実生成スキーマ・性能測定は未実施。

## UUIDの保存形式

[共通DB仕様](../common.md#uuidの保存)に合わせる。Identity等の標準モデルは維持し、認証IDの生成・検索、認証側の外部キー・要求ID、業務側の認証ID参照を一貫した表記にする。文字列IDとGuidの標準マッピングで大小文字が異なる場合を含め、PK/FK・パラメーター・認証復帰・OAuth等の照合を確認する。現行の全経路、採用版の実生成スキーマ・実DB動作は未検証。

## UTC日時の保存

[共通DB仕様](../common.md#日付時刻日時の保存)に従う。セッション・登録コード・作成成功記録等のUTC日時の保存と読取時のKind、期限判定・本人確認・失効・OAuthとの整合を採用版で検証する。Identity・OpenIddict固有の標準モデルは維持する。

参照コード: [ApiDbContext](../../../../src/Monetail.Api/Persistence/ApiDbContext.cs)、[認証モデル](../../../../src/Monetail.Authentication)、[管理メモ](../../../../src/Monetail.Authentication/Accounts/AccountAdminNote.cs)。認証ライブラリへの移行は[API構成](../../../architecture/api.md#認証ライブラリとdb)を参照する。実DBの生成・検査・テストは本整理では未実施。
