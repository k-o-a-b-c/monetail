# 家計簿のDB・業務モデル・保存構成

[← 家計簿共通設計の入口](ledger-foundation-core.md)

## 新版の業務モデル・DB設計方針（一部実装）

新版は、旧版と基本的に同じ機能を実現できることを基準に、業務モデルとDB構造を一から設計する。レシート・振替・残高・支払メモ・マスタ・集計について、操作・記録内容・計算結果を整理してから、必要な表・列・型・NULL許容・関連・制約・索引を決める。旧版の表名・列名・列の存在を、そのまま新版の要件としない。ソースの命名方針は[04](architecture-winui.md#新版windows版の構成)を正本とする。

業務テーブルの列名・主キー・参照関係・一意性・採番の確定仕様は[DB仕様の入口](specs/db/README.md)および各機能別正本に従う。旧版のSeq／Codeをそのまま新版の要件とせず、実装との差分はDB実装台帳で管理する。

構造の再設計と機能の変更を分け、旧版と異なる操作・計算・保存内容が必要になった場合は実装前に確認する。既存データの引継ぎと保存時合計の保持は[新規利用と既存DBの境界](ledger-core-transition.md#新規利用と既存dbの境界)に従い、新スキーマ確定後に旧列・旧キーとの対応を整理する。確定した物理仕様・採番の参照先は[DB仕様の入口](specs/db/README.md)に集約する。


<a id="master-order-storage"></a>

## マスタの表示順管理

[共通DB仕様の表示順管理](specs/db/common.md#表示順管理)を参照する。

## 科目マスタ（DEC-137・139・140）

<a id="科目マスタdec-137139140dbapiclient実装済み"></a>

<a id="category-master"></a>

科目の外部契約（権限・入力・業務制約・一覧・書込・競合・再送）は[科目API](specs/api/features/categories.md)を正本とする。本節は管理画面・業務上の接続と物理DB正本への案内を扱う。実装状況は[API実装台帳](specs/api/README.md)・[画面台帳](screen-inventory.md)を参照する。[Client・WinUI接続](architecture-winui.md#科目のclient接続画面)を参照する。

### 科目管理画面

[科目管理画面](specs/winui/features/category/README.md)を参照する。

### 科目固有の収支区分と初期税区分（DEC-139・140）

科目の値・名称・用途・変更制約は[科目API](specs/api/features/categories.md#3-科目の値業務制約)を正本とする。収支区分はグループ単位では変更せず、グループ・明細に税区分コードは保存せず、明細には選択した実税率を保持する。明細・周期・計算との接続は[科目とレシート](#category-receipt-handoff)を参照する。

### 科目の物理モデルと制約

[科目DB](specs/db/features/categories.md)を参照する。

## 科目CRUD API

<a id="category-crud-api"></a>
<a id="科目crud-api実装済み"></a>

[科目API正本](specs/api/features/categories.md)を参照。

## 科目並び替えAPI

<a id="category-order-api"></a>
<a id="科目並び替えapi実装済み"></a>

[科目API正本](specs/api/features/categories.md)を参照。

## 共通税区分・日付別税率履歴（DEC-138・DB基盤実装済み）

<a id="shared-tax-history"></a>

ここでの税区分（`TaxCategory`）は標準・軽減・非課税の分類であり、従来の税込/税抜設定（`TaxType`）とは別の概念。**税区分は科目の初期税率を決めるためだけに使用**し、レシート入力画面では税区分を選択せず、グループにも税区分を保存しない。税込/税抜設定や既存計算は変更しない。

物理仕様・初期マスタ・期間整合性は[共通税区分・税率履歴DB](specs/db/features/tax-rates.md)を参照する。

### 税率履歴の全履歴同期CLI（D4-CLI実装済み）

- `sync-tax-rates --file PATH --dry-run`で希望状態とDB現状の差分を検証・表示し、**DBを変更しない**。実際の更新は`sync-tax-rates --file PATH --apply`を明示する。運営者がAPIサービスを停止し、SQLiteの正しいバックアップを取得した上で実行する。既存DB接続設定を使用し、コマンドから新規DBを作成しない。
- 入力JSONは[共通税区分・税率履歴API第5節](specs/api/features/tax-rates.md#5-成功応答並び順)のGET成功応答と同じ項目・型で、全税区分・全期間の**希望する完全な履歴集合**を指定する。抜粋ファイルを部分追加の指示と扱わない。 `Exempt`の率はnull必須、他の3区分のnullも有効。率nullは削除ではない。
- 同一税区分の期間重複・無効日付・数値書式・区分外コード・NULL規則を検証してから反映する。既存行は`(taxCategoryCode,validFrom)`を基準に照合し、値が不変ならID・revisionを維持、終了日・率の変更時だけ更新、新しい開始日は行を追加する。存在しなくなった行は削除候補とし、**通常の`--apply`は削除候補があれば拒否**。削除を許す場合のみ`--apply --allow-delete`を明示する。
- `--apply`時も最新DBを**書込トランザクション内で再照合**して同じ入力ファイルの全差分を検証する。削除許可の有無・期間重複などを判定した後、必要な削除・保持行の更新・新規追加を同一トランザクションで処理する。全件成功時だけコミット、失敗時はロールバック。変更のない再適用はID・revision・保存値を変更しない。
- 実装は`TaxRateSyncCommand`/`TaxRateSync`。引数は上記の操作オプションだけを受け付け、DB接続は他の管理CLIと同じ設定ファイル/環境変数を使用する。未知・重複・矛盾オプション、必須項目の欠落、余分/重複JSONプロパティ、不正なDecimalの丸めを拒否する。空の`rates`も完全な希望状態であり、既存行は全件削除候補となる。
- dry-runはSQLiteのReadOnly接続、applyはReadWrite接続の`BEGIN IMMEDIATE`で書込権を確保してから現行構造/初期マスタ・全履歴・差分を読み直す。削除・保持行の更新・新規行の追加を原子的に処理し、確定状態で期間の重複がないことを保証する。開始日は照合キーとして不変のため、保持行間で開始日をまたぐ拡張は希望状態の重複検証で拒否される。Decimalの数値が同じ表記差だけでは更新せず、保存済み文字列も保持する。
- 差分は区分コードのOrdinal昇順・開始日昇順で、追加/変更/削除件数と行ごとの終了日/率の変更前後を標準出力へ表示する。失敗は標準エラーと終了1、成功は0。DB接続文字列や秘密は出力しない。運用手順は[Docker/Tailscale構成例](deployment-examples/docker-tailscale.md#税率履歴の手動同期d4-cli実装済み)を参照。
- `initialize-db`は履歴0件のまま。正式リリース前にMigrationや既存スキーマの自動変換を行わない。DB制約緩和後の最新スキーマで新規DBを作成する。CLIによる履歴変更は保存済みレシートを自動書換えしない。

### 登録用の税率履歴JSON（2026-11-12確認、DB未登録）

全期間の希望状態を記述した初期データの管理元は、リポジトリの[`config/tax-history.json`](../config/tax-history.json)とする。**これは運営者が内容を確認し、D4-CLIで明示実行するためのデータファイルであり、DBの初期シード・APIビルド時の埋込み・自動配備ではない。** レートは国税と地方消費税を含む合計の百分率。

- `Standard`は**1989-03-31までNULL、1989-04-01から3%、1997-04-01から5%、2014-04-01から8%、2019-10-01から10%**。2019-10-01以降は終了日を設けず、後の法改正時にJSONを改定する。
- `ReducedFood`・`ReducedNewspaper`は、**2019-09-30以前にはMonetailの科目初期値として同日の標準税率を採用**する。2019-10-01以降は8%。軽減税率制度そのものは2019-10-01導入であり、それ以前に法律上の軽減区分があったという意味ではない。取引の個別例外は実税率を手動選択する。
- `Exempt`は最初の日付`0001-01-01`から終了なし、`rate:null`の1行。過去の消費税未導入期間は他の3区分でも`rate:null`を登録するため、履歴の欠落と区別できる。
- **2027-04-01から食品1%を2年間とする法案は、2026-11-12時点で衆院通過・参院審議中（未成立）**。確定した施行データではないのでファイルに反映しない。法律が成立して改定内容と日付を確認した後、JSONをPRで更新し、CLIのdry-run→明示applyを行う。ファイル変更だけではDB値は変わらない。

照合資料：[国税庁：消費税と地方消費税の税率](https://www.nta.go.jp/taxes/shiraberu/taxanswer/shohi/6303.htm)、[財務省：軽減税率制度](https://www.mof.go.jp/tax_information/qanda023.html)、[国立国会図書館レファレンス：1989～2019年の税率変遷](https://crd.ndl.go.jp/reference/entry/index.php?id=1000339322&page=ref_view)、[衆議院：2027年食品税率引下げ法案の審議経過](https://www.shugiin.go.jp/internet/itdb_gian.nsf/html/gian/keika/1DE342E.htm)。**将来の適用前には改めて法令・附則・経過措置を確認する。** サーバー側の配置例は[Dockerサーバー配備例](deployment-examples/docker-tailscale.md#税率履歴jsonの配置管理cli未実装)を参照。

詳細なCodex受入条件は[工程6-D4ガイド](ledger-receipt-implementation.md#税率履歴全件getと全履歴同期cli仕様確定)を参照.

### 共通税率履歴の全件GET・メモリキャッシュ

[全家計簿共通の税率履歴キャッシュ](ledger-receipt-ui.md#全家計簿共通の税率履歴キャッシュ方針確定d4-aで実装)を参照する。

### 既存API用DBの扱い

<a id="category-master-development-databases"></a>

既存API用DBの非変更、新規DB作成、Migrationの準備・運用境界は[DB初期化](42-api-foundation.md#db初期化登録復旧コマンド)に従う。

### 後続レシート実装への引き継ぎ（DEC-139以降・DB基盤実装済み）

<a id="category-receipt-handoff"></a>

この節は**科目・共通税率履歴とレシートの接続点**。レシート4表の列・FK・索引・周期等は[レシートDB](specs/db/features/receipts.md)、HTTP/JSON・保存時の入力検証・権限は[レシートAPI](specs/api/features/receipts.md)、計算は[計算契約](12-calculation-contract.md#新レシートの明細別税率と計算境界)、初期値・下書き・流用は[レシート画面](ledger-receipt-ui.md)を正本とする。実装状況は[API実装台帳](specs/api/README.md)・[画面台帳](screen-inventory.md)を参照する。

- 科目とグループの物理的な関係は[レシートDB](ledger-receipt-schema.md#3-ledger_receipt_groups科目グループ)、科目収支区分の変更制約は[科目API](specs/api/features/categories.md)に従う。
- 税率の初期選択・明細・周期・人物の入力操作および金額計算は上記の各正本を参照する。

<a id="レシート操作の権限利用者確認済みapi未実装"></a>

### レシート操作の権限

レシートの認可・書込権限は[レシートAPI第2節](specs/api/features/receipts.md#2-エンドポイントと権限)、成功済み要求の再送は[第7節](specs/api/features/receipts.md#7-整合性再送)を正本とする。実装状況は[API実装台帳](specs/api/README.md)を参照する。

## 支払方法の評価額と残高連携（DEC-305〜347・未実装）

支払方法の評価額属性・期間・参照制約は[支払方法API](specs/api/features/payment-methods.md)と[支払方法DB](specs/db/features/payment-methods.md)を参照する。通常集計は残高、評価額モードでは評価額ありの支払方法は評価額のみ、なしは残高を参照し、相互に転記・代用しない。残高・評価額の物理保存と推算は[残高DB](specs/db/features/balances.md)、外部契約は[残高API](specs/api/features/balances.md)・[推算残高API](specs/api/features/balance-estimates.md)、画面は[残高画面](ledger-balance-ui.md)を正本とする。実装状況は[API実装台帳](specs/api/README.md)。正式リリース前の初期化方針は維持する。


<a id="支払方法の所有者表示順dec-118dec-130で所有者必須へ変更未実装"></a>
<a id="支払方法名の重複制約dec-123dec-130で所有者必須に対応未実装"></a>
<a id="支払方法idの採番dec-124仕様確定未実装"></a>
<a id="支払方法の削除制約dec-125仕様確定未実装"></a>
<a id="支払方法の削除権限dec-126dec-130対応未実装"></a>
<a id="支払方法の追加権限dec-127dec-130対応未実装"></a>
<a id="支払方法の並び替え権限dec-128dec-130対応未実装"></a>
<a id="支払方法の並び順更新版の単位dec-129dec-130で保存先確定未実装"></a>
<a id="支払方法の所有者必須と人物表への並び順更新版dec-130仕様確定未実装"></a>
<a id="支払方法の所有者変更禁止dec-131仕様確定未実装"></a>
<a id="支払方法の並び順採番保存api競合dec-132api実装済み"></a>
<a id="並び順の保存採番確定"></a>
<a id="api契約確定"></a>

## 支払方法の業務・API契約

所有者・名前・有効期間・評価額属性・削除制約・権限・採番・所有者別順序・更新版の外部契約は[支払方法API](specs/api/features/payment-methods.md)を正本とする。物理DBは[支払方法DB](specs/db/features/payment-methods.md)、画面は以下の各節に従う。旧版データの取込み時、所有者を判定できない支払方法に対し推測で人物を割り当てない。

<a id="支払方法マスタの物理db構成dec-133モデルとmigration実装済業務api未実装"></a>

## 支払方法マスタの物理DB構成（DEC-133・実装済み）

[支払方法DB](specs/db/features/payment-methods.md)を参照する。

<a id="支払方法の所有者変更をdbトリガーで禁止dec-134migration実装済業務api未実装"></a>

<a id="支払方法の所有者変更をdbトリガーで禁止dec-134実装済み"></a>

## 支払方法の所有者の不変性

[支払方法DB](specs/db/features/payment-methods.md#保存削除時の整合性)を参照する。

<a id="支払方法の作成編集削除apidec-135crud実装済み"></a>
<a id="エンドポイント確定"></a>
<a id="支払方法の作成編集削除apidec-135仕様確定未実装"></a>

## 支払方法の作成・編集・削除API

GET・POST・PATCH・DELETE・所有者別順PUTのHTTP・JSON・再送・競合契約は[支払方法API](specs/api/features/payment-methods.md)に従う。APIの実装状況は[API実装台帳](specs/api/README.md)で管理する。

<a id="payment-method-management"></a>

## Windows版の支払方法管理画面（DEC-136・WinUI実装済み）

[支払方法管理画面](specs/winui/features/payment-method/README.md)を参照する。

### 一覧・操作（利用者確認済み）

[一覧・操作](specs/winui/features/payment-method/README.md#一覧操作利用者確認済み)を参照する。

### 追加・編集・削除（利用者確認済み）

[追加・編集・削除](specs/winui/features/payment-method/README.md#追加編集削除利用者確認済み)を参照する。

### 人物別の並び順変更（利用者確認済み）

[人物別の並び順変更](specs/winui/features/payment-method/README.md#人物別の並び順変更利用者確認済み)を参照する。

## 保存構成（APIの初回定義へ実装済み）

物理仕様は[DB仕様の入口](specs/db/README.md#業務db)から参照する。

| テーブル | 正本 |
| --- | --- |
| ledgers・ledger_navigation | [家計簿DB](specs/db/features/ledgers.md) |
| ledger_members | [参加者DB](specs/db/features/members.md) |
| ledger_people | [人物DB](specs/db/features/persons.md) |
| ledger_invitations | [招待DB](specs/db/features/invitations.md) |
| operation_requests | [業務成功再送記録](ledger-operation-retries.md) |

<a id="ledger-navigation-storage"></a>

### 家計簿一覧順序・最終選択の保存構成

[家計簿DB](specs/db/features/ledgers.md#ledger_navigation)を参照する。

<a id="ledger-invitations-storage"></a>

### 家計簿招待の保存構成

[招待DB](specs/db/features/invitations.md)を参照する。

<a id="支払方法の有効期間dec-119基本仕様確定未実装"></a>
<a id="支払方法の候補表示dec-120仕様確定未実装"></a>
<a id="集計期間との重なり有効期間の保存検証dec-121仕様確定未実装"></a>
<a id="既存業務データの日付変更時の有効期間チェックdec-122仕様確定未実装"></a>

## 支払方法の候補表示・集計

- 管理画面は本日有効な支払方法を初期表示とし、有効期間外も表示する切替を持つ。詳細は上記の支払方法管理画面に従う。
- 新規レシート・振替・残高の入力候補は現在日ではなく入力対象日で判定する。過去日でもその日に有効なら選択可能。対象日変更時は候補を新しい日付で判定する。保存済みの支払方法は元の対象日が期間内なら保持して編集できる。期間外となる保存は拒否し、自動削除・置換を行わない。
- 集計対象期間と支払方法の有効期間が1日以上重なる場合に表示対象とする。両端を含み、開始日・終了日がNULLならその側は無制限。本日有効かどうかは判定に使わない。集計金額は集計対象期間内の記録で計算し、別期間の記録を加算しない。データ0件時の表現等は集計の設計に従う。
- 有効期間の保存・削除・業務記録との整合性は[支払方法API第3節](specs/api/features/payment-methods.md#3-支払方法の値業務制約)と各業務APIの契約に従う。
