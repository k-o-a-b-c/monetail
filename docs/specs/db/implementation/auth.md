# 認証DBの実装差分

[DB仕様の入口](../README.md#認証db) · [認証API実装台帳](../../api/implementation/auth.md) · [テスト台帳](../../../../tests/README.md)

本書は現在の物理実装との差分・検証事項・未決定事項を扱う。外部APIの実装差分は認証API実装台帳を参照する。

| 対象 | 静的照合結果・未対応事項 |
| --- | --- |
| アカウント・ロール・パスキー | ApiDbContextがIdentityDbContextを継承し、IsEnabled既定false、DisplayNameの長さ設定を持つ。標準表の全列・索引・実生成スキーマは未照合。 |
| セッション・登録コード | AuthSession / EnrollmentCode / ApiDbContextで表名、キー、必須性、削除制限、登録コードの部分一意索引を照合。実DBの物理列・索引の実行検証は未実施。 |
| OAuth | DesktopOAuthModelのUseOpenIddictと公開クライアントの初期データ設定を照合。標準表の全列・索引・実生成スキーマは未照合。 |
| 管理メモ・作成再送 | AccountAdminNote / AccountCreationRequest / ApiDbContextの既存列・キー・削除動作・作成先IDの一意性を照合。初回入力ハッシュ `RequestHash`（BLOB）が未実装。認証・業務で共通の32バイト形式を使用し、初回入力の正規化・再送照合、成功記録の原子性を検証する。 |
| 自己登録成功件数 | DEC-456で永続成功件数枠・専用表の廃止が確定しているが、現行SelfRegistrationCompletionとApiDbContextにauth_self_registration_completionsが残る。空DBの初期化・構造検証から除外する実装が必要。 |


## 命名規則

[共通DB仕様](../common.md#命名規則)に従い、現行の独自認証表のPascalCase列をsnake_caseに揃える。AspNetUsersの標準列は維持し、Monetail拡張のIsEnabled・DisplayNameのみ `is_enabled`・`display_name` にマッピングする。独自表のキー・参照先・部分一意索引（現在のConsumedAtUtc・RevokedAtUtcのフィルターを含む）、生SQL、初期化・構造検証・認証関連テストを新しい物理名に整合させる。C#名やAPI名、用途・値の意味、認証・認可契約は変更しない。既存DBの自動変換は行わない。実生成スキーマと動作の検証は未実施。

明示的な制約名・索引名は[共通DB仕様](../common.md#制約名索引名トリガー名)に従う。標準認証モデル・EF Coreの自動生成名は維持し、初期化・構造検証・テストと照合する。制約内容は変更しない。

## DB初期化・接続設定

[DB初期化・運用](../../../42-api-foundation.md#db初期化登録復旧コマンド)に従い、現行DatabaseInitializer・DatabaseSchemaの生成DDL書換と独自トリガー作成を廃止し、EF Core標準のスキーマ生成に集約する。認証ライブラリと業務ホストの共通DB初期化経路を整理し、通常接続のReadWrite・Foreign Keys=Trueと初期化時のみの新規ファイル作成を維持する。接続プール・タイムアウトはプロバイダー既定値を基本とし、既存CLIの30秒キャンセル契約を変更しない。EnsureCreatedAsyncを既存DBの互換性検証の代替にしない。具体的な標準APIの選択は採用版でトランザクションとの組合せを検証して決める。空／未存在DBの作成、初期データとDDLの原子性・失敗時ロールバック、再実行・並行初期化、旧形式・不正DBの非変更、標準Identity・OpenIddictの初期データと既存構造検証を維持する。実DB検証は未実施。

## Migrationの設計時実行環境（認証・業務共通）

[DB初期化・Migration](../../../42-api-foundation.md#db初期化登録復旧コマンド)に従い、業務ホストの単一DbContextに対する設計時実行環境を整備する。現行Monetail.Api.csprojはEF Core Sqliteを参照するがDesignパッケージの参照がなく、リポジトリのツールマニフェストも未整備。採用EF Coreと版を揃えたローカルdotnet-ef・Design参照（PrivateAssets等で開発時依存に限定）を整備し、認証・業務のモデル構成が実行時と一致する設計時DbContext生成経路を用意する。必要な場合だけ標準の設計時ファクトリーを追加する。`dotnet tool restore`、`dotnet ef dbcontext info` 等で生成経路を確認し、実DBへ接続・書込せずにモデルを参照できること、Migrationファイル・Snapshot・履歴表が生成されないこと、通常起動・初期化・Docker配布の契約が変わらないことを検証する。Migrationの生成・適用・初回切替手順の実装は対象外。コード変更・実行検証は未実施。

## ジャーナルモード・同期設定

[SQLite接続・耐障害性](../../../42-api-foundation.md#sqlite接続耐障害性)に従い、新規初期化のWAL設定と、認証・業務・管理CLIの各書込接続のFULL同期を採用する。現行ApiDbContext.Configure・AuthDatabaseServices・DatabaseInitializerに明示的なjournal_mode/synchronous設定はない。EF Core標準のDB作成経路と採用SQLiteの既定値を確認し、必要な最小限の設定だけを追加する。ジャーナル設定をDDLトランザクション外で行う必要性と初期化の並行性・失敗時の空DB再開、既存非空DBの非変換、接続プールの再利用を含む各書込経路のPRAGMA実値、標準チェックポイント、停止バックアップとSQLite Backup APIによる復元を確認する。実DB・実ストレージの耐障害性検証は未実施。

## 初期化の排他制御

[DB初期化・運用](../../../42-api-foundation.md#db初期化登録復旧コマンド)に従い、DatabaseInitializer.AcquireLockAsyncと`.initialize.lock`による独自排他・再試行を廃止する。既存の非空DBのReadOnly検証を維持し、新規作成経路ではSQLiteの書込権取得後に空/正規構造を再確認し、DDL・初期データ・確定前検証を同一トランザクションで扱う。新規ファイル・空ファイルへの別接続・別プロセスからの同時初期化、先行成功後の再実行、ロック競合時のタイムアウトとキャンセル、失敗時のロールバックと再開、既存DB・親ディレクトリの非変更を実SQLiteで検証する。独自ロックファイルを前提とするテストは標準排他制御の検証へ置換する。実行検証は未実施。

## 構造検証の実行時点

[DB初期化・運用](../../../42-api-foundation.md#db初期化登録復旧コマンド)に従い、DatabaseInitializer.EnsureReadyAsync相当の構造・初期データの検証をAPI起動時に集約する。認証ライブラリではホスト全体の起動時検証と管理CLIから利用できる構成とし、AuthRequestFilter・DesktopOAuth・AdminAccountProvisioningService等の要求内の重複検証を除去する。管理CLIの検証、初期化の厳密検証、OAuth固定設定の照合、認証・認可の固有の再確認・DB障害時の応答は維持する。未初期化・旧形式・構造不備・固定設定不備のDBではHTTP待受け前に起動を拒否し、DBを変更しないこと、正常DBで起動し要求ごとの構造照会がなくなること、CLI・初期化が引き続き異常DBを拒否することを確認する。現行の未準備DBに対するHTTP 503の期待値は起動拒否の検証へ変更する。稼働中に発生するDB障害の503等の契約は維持する。実行検証は未実施。

## 既定値と初期値

[共通DB仕様](../common.md#既定値と初期値)に従い、AuthUser.IsEnabledのbool初期値falseとApiDbContextの `HasDefaultValue(false)` を維持し、物理名を `is_enabled` に揃える。未指定のアカウントが無効状態で保存されること、登録完了等の承認済み有効化処理が正しく保存されることを生成スキーマ・実SQLiteで確認する。その他の独自列の初期値はC#側で設定し、標準認証モデルの既定値・初期データは維持する。実DB検証は未実施。

## 索引の構成

[共通DB仕様](../common.md#索引の構成)に従い、標準認証モデルの索引を維持する。独自認証表のPK・FK・一意索引と実際の検索条件を生成スキーマで照合し、特に登録コードの部分一意索引が未消費・未取消の行だけに適用され、全行のFK検索や失効処理に必要な索引を誤って重複扱いしないことを確認する。自己登録成功件数専用表の廃止に伴う索引の除去は既存の確定差分に従う。実生成スキーマ・性能測定は未実施。

## UUIDの保存形式

[共通DB仕様](../common.md#uuidの保存)に合わせる。Identity等の標準モデルは維持し、認証IDの生成・検索、認証側の外部キー・要求ID、業務側の認証ID参照を一貫した表記にする。文字列IDとGuidの標準マッピングで大小文字が異なる場合を含め、PK/FK・パラメーター・認証復帰・OAuth等の照合を確認する。現行の全経路、採用版の実生成スキーマ・実DB動作は未検証。

## UTC日時の保存

[共通DB仕様](../common.md#日付時刻日時の保存)に従う。セッション・登録コード・作成成功記録等のUTC日時の保存と読取時のKind、期限判定・本人確認・失効・OAuthとの整合を採用版で検証する。Identity・OpenIddict固有の標準モデルは維持する。

参照コード: [ApiDbContext](../../../../src/Monetail.Api/Persistence/ApiDbContext.cs)、[認証モデル](../../../../src/Monetail.Api/Authentication)、[管理メモ](../../../../src/Monetail.Api/Features/Accounts/AccountAdminNote.cs)。認証ライブラリへの移行は[API構成](../../../architecture-api.md#認証ライブラリとdb)を参照する。実DBの生成・検査・テストは本整理では未実施。
