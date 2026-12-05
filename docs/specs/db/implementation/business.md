# 業務DBの実装差分

[DB仕様の入口](../README.md#業務db) · [API実装台帳](../../api/README.md)

## 家計簿・人物・参加者・招待

- [家計簿DB](../features/ledgers.md)・[参加者DB](../features/members.md)：現行LedgerModelでは `ledger_navigation.last_opened_ledger_id` が必須で、`order_revision` と `ledger_members.display_order` の明示マッピングがない。確定済みのNULL許容、管理行の必要時初期化、参加0件時の保持、順位値、一覧順序版の原子的な更新、家計簿削除時の最終選択NULL化を実装する。既存LedgerNavigationTestsの作成時選択更新等の期待値を確定APIに整合させる。APIの差分と検証条件は[家計簿API実装台帳](../../api/implementation/ledger-management.md#家計簿apiの未対応差分)を参照する。
- [人物DB](../features/persons.md)：現行LedgerModelの人物表には表示順の非負CHECKがなく、その構成を維持する。C#の採番時に上限を確認し、上限時の書込拒否・ロールバックを検証する。[API実装台帳](../../api/implementation/masters.md)を参照する。人物・参加者の複合FK、一意性、NULL許容、参照中削除制限と版の独立性を維持する。
- 家計簿招待のハッシュ保存差分は[ハッシュの保存形式](#ハッシュの保存形式)を参照する。上記は現行EFマッピング・既存仕様・API実装台帳の静的照合であり、生成スキーマ・実行テストは未実施。

## 科目・支払方法・共通税率

- [科目DB](../features/categories.md)：現行LedgerCategoryModelの名前長CHECKの廃止は[実装済み](#check制約と入力検証)。収支区分・期間・表示順の業務契約・一意性・FKを維持する。
- [支払方法DB](../features/payment-methods.md)：has_valuation列と真偽値CHECKを追加する。自身ID列の統一は[実装済み](#主キー外部キーの列名)。所有者別順序版・参照制約を維持する。
- [共通税率DB](../features/tax-rates.md)：現行TaxModelの初期4区分、期間CHECK、ExemptのNULL制約、期間索引を維持する。日付形式CHECKの廃止は[実装済み](#check制約と入力検証)。既存の重複防止トリガーの廃止は[実装済み](#独自トリガーの廃止)。全履歴同期の整合性・NULLと0の区別・無変更時の版保持を検証する。
- API差分は[マスタAPI実装台帳](../../api/implementation/masters.md)を参照する。工程1-B1で実行した共通基盤の検証は[テスト台帳](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db共通基盤の標準化工程1-b1)を参照する。

## レシート

- DEC-512：明細の `unit_discount_amount` を[レシートDB](../features/receipts.md#ledger_receipt_details)の `discount_amount` へ置き換え、INTEGER NOT NULL・符号付きInt32のCHECKを維持する。EFモデル・構造検証・新規DB初期化・スキーマテストを整合させる。既存データと再送記録の扱いは[移行境界](../../../migration/data-calculation-audit.md#金額値引への変更に伴う移行境界dec-512)を参照。

[レシートDB](../features/receipts.md)に従い、現行LedgerReceiptModelの4表、複合PK/FK、グループの一意性、整数・周期制約、日時・明細順索引を維持する。仮登録列と0/1 CHECKを追加し、親子FKの削除動作を変更する。列挙値・日時・入力形式CHECKは工程1-B3で対応した。[レシートAPI実装台帳](../../api/implementation/transactions.md)の確定契約との差分も確認する。

- 追加索引候補 (ledger_id, payment_method_id, transaction_at, id) は未採用。現行ReceiptSchemaTestsの日時・ID降順の実行計画確認を維持し、月指定全件取得と全期間ページング、支払方法等の絞り込みで必要性を計測後に判断する。追加を確定扱いしない。
- ReceiptSchemaTestsの4表・列一覧、家計簿間FK拒否、一意性、NULL・金額・列挙・周期、子の削除制約、Decimal精度、版競合、原子性、初期化・構造検証を確定契約に合わせる。CASCADE化後は明細移動時のID・対象人物保持とマスタ削除制限も検証する。
- 旧版からの業務データ引継ぎ、旧totalのNULLの個別対応、保存済み空文字の物理的な是正は別途確認する。既存DBを読取・起動時に自動変換しない。保存形式の検証結果は[テスト台帳](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db保存形式の標準化工程1-b3)を参照する。

## 振替

[振替DB](../features/transfers.md)に従い、現行LedgerTransferModelの13列・複合PK・5本のRESTRICT FK・一覧索引、元先相違と正整数金額のCHECKを維持する。UUID・日時マッピング・入力形式CHECKは工程1-B3で対応した。入力検証は振替APIが担当する。

- TransferSchemaTestsの列・型・PK・NULL・金額境界・FK・元先相違・一覧の降順実行計画・初期化・ロールバック・構造検証を確定契約に合わせる。文字列形式はAPIで検証する。APIの版・監査・成功再送記録の原子性と無変更時の維持は[振替API実装台帳](../../api/implementation/transactions.md)を参照する。
- 人物・支払方法・名称候補・補完検索のための追加索引は未採用。必要性は実行計画と代表データでの測定後に判断する。金額のInt64化、追加列・型・制約の変更は未承認であり、現行確定範囲に含めない。
- 旧データの変換・保存済み空文字の物理的な是正は別途確認する。既存DBを読取・起動時に自動変換しない。保存形式の検証結果は[テスト台帳](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db保存形式の標準化工程1-b3)を参照する。

## 残高・推算残高

[残高DB](../features/balances.md)のledger_balancesは未実装。現行ApiDbContextには対応モデル登録がない。12列、複合PK、4本のRESTRICT FK、日付・支払方法の一意制約、NULLと整数格納のCHECK、版・監査・初期化を実装する。支払方法の評価額属性、人物・支払方法との相互整合性も対象とする。

- 追加索引は先回りせず、日付単位一覧、支払方法別の基準残高検索、取引一括取得の実行計画・代表データで判断する。
- 一意制約の配列順適用、全件ロールバック、同一要求再送、無変更時の版・監査保持、同じ読取スナップショット、Int64境界、NULLと0、推算時の途中オーバーフロー、FK・CHECK・初期化・構造検証を実SQLiteで確認する。API・性能検証の詳細は[残高・推算残高API実装台帳](../../api/implementation/balances.md#残高推算残高の実装工程と検証)を参照する。
- 旧版データから評価額属性を推定しない。実データの引継ぎは別工程とする。既存DBの自動更新・Migration追加は行わない。現行モデル登録の静的確認のみで、実行検証は未実施。

## 支払メモ

[支払メモDB](../features/payment-memos.md)のledger_payment_memosは未実装。現行ApiDbContextには対応モデル登録がない。9列・複合PK・4本のRESTRICT FK・確認日とメモの両NULLを拒否するCHECK・版・監査・初期化を実装する。

- 同一家計簿内の参照、参照中削除の拒否、未来日・有効期間外の保存と期間変更時の保持、両NULLによる削除、削除後の再登録、実変更・無変更の版と監査、複数行の原子性、同一要求再送と現在一覧、他の保存データ・版・順序の非変更を実SQLiteで確認する。
- PK・FKに必要な索引を基本とし、追加索引は代表データと実行計画で必要性を確認する。API側の検証詳細は[支払メモAPI実装台帳](../../api/implementation/balances.md#支払メモの実装工程と検証)を参照する。
- 現行モデル登録の静的確認のみで、生成スキーマ・実行検証は未実施。

## 業務成功再送記録

[業務成功再送記録DB](../features/operations.md)に従い、現行OperationRequest・LedgerModelの6列、要求IDの単独PK、操作者の認証FK（RESTRICT）、結果IDの非FKを維持する。要求ハッシュのBLOB化は[実装済み](#ハッシュの保存形式)。

- 操作者・操作種別・対象範囲・正規化済み入力の照合、同一要求の並行再送、不一致再使用、無変更成功、対象削除後の再送、認可、業務変更との原子的確定・ロールバックを関連APIテストで検証する。対象操作と再送応答は[共通再送契約](../../api/common/retries.md)および個別APIに従う。
- 未実装の残高・支払メモ一括書込も共通表を使用し、家計簿IDを結果IDに保持する。認証側の再送表は統合しない。
- 実装済み操作の保存・再送検証は[テスト台帳](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db保存形式の標準化工程1-b3)を参照する。

## ハッシュの保存形式

- 工程1-B3で、[業務再送記録](../features/operations.md)の `operation_requests.request_hash` をSHA-256の32バイトBLOBに変更した。バイト列の値で照合し、EF経由と無変更時の条件付きINSERTで同じバイナリ値を保存する。[検証](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db保存形式の標準化工程1-b3)
- [家計簿招待DB](../features/invitations.md)の `ledger_invitations.token_hash` も同じ形式に従う。現行LedgerModelは平文 `token` の一意索引を使用しているため、BLOBハッシュへの変更、発行時のみURL返却、照合・再送・再発行の整合を確認する。API・Client側の差分は[招待トークンの保存保護](../../api/implementation/ledger-management.md#家計簿招待トークンの保存保護dec-426432)を参照する。関連実装の全経路・実DB検証は未実施。
- 初期化・構造検証・関連テストを新しい物理仕様に整合させる。正式リリース前のMigrationや既存DBの自動変換は行わない。

## 主キー・外部キーの列名

工程1-B2で、人物・科目・支払方法・レシート・科目グループ・明細・振替の自身ID列を `id` に統一した。複合PKの構成と参照元の列名を維持し、複合FKの参照先と一覧・履歴検索・保存確認の生SQLを新しい物理名に揃えた。要求IDと関連表のキー名はその意味を維持する。残高は[未実装](#残高推算残高)。[共通DB仕様](../common.md#主キー外部キーの列名) · [検証](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db物理名の統一工程1-b2)

## 制約名・索引名・トリガー名

工程1-B2で、明示的なCHECK制約の接頭辞を `ck_` に揃えた。明示索引は既存名で命名規則を満たす。EF Coreの自動命名規則と、制約・索引の列構成、条件、一意性を維持した。既存の科目・支払方法の一意違反識別が参照する表名・列名も維持した。[共通DB仕様](../common.md#制約名索引名トリガー名) · [検証](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db物理名の統一工程1-b2)

## DB初期化・接続設定

Migrationの先行整備と検証は、認証・業務で共有する[設計時実行環境の実装差分](auth.md#migrationの設計時実行環境認証業務共通)に集約する。

工程1-B1で業務表も[認証DBと同じ初期化経路](auth.md#db初期化接続設定)で作成する。税区分4件を作成し、税率履歴は0件とする。

## 構造検証の実行時点

[DB初期化・運用](../../../deployment/api-operations.md#db初期化登録復旧コマンド)に従い、業務表・税区分の初期マスタもホストの起動時検証に含める。税率同期CLIのトランザクション内の検証は維持し、通常APIの要求内で構造を再検証しない。起動・初期化の検証方式は[認証DB実装差分](auth.md#構造検証の実行時点)を参照する。実行検証は未実施。

## 既定値と初期値

[共通DB仕様](../common.md#既定値と初期値)に従い、業務列の初期値・採番をC#の作成処理で設定し、重複するDB DEFAULTを設けない。現行の主要EFモデルには独自列の明示的なDEFAULTを確認していない。未実装の仮登録・評価額属性を含む各列の初期値、NULL、UUID生成版・更新版・順序版、日時、API省略時の意味、確定済み初期マスタデータを照合し、生成スキーマと登録・更新時の保存値を検証する。実DB検証は未実施。

## 更新版・順序版の生成と照合

[共通DB仕様](../common.md#更新版順序版の生成と照合)に従い、各操作で更新対象の版を明示的に生成する。現行LedgerModel・LedgerCategoryModel・LedgerReceiptModel・LedgerTransferModelにはConcurrency Tokenの設定があり、一部の順序版には設定がない。標準のConcurrency Tokenと書込トランザクションを利用し、要求版の照合対象・無変更・行版と順序版の独立性を各API契約に合わせる。LedgerModelのpeople_order_revisionに設定されているConcurrency Tokenを含め、順序版の一律設定を見直す。行更新版の照合が不要な順序操作等では、変更列と照合条件を操作単位に限定する。必要な場合は標準のExecuteUpdate等を使い、影響行数、追跡状態との不整合・古い値による上書きの防止を確認する。家計簿名編集と人物・科目順序変更、人物属性編集と支払方法順序変更、各マスタ属性編集とその並び替え、家計簿一覧順序変更と最終選択保存について、無関係な版の変化で競合を返さず、対象版の不一致は無変更操作も含め確定API契約に従って拒否することを検証する。親の版を更新する子変更・集合変更、同時書込、版競合時の最新情報と認可、成功再送記録の原子性、ロールバック、未実装機能の版管理を実SQLiteで確認する。版の一律自動生成は追加しない。実行検証は未実施。

## 文字列の照合順序

工程1-B1で、人物・科目・支払方法の名前列にあった冗長な `UseCollation("BINARY")` と生成DDLの書換を廃止した。SQLite既定のBINARY照合を使用し、検索・並び順の既存クエリは維持する。実SQLiteで索引の照合順序を確認し、NOCASEへ変更された構造は修復せず拒否する。[共通DB仕様](../common.md#文字列の照合順序)

## 索引の構成

[共通DB仕様](../common.md#索引の構成)に従い、現行LedgerModel・LedgerCategoryModel・LedgerReceiptModel・LedgerTransferModel・TaxModelの明示索引とEF規約・PK/UNIQUEによる生成索引を実SQLiteで照合する。家計簿単位・所有者単位・子FK・明細の表示順・日時順・税率期間・参照中削除の検索、残高・支払メモの未実装テーブルを含め、実際のクエリに対する重複・不足を評価する。確定済み一意性と一覧順・カーソルの契約を維持する。個別の追加・削減は実行計画と代表データでの測定後に決定する。生成スキーマ・性能測定は未実施。

## UUIDの保存形式

工程1-B3で、業務ID・更新版・順序版・業務要求IDと結果IDをC#のGuidとSQLiteの標準D形式TEXTに統一した。Sqliteの標準バインドによる大文字DでPK・FK・照合を揃え、既存のAPI入出力と保護カーソルの形式を保つ。認証IDとその参照列の移行は[認証側の後続工程](auth.md#uuidの保存形式)で扱う。[共通DB仕様](../common.md#uuidの保存)

## 日付・日時の保存

工程1-B3で、取引日時を標準SQLiteマッピングの空白区切り・秒精度で保存し、一覧の月境界とカーソル比較にも同じDateTimeのバインドを使う。暦日はDateOnly、UTC監査値はDateTimeの標準マッピングで保存し、EFの読取時にUTCのKindを設定する。取引日時はUnspecifiedを維持する。税率CLIの暦日・Decimalも型付きパラメーターで保存する。[共通DB仕様](../common.md#日付時刻日時の保存)

## 独自トリガーの廃止

工程1-B1で、支払方法の所有者不変と税率履歴の挿入・更新時の重複を検査していた独自トリガー3本を新規構造から除外した。支払方法の所有者はAPIの更新項目に含めず、C#モデルでは初期化時のみ設定できる。税率履歴の同期CLIは全履歴を検証し、書込権を得た後にも既存値と希望値の期間を検証する。実SQLiteと正規書込経路の確認は[テスト台帳](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db共通基盤の標準化工程1-b1)を参照する。[共通DB仕様](../common.md#独自トリガー)

## 外部キーの削除動作

[共通DB仕様](../common.md#外部キーの削除動作)と[レシートDB](../features/receipts.md#保存削除時の整合性)に従い、現行LedgerReceiptModelのグループ→レシート、明細→グループ、明細対象人物→明細の3本のRESTRICTをCASCADEへ変更する。他のFKは維持する。DELETEの手動子削除を整理し、PUTの既存明細移動では新規・既存移動先へのFK更新を不要な元グループ削除より先にDBへ反映する。EF Coreの追跡・連鎖削除による誤削除を防ぎ、移動時の明細ID・維持対象人物の保持、不要な子の削除、他家計簿・マスタ・認証アカウントの保護、原子的な更新版・成功再送記録・ロールバック、初期化・構造検証を実SQLiteで確認する。現行実装との差分であり実DB検証は未実施。

## CHECK制約と入力検証

工程1-B3で、科目名、レシートの取引日時書式と各階層のメモ、振替名・メモ、税率履歴の暦日書式、および科目・支払方法・レシート明細の表示順CHECKを廃止した。APIとCLIが入力を検証する。NOT NULL・FK・一意性・期間の順序・数量と金額の値域・列挙値・周期条件・振替元先の相違・非課税区分のNULLは引き続きDB制約で保証する。未実装の機能固有CHECKは各DB正本に従う。[共通DB仕様](../common.md#check制約と入力検証)

## 数値・真偽値の保存

工程1-B3で、現行列にSQLiteの標準型マッピングを使う。整数・真偽値はINTEGER、税率・率値引はDecimal/TEXTとし、税率同期も同じ形式で保存する。税率のNULLと0を区別し、同期時の数値同値・無変更行の保持を確認する。残高・評価額属性・仮登録列は各機能の後続工程に従う。[共通DB仕様](../common.md#数値真偽値の保存)

## 列挙型の保存

工程1-B3で、参加者の役割、科目の収支区分、レシートの税込税抜・端数方式・周期単位・費用区分・発生区分をenum/TEXTで保存した。税込税抜はInclusive/Exclusive、端数方式はFloor/HalfUp。既存APIの数値・文字列と計算入力には公開境界で変換する。[共通DB仕様](../common.md#列挙型の保存) · [検証](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#db保存形式の標準化工程1-b3)
