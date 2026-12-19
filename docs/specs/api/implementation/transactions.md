# API実装台帳：レシート・振替・履歴候補

[API仕様・実装台帳の入口](../README.md#3-機能別の実装状況契約参照先)。本書は現行実装との差分・検証事項を管理する。外部契約はリンク先の正本を参照し、未確認事項は実装済みと扱わない。 共通変更は[HTTP境界・通信](http.md)と[JSON・業務契約・再送](contracts.md)の対象箇所を確認する。

## 現行実装の概要

- **レシート**：一覧・詳細・書込・保存行focus、計算／検証・メモ正規化は実装済み。UUID・業務エラー・存在しないマスタID・未知／重複JSONキーの応答、所在地のNULL正規化・品名の空文字拒否・全階層のメモの100 UTF-16コード単位制限・税設定のAPI文字列列挙値への統一・月指定全件取得とfocus廃止、仮登録フラグ、Clientの権限再取得は未対応。保存用フリーテキストの共通契約への切替も未対応（DEC-383）。
- **レシート履歴候補・自動補完**：2 GETの処理は実装済み。URLのreceipts配下への変更、UUID・エラー形式・補完の空店名拒否・検索文字数制限の廃止・空候補除外・所在地追加・補完履歴の選定変更・補完の取引日クエリ廃止とClient整合が未対応
- **振替**：5操作を実装済み。UUID・業務エラー・再送・検証順・月全件取得・保存行復帰・マスタ不整合・検索用正規化の確定契約への切替が未対応。保存用フリーテキストの共通契約への切替も未対応（DEC-383）。
- **振替履歴**：名称候補・自動補完GETを実装済み。URL・検索語制限・検索用正規化・UUID・業務エラー・本人所有最新履歴の取得・Client期間判定への切替が未対応。

## 実装差分・検証事項

### レシート・履歴候補の確定契約との差分（利用者確認済み・2026-11-27以降）

- DEC-512対応済み：API・共有計算・Windows Clientは[明細全体の金額値引](../../business/features/receipts.md#明細の値引計算)を使う。旧版との計算対照用の24ケースは、JSONの旧単価値引を新版側のテストでだけ数量倍して照合する。旧Windows版の変更・データ移行・旧形式の受付は対象外。



- DEC-371・374の仮登録フラグは未実装。[レシートAPI](../features/receipts.md)・[DB](../../db/features/receipts.md)・[画面](../../winui/features/receipts.md)に従い、親の列とCHECK、POST／PUTの必須真偽値、一覧／詳細／409のlatest、Clientのモデル・送受信・編集状態・一覧表示を整合させる。欠落・null・型不正の400（`errors` のキーは `isProvisional`）、true／falseの往復、フラグだけの変更時の更新版更新・同値PUTの版保持、同一再送と異なるフラグによる422 `request_conflict`、通常登録と同じ認可・入力検証・金額計算・集計対象・原子性、履歴候補・自動補完への包含、流用登録で現在の編集値の仮登録状態をPOSTに反映することを検証する。既存DBと成功再送記録の互換性は実装前に確認し、必要なデータ是正は別途承認を得る。Migrationや既存DBの自動更新は行わない。仮登録の絞り込みおよび要確認一覧（仮登録、対象人物0人の明細を含むレシート等の抽出）は後続開発とし、今回のクエリ・専用API・警告専用フラグ／テーブルは追加しない。

- レシート／履歴APIのパス・本文・クエリのUUIDを共通契約に、応答とLocationを共通UUID契約に揃える。現行 `ReceiptPayload.cs`・`ReceiptEndpoints.cs`・`ReceiptHistoryEndpoints.cs`・`ReceiptListQuery.cs` 等はD形式を使用し、不正パスを400とする。Clientの送受信も整合させる。全桁ゼロの本文／クエリは400、パスは通常の認可・存在確認。DB形式は[共通DB仕様](../../db/common.md#uuidの保存)に従い、生成UUID版は維持。
- 業務エラー・503のProblem Details、未知・重複JSONキーの項目特定なし、入力エラーの `errors` の配列パスを検証する。現行の `permissions` と `reason` をレシート／履歴APIの契約から除き、PUTのマスタ不整合は400 master_changedへ変更する。Clientの403／404時の家計簿個別GET、入力保持・保存不可、[DEC-376のfield別マスタ再取得](../../winui/features/receipts.md#マスタ不整合による保存拒否)を整合させる。全対象fieldで該当マスタだけを再取得すること（paymentMethodIdは支払方法・人物の両方）、入力保持・自動保存なし、再取得失敗時の読み取り専用・明示再試行・成功後の編集復帰を検証する。現行の参照マスタ不存在404を400 invalid_inputへ変更（`errors` のキーは入力パス）。他家計簿の有無を漏らさず、対象レシート・既存子IDの不存在404は維持。 DEC-373に従い、全階層（段階4）の未知・重複JSONキーは項目の特定不要、定義済み項目の型不正・必須キー欠落は具体的な項目パスとする。関連テストで検証する。
- DEC-370に従い、月指定の一覧GETは件数制限なし・`nextCursor=null`、全期間は従来の100件カーソル取得とする。月指定での `cursor` は400 `invalid_input`（`errors` のキーは `cursor`）、廃止した `focusReceiptId` も未知クエリとして400とする。`ReceiptListQuery.cs`・`ReceiptListManagement.cs` のレシート専用focus分岐・SQLを除き、Clientのクエリ・応答検証（100件上限は全期間のみ）・保存行探索・focusの404復帰／先頭復帰UIを整理する。DEC-377に従い、保存成功後は取引月へ切り替え、不一致の人物・支払方法・店名条件だけ解除して月全件を取得し、対象IDを選択・表示する。一致条件の保持、共通キーワード解除時の振替側との同期、全期間から月指定への切替、失敗・競合・取消・結果不明時の条件保持を検証する。振替の月指定・保存行復帰の切替は下記の振替API差分を参照。月指定0件・100件超・300件超・64KiB超の応答、月境界、複合検索・同日時順、全期間の後続／不正カーソル、月指定のcursor拒否、保存行の選択・中断復帰・古い応答の破棄を検証する。月指定の件数・通信量の実測とClientの応答サイズ制限を確認し、追加の業務件数上限は設けない。
- DEC-369に従い、税設定のAPIの値を文字列列挙値 `Inclusive`／`Exclusive`・`Floor`／`HalfUp` に統一する。DBの保存はDEC-493の[共通DB仕様](../../db/common.md#列挙型の保存)に従い、`tax_inclusion_mode`のTEXT化と両列のCHECK、書込・詳細・競合・自動補完応答、Client DTO・画面・共通計算の型を整合させ、C#内部はenumを用いる。JSON数値・null・型不正は入力表現の検証で拒否し、文字列の未定義値は列挙値の業務検証で拒否し、大小文字違いは共通列挙値契約（DEC-443）に従い同値とする。自動補完の履歴なしのnullは維持する。4組の設定の往復・エラー優先順位・同値更新・再送・旧VBとの計算照合を検証し、計算式・期待金額は変更しない。旧Windows版は変更しない。既存新版DBの値変換と成功記録のハッシュ互換性は実装前に照合し、必要なデータ是正は別途確認する。正式リリース前のMigrationは追加しない。
- レシート・科目グループ・明細の各メモはDEC-368の上限を維持し、DEC-383の共通契約へ切り替える。上限超過の400 `invalid_input`（`memo`・`groups[i].memo`・`groups[i].details[j].memo`）、100/101 UTF-16単位・サロゲートペア・入力保持・原子性を検証する。
- 品名の必須値検証はDEC-367をDEC-383の正規化後の空判定に整合させる。`ReceiptValidation.cs` とClientの明細追加・更新に適用し、400 `invalid_input`（`groups[i].details[j].name`）と古い版との競合時の409を確認する。
- 所在地・メモの空文字とnullの同値、旧保存値の空文字のNULL応答は維持し、入力はDEC-383の共通契約へ切り替える。既存成功記録のハッシュとの互換性・無変更PUT・旧データの非自動更新を検証する。
- 成功済みPOST／PUT／DELETEの再送は現在の認証・参加・書込ロールと同一性だけを検証し、既存処理を繰り返さない。現行 `ReceiptManagement.cs` の再送分岐はこの方式。所有者変更・Viewer・参加喪失・対象削除後の成功再送、異内容の422（DEC-445）、成功記録と業務データの原子性を回帰確認する。
- 履歴候補・自動補完のURLを家計簿直下の `receipt-suggestions`・`receipt-autofill` から `receipts/suggestions`・`receipts/autofill` に変更する。`ReceiptHistoryEndpoints.cs`・Client・関連テストのURLを整合させる。詳細取得等との区別はUUIDルート制約を使用し、独自の分岐は追加しない。旧URLの互換ルートは設けない。振替履歴APIのURL変更は本書の振替API・振替履歴APIの未対応差分を参照。
- `ReceiptHistoryQuery.cs` の自動補完空店名を400へ、候補検索の空文字・空白のみを除外へ変更する。履歴候補検索・基本情報自動補完の `shopName`・`q` の100 UTF-16コード単位制限を廃止する。保存時の店名・所在地・品名の制限はDEC-383に従う。関連テストでは100単位超の検索語・店名が文字数だけを理由に400にならないことを確認する。DEC-364に従い、`ReceiptHistoryManagement.cs` の本人所有履歴は有効期間で絞らず最新1件を選び、その所在地を応答に追加する。DEC-366に従い、`ReceiptHistoryQuery.cs`・Clientの補完要求から `transactionDate` を廃止し、店名だけを受け付ける。APIでは書込ロールのみ選定後に判定し、Viewerなら支払方法だけ`null`とする。支払方法・所有人物の有効期間によるAPI側の絞り込み・判定を廃止する。Clientは取得済みマスタと適用時の取引日で両者の有効期間を確認し、不適合・マスタ不明なら補完しない。古い有効な支払方法へフォールバックせず、保存時の最新マスタ・権限の検証を維持する。税設定は従来どおり全人物の最新同名店履歴から取得する。本人・他人物の履歴の混在、本人の最新が期間外でもAPIはそのIDを返すこと、Clientでは補完せず古い有効履歴へ戻らないこと、期間の両端、マスタ不明、取引日変更中の応答を適用時の日付で判定し日付だけで再取得しないこと、店名のみの要求成功・旧取引日クエリ400、本人対応なし・Viewer・履歴なし、所在地の`null`・空文字のNULL統一と既存保存値の保持、同時刻のID順を検証する。Client DTOと画面の所在地適用・古い応答破棄・手動操作保護を整合させる。追加DB列やAPIは不要。
- `ReceiptApiSafetyTests.cs`、`ReceiptApiTests.cs`、`ReceiptListFocusTests.cs`、`ReceiptHistoryInputTests.cs`、`ReceiptHistorySearchTests.cs`、`ReceiptAutofillTests.cs`、Clientの読取・書込・競合・フォーカス・編集状態テスト等を更新・追加して確定契約を確認する。既存コード維持を前提としないが、レシートと振替で共有するUUID・カーソル・エラー処理の変更により、振替の確定契約に反する変更を行わない。DB構造は確定した変更範囲に限定し、認証・共有制限・既存データは維持する。
- レシートの検証順は[共通の検証原則](../common/validation.md#共通の検証原則)に整合させる。現行はJSON読取後に参加・書込ロールを確認してから許可キーと個別項目を検証している。DEC-452に従いJSON本文の検証を参加・書込ロール確認後に集約する。現行の `ReceiptPayload.Canonical` は不正なDecimal文字列を `invalid:` 付きでハッシュ化し、実際の入力拒否は後段に委ねている。日時・Decimal形式／表現可能性は再送・版照合前の入力検証へ整合させる。整数の表現可能性・保存値範囲を版照合前に検証する。古い版と形式不備・入力表現不能・率の業務範囲外・数量等の保存値範囲外が重なると400になることを検証する（DEC-449）。正常値の再送同一性・所有者・版・マスタの契約は維持する。
- 文書移行ではコード・テストを変更しない。人物按分の新版最終丸め・人物別期間合計、URL全体の独自バイト上限、検索性能保証値、旧版100文字超名称の移行は未決定であり、今回のAPI仕様には追加しない。
- 詳細GETの全階層と更新版の整合性は現行 `ReceiptManagement.cs` の `GetReceiptAsync`・`ReceiptGraphAsync` と `LedgerApiSupport.cs` の `InLedgerAsync` に基づく既存の取得保証として維持する。 一覧・詳細・履歴候補・自動補完の取得障害時は部分的な成功応答を返さないことも関連テストで確認する。
- レシート一覧・履歴APIのクエリ名の照合は共通クエリ契約に従う。一覧の空文字メモのNULL正規化、計算範囲超過時の明細／科目グループ／レシート全体の `errors` のキー（それぞれ `groups[i].details[j]`／`groups[i]`／`groups`）は現行契約・実装に沿って維持する。関連テストで確認する。
- DEC-375：既存科目グループの科目変更を禁止する。現行 `ReceiptPersistence.cs` は未使用の科目への変更を許容するため、既存 `groupId` に異なる `categoryId` を指定した新規PUT要求を版照合後に400 `invalid_input`（`errors` のキーは `groups[i].categoryId`）で拒否するよう整合させる。同じ科目の既存グループID維持、明細ID維持での科目間移動（既存／新規の移動先）、不要グループ削除、既存科目への別既存ID指定で両400条件が成立するときの許容される `errors` のキー集合、未知・他レシートの子IDの404、古い版の409優先、失敗時の全階層・版・成功再送記録の不変を検証する。成功済み同一要求の再送保証は維持し、新しいDBトリガー等は必須としない。

- 履歴候補の検索計画・索引・負荷、キャンセル・古い応答の破棄を確認する。通信サイズ制限は[共通HTTP](../common/http.md#clientの通信制限)を参照する。追加索引は[業務DB実装台帳](../../db/implementation/business.md#レシート)に従う。
- 現行の対象外（将来の別判断）：必須の店舗マスタ、明細の税区分コード・別の課税対象フラグ、グループ専用表示順、明細の周期列、旧ポイント明細（`t_receipt_points`）、週/月/年から次回入力候補を計算する月末・曜日・営業日ルール。先取りしてDBへ追加しない。周期の確定契約は[業務仕様](../../business/features/receipts.md#4-業務ルール)を参照する。
- 計算・税率履歴・候補操作の回帰検証は[テスト台帳](../../../../tests/README.md#レシート税率履歴の後続回帰検証)を参照する。旧DBの実データ移行（`total=NULL`等）と新API DBの現行モデル初期化を区別する（[旧DB引継ぎ](../../../migration/legacy-database.md)、[移行前監査](../../../migration/data-calculation-audit.md)）。

### 振替API・振替履歴APIの未対応差分

振替保存の元先相違・正のInt32金額はAPIとWindowsで `TransferMovement` に共通化済み。APIでは金額の整数形式とInt64の表現可能性を再送照合前に、元先相違と金額の値域を再送照合・個別認可の後、版照合前に検証する。

正本は[振替API](../features/transfers.md)・[振替履歴API](../features/transfer-history.md)。既存7操作とClient接続はあるが、以下は利用者承認済みの最終契約への切替差分。コード・テスト・DBは今回変更しない。

- UUID：現行の要求ID（旧JSON `requestId`、確定契約では `Idempotency-Key`）／`revision` のv4限定を廃止し、入力・応答・Locationを共通UUID契約に揃える。本文／クエリの全桁ゼロ拒否、パスのUUIDルート制約を適用する。UUID値として同一性を比較し、DB表記と生成規則は維持。TransferEndpoints.cs、TransferCreateInput.cs、TransferUpdateInput.cs、TransferDeleteInput.cs、TransferListQuery.cs、TransferAutofillQuery.cs、Client Transport、関連テストを照合する。
- 業務エラー：permissionsを除くProblem Details（503も共通形式）、未知／重複JSONキーの項目特定なし、未知クエリ拒否、入力支払方法不存在の400、PUTの期間不整合master_changedとfield指定を実装する。Clientは403／404で家計簿APIから参加・ロール・本人対応を再取得、master_changedでは人物・支払方法を再取得して入力保持・自動保存なし。TransferUpdateInputTests.cs、TransferUpdateAccessTests.cs、TransferUpdateSafetyTests.cs等で検証する。
- 検証順・再送：POST／PUTもDELETEと同様に、現在の参加・書込ロールと既存の要求同一性の照合で元の成功を返す。成功済み再送では所有権・マスタ・版を再検証しない。新規要求の両側（PUTは旧新）の所有権・期間、版・原子性および既存成功記録との互換性を維持する。共通原則への段階整合とInt64表現可能性・Int32保存値制約の分離は未対応。TransferCreateManagement.cs、TransferUpdateManagement.cs、TransferDeleteManagement.cs、TransferUpdateReplayTests.cs、TransferDeleteReplayTests.cs等を照合する。共通認証1回化は[共通HTTP境界の実装台帳](http.md)に従う。UUID表記・受理形式・入力解析の変更で既存成功記録の要求ハッシュとの互換性を壊さないことを実装前に照合し、既存の成功記録による再送・元の結果ID・業務データ不変を検証する。
- 一覧：TransferListQuery.cs・TransferListManagement.csの月指定100件制限とfocusTransferId分岐を除去し、月指定全件・全期間100件へ。月のcursor指定と未知のfocusTransferIdは400。全期間カーソルの家計簿・検索条件・改ざん保護・再起動後利用を維持する。既存永続Data Protection鍵と振替専用purpose Monetail.TransferList.Cursor.v1を利用する現行方式を基本に、契約を満たす単純な構造を選ぶ。Clientの保存行300件探索・focus専用復帰・［先頭に戻る］を除去し、月全件取得からIDで選択・表示する。TransferListFocusTests.cs、TransferListFocusSecurityTests.cs等を新契約に整合させ、月100件超／300件超・月境界・条件AND・全期間継続・不正カーソル、保存後不一致条件のみ解除、旧応答破棄、応答サイズを検証する。
- 候補・補完：旧transfer-suggestions／transfer-autofillをtransfers/suggestions／transfers/autofillへ切替、互換ルートなし。検索語上限を廃止し、保存名上限・元文字列完全一致・候補最大100件は維持。レシート履歴と同様に空文字・空白のみの候補を除外する。DEC-382に従い、振替一覧と振替名候補の部分一致検索をレシートと同じUnicode NFKC・かな種統一・言語非依存の大小文字非区別へ切り替える。既存のレシート検索用正規化処理の再利用を優先し、実装の重複を避ける。両APIで全角／半角英数字・半角カタカナ／全角カタカナ／ひらがな・英字大小・互換文字の一致、濁点・空白の非除去、元文字列保持、元文字列単位の候補重複除去と完全一致による自動補完、ページング前の全対象検索を検証する。カーソルの検索条件への結び付けは維持し、Clientの送信文字列・DB保存値・再送同一性を検索用に正規化しない。transactionDateを廃止。Adminは少なくとも片側本人、Editorは両側本人の最新同名履歴を選び、本人対応なしは補完なし、Viewerは403。参加・書込ロール、全クエリの検証を先に行い、本人対応なしのAdmin／Editorでは有効な形式の不存在指定元も含め200両nullとする（実在・所有者権限確認・履歴検索なし）。本人対応ありでは指定元の不存在400、所有者権限不足403を確認する。指定元の絞り込みを維持し、期間はClientのマスタと応答適用時の日付で判定して古い履歴へ遡らない。日付変更のみで再取得しない。TransferSuggestionsQuery.cs、TransferAutofillQuery.cs、TransferAutofillManagement.cs、TransferAutofillInputTests.cs、TransferAutofillSelectionTests.cs等とClientの段階補完・入力保護を整合させる。両ID同一履歴、同時刻順、本人片側／両側／なし、他家計簿、手動値保持、無効な最新履歴、マスタ不明、期間の両端、応答待ち中の日付変更、日付だけの変更で再取得しないこと、指定元とエラー優先順位を検証する。
- 既存コードの維持を前提とせず、確定仕様を満たす最も簡潔な構造へ置換・整理する。DB構造・保存済みデータ・書込権限・共有認証／回数制限・再送記録を維持する。関連API・Clientテストは実装時に切り替える。今回の照合はソース確認であり、ビルド・テスト再実行はしていない。
