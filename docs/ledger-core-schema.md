# 家計簿のDB・業務モデル・保存構成

[← 家計簿共通設計の入口](INDEX.md)

## 新版の業務モデル・DB設計方針（一部実装）

[DB仕様の設計方針](specs/db/README.md#業務モデルの設計方針)・[旧DB引継ぎ](ledger-core-transition.md#新規利用と既存dbの境界)を参照する。

<a id="新版の業務モデルdb設計方針未実装"></a>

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

科目の値・名称・用途・変更制約は[科目API](specs/api/features/categories.md#3-科目の値業務制約)を正本とする。グループ・明細の保存構成は[レシートDB](specs/db/features/receipts.md)、入力・計算との接続は[科目とレシート](#category-receipt-handoff)を参照する。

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

税区分の意味・初期税率への利用は[共通税区分・税率履歴の業務仕様](specs/business/features/tax-rates.md)、画面での税率選択は[レシート画面](ledger-receipt-ui.md#税率候補正式計算の画面接続工程6-d4-c実装済み)を参照する。

物理仕様・初期マスタ・期間整合性は[共通税区分・税率履歴DB](specs/db/features/tax-rates.md)を参照する。

### 税率履歴の全履歴同期CLI（D4-CLI実装済み）

[税率履歴同期CLI](42-api-foundation.md#税率履歴の全履歴同期cli)を参照する。

### 登録用の税率履歴JSON（2026-11-12確認、DB未登録）

[登録用JSON](42-api-foundation.md#登録用の税率履歴json)を参照する。

### 共通税率履歴の全件GET・メモリキャッシュ

[全家計簿共通の税率履歴キャッシュ](ledger-receipt-ui.md#全家計簿共通の税率履歴キャッシュ方針確定d4-aで実装)を参照する。

### 既存API用DBの扱い

<a id="category-master-development-databases"></a>

既存API用DBの非変更、新規DB作成、Migrationの準備・運用境界は[DB初期化](42-api-foundation.md#db初期化登録復旧コマンド)に従う。

### 後続レシート実装への引き継ぎ（DEC-139以降・DB基盤実装済み）

<a id="category-receipt-handoff"></a>

この節は**科目・共通税率履歴とレシートの接続点**。レシート4表の列・FK・索引・周期等は[レシートDB](specs/db/features/receipts.md)、HTTP/JSON・保存時の入力検証・権限は[レシートAPI](specs/api/features/receipts.md)、計算は[計算契約](12-calculation-contract.md#新レシートの明細別税率と計算境界)、初期値・下書き・流用は[レシート画面](ledger-receipt-ui.md)を正本とする。実装状況は[API実装台帳](specs/api/README.md)・[画面台帳](screen-inventory.md)を参照する。

- 科目とグループの物理的な関係は[レシートDB](specs/db/features/receipts.md#ledger_receipt_groups)、科目収支区分の変更制約は[科目API](specs/api/features/categories.md)に従う。
- 税率の初期選択・明細・周期・人物の入力操作および金額計算は上記の各正本を参照する。

<a id="レシート操作の権限利用者確認済みapi未実装"></a>

### レシート操作の権限

レシートの認可・書込権限は[レシートAPI第2節](specs/api/features/receipts.md#2-エンドポイントと権限)、成功済み要求の再送は[第7節](specs/api/features/receipts.md#7-整合性再送)を正本とする。実装状況は[API実装台帳](specs/api/README.md)を参照する。

## 支払方法の評価額と残高連携（DEC-305〜347・未実装）

支払方法の評価額属性・期間・参照制約は[支払方法API](specs/api/features/payment-methods.md)と[支払方法DB](specs/db/features/payment-methods.md)を参照する。集計時の参照値は[集計・分析の仕様](../UI_DESIGN.md#集計分析の画面切替dec-2852026-11-15確定winui画面業務api未実装)に従う。残高・評価額の物理保存と推算は[残高DB](specs/db/features/balances.md)、外部契約は[残高API](specs/api/features/balances.md)・[推算残高API](specs/api/features/balance-estimates.md)、画面は[残高画面](ledger-balance-ui.md)を正本とする。実装状況は[API実装台帳](specs/api/README.md)。正式リリース前の初期化方針は維持する。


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

所有者・名前・有効期間・評価額属性・削除制約・権限・採番・所有者別順序・更新版の外部契約は[支払方法API](specs/api/features/payment-methods.md)を正本とする。物理DBは[支払方法DB](specs/db/features/payment-methods.md)、画面は以下の各節に従う。旧版データの取込みは[旧DB引継ぎ](ledger-core-transition.md#新規利用と既存dbの境界)を参照する。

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
| operation_requests | [業務成功再送記録](specs/db/features/operations.md) |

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

[支払方法管理画面](specs/winui/features/payment-method/README.md)・[入力候補と集計対象](../UI_DESIGN.md#支払方法の有効期間による入力候補集計対象)・[支払方法API](specs/api/features/payment-methods.md#3-支払方法の値業務制約)を参照する。
