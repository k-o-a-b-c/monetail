# 業務DBの実装差分

[DB仕様の入口](../README.md#業務db) · [API実装台帳](../../api/README.md)

## ハッシュの保存形式

- [業務再送記録](../../../ledger-operation-retries.md)の `operation_requests.request_hash` は[OperationRequest](../../../../src/Monetail.Api/Features/Monetail/Operations/OperationRequest.cs)と[LedgerModel](../../../../src/Monetail.Api/Features/Monetail/Ledgers/LedgerModel.cs)で現在string/TEXT。SHA-256の16進数化を廃止し、[共通DB仕様](../common.md#ハッシュの保存)の32バイトBLOBに変更する。照合時は参照同一性ではなくバイト列の値の一致を使う。成功再送の同一性・不一致再使用・原子性のテストを維持する。
- 家計簿招待の `ledger_invitations.token_hash` も同じ形式に従う。現行の物理型・関連実装の全経路は未照合。
- 初期化・構造検証・関連テストを新しい物理仕様に整合させる。正式リリース前のMigrationや既存DBの自動変換は行わない。

業務DB全体の詳細照合、生成スキーマ・実行検証は未実施。
