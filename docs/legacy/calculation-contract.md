# 旧Windows版の計算・集計契約

VB.NET版の会計・参考額・残高推算を扱う。新版の計算とデータ引継ぎの差は[新旧のデータ・計算差分](../migration/data-calculation-audit.md)を参照する。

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

入力の認識・補正と金額範囲の表示は[入力検証](input.md)を参照する。明細の計算は次の順序で行う。

```text
x = (fee - discount_fee) * quantity
discount_by_rate = Math.Ceiling(x * discount_rate / 100)
net = x - discount_by_rate
```

明細計算は `ReceiptDetail.CalculateDiscountedFee` を共用する。Decimalで計算し、Math.Ceilingで値引額を整数化して差し引く。戻り値は整数金額を保持するDecimalとし、Int32への変換は従来の各呼出側で行う。算出した`net`を`tax_target`で課税・非課税に分配する。レシート合計・分類／明細／人別参考額はこの共通処理を利用する。

DBの`discount_rate`は元DDLの`INTEGER NOT NULL`のまま、小数率はSQLiteのREALとして保持できる。共通読込・子再読込は`GetDecimal`で率を取得する（LEG-005）。例として、3,000円の1.1%引きは33円を差し引いた2,967円になる。読込だけでは率や保存時合計を変更しない。

オーケー会員割引（LEG-020）はレシート記載の額を`discount_fee`に手で入力する。店舗での商品単位の`floor(税抜単価 × 3 / 103)`はまとめ明細の金額だけから復元できない。単価100円を2個なら商品単位では4円、合計200円から計算すると5円になる。会員割引の専用計算は設けない。[入力例と注意点](user-guide.md#2-レシートの新規登録)。

## 2. 合計と内訳の丸め粒度の違い

### `Receipt.Total`（保存時の合計と一覧表示用）

1. グループごとの明細`net`を計算。
2. **レシート内の税率`Rate`ごと**に課税対象／非課税対象の金額をそれぞれ合算（分類が違っても税率が同じなら合算）。
3. 税率ごとの課税額を`T`、非課税額を`N`として、`Calculation.TaxRateSubtotal`を適用する。
   - 税込: `Math.Floor(T + N)`。整数円の明細では方式によって変化しない。
   - 税抜・`floor`: T・NをDecimalとし、`Math.Floor(T * (1D + rate / 100D) + N)`。税率別合算と戻り値もDecimalとする。
   - 税抜・`half_up`: Decimalで税額を計算し、`T + Math.Round(Decimal(T) * rate / 100, 0, AwayFromZero) + N`。
4. 税率ごとの結果を合計して`Convert.ToInt32`。

税率計算はDecimalで行う。例えば税抜10%の−100円は−110円、−50円は−55円になる。`half_up`では税額−0.5円を−1円へ丸める。会計計算にDBの保存時合計を混ぜず、税設定のプレビューは[入力検証](input.md#レシート別税端数方式の初期値)に従う。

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

税率別の会計合計を正本とし、グループ／明細の参考額の合計で上書きしない。`half_up`でも、税抜10%の15円を別々の2グループに入れると`Total=33円`、グループ表示の合計`34円`となる。

保存する設定は`TaxRoundingMode`だけで、集約単位のDB列は追加していない。会計合計の集約単位は「レシート内の税率ごと」で固定する。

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

税抜10%・+5円と−1円では、`floor`は`Total=4 / Expenses=5 / Incomes=-2`、`half_up`は`Total=4 / Expenses=6 / Incomes=-1`となる。

月・年集計では既存のInt32加算・変換とその順序を維持する。途中または符号別の集計が範囲外なら、最終合算が範囲内でも範囲超過となる。[表示時の扱い](input.md#金額範囲の扱い)。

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

選択順序は一致条件に影響しない。集計の対象者はUser.Codeで比較し、同コードなら別インスタンスや別の表示名でも一致させる。同名でも異なるコードは一致させない。User全体の等価比較は変更せず、DB・収支の符号判定にも影響しない。按分時に複数人を選択しても、採用明細から算入するのは1人分であり、選択者数を掛けない。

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
- 登録残高は日末の値と確定。`dateFrom`は残高の保存日時の日付部分の翌日00:00:00、`dateTo`は対象日の翌日00:00:00とし、推算では`date >= from AND date < to`で検索する。起点なしはMinValueから。最終日9999/12/31はMaxValueを含む上限とする。一般の期間読込の3引数呼出は従来の両端包含を維持する。対象日の小数秒・最後の1tickも含め、起点日の取引と翌日00:00:00は含めない。日付部分だけで区切り、保存日時・保存時合計・更新版を変更しない。
- 負のレシート合計（収入）があれば「`- Total`」のため残高は増える。
- 公開2引数の`Calculation.AutoBalance`は共有`Calculation.DataAccess`、`DataAccess.GetAutoBalance`は自身のインスタンスを読込元とする。後者は共有接続が未設定／別DBでも自身のDBを読み、共有設定を変更しない。同一日時の複数残高の優先順位はSQLで指定していない。評価額は推算に使わない。Int32の途中超過は例外となり、最終値が範囲内へ戻る場合も同様。

## 6. 為替換算

- 取得: 指定年度の`t_exchange_rates`から`base_currency=USD`、`quote_currency=JPY`を抽出。
- 月の代表レート: その月の末日に**日付が近い行**を選択。必ずしも月末当日のデータではない。
- 換算: `JPY残高 / middle_rate`、小数2桁、`MidpointRounding.AwayFromZero`。
- レートがない月は空欄。為替取得・データ投入の業務プロセスは確認できない。

[Receipt.vb](../../HouseholdAccountsBeta/HouseholdAccountsBeta/Data/Data/Receipt.vb)・[Calculation.vb](../../HouseholdAccountsBeta/HouseholdAccountsBeta/Logic/Calculation.vb)、[DataAccess.vb](../../HouseholdAccountsBeta/HouseholdAccountsBeta/DataAccess/DataAccess.vb)、[DataAccessList.vb](../../HouseholdAccountsBeta/HouseholdAccountsBeta/DataAccess/DataAccessList.vb)

レシートの登録・流用は店名・税区分・支払方法・明細を共通確認し、不備があれば確認やヘッダー転記前に中止する。金額範囲の既存警告・計算式・保存仕様は維持する。[必須入力](input.md#レシート)。

集計詳細は明細・グループの既存計算が範囲外なら表内で通知し、途中行を残さない。表示を切り替えて再計算し、成功・超過・他の例外でも表示設定を復元する。式・丸め・保存値は変更しない。[詳細表示](input.md#金額範囲の扱い)。

レシート一覧は表示用の行から元Receiptの金額を参照し、範囲外だけを表内の文字列へ変換する。正常時の整数とN0書式、Receipt.Totalの例外契約・計算・保存値は維持する。[一覧表示](input.md#金額範囲の扱い)。

明細の率値引もDecimalで行う。基礎金額からCeilingで整数化した値引額を差し引き、明細ごとに整数金額を確定してから税率別へ合算する。人数按分は整数化済みの明細金額を受け取り、従来のDoubleによる人数割りと条件を維持する。[明細のDecimal計算](calculation-contract.md)。
