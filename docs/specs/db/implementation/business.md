# 業務DBの実装差分

[DB仕様の入口](../README.md#業務db) · [API実装台帳](../../api/README.md)

## 家計簿・人物・参加者・招待

- [家計簿DB](../features/ledgers.md)・[参加者DB](../features/members.md)：現行LedgerModelでは `ledger_navigation.last_opened_ledger_id` が必須で、`order_revision` と `ledger_members.display_order` の明示マッピングがない。確定済みのNULL許容、管理行の必要時初期化、参加0件時の保持、順位値、一覧順序版の原子的な更新、家計簿削除時の最終選択NULL化を実装する。既存LedgerNavigationTestsの作成時選択更新等の期待値を確定APIに整合させる。APIの差分と検証条件は[家計簿API実装台帳](../../api/implementation/ledger-management.md#家計簿apiの未対応差分)を参照する。
- [人物DB](../features/persons.md)：現行LedgerModelの人物表には表示順の非負CHECKがなく、その構成を維持する。C#の採番時に上限を確認し、上限時の書込拒否・ロールバックを検証する。[API実装台帳](../../api/implementation/masters.md)を参照する。人物・参加者の複合FK、一意性、NULL許容、参照中削除制限と版の独立性を維持する。
- 家計簿招待のハッシュ保存差分は[ハッシュの保存形式](#ハッシュの保存形式)を参照する。上記は現行EFマッピング・既存仕様・API実装台帳の静的照合であり、生成スキーマ・実行テストは未実施。

## 科目・支払方法・共通税率

- [科目DB](../features/categories.md)：現行LedgerCategoryModelの自身ID列・名前長CHECK・明示BINARY設定は後述の共通差分に従う。収支区分・期間・表示順の業務契約・一意性・FKを維持する。
- [支払方法DB](../features/payment-methods.md)：has_valuation列と真偽値CHECKを追加する。自身ID列の統一、明示BINARY・所有者不変トリガーの廃止は共通差分に従う。所有者別順序版・参照制約を維持する。
- [共通税率DB](../features/tax-rates.md)：現行TaxModelの初期4区分、期間CHECK、ExemptのNULL制約、期間索引を維持する。日付形式CHECKと重複防止トリガーは後述の共通差分に従う。全履歴同期の整合性・NULLと0の区別・無変更時の版保持を検証する。
- API差分は[マスタAPI実装台帳](../../api/implementation/masters.md)を参照する。静的照合のみで、生成スキーマ・実行検証は未実施。

## レシート

- DEC-512：明細の `unit_discount_amount` を[レシートDB](../features/receipts.md#ledger_receipt_details)の `discount_amount` へ置き換え、INTEGER NOT NULL・符号付きInt32のCHECKを維持する。EFモデル・構造検証・新規DB初期化・スキーマテストを整合させる。既存データと再送記録の扱いは[移行境界](../../../migration/data-calculation-audit.md#金額値引への変更に伴う移行境界dec-512)を参照。

[レシートDB](../features/receipts.md)に従い、現行LedgerReceiptModelの4表、複合PK/FK、グループの一意性、整数・周期制約、日時・明細順索引を維持する。仮登録列と0/1 CHECKを追加し、自身ID列、列挙値、日時マッピング、入力形式CHECK、親子FKの削除動作を後述の共通差分に従って変更する。[レシートAPI実装台帳](../../api/implementation/transactions.md)の確定契約との差分も確認する。

- 追加索引候補 (ledger_id, payment_method_id, transaction_at, id) は未採用。現行ReceiptSchemaTestsの日時・ID降順の実行計画確認を維持し、月指定全件取得と全期間ページング、支払方法等の絞り込みで必要性を計測後に判断する。追加を確定扱いしない。
- ReceiptSchemaTestsの4表・列一覧、家計簿間FK拒否、一意性、NULL・金額・列挙・周期、旧形式CHECK・表示順CHECKの廃止、子の削除制約、Decimal精度、版競合、原子性、初期化・構造検証を確定契約に合わせる。CASCADE化後は明細移動時のID・対象人物保持とマスタ削除制限も検証する。
- 旧版からの業務データ引継ぎ、旧totalのNULLの個別対応、保存済み空文字の物理的な是正は別途確認する。既存DBを読取・起動時に自動変換しない。現行モデルと関連テストの静的照合のみで、実DB検証は未実施。

## 振替

[振替DB](../features/transfers.md)に従い、現行LedgerTransferModelの13列・複合PK・5本のRESTRICT FK・一覧索引、元先相違と正整数金額のCHECKを維持する。自身ID列・UUID・日時マッピング・制約名・入力形式CHECKは後述の共通差分に従う。入力検証は振替APIで維持する。

- TransferSchemaTestsの列・型・PK・NULL・金額境界・FK・元先相違・一覧の降順実行計画・初期化・ロールバック・構造検証を確定契約に合わせる。旧文字列CHECKの直接SQL拒否を期待する検証はAPI側の入力検証に整合させる。APIの版・監査・成功再送記録の原子性と無変更時の維持は[振替API実装台帳](../../api/implementation/transactions.md)を参照する。
- 人物・支払方法・名称候補・補完検索のための追加索引は未採用。必要性は実行計画と代表データでの測定後に判断する。金額のInt64化、追加列・型・制約の変更は未承認であり、現行確定範囲に含めない。
- 旧データの変換・保存済み空文字の物理的な是正は別途確認する。既存DBを読取・起動時に自動変換しない。現行モデル・関連テストの静的照合のみで、生成スキーマ・実行検証は未実施。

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

[業務成功再送記録DB](../features/operations.md)に従い、現行OperationRequest・LedgerModelの6列、要求IDの単独PK、操作者の認証FK（RESTRICT）、結果IDの非FKを維持する。要求ハッシュのBLOB化は次節に従う。ReceiptManagement等の生SQL、EF経由の照合・登録、初期化と構造検証も対象とする。

- 操作者・操作種別・対象範囲・正規化済み入力の照合、同一要求の並行再送、不一致再使用、無変更成功、対象削除後の再送、認可、業務変更との原子的確定・ロールバックを関連APIテストで検証する。対象操作と再送応答は[共通再送契約](../../api/common/retries.md)および個別APIに従う。
- 未実装の残高・支払メモ一括書込も共通表を使用し、家計簿IDを結果IDに保持する。認証側の再送表は統合しない。
- 現行モデル・照合処理の静的確認のみで、生成スキーマ・実行検証は未実施。

## ハッシュの保存形式

- [業務再送記録](../features/operations.md)の `operation_requests.request_hash` は[OperationRequest](../../../../src/Monetail.Api/Features/Monetail/Operations/OperationRequest.cs)と[LedgerModel](../../../../src/Monetail.Api/Features/Monetail/Ledgers/LedgerModel.cs)で現在string/TEXT。SHA-256の16進数化を廃止し、[共通DB仕様](../common.md#ハッシュの保存)の32バイトBLOBに変更する。照合時は参照同一性ではなくバイト列の値の一致を使う。成功再送の同一性・不一致再使用・原子性のテストを維持する。
- [家計簿招待DB](../features/invitations.md)の `ledger_invitations.token_hash` も同じ形式に従う。現行LedgerModelは平文 `token` の一意索引を使用しているため、BLOBハッシュへの変更、発行時のみURL返却、照合・再送・再発行の整合を確認する。API・Client側の差分は[招待トークンの保存保護](../../api/implementation/ledger-management.md#家計簿招待トークンの保存保護dec-426432)を参照する。関連実装の全経路・実DB検証は未実施。
- 初期化・構造検証・関連テストを新しい物理仕様に整合させる。正式リリース前のMigrationや既存DBの自動変換は行わない。

## 主キー・外部キーの列名

[共通DB仕様](../common.md#主キー外部キーの列名)に従い、人物・科目・支払方法・レシート・科目グループ・明細・振替・残高の自身のID列を `id` に揃える。参照元の列名は維持し、EFマッピング・複合PK/FK・索引・CHECK・トリガー・生SQL・初期化・構造検証・テストの参照先を照合する。APIのID項目、ID生成、一意性の範囲、家計簿分離、既存の参照制約・並び順を変更しない。要求IDや関連表の意味を示すキー名は維持する。実DB検証は未実施。

## 制約名・索引名・トリガー名

[共通DB仕様](../common.md#制約名索引名トリガー名)に従い、現行の明示的な `CK_` 名を `ck_` に揃え、その他の明示名も同規則で照合する。LedgerModel・LedgerCategoryModel・LedgerReceiptModel・LedgerTransferModel・TaxModel等のCHECK、明示索引、初期化時のトリガー、構造検証・生SQL・関連テストを整合させる。自動生成名は維持し、制約・索引・トリガーの意味・構成は変更しない。実DB検証は未実施。

## DB初期化・接続設定

Migrationの先行整備と検証は、認証・業務で共有する[設計時実行環境の実装差分](auth.md#migrationの設計時実行環境認証業務共通)に集約する。

[DB初期化・運用](../../../deployment/api-operations.md#db初期化登録復旧コマンド)に従い、認証側と共通の標準スキーマ生成経路で業務表・確定済み初期マスタを作成する。税区分の初期データと税率履歴0件、FK有効、独自トリガーなし、初期化・再実行・並行実行・失敗時ロールバック、既存DBの非変更と構造検証を確認する。具体的な初期化方式の検証は[認証DB実装差分](auth.md#db初期化接続設定)を参照する。実DB検証は未実施。

## 構造検証の実行時点

[DB初期化・運用](../../../deployment/api-operations.md#db初期化登録復旧コマンド)に従い、業務表・税区分の初期マスタもホストの起動時検証に含める。税率同期CLIのトランザクション内の検証は維持し、通常APIの要求内で構造を再検証しない。起動・初期化の検証方式は[認証DB実装差分](auth.md#構造検証の実行時点)を参照する。実行検証は未実施。

## 既定値と初期値

[共通DB仕様](../common.md#既定値と初期値)に従い、業務列の初期値・採番をC#の作成処理で設定し、重複するDB DEFAULTを設けない。現行の主要EFモデルには独自列の明示的なDEFAULTを確認していない。未実装の仮登録・評価額属性を含む各列の初期値、NULL、UUID生成版・更新版・順序版、日時、API省略時の意味、確定済み初期マスタデータを照合し、生成スキーマと登録・更新時の保存値を検証する。実DB検証は未実施。

## 更新版・順序版の生成と照合

[共通DB仕様](../common.md#更新版順序版の生成と照合)に従い、各操作で更新対象の版を明示的に生成する。現行LedgerModel・LedgerCategoryModel・LedgerReceiptModel・LedgerTransferModelにはConcurrency Tokenの設定があり、一部の順序版には設定がない。標準のConcurrency Tokenと書込トランザクションを利用し、要求版の照合対象・無変更・行版と順序版の独立性を各API契約に合わせる。LedgerModelのpeople_order_revisionに設定されているConcurrency Tokenを含め、順序版の一律設定を見直す。行更新版の照合が不要な順序操作等では、変更列と照合条件を操作単位に限定する。必要な場合は標準のExecuteUpdate等を使い、影響行数、追跡状態との不整合・古い値による上書きの防止を確認する。家計簿名編集と人物・科目順序変更、人物属性編集と支払方法順序変更、各マスタ属性編集とその並び替え、家計簿一覧順序変更と最終選択保存について、無関係な版の変化で競合を返さず、対象版の不一致は無変更操作も含め確定API契約に従って拒否することを検証する。親の版を更新する子変更・集合変更、同時書込、版競合時の最新情報と認可、成功再送記録の原子性、ロールバック、未実装機能の版管理を実SQLiteで確認する。版の一律自動生成は追加しない。実行検証は未実施。

## 文字列の照合順序

[共通DB仕様](../common.md#文字列の照合順序)に従い、LedgerModelの人物・支払方法とLedgerCategoryModelの科目の `UseCollation("BINARY")` を廃止し、その他の冗長な明示設定も照合する。DatabaseSchema.CreateAsyncのEF生成DDL中のBINARYの引用符を置換する互換処理を除去し、初期化・構造検証・関連テストを整合させる。既存DBの自動変換は行わない。生成スキーマ・索引の照合順序、同名登録の拒否・大小文字／全半角／Unicode正規化差の区別、検索用正規化、履歴の完全一致・重複除去、ID・日時の並び順・カーソルを実SQLiteで検証する。標準認証モデルは変更しない。実DB検証は未実施。

## 索引の構成

[共通DB仕様](../common.md#索引の構成)に従い、現行LedgerModel・LedgerCategoryModel・LedgerReceiptModel・LedgerTransferModel・TaxModelの明示索引とEF規約・PK/UNIQUEによる生成索引を実SQLiteで照合する。家計簿単位・所有者単位・子FK・明細の表示順・日時順・税率期間・参照中削除の検索、残高・支払メモの未実装テーブルを含め、実際のクエリに対する重複・不足を評価する。確定済み一意性と一覧順・カーソルの契約を維持する。個別の追加・削減は実行計画と代表データでの測定後に決定する。生成スキーマ・性能測定は未実施。

## UUIDの保存形式

現行のN形式等を[共通DB仕様](../common.md#uuidの保存)のTEXT・D形式へ統一する。業務ID・更新版・順序版・要求ID・結果ID（UUIDを保持する場合）・認証ID参照を対象とする。PK/FKと照合パラメーターの大小文字を一致させ、標準Guidマッピング、SQLiteの文字列比較・索引を利用する。UUID値・生成版・同値入力・再送・更新版照合・同日時/同順位のID順・キーセットページングを維持し、実生成スキーマとSQL・実行計画で検証する。既存DBの自動変換やMigrationは追加しない。

## 日付・日時の保存

[共通DB仕様](../common.md#日付時刻日時の保存)に従い、レシート・振替の取引日時の独自T区切り変換を標準DateTimeマッピングに置換する。暦日とUTC監査日時の標準マッピング、読取時のKind、秒精度の取引日時、UTC日時の保存精度を確認する。期間・税率・月次集計、日付絞り込み、日時順・同日時ID順・カーソルによるページング、再送・無変更・監査情報の契約を維持する。EFが生成するSQL・実行計画、実生成スキーマ・初期化を検証する。

## 独自トリガーの廃止

[共通DB仕様](../common.md#独自トリガー)に従い、DatabaseSchema.Triggersに定義されている `trg_ledger_payment_methods_owner_immutable`、`trg_tax_rate_history_overlap_insert`、`trg_tax_rate_history_overlap_update` を廃止し、生成DDL・初期化・構造検証・テストから独自トリガーを除く。支払方法の所有者変更はAPIの入力・更新項目とC#モデルで防ぎ、所有者別認可・並び順・版・FKは維持する。TaxRateSyncRow.Validate / TaxRateSync の現行全履歴検証と書込権確保後の最新状態の検証を維持し、同期CLIの期間境界・終了なし・同時apply・削除許可・無変更・失敗時ロールバックを確認する。直接SQLによる所有者変更・期間重複の拒否を期待するトリガーテストは新しい責務へ置き換え、その他のDB制約テストは維持する。空DB初期化で独自トリガーが存在しないことを確認し、既存DBの自動更新は行わない。実DB検証は未実施。

## 外部キーの削除動作

[共通DB仕様](../common.md#外部キーの削除動作)と[レシートDB](../features/receipts.md#保存削除時の整合性)に従い、現行LedgerReceiptModelのグループ→レシート、明細→グループ、明細対象人物→明細の3本のRESTRICTをCASCADEへ変更する。他のFKは維持する。DELETEの手動子削除を整理し、PUTの既存明細移動では新規・既存移動先へのFK更新を不要な元グループ削除より先にDBへ反映する。EF Coreの追跡・連鎖削除による誤削除を防ぎ、移動時の明細ID・維持対象人物の保持、不要な子の削除、他家計簿・マスタ・認証アカウントの保護、原子的な更新版・成功再送記録・ロールバック、初期化・構造検証を実SQLiteで確認する。現行実装との差分であり実DB検証は未実施。

## CHECK制約と入力検証

[共通DB仕様](../common.md#check制約と入力検証)に従い、LedgerCategoryModelの名前長、LedgerReceiptModelの取引日時書式・実在日（T区切りのGLOB/strftimeを含む）と親・グループ・明細のメモ、LedgerTransferModelの名前・メモ、TaxModelの開始日・終了日の書式・実在日を検証するCHECKを除去する。その他のモデル・初期化・構造検証も照合する。表示順のCHECK（LedgerCategoryModelの CK_ledger_categories_order、LedgerModelの CK_ledger_payment_methods_display_order、LedgerReceiptModelの CK_ledger_receipt_details_order）を廃止し、人物・参加者にも追加しない。順位値の型マッピング・採番・上限時の拒否・並び順・索引・順序版は維持する。表示順以外の確定済み整合性CHECKは維持し、未実装の確定済みCHECKも各DB正本に従う。API・CLIの入力形式の拒否、NULL・値域・列挙値・期間・組み合わせ・FK等のDB制約、標準日時マッピングでの保存、初期化・構造検証・関連テストを確認する。現行の直接SQLによる入力形式拒否を期待するテストは新しい責務に整合させる。実DB検証は未実施。

## 数値・真偽値の保存

[共通DB仕様](../common.md#数値真偽値の保存)の標準マッピングを使用する。現行のLedgerReceiptModel・TaxModel・LedgerTransferModelで税率・率値引のTEXT、整数値の制約等を確認した。数値型・値域、非課税NULLと課税0%、無変更判定・要求同一性・計算精度を維持し、独自のDecimal表記変換が残る場合は整理する。採用版の標準マッピング、生成スキーマ、Decimalの同値比較・精度境界・末尾ゼロ、Int32/Int64境界と真偽値、確定済みDB制約の実行検証は未実施。残高・評価額等の未実装項目も同じ共通仕様に従う。

## 列挙型の保存

[共通DB仕様](../common.md#列挙型の保存)に従い、参加者のrole、科目のincome_expense、レシートのtax_inclusion_mode・tax_rounding_mode・recurrence_unit、明細のexpense_type・occurrence_typeを型付きenum/TEXTに揃える。現行LedgerCategoryModelはIncomeExpenseKindの標準文字列変換、LedgerModelはroleの文字列CHECK、LedgerReceiptModelは税込税抜の整数および他の文字列CHECKを持つ。税込税抜と端数方式の保存をInclusive/Exclusive、Floor/HalfUpへ揃え、各列のCHECK、型、クエリを整合させる。APIの文字列契約・認可・計算・NULL規則・並び順・再送を維持する。採用版のマッピングと実DB検証は未実施。

業務DB全体の詳細照合、生成スキーマ・実行検証は未実施。
