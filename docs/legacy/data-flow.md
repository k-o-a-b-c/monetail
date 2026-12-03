# DBリレーション・データフロー・更新境界

旧Windows版の保存・読込の境界。列と旧版DB内の更新SQLは[DB定義](database.md)を参照する。

## 1. 物理外部キー（DDLで確認済み）

以下はアップロードされた実DDLに**明示されている外部キー**のみを使ったER図。元のDDLは16テーブル・90列・17外部キーで、税端数移行後は92列、更新版移行後は95列になるが、テーブルと外部キーの数は変わらない。必須項目と主キーの詳細は [DB定義](database.md)。

```mermaid
erDiagram
  m_user ||--o{ m_payment_classification : "user_code"
  m_user ||--o{ m_shop : "user_code"
  m_user ||--o{ t_receipt_detail_users : "user_code"
  m_point_classification ||--o{ m_payment_classification : "default_point_code"
  m_point_classification ||--o{ m_shop : "default_point_code"
  m_point_classification ||--o{ t_receipt_points : "code"
  m_group_classification ||--o{ m_shop : "default_group_classification_code"
  m_group_classification ||--o{ t_receipt_groups : "group_classification_code"
  m_payment_classification ||--o{ t_receipts : "payment_classification_code"
  m_payment_classification ||--o{ t_transfers : "from_payment_classification_code"
  m_payment_classification ||--o{ t_transfers : "to_payment_classification_code"
  m_payment_classification ||--o{ t_balance_groups : "payment_classification_code"
  m_payment_classification ||--o| t_payment_memo : "payment_classification_code"
  t_receipts ||--o{ t_receipt_groups : "receipt_seq"
  t_receipt_groups ||--o{ t_receipt_details : "receipt_seq + group_seq"
  t_receipt_details ||--o{ t_receipt_detail_users : "receipt_seq + group_seq + detail_seq"
  t_balances ||--o{ t_balance_groups : "balance_seq"
```

**外部キー総数は17件**。図の多重度は物理制約だけで実データ件数や運用上の入力必須を保証するわけではない。

### 物理的に結合されていない重要な情報

| 意味上の関係 | 現在の実体 | リスク |
| --- | --- | --- |
| レシート ↔ 店舗マスタ | `t_receipts.shop_name` と `m_shop.name` の**文字列照合** | 名前変更・同名店舗・ユーザーごとの同名店舗でマッチが曖昧 |
| ポイント行 ↔ レシート | `t_receipt_points.receipt_seq` は存在するが、**FKなし** | レシートを削除しても孤児行が残り得る |
| レシートグループ ↔ 税率マスタ | `t_receipt_groups.tax` を税率**コード**として解釈するが、**FKなし** | コード不整合時に税率取得できない |
| 為替レート | `t_exchange_rates` は単独表 | 口座別通貨コードを物理FKで持つ構造ではない |

## 2. レシート保存フロー（現行）

```mermaid
flowchart TD
    A["RegisterForm: ヘッダーは画面に保持、Groups/Details/Usersは既存どおり編集"]
    A2["必要な登録確認後、画面のヘッダー値をReceiptへ転記"]
    B{"Receipt.Seq = 0 ?"}
    C["DataAccess.RegisterReceipt"]
    D["DataAccess.UpdateReceipt"]
    E["SQLiteTransaction開始"]
    F["ヘッダーINSERTと子INSERT"]
    G["ヘッダーUPDATE"]
    H["子の削除 → 子INSERT"]
    I["Commit / 例外時Rollback"]
    A --> A2
    A2 --> B
    B -->|新規| C
    B -->|更新| D
    C --> E
    D --> E
    E --> F
    E --> G
    G --> H
    H --> I
    F --> I
```

- 必須項目と金額は[入力検証](input.md)に従う。保存確認後に画面のヘッダーを転記する。流用は確認後に`Seq = 0`として新規登録し、元DB行を保持する。

### 親子の更新・削除順

- `UpdateReceipt`: 親UPDATE → `DeleteReceiptGroups`（**対象者割当 → 明細 → グループ**）→ グループ・明細・対象者割当を再INSERT。
- `DeleteReceipt`: `DeleteReceiptGroups`（上記の順）→ **レシート親DELETE**。
- 更新・削除とも既存のトランザクション内で行い、途中のDELETE・INSERTや親DELETEが失敗すると、そのトランザクション内のDB変更をすべてRollbackする。物理FK制約に `CASCADE` は追加しない。
- `t_receipt_points` はこれらの削除処理に登場しない。実データがあれば別途取り扱いが必要。

## 3. レシートの読み込みフロー

### 一覧・残高推算の階層一括読込

`GetReceipts`（月次・年次・分類別詳細）と`GetPaymentReceipts`（残高推算等）は共通の`ReceiptHierarchySelect`／`ReadReceiptHierarchy`を通る（LEG-026）。親、グループ、明細、対象者を4表のLEFT JOINでまとめ、複合キーと並び順に従って各要素を一度だけ生成する。Seq=0も有効。マスタ未読の場合だけ別途取得し、同じDataAccess内のマスタ参照を使う。

| 読込 | 絞り込みと順序 |
| --- | --- |
| `GetReceipts` | 月初／年初から最終日の23:59:59まで（同秒の小数部は範囲外）。支払方法は親で絞り、-1は全口座。分類条件はグループのJOINに置く。親は日時・Seq降順 |
| `GetPaymentReceipts` | 支払方法コードは-1を含め完全一致。通常の期間指定は両端包含、`endExclusive=True`は上端を除外する。親はSeq昇順で読み、残高推算の整数加算順を保つ |

子のない親・グループ、対象者なしの明細も保持する。グループ・明細はSeq昇順、対象者はコード昇順。税端数方式・更新版と`t_receipts.total`を読み、後者はNULLを含む`SavedTotal As Long?`へ保持する。一覧では[再計算値と比較](input.md#保存時合計との差額)し、読込だけでDBを変更しない。

### 編集開始時の子再読込

`LoadReceiptChildData`は既存の個別SELECTで別の一時Receiptへ全グループ・明細・対象者を読み込む（LEG-040）。成功後だけ元のGroupsをClear／AddRangeで入れ替え、コレクション参照を保つ。該当する子が0件なら空へ更新する。失敗時は例外を返し、子の値と参照を保持する。成功・失敗ともヘッダー、税設定、更新版、ポイント、読込時合計は変更しない。

### 読込時のNULL・小数率

両ヘッダー読込の所在地とタグ、グループと明細のタグはSQL NULLだけを空文字に変換する。明示的な登録・更新では画面の空欄を空文字として保存する。必須の店名・品名や数値列には適用しない。両階層読込と子再読込は値引率を`GetDecimal`で取得する（LEG-005）。格納可能な型は[計算契約](calculation-contract.md#1-買い物明細の金額旧windows版)を参照する。

## 4. 振替・残高のフロー

```text
RegisterTransferForm → DataAccess.RegisterTransfer/UpdateTransfer/DeleteTransfer
  └── t_transfers （seq、振替日時・移動元・移動先・金額）

RegisterBalanceForm → DataAccess.RegisterBalance/UpdateBalance/DeleteBalance
  ├── t_balances （seq、日付）
  └── t_balance_groups （支払方法ごとの登録残高・任意の評価額）

RegisterPaymentMemoForm → DataAccess.RegisterPaymentMemo
  └── t_payment_memo （支払方法ごとの最終チェック日・メモ）
```

**残高・振替のNULLタグ（LEG-028）**: `t_balances.tag`・`t_balance_groups.tag`・`t_transfers.tag`は6箇所の読込でNULLだけを空文字へ変換し、日時・金額・評価額・支払方法・保存済みNULLと既存の保存SQL・計算・画面操作を維持する。

**残高削除（LEG-027）**: `DataAccess.DeleteBalance`は既存トランザクション内で**`t_balance_groups` → `t_balances`**の順に対象残高の子・親を削除する。親DELETEが失敗した場合は先行する子DELETEもRollbackし、例外を呼出元へ伝える。変更はDELETE順だけで、製品のFK設定・DDL・画面操作は維持する。


**支払メモ一括保存（LEG-012）**: 入力リストが空なら処理を終える。既存のUPSERTをリスト順に1つのトランザクションで実行し、全件成功時にCommitする。末尾行などで失敗した場合は、その一括保存の先行する追加・更新もRollbackして例外を呼出元へ伝え、トランザクションを破棄する。保存SQL・パラメーター・NULLの日付／タグの扱い、画面の終了時確認は変更しない。画面から空のメモを渡す場合は従来どおり空文字となる。


推算期間・出金と入金の加減算は[計算契約](calculation-contract.md#5-残高推算の契約)を参照する。

## 5. 採番と編集競合

レシート・振替・残高は`BEGIN IMMEDIATE`後に`MAX(seq)+1`を取得する（LEG-003）。ロック失敗時は変更を戻し、ロック解放後に同じ接続で再試行できる。

親3表の`revision_token`を内部プロパティ`RevisionToken`へ読み込む（LEG-016）。登録・更新は新しいN形式のGUIDを発行し、Commit成功後だけモデルへ反映する。更新は`seq`と読込時の版が一致した1行を変更してから子を入れ替える。削除では同じ書込トランザクション内で子を消す前に照合し、親DELETEにも版条件を付ける。版の不明・相違・削除済み行は`DBConcurrencyException`とし、親子・監査情報・モデルの版を保持する。流用は元の版を持ち越さず、Seqが再利用されても古い編集は通らない。

競合時は警告して入力・画面を保持し、成功扱いにしない。閉じて一覧から開き直すと最新内容を読み込む。自動マージ・強制上書き・自動再保存は行わない。DBへの適用と併用の制約は[更新版の照合](database.md#7-更新版の照合leg-016)を参照する。

[DataAccess.vb](../../HouseholdAccountsBeta/HouseholdAccountsBeta/DataAccess/DataAccess.vb)・[実SQLite DDL](database/schema/monetail_schema.sql)・[テスト台帳](../../tests/README.md)
