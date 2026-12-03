# レシート機能：旧実装ガイドの参照先

業務・API・DB・画面の確定仕様と検証条件は各正本・実装台帳へ集約した。旧リンクからの案内のみを残す。

## 参照先（必要な工程だけ読む）

- [業務・計算](specs/business/features/receipts.md)・[API](specs/api/features/receipts.md)・[履歴候補API](specs/api/features/receipt-history.md)・[DB](specs/db/features/receipts.md)・[画面](ledger-receipt-ui.md)・[候補操作](ledger-receipt-suggestions.md)。

## 実装PRの推奨分割

[API実装台帳](specs/api/implementation/transactions.md)・[DB実装台帳](specs/db/implementation/business.md#レシート)・[画面台帳](screen-inventory.md)を参照する。

## レシート401認証復帰の実装境界

[レシート画面](ledger-receipt-ui.md#401再認証と元の画面復元dec-268)・[WinUI構成](architecture-winui.md#pr3入力pageへの移管)・[画面台帳](screen-inventory.md)を参照する。

## 工程6-D4の実装前整理（調査済み事実と分割案）

<a id="現状確認工程6-d4-cまで"></a>
<a id="推奨する小prの境界d4-0d4-ad4-clid4-bd4-c実装済み"></a>
<a id="d4着手前の実装境界確認済み後続"></a>

### 税率履歴：全件GETと全履歴同期CLI（仕様確定）

#### 1. 全件GETの応答JSON（D4-A実装済み）

[税率履歴API](specs/api/features/tax-rates.md)・[マスタ実装台帳](specs/api/implementation/masters.md)。

#### 2. 管理CLI：将来の改定まで扱う全履歴同期（D4-CLI実装済み）

[同期CLI](42-api-foundation.md#税率履歴の全履歴同期cli)。

#### 3. Clientキャッシュ・受入条件（仕様確定）

[Clientキャッシュ](ledger-receipt-ui.md#全家計簿共通の税率履歴キャッシュ方針確定d4-aで実装)・[回帰検証](../tests/README.md#レシート税率履歴の後続回帰検証)。

## DB実装の判断境界

[DB仕様](specs/db/features/receipts.md)・[DB実装台帳](specs/db/implementation/business.md#レシート)。

## PR工程別・実装前確認と受入検証

[API実装台帳](specs/api/implementation/transactions.md)・[テスト台帳](../tests/README.md#レシート税率履歴の後続回帰検証)。

## 未決定・後続検証（独断で確定しない）

[API実装台帳](specs/api/implementation/transactions.md)・[DB実装台帳](specs/db/implementation/business.md#レシート)・[旧DB引継ぎ](ledger-core-transition.md)・[共通DB実装台帳](specs/db/implementation/auth.md#migrationの設計時実行環境認証業務共通)。
