# 残高DB仕様

物理仕様は[残高DB正本](specs/db/features/balances.md)に移行した。実装差分は[業務DB実装台帳](specs/db/implementation/business.md#残高推算残高)、外部契約は[残高API](specs/api/features/balances.md)・[推算残高API](specs/api/features/balance-estimates.md)を参照する。

## 物理列・キー・制約

[残高DB正本](specs/db/features/balances.md#ledger_balances)を参照する。

## 原子性・更新版・再送

[残高DB正本](specs/db/features/balances.md#保存削除時の整合性)を参照する。

## 索引・初期化

[残高DB正本](specs/db/features/balances.md#ledger_balances)・[共通DB仕様](specs/db/common.md#初期化)を参照する。
