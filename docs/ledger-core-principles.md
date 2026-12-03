# 家計簿共通前提（旧文書の参照案内）

<a id="家計簿共通前提と確定済み仕様"></a>

[文書INDEX](INDEX.md)

旧文書の内容は製品概要・API・DBの各正本へ集約した。既存リンクのため、この案内を残す。

## 確定済みの前提

- 家計簿・アカウント・人物の関係：[製品概要](product-overview.md#基本となる概念)、[家計簿API](specs/api/features/ledgers.md)、[参加者API](specs/api/features/members.md)。
- DBの構成：[共通DB仕様](specs/db/common.md)、[DB仕様の入口](specs/db/README.md)。共通税率は[税率履歴API](specs/api/features/tax-rates.md)。
- 認証と業務の権限：[共通HTTP境界・認可](specs/api/common/http.md)、[全体アカウント管理](specs/api/auth/accounts.md)、[家計簿招待API](specs/api/features/invitations.md)。各業務の操作権限は[支払方法API](specs/api/features/payment-methods.md)、[レシートAPI](specs/api/features/receipts.md)、[振替API](specs/api/features/transfers.md)等の個別正本に従う。
- 管理者の保護は[参加者API](specs/api/features/members.md)と[家計簿API](specs/api/features/ledgers.md)、緊急復旧時の扱いと未確定事項は[API仕様の入口](specs/api/README.md#共通契約の文書整理で維持する未確定事項)を参照する。

## 確定した仕様（DEC-046・048）

家計簿の作成・名前・並び順・削除は[家計簿API](specs/api/features/ledgers.md)、任意の人物対応は[参加者API](specs/api/features/members.md)、人物名等は[人物API](specs/api/features/persons.md)を参照する。実装状況・未確定事項は[API実装台帳](specs/api/README.md)と[画面台帳](screen-inventory.md)を参照する。
