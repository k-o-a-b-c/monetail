# 58 家計簿のDB・APIと後続設計

本書は旧リンクの互換案内です。現在の仕様・実装状況は[文書INDEX](INDEX.md)、[API実装台帳](specs/api/README.md)、[DB仕様・実装台帳](specs/db/README.md)、[画面台帳](screen-inventory.md)を参照してください。

## 分野別の正本

新規参照は文書INDEXまたは担当する正本に直接リンクしてください。

| 内容 | 正本 |
| --- | --- |
| 家計簿・アカウント・人物の関係 | [製品概要](product-overview.md)・[参加者API](specs/api/features/members.md) |
| 業務モデル方針・DB構成 | [DB仕様](specs/db/README.md) |
| 家計簿の作成／再送、参照・開く、名前変更・並び順・削除 | [家計簿API](specs/api/features/ledgers.md) |
| 業務APIの共通契約 | [API仕様](specs/api/README.md#2-配置と共通契約) |
| 旧版DBの一度きりの引継ぎ | [旧DB引継ぎ](ledger-core-transition.md) |

## 旧見出しへの案内

既存の `ledger-foundation-core.md#...` はこの見出しから各正本を参照できます。新規リンクは分割先へ直接張ってください。

<a id="確定済みの前提"></a> [確定済みの前提](product-overview.md#基本となる概念)

<a id="確定した仕様dec-046048"></a> [確定した仕様（DEC-046・048）](specs/api/features/ledgers.md)

<a id="新版の業務モデルdb設計方針未実装"></a> [新版の業務モデル・DB設計方針](specs/db/README.md#業務モデルの設計方針)

<a id="保存構成apiの初回定義へ実装済み"></a> [保存構成](specs/db/README.md#業務db)

<a id="家計簿作成と再送"></a> [家計簿作成と再送](specs/api/features/ledgers.md#7-整合性作成の再送)

<a id="作成参照apiと後続案"></a> [作成・参照APIと後続案](specs/api/features/ledgers.md#2-エンドポイントと権限)

<a id="アカウント単位の回数制限dec-049"></a> [アカウント単位の回数制限（DEC-049）](specs/api/common/http.md#アカウント単位の回数制限)

<a id="新規利用と既存dbの境界"></a> [新規利用と既存DBの境界](ledger-core-transition.md#新規利用と既存dbの境界)

<a id="次の実装と確認"></a> [次の実装と確認](specs/api/README.md#3-機能別の実装状況契約参照先)

<a id="後続で確定すること"></a> [後続で確定すること](specs/api/README.md#共通契約の文書整理で維持する未確定事項)
