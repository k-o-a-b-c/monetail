# 振替DB仕様

物理仕様は[振替DB正本](specs/db/features/transfers.md)に移行した。実装差分・未決定事項は[業務DB実装台帳](specs/db/implementation/business.md#振替)、外部契約は[振替API](specs/api/features/transfers.md)を参照する。

## DB実装の範囲

[業務DB実装台帳](specs/db/implementation/business.md#振替)・[テスト台帳](../tests/README.md#振替db確定範囲の実装)を参照する。

<a id="業務と入力値確定"></a>

## 物理列・キー・制約

[振替DB正本](specs/db/features/transfers.md#ledger_transfers)を参照する。

## 振替DB保存の原子性・更新版・索引（2026-11-15確定）

[振替DB正本](specs/db/features/transfers.md#保存削除時の整合性)を参照する。
