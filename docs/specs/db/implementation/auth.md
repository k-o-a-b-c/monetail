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

工程1-B2で、独自認証表の列をsnake_caseに、自己登録完了記録のIDを `id` に統一した。`AspNetUsers` の拡張列は `is_enabled` と `display_name`。認証コードの部分一意索引は新しい列名を参照する。ハッシュ・要求ID・アカウント単位のキー、Identity・OpenIddict標準名とEF Coreの自動命名規則を維持した。旧構造のDBは初期化とホスト起動時に拒否する。[共通DB仕様](../common.md#命名規則) · [検証](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db物理名の統一工程1-b2)

## DB初期化・接続設定

工程1-B1で実装。空／未存在のファイルに対し、EF Coreの `IRelationalDatabaseCreator.CreateTablesAsync` で表・制約・索引と `HasData` の初期データを同じトランザクションに作成し、構造・初期マスタ・外部キーの確定前検証後にコミットする。検証用の期待構造も同じ標準APIで作る。認証のIdentity・OpenIddictと業務モデルは単一の `ApiDbContext` を使用する。DDL書換・独自トリガーを生成していた `DatabaseSchema` は廃止した。既存非空DBは読取専用で検証し、旧DDL・不足・不正・余分な構造を修復または変換しない。[運用仕様](../../../deployment/api-operations.md#db初期化登録復旧コマンド)

## Migrationの設計時実行環境（認証・業務共通）

工程1-Cで実装。ローカルの `dotnet-ef` とDebug限定のDesignパッケージはEF Core 11.0.0に揃える。EFツールは標準ホスト検出で `ApiDbContext` を生成する。設計時と通常実行時はSQLiteプロバイダーとストア登録を共用し、`AddAuthenticationStores` がIdentityのSchemaVersion 3とOpenIddictのEFストア設定を供給する。設計時ホストは固定のインメモリ接続を使い、HTTP待受けとDB初期化は行わない。DockerはRelease構成で復元・発行する。[操作手順](../../../deployment/api-operations.md#db初期化登録復旧コマンド)・[検証](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#migrationの設計時実行環境工程1-c)

## ジャーナルモード・同期設定

工程1-B1で実装。空DBへのWAL設定はDDLトランザクション外で行い、設定結果を検証する。既存非空DBのモードは変更しない。採用SQLiteの書込接続は既定の `synchronous=FULL` を用い、通常の接続設定・自動チェックポイントを維持する。実ストレージでの停電・クラッシュ耐久性は未検証。[SQLite接続・耐障害性](../../../deployment/api-operations.md#sqlite接続耐障害性)

## 初期化の排他制御

工程1-B1で実装。初期化専用の非プール接続でSQLiteの書込権を確保し、空／既存を再判定する。WALへの切替が必要な場合は、通常ロックモードで排他トランザクションを開始する。空かつ非WALと再確認した接続だけを排他モードにし、WAL設定とDDLの間も取得済みロックを保持する。WAL設定済みの空DBは通常の書込トランザクションで再初期化できる。いずれも成功・失敗・取消でロックを解放する。通常の認証・業務接続は従来どおりのReadWrite・外部キー有効で開く。空DBへの初期化に失敗した場合はDDL・初期データをロールバックし、WAL設定を保持した空DBを再初期化できる。SQLiteのネイティブなロック待ちはプロバイダーのタイムアウトで戻り、取消はその後も判定する。利用者のDBファイル・親ディレクトリの削除や、独自ロックファイルの作成は行わない。[検証](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db共通基盤の標準化工程1-b1)

## 構造検証の実行時点

工程1-Aで集約。工程1-B1では標準のホスト起動処理から `DatabaseInitializer.ValidateStartupAsync` を実行し、読み取り専用接続で必要な構造・初期マスタをHTTP待受け前に検証する。管理CLIの準備検証と `initialize-db` の厳密検証を維持する。認証ルートの要求内構造照会を廃止し、認証・認可・DB障害時の操作別応答を維持する。確認内容は[テスト台帳](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#認証ライブラリの独立化工程1-a)を参照。

## 既定値と初期値

工程1-B2で `AspNetUsers.is_enabled` にマッピングした。C#とDBの既定値falseを維持し、管理者の招待作成と登録完了による有効化を実SQLiteで検証する。その他の独自列の初期値はC#側で設定する。[共通DB仕様](../common.md#既定値と初期値)

## 索引の構成

[共通DB仕様](../common.md#索引の構成)に従い、標準認証モデルの索引を維持する。独自認証表のPK・FK・一意索引と実際の検索条件を生成スキーマで照合し、特に登録コードの部分一意索引が未消費・未取消の行だけに適用され、全行のFK検索や失効処理に必要な索引を誤って重複扱いしないことを確認する。自己登録成功件数専用表の廃止に伴う索引の除去は既存の確定差分に従う。実生成スキーマ・性能測定は未実施。

## UUIDの保存形式

[共通DB仕様](../common.md#uuidの保存)に合わせる。Identity等の標準モデルは維持し、認証IDの生成・検索、認証側の外部キー・要求ID、業務側の認証ID参照を一貫した表記にする。文字列IDとGuidの標準マッピングで大小文字が異なる場合を含め、PK/FK・パラメーター・認証復帰・OAuth等の照合を確認する。DEC-515に従い、全発行経路でUUID v4とD形式へ統一する変更は工程2-Cで行う。標準の文字列キーを維持する。現行の全経路、採用版の実生成スキーマ・実DB動作は未検証。

## UTC日時の保存

工程1-B3で、独自認証モデルのUTC列はSQLite標準日時で保存し、EFで読み込むときに `DateTimeKind.Utc` を設定する。小数秒とNULLを保持する。Identity・OpenIddictの標準モデルおよびセッション期限・本人確認判定は維持する。[共通DB仕様](../common.md#日付時刻日時の保存)

参照コード: [ApiDbContext](../../../../src/Monetail.Api/Persistence/ApiDbContext.cs)、[認証モデル](../../../../src/Monetail.Authentication)、[管理メモ](../../../../src/Monetail.Authentication/Accounts/AccountAdminNote.cs)。認証ライブラリへの移行は[API構成](../../../architecture/api.md#認証ライブラリとdb)を参照する。実DBの生成・検査・テストは本整理では未実施。
