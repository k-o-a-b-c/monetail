# 認証DBの実装差分

[DB仕様の入口](../README.md#認証db) · [認証API実装台帳](../../api/implementation/auth.md) · [テスト台帳](../../../../tests/README.md)

本書は現在の物理実装との差分・検証事項・未決定事項を扱う。外部APIの実装差分は認証API実装台帳を参照する。

| 対象 | 実装・検証範囲 |
| --- | --- |
| アカウント・ロール・パスキー | Identity SchemaVersion 3の標準モデルを使用。SQLiteの `AspNetUserPasskeys.CredentialId` はBLOBの単独主キー、`UserId` はアカウント外部キー。鍵数と登録時の上書き禁止は認証サービスと標準の書込トランザクションで保証する。 |
| セッション・登録コード | 新規SQLiteの表・列・索引は設計時と通常初期化の構造照合に含む。参照制約、招待コードの部分一意索引・再発行は[実SQLiteの構造・挙動試験](../../../../tests/README.md#db物理名の統一工程1-b2)、UTC日時は[再読込試験](../../../../tests/README.md#db保存形式の標準化工程1-b3)で確認する。 |
| OAuth | OpenIddictの表・列・索引とデスクトップ公開クライアントの初期データは新規SQLiteの設計時・通常初期化の照合に含む。採用モデルと実生成の一致を確認する試験であり、OpenIddictの標準契約全体や実運用DBの個別照合ではない。 |
| 管理メモ・作成再送 | 工程2-Dで、`AccountCreationRequest` に標準Guidマッピングの要求IDと初回入力ハッシュ `RequestHash`（32バイトの `BLOB NOT NULL`）を適用。既存のキー・削除動作・作成先IDの一意性を維持し、業務の再送記録と分離する。列が欠ける旧構造は共通の構造照合で拒否する。 |
| 自己登録成功件数 | 工程2-Cで `auth_self_registration_completions` と付属索引をEFモデル・新規初期化の対象から除去した（DEC-456）。旧表が残るDBは共通の構造照合で余分な構造として拒否する。 |


## 命名規則

工程1-B2で、独自認証表の列をsnake_caseに統一した。`AspNetUsers` の拡張列は `is_enabled` と `display_name`。認証コードの部分一意索引は新しい列名を参照する。ハッシュ・要求ID・アカウント単位のキー、Identity・OpenIddict標準名とEF Coreの自動命名規則を維持した。旧構造のDBは初期化とホスト起動時に拒否する。[共通DB仕様](../common.md#命名規則) · [検証](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db物理名の統一工程1-b2)

## DB初期化・接続設定

工程1-B1で実装。空／未存在のファイルに対し、EF Coreの `IRelationalDatabaseCreator.CreateTablesAsync` で表・制約・索引と `HasData` の初期データを同じトランザクションに作成し、構造・初期マスタ・外部キーの確定前検証後にコミットする。検証用の期待構造も同じ標準APIで作る。認証のIdentity・OpenIddictと業務モデルは単一の `ApiDbContext` を使用する。DDL書換・独自トリガーを生成していた `DatabaseSchema` は廃止した。既存非空DBは読取専用で検証し、旧DDL・不足・不正・余分な構造を修復または変換しない。[運用仕様](../../../deployment/api-operations.md#db初期化登録復旧コマンド)

## Migrationの設計時実行環境（認証・業務共通）

工程1-Cで実装。ローカルの `dotnet-ef` とDebug限定のDesignパッケージはEF Core 11.0.1に揃える（[#447](https://github.com/k-o-a-b-c/monetail/pull/447)）。参照元は[ツールマニフェスト](../../../../.config/dotnet-tools.json)と[中央パッケージ定義](../../../../Directory.Packages.props)。EFツールは標準ホスト検出で `ApiDbContext` を生成する。設計時と通常実行時はSQLiteプロバイダーとストア登録を共用し、`AddAuthenticationStores` がIdentityのSchemaVersion 3とOpenIddictのEFストア設定を供給する。設計時ホストは固定のインメモリ接続を使い、HTTP待受けとDB初期化は行わない。DockerはRelease構成で復元・発行する。[操作手順](../../../deployment/api-operations.md#db初期化登録復旧コマンド)・[設計時スキーマの検証範囲](../../../../tests/README.md#migrationの設計時実行環境工程1-c)。#447マージ後の[CI](https://github.com/k-o-a-b-c/monetail/actions/runs/50695990817/job/156433896137)ではSQLite構造109項目と初期データが一致した。

## ジャーナルモード・同期設定

工程1-B1で実装。空DBへのWAL設定はDDLトランザクション外で行い、設定結果を検証する。既存非空DBのモードは変更しない。採用SQLiteの書込接続は既定の `synchronous=FULL` を用い、通常の接続設定・自動チェックポイントを維持する。実ストレージでの停電・クラッシュ耐久性は未検証。[SQLite接続・耐障害性](../../../deployment/api-operations.md#sqlite接続耐障害性)

## 初期化の排他制御

工程1-B1で実装。初期化専用の非プール接続でSQLiteの書込権を確保し、空／既存を再判定する。WALへの切替が必要な場合は、通常ロックモードで排他トランザクションを開始する。空かつ非WALと再確認した接続だけを排他モードにし、WAL設定とDDLの間も取得済みロックを保持する。WAL設定済みの空DBは通常の書込トランザクションで再初期化できる。いずれも成功・失敗・取消でロックを解放する。通常の認証・業務接続は従来どおりのReadWrite・外部キー有効で開く。空DBへの初期化に失敗した場合はDDL・初期データをロールバックし、WAL設定を保持した空DBを再初期化できる。SQLiteのネイティブなロック待ちはプロバイダーのタイムアウトで戻り、取消はその後も判定する。利用者のDBファイル・親ディレクトリの削除や、独自ロックファイルの作成は行わない。[検証](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db共通基盤の標準化工程1-b1)

## 構造検証の実行時点

[運用仕様](../../../deployment/api-operations.md#db初期化登録復旧コマンド)に従い、`DatabaseInitializer` の共通処理が、現行EFモデルから生成した期待DDLと `sqlite_schema` のキー・定義を初期化・ホスト起動・管理CLIで照合する。余分な構造も同じ照合で検出する。起動時は読み取り専用接続でHTTP待受け前に検証し、`initialize-db` は外部キー整合性も確認する。認証ルートの要求内構造照会は行わない。[テスト台帳](../../../../tests/README.md#認証apiの登録条件と認証id工程2-c)を参照。

## 既定値と初期値

工程1-B2で `AspNetUsers.is_enabled` にマッピングした。C#とDBの既定値falseを維持し、管理者の招待作成と登録完了による有効化を実SQLiteで検証する。その他の独自列の初期値はC#側で設定する。[共通DB仕様](../common.md#既定値と初期値)

## 索引の構成

[共通DB仕様](../common.md#索引の構成)に従い、標準認証モデルの索引を維持する。独自認証表のPK・FK・一意索引と実際の検索条件を生成スキーマで照合し、特に登録コードの部分一意索引が未消費・未取消の行だけに適用され、全行のFK検索や失効処理に必要な索引を誤って重複扱いしないことを確認する。自己登録成功件数の索引は工程2-Cで専用表とともに廃止した。

## UUIDの保存形式

[共通DB仕様](../common.md#uuidの保存)とDEC-515に従い、工程2-Cで全発行経路をUUID v4へ統一した。Identityの認証ID・参照列・照合パラメーターは採用版のMicrosoft.Data.SqliteのGuidバインドに揃えた大文字D形式。APIの小文字D形式とは境界で変換する。その他の標準識別子は維持する。

## UTC日時の保存

工程1-B3で、独自認証モデルのUTC列はSQLite標準日時で保存し、EFで読み込むときに `DateTimeKind.Utc` を設定する。小数秒とNULLを保持する。Identity・OpenIddictの標準モデルおよびセッション期限・本人確認判定は維持する。[共通DB仕様](../common.md#日付時刻日時の保存)

参照コード: [ApiDbContext](../../../../src/Monetail.Api/Persistence/ApiDbContext.cs)、[認証モデル](../../../../src/Monetail.Authentication)、[管理メモ](../../../../src/Monetail.Authentication/Accounts/AccountAdminNote.cs)。認証ライブラリへの移行は[API構成](../../../architecture/api.md#認証ライブラリとdb)を参照する。検証は[テスト台帳](../../../../tests/README.md#認証apiの登録条件と認証id工程2-c)を参照。
