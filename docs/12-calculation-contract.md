# 12 計算・集計互換性仕様（移植時の契約）

更新: 2026-10-18 / 現行VBコードと実装済み税端数処理・自動回帰テストに基づく契約。全項目がテスト済みではなく、実施範囲は第8節と [06](06-test-cases.md) を参照。実データでの検証・手動E2Eは未実施。

新版の正式レシート計算は工程6-D4-Bで`Monetail.Calculations`へ移動し、API/Windows Clientが同じDLLを使用する。新版の計算は[レシート業務仕様](specs/business/features/receipts.md#5-計算集計)に従う。検証順序・最終変換境界は維持する。旧VBの計算ソースは変更しない。新旧の比較テストと固定期待値による検証は[API実装台帳](specs/api/implementation/transactions.md#レシート履歴候補の確定契約との差分利用者確認済み2026-11-27以降)を参照。構成は[APIの参照関係](architecture-api.md#共通計算の参照関係工程6-d4-b実装済み)、新版固有の保存検証は[レシートAPI](specs/api/features/receipts.md#3-レシートの値業務制約)を参照。

**適用範囲**：旧Windows版の式・引数・入力補正・実行済み回帰記録は旧版の契約である。新版の明細計算は[レシート業務仕様](specs/business/features/receipts.md#5-計算集計)を正本とする。

**税設定の表現**：以下の旧VBの引数・値は旧版の計算互換性を説明する。新版のAPIの値は[レシートAPIの税設定](specs/api/features/receipts.md#3-レシートの値業務制約)、DBの保存は[共通DB仕様](specs/db/common.md#列挙型の保存)に従い、C#内部では型付きenumを用いる。`Inclusive`／`Exclusive` は旧版の `0`／`1`、`Floor`／`HalfUp` は旧版の `floor`／`half_up` と同じ計算規則に対応する。表現の変更で計算式・端数処理・集計単位・金額の期待値は変更しない。旧版の値・コードも変更しない。

## 1. 買い物明細の金額（旧Windows版）

引数:

- `fee`: 明細の単価（`Integer`）
- `quantity`: 数量（`Integer`）
- `discount_fee`: 単価に対する金額値引（`Integer`）
- `discount_rate`: 割引率（VB`Decimal`、%。入力はDecimal.TryParse、DB読込はGetDecimal）
- `tax_target`: 課税対象か否か
- `TaxType`: レシートの税区分（`0`=税込、`1`=税抜）
- `TaxRate.Rate`: グループに設定されている税率（%）
- `TaxRoundingMode`: レシートに保存する端数方式（`floor`／`half_up`）

数量・率の欄を離れたときと明細追加・更新時に、不正な数量は1、不正な値引率は0、100%超の有限値は100へ補正する。小数率は維持し、通知ダイアログは表示しない。負の単価は維持する。入力検証を計算・DataAccess・DB制約へは持ち込まず、既存の範囲外値の読込・計算は従来どおり。[23 入力契約](23-detail-input-validation.md)参照。

単価・値引額の入力は`IntegerExpression`で整数の加減算・乗算を評価し、乗算を優先する。不正式・式の途中のInt32範囲超過は0へ補正し、明細には整数の結果を渡す。保存済み値の読込と以下の金額計算式は維持する。[24 入力契約](24-integer-money-expressions.md)参照。

明細の候補反映・登録・流用の前に、選択税設定で既存の合計／収支・グループ／明細計算を確認する。各整数変換が範囲外なら警告して中止し、補正後の入力と元モデル・DBを保持する。式入力とは異なり金額超過を0へ補正しない。[25 金額範囲](25-receipt-amount-overflow.md)参照。

分類・収支の月年集計は、既存の整数加算や収支別集計で範囲超過になれば表全体をエラー表示へ置き換える。正常時の計算・加算順序・型は維持し、データを修正せず条件変更で復帰する。[26 集計契約](26-statistics-amount-overflow.md)参照。

残高推算の両APIは途中のInt32範囲超過例外を維持し、表示側で扱う。残高登録・支払メモは推算欄に範囲超過を表示し、文字列を残高に転記しない。残高集計は表とグラフを消去し、条件変更で復帰する。[27 残高の範囲](27-balance-amount-overflow.md)参照。

振替の金額は既存の整数入力を維持し、登録と流用の共通検証で確認前に整数を取得する。不正値を0へ補正せず、モデルのSeq変更・転記や保存より前に中止する。[28 振替入力](28-transfer-input-validation.md)参照。

残高登録は一時的な明細リストを作り、全行の入力検証と既存の確認後にモデルへ反映する。入力エラー・確認取消で元の日付・タグ・明細と参照を保持し、計算や保存SQLは維持する。[29 残高入力](29-balance-input-state.md)参照。

処理順は次の通り。**通常の%割引に近似した3/103割引ではない**。

```text
x = (fee - discount_fee) * quantity
discount_by_rate = Math.Ceiling(x * discount_rate / 100)
net = x - discount_by_rate
```

上記の明細計算はReceiptDetail.CalculateDiscountedFeeへ共通化する。Decimalで計算し、Math.Ceilingで値引額を整数化して差し引く。戻り値は整数金額を保持するDecimalとし、Int32への変換は従来の各呼出側で行う。算出した`net`を`tax_target`で課税・非課税に分配する。レシート合計・分類／明細／人別参考額はこの共通処理を利用する。

DBの`discount_rate`は元DDLの`INTEGER NOT NULL`を維持し、小数率はSQLiteのREALとして保存できる。共通読込・子再読込はGetDecimalで率をDecimalモデルへ戻す。旧GetInt32のREAL読込例外をGetDoubleで修正した後、入力から明細計算までDecimalへ統一した。読込だけで保存済みの率や合計を書き換えず、値引額をCeilingで整数化する規則も維持する（LEG-005、[41](41-decimal-discount-calculation.md)）。

## 2. 合計と内訳の丸め粒度の違い

### `Receipt.Total`（保存時の合計と一覧表示用）

1. グループごとの明細`net`を計算。
2. **レシート内の税率`Rate`ごと**に課税対象／非課税対象の金額をそれぞれ合算（分類が違っても税率が同じなら合算）。
3. 税率ごとの課税額を`T`、非課税額を`N`として、`Calculation.TaxRateSubtotal`を適用する。
   - 税込: `Math.Floor(T + N)`。整数円の明細では方式によって変化しない。
   - 税抜・`floor`: T・NをDecimalとし、`Math.Floor(T * (1D + rate / 100D) + N)`。税率別合算と戻り値もDecimalとする。
   - 税抜・`half_up`: Decimalで税額を計算し、`T + Math.Round(Decimal(T) * rate / 100, 0, AwayFromZero) + N`。
4. 税率ごとの結果を合計して`Convert.ToInt32`。

当初は旧floor式の互換性として−100円・10%の−111円を固定していた。現在は利用者承認に基づき税率乗算をDecimalに統一し、−110円へ修正する。−50円の−56円も−55円となる。過去／新規を分岐せず、保存済みtotalは比較用として維持する。half_upの税額−0.5円を−1円へ丸める規則は維持する。[40 Decimal税計算](40-decimal-tax-calculation.md)。

`Receipt.GetTotal(taxType, taxRoundingMode)`は同じ集計処理へ引数を渡すプレビュー用の入口。Receiptのプロパティを変更せず、`Total`・`Incomes`・`Expenses`も変えない。登録画面は内税／外税と端数方式を画面だけに保持し、確認後の保存時に転記する。編集用オブジェクトのディープコピーやキャンセル時の設定復元は使わない。

### `Calculation.GroupCalculatedFee`

- **グループ単位**で課税分と非課税分を集計し、税抜なら課税分へレシートの端数方式を適用して非課税分を加算する。
- 税率が同じでも異なるグループの値は分離して端数処理する。

### `Calculation.DetailCalculatedFee`

- **明細単位**で`net`を計算し、税抜の課税対象ならレシートの端数方式で税込額を計算する。
- 税率が同じ明細どうしでも端数は統合しない。

### 再現例（`floor`の既存結果を維持）

| ケース | 既存計算 | 値 |
| --- | --- | ---: |
| 税抜10%、課税19円の明細2件を同税率グループに登録 | `Receipt.Total = Floor((19+19)×1.1)` | 41円 |
| 同条件、明細表示額の合計 | `Floor(19×1.1)×2` | 40円 |
| 同条件、**別の同税率グループ**に分割 | 各グループで`Floor(19×1.1)`、合計`40` | グループ表示40円 |
| 同条件のレシート合計（グループ分割後） | 同税率なら`Receipt.Total`は税率ごとに再集計 | 41円 |

税率別の会計合計を正本とし、グループ／明細の参考額の合計で上書きしない。この粒度差は自動テストで確認している。`half_up`でも、税抜10%の15円を別々の2グループに入れると`Total=33円`、グループ表示の合計`34円`となる。

保存する設定は`TaxRoundingMode`だけで、集約単位のDB列は追加していない。会計合計の集約単位は「レシート内の税率ごと」で固定する。

## 新レシートの明細別税率と計算境界

新版は[レシート業務仕様の計算・集計](specs/business/features/receipts.md#5-計算集計)を正本とする。

### 明細の値引計算

[新版の明細の値引計算](specs/business/features/receipts.md#明細の値引計算)を参照。

### 合算・丸め境界

[新版の合算・丸め境界](specs/business/features/receipts.md#合算丸め境界)を参照。人物按分の新版の小数・負額の厳密な最終丸めと、人物別レシート全体・期間合計の集約単位の未決定事項は[API実装台帳](specs/api/implementation/transactions.md)を参照。


## 3. 収入・支出の分離とその差

- `Receipt.Incomes` は、`net < 0`の明細だけを税率ごとにまとめて税・丸めを計算。
- `Receipt.Expenses` は、`net > 0`の明細だけを同様に集計。
- `Total`・`Incomes`・`Expenses`は同じ計算処理を使い、対象明細の符号フィルターだけを変える。端数方式は同じレシートの保存値を参照する。
- 収入は現行の負符号を維持し、支出は正。
- **税抜モードでは、一般に `Total = Incomes + Expenses` を保証できない**。正負別と相殺後で税の端数処理の対象金額が異なるため。税込モードは、現行の整数単価・数量と `Ceiling` 後の整数金額を前提にすると通常は一致する。

**例（従来の`floor`式）**: 税抜10%、課税対象の+19円と-1円を同一レシートに含める。

```text
Total = Floor((19 - 1) * 1.10) = 19
Expenses = Floor(19 * 1.10) = 20
Incomes = Floor(-1 * 1.10) = -2
Expenses + Incomes = 18  ← Total(19) と1円異なる
```

正負を分離する仕様は維持しており、両方式で合計との差を自動テストしている。実行済みケースの税抜10%・+5円と−1円では、`floor`は`Total=4 / Expenses=5 / Incomes=-2`、`half_up`は`Total=4 / Expenses=6 / Incomes=-1`となる。収支列の合計で会計合計を再構築しない。

## 4. 人別分類集計

`GetGroupStatisticsList(users, IsAnd, IsOnlyPerson)` はレシート内の**各グループ単位**で返す。

| 条件 | 採用する明細 |
| --- | --- |
| `users.Count=0` かつ `IsAnd=False` | 全明細 |
| `users.Count=0` かつ `IsAnd=True` | 対象者が0人の明細だけ |
| `users.Count>0` かつ `IsAnd=False` | 指定者集合と共通する対象者が1名以上いる明細 |
| `users.Count>0` かつ `IsAnd=True` | 指定者集合と明細の対象者集合が完全に一致 |
| `IsOnlyPerson=True` | 対象明細の`net`を`detail.Users.Count`で割り、グループごとに税・丸めを実施 |
| `IsOnlyPerson=True` で`detail.Users.Count=0` | 0除算は行わず、その明細の集計額を加算しない |

**注意**: 「対象者1人の按分額」を出す目的なら、`IsOnlyPerson=True`だけでなく、適切な利用者選択と`IsAnd`の条件設定が必要。

選択順序は一致条件に影響しない。集計の対象者はUser.Codeで比較し、同コードなら別インスタンスや別の表示名でも一致させる。同名でも異なるコードは一致させない。User全体の等価比較は変更せず、DB・収支の符号判定にも影響しない。按分時に複数人を選択しても、採用明細から算入するのは1人分であり、選択者数を掛けない。この挙動は業務仕様の承認と区別して固定する。

分類・個人配分はグループ単位の参考額。`half_up`の個人配分では最終端数を`AwayFromZero`で四捨五入し、税込時も按分後の小数額を四捨五入する。既存`floor`の分類・個人別参考額は従来どおり切り捨てる。個人別合計でレシートの会計総額を変更しない。

## 5. 残高推算の契約

`Calculation.AutoBalance`と`DataAccess.GetAutoBalance`は、`Calculation`の内部3引数オーバーロードへ同じ処理を委譲する。`GetLastBalance(TargetDate.Date, PaymentClassification)`から**対象日より前**の最新残高を取得し、以下を反映する。

```text
balance = （起点となる登録残高。なければ0）
        - 起点の日の翌日から対象日末までのレシートTotalの合計
        - その支払方法から出る振替金額
        + その支払方法へ入る振替金額
```

- 前回残高・当該期間のレシート・振替が全くなければ `Nothing`。
- 登録残高は日末の値と確定。`dateFrom`は残高の保存日時の日付部分の翌日00:00:00、`dateTo`は対象日の翌日00:00:00とし、推算では`date >= from AND date < to`で検索する。起点なしはMinValueから。最終日9999/12/31はMaxValueを含む上限とする。一般の期間読込の3引数呼出は従来の両端包含を維持する。[21 日末残高](21-end-of-day-balance.md)参照。
- 負のレシート合計（収入）があれば「`- Total`」のため残高は増える。
- 公開2引数の`Calculation.AutoBalance`は共有`Calculation.DataAccess`、`DataAccess.GetAutoBalance`は自身のインスタンスを読込元とする。後者は共有接続が未設定／別DBでも自身のDBを読み、共有設定を変更しない。両入口の結果は固定期待値で検証する。

## 6. 為替換算

- 取得: 指定年度の`t_exchange_rates`から`base_currency=USD`、`quote_currency=JPY`を抽出。
- 月の代表レート: その月の末日に**日付が近い行**を選択。必ずしも月末当日のデータではない。
- 換算: `JPY残高 / middle_rate`、小数2桁、`MidpointRounding.AwayFromZero`。
- レートがない月は空欄。為替取得・データ投入の業務プロセスは確認できない。

## 7. 実装言語間で一致させる要素

| 項目 | 避けるべき変更 |
| --- | --- |
| 金額演算 | `Double`→整数・`Decimal`の変更で端数が変わる場合がある。変更する場合は期待値を確認 |
| 税計算 | 税率別合算の単位と保存済み方式を維持。両方式とも合算・税計算はDecimal。floorは負の方向への切り捨て、half_upは税額の`AwayFromZero` |
| 負額 | `floor`は0方向でなく負の無限大方向。`half_up`は税額の中間値をゼロから遠い側へ丸める |
| 割引 | 旧版は第1節、新版は[明細の値引計算](#明細の値引計算)に従う。率値引のCeilingと税処理の順序は維持 |
| 按分 | 人数割りの後にグループ単位で税計算。既存`floor`の切り捨てを保持し、`half_up`の個人最終端数は四捨五入 |
| 日時 | 登録された`DateTime`と日時境界をUTCへ読み替えてはいけない（既存DBはローカル時刻運用） |
| DB | 物理型とVB読込型の不整合は実DBで検証してから変換 |

## 8. 回帰契約と現在の検証範囲

- **CAL-001**: 19円×2件（同グループ・別グループ）: レシート合計と詳細表示差。
- **CAL-002**: 税抜10%、+19円・-1円の同居: `Total=19 / Expenses=20 / Incomes=-2`。
- **CAL-003**: 値引率の境界（0%、小数、100%超）と数量0・複数。
- **CAL-004**: 対象者0人、1人、2人、完全一致／部分一致／人数按分。
- **CAL-005**: 月末残高・同日取引・振替・データなし`Nothing`。
- **CAL-006**: 為替なし月・月末近傍のデータ・負数換算。
- **CAL-007**: オーケーの会員割引は**新規3/103自動計算をしない**。現行`discount_fee`に手入力し、**数量倍される計算**・税率別合算・収支への影響を既存コードの回帰テストで確認する。

上記は旧Windows版の回帰契約の一覧であり、新版の値引計算は[明細の値引計算](#明細の値引計算)に従う。全条件を実行済みという意味ではない。現時点の自動テストは以下を実施している。

- CAL-001の税率別合算とグループ／明細の参考額の差、CAL-002と同じ正負分離の性質（実行入力は+5円・−1円）。
- CAL-003の単価値引・数量2・小数率2.6%の計算。加えて、新規・更新それぞれで率0%／3%／2.5%／2.6%、外税8%の`floor`／`half_up`、単価103・単価値引3・数量2のDB往復を自動検証済み。一覧・残高・子再読込で率と合計、読込による保存値の不変を確認した。画面では数量の不正値を1、率の不正値を0・100%超を100へ補正する回帰を追加した。欄を離れるだけでは明細・保存値を保持し、追加／更新でも同じ補正を行う。0%・100%・小数・空欄と負単価の正常保存、既存の数量0／−2・率125%／150%の読込・計算・取消も確認する。既存の任意の範囲外組合せを網羅したものではない。
- CAL-004は対象者0〜3名とA・B・C・無関係者Dの全16選択集合を、完全一致／部分一致、按分あり／なし、内税／外税、両端数方式で比較する。正負・8%／10%・課税／非課税混在、グループごとの合算・空行と日時／分類の保持、Userのコード一致（同参照／別参照・改名・同名別コード）、呼出前後のレシートと選択者の不変も検証する。重複対象者・重複選択や画面E2Eは含めない。[22 現行挙動と残る判断](22-person-group-statistics.md)参照。
- CAL-005のレシート方式を反映した残高推算とデータなし`Nothing`。NULLタグを含む出金・入金・別口座の固定例に加え、FK ON/OFFで起点なし／0円、口座別起点、同日残高、両端包含、小数秒・TEXTのゼロ表記、月末・年末・うるう日、時刻付き残高の実SQLite回帰を追加し、日末残高の境界仕様に合わせて期待値を更新した。最小日・最終日も検証する。[21 仕様](21-end-of-day-balance.md)参照。同一日時の複数残高・別形式の日時・タイムゾーン・実データを網羅した意味ではない。
- CAL-007の既存手入力値引・数量乗算・正負の回帰。オーケーの専用自動計算は追加していない。
- CAL-006の為替回帰は未整備。

実行方法と全体の自動テスト件数は[tests/README.md](../tests/README.md)および[06](06-test-cases.md)を参照。

参照: [Receipt.vb](../HouseholdAccountsBeta/HouseholdAccountsBeta/Data/Data/Receipt.vb)、[Calculation.vb](../HouseholdAccountsBeta/HouseholdAccountsBeta/Logic/Calculation.vb)、[DataAccess.vb](../HouseholdAccountsBeta/HouseholdAccountsBeta/DataAccess/DataAccess.vb)、[DataAccessList.vb](../HouseholdAccountsBeta/HouseholdAccountsBeta/DataAccess/DataAccessList.vb)

レシートの登録・流用は店名・税区分・支払方法・明細を共通確認し、不備があれば確認やヘッダー転記前に中止する。金額範囲の既存警告・計算式・保存仕様は維持する。[30 必須入力](30-receipt-input-validation.md)。

集計詳細は明細・グループの既存計算が範囲外なら表内で通知し、途中行を残さない。表示を切り替えて再計算し、成功・超過・他の例外でも表示設定を復元する。式・丸め・保存値は変更しない。[31 詳細表示](31-detail-view-amount-overflow.md)。

レシート一覧は表示用の行から元Receiptの金額を参照し、範囲外だけを表内の文字列へ変換する。正常時の整数とN0書式、Receipt.Totalの例外契約・計算・保存値は維持する。[32 一覧表示](32-receipt-list-amount-overflow.md)。

明細の率値引もDecimalで行う。基礎金額からCeilingで整数化した値引額を差し引き、明細ごとに整数金額を確定してから税率別へ合算する。人数按分は整数化済みの明細金額を受け取り、従来のDoubleによる人数割りと条件を維持する。[41 明細のDecimal計算](41-decimal-discount-calculation.md)。
