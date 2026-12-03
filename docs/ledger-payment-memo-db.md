# 支払メモDB仕様

物理仕様は[支払メモDB正本](specs/db/features/payment-memos.md)に移行した。実装差分は[業務DB実装台帳](specs/db/implementation/business.md#支払メモ)、外部契約は[支払メモAPI](specs/api/features/payment-memos.md)を参照する。

## 物理列・キー・制約

[支払メモDB正本](specs/db/features/payment-memos.md#ledger_payment_memos)を参照する。

## 監査列・再送記録

[支払メモDB正本](specs/db/features/payment-memos.md#保存削除時の整合性)を参照する。

## 索引・初期化

[支払メモDB正本](specs/db/features/payment-memos.md#ledger_payment_memos)・[共通DB仕様](specs/db/common.md#初期化)を参照する。
