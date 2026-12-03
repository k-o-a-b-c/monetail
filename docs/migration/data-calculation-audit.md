# 旧版／新版の計算・DBアクセス・移行境界照合

比較時点の記録。現在の仕様・実装状況・未決定事項は[新版の正本と実装台帳](../INDEX.md#新版の仕様)を参照する。

[← 機能・画面比較](feature-comparison.md) | [旧版計算契約](../legacy/calculation-contract.md) | [新版レシート計算／API](../specs/business/features/receipts.md#5-計算集計) | [旧DB](../legacy/database.md) | [新版レシートDB](../specs/db/features/receipts.md)

この文書は比較・監査時点の記録（後続の追記を含む）。現行の契約・進捗・優先順位は[文書索引](../INDEX.md)の正本・実装台帳・ロードマップを参照する。

## 照合の範囲と判定方法

2026-11-12時点の`main`を基点に、旧VB.NETの`Receipt`／`ReceiptDetail`／`Calculation`／`DataAccess`と、新C#の`ReceiptCalculator`／`ReceiptValidation`／`ReceiptManagement`、両DB定義を**静的照合**した。加えて、PR #154では**旧VBと新APIの実計算コードを同一の24ケースで別プロセス実行して結果を直接比較**した。金額の一部の互換性検証と、実DBの移行可否は区別する。

**直接対照テスト（24ケース、成功）**：共通の[入力JSON](../../tests/fixtures/receipt-parity-cases.json)を旧VBテストプロジェクト（.NET 8）へ渡し、旧`Receipt.Total`／`Incomes`／`Expenses`／`GroupCalculatedFee`／`DetailCalculatedFee`／明細値引後額を出力。新版APIの`ReceiptCalculator`（.NET 10）を同じデータ・同じグループ順で実行し、全項目を比較した。[GitHub Actions成功記録](https://github.com/k-o-a-b-c/monetail/actions/runs/43187316579)（旧VBから24ケース出力、新API対照xUnit 1件成功）。**旧データのDB読込・税率の取引日妥当性・0人/複数人の按分・旧版未対応の同グループ混合税率は対象外**。既存テスト単独の成功だけをもってこの直接比較に代えない。

- **対応**：同じ業務値を表現できる範囲の計算・トランザクションの契約がソース上で一致。
- **承認済み変更**：旧データの表現と新入力制約が異なるが、新版正本で明示済み。
- **要対応**：新旧の値／制約の同時保持が現状不可能、または移行前に方法を決める必要がある。
- **後続**：新版の振替・残高・支払メモ・人物別集計等が未実装／最終仕様未確定で、数値の一致をまだ判定できない。

工程6-D4-Bでは新版の計算・基本検証を`Monetail.Calculations`へ移し、API/Windows Clientから参照する。式や旧VB側の処理は変更せず、以下の監査上の対応/差異・人物按分の未決定範囲を維持する。API固有のマスタ検証はAPIに残す。

## 1. 金額計算の処理順と固定例

以下の既存照合結果は監査時の単価値引方式による記録。DEC-512の新版仕様・再検証は[計算契約](../specs/business/features/receipts.md#明細の値引計算)・[API実装台帳](../specs/api/implementation/transactions.md)を参照する。

| 項目 | 旧VB.NET | 新C# | 照合結果 |
| --- | --- | --- | --- |
| 単価・単価値引・数量・率値引 | `(fee-discount_fee)*quantity`を先に計算し、`Ceiling(基礎額*率/100)`を引く。Decimal | 監査時の `ReceiptCalculator` は同じ式。新版の確定仕様は[明細の値引計算](../specs/business/features/receipts.md#明細の値引計算)に変更 | **確定変更（DEC-512・未実装）**。監査時の一致結果は変更後の検証結果ではない |
| 税抜`floor` | 同率課税額を**レシート全体**で合算して`Floor(T*(1+r/100)+N)` | 同じ率の明細を科目をまたいで合算し`decimal.Floor` | **対応**。旧`TaxTarget=False`は新版`tax_rate=null`へ意味を変換 |
| 税抜`half_up` | 合算後の税額を`AwayFromZero`で丸めて加算。負の税も同じ規則 | `decimal.Round(..., AwayFromZero)` | **対応** |
| 税込 | 明細の値引後額を合算し、外税を加算しない | 同じ。内部の課税／非課税バケットは別でも会計合計は同額 | **対応** |
| レシート合計と参考額 | 会計合計はレシート全体・税率単位、グループ／明細参考額は各々の単位で丸める | 会計合計は全体、参考額はグループ内の税率単位・明細単位 | **従来の丸め境界を維持**。ただし新版は同科目に複数税率可 |
| 符号別収支 | 各**値引後明細**の正負で収入・支出を別集計・別丸め。会計合計と和が不一致になり得る | `Net < 0`と`Net > 0`で独立集計 | **対応**。科目のIncome/Expense区分だけでは符号を変更しない |
| 0人の人物・按分 | 0人の明細は全体会計合計に含む。人物按分時は0除算せず**算入しない** | 明細対象人物0人を保存可能。人物按分計算はまだ未実装 | **会計額は対応、人物別集計は後続** |
| 収支・参考額の数値上限 | 旧`Int32`最終変換、各画面の範囲超過通知。計算途中にDecimalを用いる | 新版は合計・符号別・グループ・明細の**それぞれの最終額**をInt32で検証。Decimal途中超過も拒否 | **近い契約だが境界の完全一致は未検証**。負額の相殺や個別参考額超過の両実装比較が必要 |
| 期間別の税率適合 | グループが保存しているマスタ税率を計算に使用。旧レシート再保存に新版と同じ期間履歴検証はない | 全明細の実税率について取引日の履歴候補を**更新時も**検証 | **承認済み変更**。旧税率を単純に持ち込んだレシートが新版で更新不可になる可能性 |

**両ソースから確認できる計算例（新C#では既存の`ReceiptCalculationTests`にも期待値あり）**

| 入力（税抜、課税10%） | 会計合計 | 参考額や収支 | 照合目的 |
| --- | ---: | --- | --- |
| 19円の明細2件を**異なる科目グループ**へ、`floor` | 41円 | 各明細・各グループの合計40円 | 同率・グループ横断の端数 |
| 15円の明細を2グループへ、`half_up` | 33円 | グループ参考額合計34円 | グループ間で参考額を合計しない |
| 単価1,503円、単価値引3円、数量2、率値引1.1%、`floor` | 3,263円 | 税前2,967円。half_upなら3,264円 | 単価値引→数量→Ceiling |
| 明細-5円、`floor`または`half_up` | -6円 | 収入-6円 | 負税額の丸め |
| 明細5円と-1円、`floor` | 4円 | 収入-2円・支出5円（和3円） | 収支の独立した丸め |
| 同じ5円と-1円、`half_up` | 4円 | 収入-1円・支出6円（和5円） | 正負混在と端数方式 |

**注意**：上表の`tax_rate=null`（非課税）と`tax_rate="0"`（課税0%）は新版で**別の税区分**として格納するが、税額だけでは区別できない。旧`TaxTarget=False`のレシートに税率0を設定していたかどうかも、旧`tax`コードとマスタを紐付けて検証すること。

**人物按分は未照合のまま残す**：旧`Receipt.GetGroupStatisticsList`は、明細のDecimalを`Double`へ変換して人数で割り、グループの`Double`へ加算してからDecimalへ戻す。新版DEC-157は明細別按分後にグループ内の税率別集計まで確定したが、**負額・小数配分の最終端数**は未決定。旧版から安易に`Decimal`の人数割りへ置き換えて「完全互換」と呼ばない。

**参照ソース**：[旧レシート](../../HouseholdAccountsBeta/HouseholdAccountsBeta/Data/Data/Receipt.vb)／[旧計算](../../HouseholdAccountsBeta/HouseholdAccountsBeta/Logic/Calculation.vb)／[新共通計算](../../src/Monetail.Calculations/Receipts/ReceiptCalculator.cs)／[新保存検証](../../src/Monetail.Api/Features/Monetail/Receipts/ReceiptValidation.cs)／[新計算テスト](../../tests/Monetail.Api.Tests/ReceiptCalculationTests.cs)。

## 2. DBアクセス・保存／読み取りの境界

| 対象 | 旧Windows版で確認 | 新版で確認 | 判定 |
| --- | --- | --- | --- |
| レシート新規ID | SQLiteトランザクション内で`MAX(seq)+1`。子の`seq`も並び順から振り直す | サーバー発行UUID v7。家計簿内の複合PK/FK | **承認済み変更**。移行時は旧→新IDの対応が必須 |
| 親子の作成・更新・削除 | 単一トランザクション。**更新時は子全削除→全再挿入**。削除は対象者→明細→グループ→親 | 単一DBトランザクション。更新は既存`groupId/detailId`を維持する差分更新。削除は対象者→明細→グループ→親 | **原子性は対応、子IDの維持方法は変更** |
| 競合・再送 | 親に`revision_token`、UPDATE/DELETEで照合。重複要求IDによる成功再送の契約はない | 親の`revision`、`requestId`記録・同一要求の再送、確定前の参加／権限・マスタ再照合 | **承認済み強化** |
| レシート一覧読取 | 親と子をLEFT JOINの**1回の階層SELECT**で読込み、未設定子があっても親を保持。合計はモデルで再計算 | 一覧は親7フィールドの概要を最大100件カーソル取得。詳細は別APIで親→グループ→明細→人物を取得 | **承認済み変更**。旧版の明細人数0警告・再計算差異を親一覧だけで復元できない |
| 保存済み合計 | `t_receipts.total`はNULL可。表示・集計は再計算額、保存値は比較用に保持 | `total_amount`はNOT NULLのInt32。**詳細GETに保存時合計なし** | **移行上の要対応**。NULL保存額を推測で0や再計算額に置換しない |
| 旧マスタの参照 | `t_receipt_groups.tax`は税率マスタの**コード**で、DBの税率マスタFKはない | 新`tax_rate`は**明細の実数値**、保存時に期間履歴と照合 | **値の変換が必須**。コード`8`を無条件に8%と読まない |
| NULL文字列 | 旧DataAccessは所在地とタグのNULLを**読取時のみ空文字に変換**、元DB値は変えない | 新版は所在地・各メモのNULLを意味ある保存値として扱い、未編集時に元値を保持するUI契約 | **承認済み差異**。移行SQLでNULL/空文字を勝手に同一化しない |
| 人物・所有者 | 旧`m_user.account_name`とWindows利用者名を一部の参照・表示に使う | 認証アカウントと家計簿の**人物ID対応**・支払方法所有者を検証 | **移行時に明示的対応表**が必要。名前の自動照合は禁止 |
| 振替・残高・支払メモ | 旧版にSQLとトランザクションあり。残高は指定日終了時点、支払メモは全行の一括UPSERT | 新版で対応する業務テーブル/API/集計経路は後続 | **後続**。旧データの変換可否と計算互換はまだ断定不可 |

**参照ソース**：[旧SQL](../../HouseholdAccountsBeta/HouseholdAccountsBeta/DataAccess/DataAccess.vb)／[新版レシート保存](../../src/Monetail.Api/Features/Monetail/Ledgers/ReceiptManagement.cs)／[旧DDLと危険箇所](../legacy/database.md)／[新版DB](../specs/db/features/receipts.md)／[新版API](../specs/api/features/receipts.md)。

## 3. 新たに見つかった移行時の重要差異と事前検査

これらは**既存の承認済み仕様を否定せず、実データ投入前の矛盾・境界を明確にする**もの。まだデータ移行SQLは作らない。

| 優先 | 差異／影響 | 旧版側の根拠 | 新版側の根拠 | 必要な判断・検証 |
| --- | --- | --- | --- | --- |
| **高** | **保存時合計NULLを無損失でそのまま新`total_amount`へ格納できない**。新カラムはNOT NULL、旧はNULL可 | `t_receipts.total`（SQLite NULL可）、`SavedTotal As Long?` | `ledger_receipts.total_amount INTEGER NOT NULL`、Int32 | **旧保存値を補正しない方針と物理制約が衝突**。NULLあり件数・Int32外保存額件数を事前集計し、別格納・履歴保持等の扱いを**ユーザー承認のうえ**決める |
| **高** | **空の科目グループ**：旧画面はグループだけ追加可能、レシート全体として明細が1件あれば保存を許すため、空グループが残る可能性 | `RegisterForm.AddGroupButton_Click`でグループ作成、`HasRequiredReceiptInput`は`Any(Details.Count>0)` | `ReceiptValidation.Parse`は**すべてのグループに明細1件以上**を要求 | 旧DB内の空グループ数を調べ、移行時にグループメモ・税率情報を失わない扱いを決める。**実データに存在するとは未確認** |
| **高** | **時刻精度の変更**：旧`date TEXT`と`DateTime`は秒未満を格納し得る。一覧SQLの上限`23:59:59`は秒未満の終端レコードを取りこぼし得る | 旧`GetReceipts(Year,Month)`の`BETWEEN`上限、元DDLのTEXT | 新`transaction_at`は`yyyy-MM-ddTHH:mm:ss`の**秒精度のみ** | 秒未満・日時形式の異種値・同一秒への集約を**旧DBのSQL直接照会**で検査。移行時の丸め・切捨て・保存場所を決め、旧一覧に表示されない行も見落とさない |
| **高** | **グループ税率コード→明細税率**：課税対象Falseは非課税へ、Trueは旧税率**コードをマスタから実率に変換**する必要がある | 旧`t_receipt_groups.tax`、`t_receipt_details.tax_target` | 新`ledger_receipt_details.tax_rate` NULL／Decimalと履歴照合 | 存在しない旧コード・同コードに対する率の揺れ・期間外の率・課税0%と非課税を検査。率が数値的に同じでも税区分の意味を落とさない |
| **高** | **新版での再保存不可**：取引日時・マスタ有効期間・税率履歴が旧値を覆わない場合、メモ変更だけでもAPIが全明細を拒否する | 旧グループ税率と旧マスタの使用 | `ValidateForSave`と全明細の現行候補照合 | 過去期間の履歴整備、読取互換・変更制限の表示方法を移行前に確定。**単なるマスタ追加で保存済み業務値を自動変更しない** |
| **中** | **グループ／明細の識別・順序**：旧複合Seq、更新時に子を作り直す。新版は子IDを保持し、明細`display_order`で表示 | 旧`SetChildSequence`・`DeleteReceiptGroups` | 新`ReceiptManagement`・`display_order` | 旧Seq→新UUIDと旧子順の対応表を保持し、同科目グループの重複・名称変更・空グループを検査 |
| **中** | **人物の割当・支払方法の所有者**：旧人物コードとWindowsアカウント名は新版の認証ユーザーIDではない | `m_user`、`m_payment_classification`、`t_receipt_detail_users` | 新家計簿・人物・参加者・所有者複合FKと権限 | 旧人物／支払方法／家計簿の明示マッピング。NULL所有者や参照欠損があれば手動確認 |
| **中** | **旧DBに制約が弱い参照**：旧グループ税コードに税率FKなし、旧ポイントもレシートFKなし | 旧DDLと実コード | 新レシートは強い複合FK・CHECK。ポイントは後続 | FK検査に加え**アプリ上の論理参照**（旧税コードとポイント）を別集計。孤児・不正コードを黙って除去しない |
| **中** | **割引率の保存型**：旧SQLiteはINTEGER宣言でも実データがREALとなり得る。新版はDecimal文字列TEXT | 旧`GetDecimal`・DDL | 新`discount_rate TEXT`・InvariantCulture検証 | 旧REALの小数率をどの精度でDecimal文字列へ写すか決め、再計算・保存済み額の差を固定例で確認 |

**直接チェックしたい旧DBの最小SQL例（実データには未実行）**：

```sql
-- 保存合計のNULL・新版Int32外の存在確認
SELECT COUNT(*) AS receipts,
       SUM(total IS NULL) AS null_totals,
       SUM(total IS NOT NULL AND (total < -2147483648 OR total > 2147483647)) AS out_of_int32
FROM t_receipts;

-- 少なくとも1つの空グループ（子明細0件）
SELECT COUNT(*) AS empty_groups
FROM t_receipt_groups g
WHERE NOT EXISTS (
  SELECT 1 FROM t_receipt_details d
  WHERE d.receipt_seq=g.receipt_seq AND d.group_seq=g.seq
);

-- マスタに存在しない税率コード（FKの宣言がない）
SELECT g.tax, COUNT(*) AS groups_count
FROM t_receipt_groups g LEFT JOIN m_tax_rate t ON t.code=g.tax
WHERE t.code IS NULL
GROUP BY g.tax;

-- 税対象の実態。非課税へ移す明細の件数確認
SELECT tax_target, COUNT(*) AS details_count
FROM t_receipt_details
GROUP BY tax_target;
```

日付の異種形式と小数秒の検出はSQLiteの`typeof(date)`・`length(date)`・`substr(date,...)`等を**実際の保存例に合わせて**設計する。旧`System.Data.SQLite`の日付保存表現を、根拠なく全件ISO文字列と仮定しない。

### 金額値引への変更に伴う移行境界（DEC-512）

旧単価値引額と数量の積が符号付きInt32に収まる場合、明細全体の金額値引額として表現すれば旧式と代数的に等価になる。積が範囲外となる場合は同じ値を新しい列に格納できない。旧Windows版DBと旧形式の開発中API用DBの既存データについて、この境界・成功再送記録の扱いは移行が必要になった段階で別途確認・承認する。切り詰め・丸め・分割等の扱いは未決定であり、移行処理は今回の対象外。[DB初期化・Migrationの運用境界](../deployment/api-operations.md#db初期化登録復旧コマンド)に従う。実データの該当件数は未確認。

## 4. 次の検証順序・未完了判定

1. **旧DB実値の棚卸し**：上記SQL、日時の異種形式・小数秒、実率マスタと旧税コード、同科目の重複、0人明細、未知の科目／支払方法／人物、NULLメモ、割引率REALを集計。**実運用DBに未アクセス**なので、件数と発生率を推測しない。
2. **計算の対照テスト**：正常値24ケースの直接比較結果は[照合の範囲](#照合の範囲と判定方法)・第1節を参照。双方の例外契約・途中Decimal超過・入力制約不一致・実DB読込からの対照は未検証。金額値引への変更後の対照は[レシートAPI実装台帳](../specs/api/implementation/transactions.md)に従う。
3. **旧版の人物別集計を固定例にする**：対象者0・1・複数、完全/部分一致、人数按分、負額・半端な割り算、税込/税抜、`floor/half_up`。新版の人物別APIが実装されてから差分を測定する。
4. **振替・残高・為替**：旧日末境界・税後レシート額と振替の加減算、基準残高なし／取引なしの`Nothing`、月末・閏日・最大日・USD中値と欠損を固定例化。新版業務API未実装時点で同等性を宣言しない。
5. **移行試験**：旧DBの**コピー**と新空DBで件数・親子ID対応・NULL・金額・日付・FK・再計算差額・画面表示を照合。DB初期化とMigrationの運用境界は[運用正本](../deployment/api-operations.md#db初期化登録復旧コマンド)、一度きりの移行は[旧DB引継ぎ](legacy-database.md)を参照する。

**完了条件**：正常値24ケースの直接対照は完了。ただし旧データの値域を確認し、**高優先度の非互換の扱いを確定**し、例外／入力境界・人物按分を含む追加の対照テストと移行コピーの差分結果を記録して初めて「計算・DB・移行も照合済み」とする。本書は静的監査と限定した直接対照の記録。詳細な正本は[旧計算](../legacy/calculation-contract.md)、[新版レシート](../specs/api/features/receipts.md)、[移行方針](legacy-database.md)、[検証記録](../../tests/README.md)とし、本書からこれらの仕様を変更しない。

## 計算の互換性と表現の対応

新版の正式レシート計算は工程6-D4-Bで`Monetail.Calculations`へ移動し、API/Windows Clientが同じDLLを使用する。新版の計算は[レシート業務仕様](../specs/business/features/receipts.md#5-計算集計)に従う。検証順序・最終変換境界は維持する。旧VBの計算ソースは変更しない。新旧の比較テストと固定期待値による検証は[API実装台帳](../specs/api/implementation/transactions.md#レシート履歴候補の確定契約との差分利用者確認済み2026-11-27以降)を参照。構成は[APIの参照関係](../architecture/api.md#共通計算の参照関係工程6-d4-b実装済み)、新版固有の保存検証は[レシートAPI](../specs/api/features/receipts.md#3-レシートの値業務制約)を参照。

**税設定の表現**：旧VBの引数・値は旧版の計算互換性を説明する。新版のAPIの値は[レシートAPIの税設定](../specs/api/features/receipts.md#3-レシートの値業務制約)、DBの保存は[共通DB仕様](../specs/db/common.md#列挙型の保存)に従い、C#内部では型付きenumを用いる。`Inclusive`／`Exclusive` は旧版の `0`／`1`、`Floor`／`HalfUp` は旧版の `floor`／`half_up` と同じ計算規則に対応する。表現の変更で計算式・端数処理・集計単位・金額の期待値は変更しない。旧版の値・コードも変更しない。

比較時点で残っていた論点は、人物按分の小数・負額の最終丸めと、人物別レシート全体・期間合計の集約単位。現在の契約と差分は[レシート業務仕様](../specs/business/features/receipts.md#合算丸め境界)と[API実装台帳](../specs/api/implementation/transactions.md)を参照する。

### 実装言語間で一致させる要素

| 項目 | 避けるべき変更 |
| --- | --- |
| 金額演算 | `Double`→整数・`Decimal`の変更で端数が変わる場合がある。変更する場合は期待値を確認 |
| 税計算 | 税率別合算の単位と保存済み方式を維持。両方式とも合算・税計算はDecimal。floorは負の方向への切り捨て、half_upは税額の`AwayFromZero` |
| 負額 | `floor`は0方向でなく負の無限大方向。`half_up`は税額の中間値をゼロから遠い側へ丸める |
| 割引 | 旧版は[買い物明細の金額](../legacy/calculation-contract.md#1-買い物明細の金額旧windows版)、新版は[明細の値引計算](../specs/business/features/receipts.md#明細の値引計算)に従う。率値引のCeilingと税処理の順序は維持 |
| 按分 | 人数割りの後にグループ単位で税計算。既存`floor`の切り捨てを保持し、`half_up`の個人最終端数は四捨五入 |
| 日時 | 登録された`DateTime`と日時境界をUTCへ読み替えてはいけない（既存DBはローカル時刻運用） |
| DB | 物理型とVB読込型の不整合は実DBで検証してから変換 |
