# レシートDBの物理設計（DBモデル・初期化実装済み）

物理仕様は[レシートDB正本](specs/db/features/receipts.md)へ移行した。実装差分・未決定事項は[業務DB実装台帳](specs/db/implementation/business.md)、APIは[レシートAPI](specs/api/features/receipts.md)、計算は[計算契約](12-calculation-contract.md)を参照する。

## 1. 全体構造とキー

[レシートDB正本](specs/db/features/receipts.md#全体構造)を参照する。

## 2. `ledger_receipts`（レシート親）

[レシートDB正本](specs/db/features/receipts.md#ledger_receipts)を参照する。

## 3. `ledger_receipt_groups`（科目グループ）

[レシートDB正本](specs/db/features/receipts.md#ledger_receipt_groups)を参照する。

## 4. `ledger_receipt_details`（明細）

[レシートDB正本](specs/db/features/receipts.md#ledger_receipt_details)を参照する。

<a id="メモの共通null正規化親科目グループ明細"></a>

### 所在地・メモのNULL正規化

[レシートDB正本](specs/db/features/receipts.md#保存削除時の整合性)を参照する。

## 5. `ledger_receipt_detail_people`（対象人物）

[レシートDB正本](specs/db/features/receipts.md#ledger_receipt_detail_people)を参照する。

## 6. FK・保存・読取の原則

[レシートDB正本](specs/db/features/receipts.md#保存削除時の整合性)を参照する。

## 実装境界

[レシートDB正本](specs/db/features/receipts.md#保存削除時の整合性)を参照する。

