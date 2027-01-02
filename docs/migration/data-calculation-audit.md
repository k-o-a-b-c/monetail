# 旧DBの事前検査と計算の引継ぎ

[旧DB引継ぎ全体](legacy-database.md)で使う検査項目と計算差分。現行の規則は[新版レシートの計算契約](../specs/business/features/receipts.md#5-計算集計)と[新版レシートDB](../specs/db/features/receipts.md)を参照する。

## 計算と保存値の対応

- 旧版ではグループ税率コードをマスタから実率へ引く。課税対象外は非課税NULL、課税対象の税率0%は数値の0とし、金額だけで判別しない。税込／税抜の旧`0`／`1`と`floor`／`half_up`は計算方式として対応する。新版の列・APIの表現はそれぞれの正本に従う。
- 会計合計は旧版でもレシート全体で同率を先に合算する。グループと明細の参考額、正負別の収入と支出には別の丸め境界がある。参考額を足して会計合計と比較しない。負額の方向、Decimalの途中超過とInt32の最終変換、科目内複数税率、税率の取引日適合を検査する。[旧計算契約](../legacy/calculation-contract.md)
- 人物0人の明細は会計額に含む。旧版の人別集計では0人は按分に算入せず、人数割りにDoubleを用いる。新版の人物按分と負額・小数配分の最終丸めの確定範囲は[合算・丸めの境界](../specs/business/features/receipts.md#合算丸め境界)を参照する。按分の互換性は未検証。
- 旧版の更新は子全削除・全再挿入。新版に移す際は親・子の複合Seqを新しいID・表示順へ対応付け、同一レシート内の同じ科目のグループを統合する。重複や空グループがあれば、メモ・税率を失わない変換方法を確認する。
- 所在地・タグのNULLは旧画面では空欄になるが、読込・表示でDBは変わらない。移行時はDBに格納されたNULL・空文字を確認する。

## 3. 新たに見つかった移行時の重要差異と事前検査

合成データで検査手順を確認してから旧実DBの作業コピーを読み取り専用で調べる。件数や発生率は事前に仮定しない。

| 優先 | 差異／影響 | 旧版側の根拠 | 新版側の根拠 | 必要な判断・検証 |
| --- | --- | --- | --- | --- |
| **高** | **保存時合計NULLを無損失でそのまま新`total_amount`へ格納できない**。新カラムはNOT NULL、旧はNULL可 | `t_receipts.total`（SQLite NULL可）、`SavedTotal As Long?` | `ledger_receipts.total_amount INTEGER NOT NULL`、Int32 | **旧保存値を補正しない方針と物理制約が衝突**。NULLあり件数・Int32外保存額件数を事前集計し、別格納・履歴保持等の扱いを**ユーザー承認のうえ**決める |
| **高** | **空の科目グループ**：旧画面はグループだけ追加可能、レシート全体として明細が1件あれば保存を許すため、空グループが残る可能性 | `RegisterForm.AddGroupButton_Click`でグループ作成、`HasRequiredReceiptInput`は`Any(Details.Count>0)` | `ReceiptValidation.Parse`は**すべてのグループに明細1件以上**を要求 | 旧DB内の空グループ数を調べ、移行時にグループメモ・税率情報を失わない扱いを決める。**実データに存在するとは未確認** |
| **高** | **時刻精度の変更**：旧`date TEXT`と`DateTime`は秒未満を格納し得る。一覧SQLの上限`23:59:59`は秒未満の終端レコードを取りこぼし得る | 旧`GetReceipts(Year,Month)`の`BETWEEN`上限、元DDLのTEXT | 新`transaction_at`は`yyyy-MM-ddTHH:mm:ss`の**秒精度のみ** | 秒未満・日時形式の異種値・同一秒への集約を**旧DBのSQL直接照会**で検査。移行時の丸め・切捨て・保存場所を決め、旧一覧に表示されない行も見落とさない |
| **高** | **グループ税率コード→明細税率**：課税対象Falseは非課税へ、Trueは旧税率**コードをマスタから実率に変換**する必要がある | 旧`t_receipt_groups.tax`、`t_receipt_details.tax_target` | 新`ledger_receipt_details.tax_rate` NULL／Decimalと履歴照合 | 存在しない旧コード・同コードに対する率の揺れ・期間外の率・課税0%と非課税を検査。率が数値的に同じでも税区分の意味を落とさない |
| **高** | **新版での再保存不可**：取引日時・マスタ有効期間・税率履歴が旧値を覆わない場合、メモ変更だけでもAPIが全明細を拒否する | 旧グループ税率と旧マスタの使用 | 取引日と全明細に対する現行マスタの照合 | 過去期間の履歴整備、読取互換・変更制限の表示方法を移行前に確定。**単なるマスタ追加で保存済み業務値を自動変更しない** |
| **中** | **グループ／明細の識別・順序**：旧複合Seq、更新時に子を作り直す。新版は子IDを保持し、明細`display_order`で表示 | 旧`SetChildSequence`・`DeleteReceiptGroups` | 新`ReceiptManagement`・`display_order` | 旧Seq→新UUIDと旧子順の対応表を保持し、同科目グループの重複・名称変更・空グループを検査 |
| **中** | **人物の割当・支払方法の所有者**：旧人物コードとWindowsアカウント名は新版の認証ユーザーIDではない | `m_user`、`m_payment_classification`、`t_receipt_detail_users` | 新家計簿・人物・参加者・所有者複合FKと権限 | 旧人物／支払方法／家計簿の明示マッピング。NULL所有者や参照欠損があれば手動確認 |
| **中** | **旧DBに制約が弱い参照**：旧グループ税コードに税率FKなし、旧ポイントもレシートFKなし | 旧DDLと実コード | 新レシートは強い複合FK・CHECK。ポイント専用機能は保留 | FK検査に加え、旧税コードの論理参照と旧ポイントのマスタ・取引の件数、取引と元レシート・ポイント種別との対応を確認する。孤児・不正コードを黙って除去しない。記録がある場合は引継ぎ方法を別途判断し、元データを変更しない |
| **中** | **割引率の保存型**：旧SQLiteはINTEGER宣言でも実データがREALとなり得る。新版の格納先はレシートDBの正本を参照 | 旧`GetDecimal`・DDL | 新`discount_rate TEXT`・InvariantCulture検証 | 旧REALの小数率をどの精度でDecimal文字列へ写すか決め、再計算・保存済み額の差を固定例で確認 |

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

## 移行リハーサルで照合するもの

作業コピーと新空DBで、件数、親子ID対応、[保存時合計と再計算との差および仮登録化](legacy-database.md#レシートの会計合計を照合する)、NULL、金額・型、日付、外部キーと論理参照、画面の表示を照合する。残高・振替・為替は日末の境界、起点なし・取引なし、閏日・最終日、USD中値の欠損を含めて確認する。[旧DBの健全性確認](../legacy/db-audit.md)・[振替データの引継ぎ](legacy-database.md#振替データの引継ぎ)

過去の同一入力・実計算の対照では単価値引方式の24ケースを照合した。適用範囲は合成入力の計算で、旧DBの読取からの移行、取引日時点の税率検証、人物按分、旧版にない同グループ内の複数税率を含まない。DEC-512による変更後の対照と実装状況はAPI実装台帳で確認する。[照合の原文](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/legacy-new-data-calculation-audit.md#照合の範囲と判定方法)・[レシート実装台帳](../specs/api/implementation/transactions.md)
