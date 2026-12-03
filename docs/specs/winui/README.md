# 新WinUI 3の機能別仕様

Windows 11／WinUI 3の画面と操作を対象とする。[画面台帳](screen-inventory.md)で画面IDと実装状況を確認する。

## 記載範囲

- **機能別を基本単位**とする。画面一覧・入力・保存など、同じ機能に属する操作をまとめる。
- 機能内の独立した画面・操作フロー（例：レシート一覧、レシート編集）は、十分に大きい場合だけ別ファイルに分ける。単純な機能を画面・ロジックごとに機械的に細分化しない。
- **画面仕様**には表示、初期状態、フォーカス、操作、遷移、読み込み・空・エラー状態を書く。**Windows側の振る舞い**には入力補完、編集状態、保存結果の扱い、競合・認証復帰などを書く。ただし重複する業務規則は一か所だけに置く。
- API・DB・認証・計算などWinUI固有でない契約は既存正本をリンクするだけにし、WinUI側へ複写しない。実装クラス（Page / ViewModel / Client）の配置を機能仕様で固定しない。
- 共通操作・見た目・キー操作は共通仕様へ寄せ、機能別には例外や追加条件だけを書く。
- 確定事項を機能仕様、実装状態と未決定事項を[画面台帳](screen-inventory.md)に記載する。旧Windows版は[比較資料](../../migration/feature-comparison.md)から参照する。

## 画面別の参照先

共通操作は[UI設計](../../../UI_DESIGN.md)・[入力コントロール](common/input.md)を参照する。

| 機能 | 対応画面（[画面台帳](screen-inventory.md)） | 正本・関連資料 |
| --- | --- | --- |
| `connection` 接続先・接続失敗 | A01〜A03、M14 | [Windows接続](features/connection.md)、[Windows認証](../../architecture/windows-authentication.md) |
| `authentication` ログイン・ログイン情報 | A04〜A05、M15 | [Windows接続](features/connection.md)、[Windows認証](../../architecture/windows-authentication.md)、[新規利用](features/ledger-onboarding.md) |
| `ledger` 家計簿選択・作成・切替 | A06〜A08 | [新規利用](features/ledger-onboarding.md)、[家計簿API](../api/features/ledgers.md) |
| `record-home` 記録ホーム・共通フィルター | R01 | [ホームと共通フィルター](../../../UI_DESIGN.md#ホーム) |
| `receipt` レシート一覧・登録・編集 | R02〜R03 | [レシートWinUI](features/receipts.md)、[候補](features/receipt-history.md)、[レシートAPI](../api/features/receipts.md) |
| `transfer` 振替一覧・登録・編集 | R04〜R05 | [振替WinUI](features/transfers.md)、[振替API](../api/features/transfers.md) |
| `balance` 残高一覧・登録・編集 | R06〜R07 | [残高画面](features/balances.md)、[残高API](../api/features/balances.md)、[推算残高API](../api/features/balance-estimates.md)、[画面台帳](screen-inventory.md) |
| `payment-memo` 支払メモ | 記録画面内の共通パネル（独立画面IDなし） | [支払メモ画面](features/payment-memos.md)、[画面台帳](screen-inventory.md) |
| `analytics` 科目別・収支・残高集計と内訳 | R08〜R09 | [共通UIの集計](../../../UI_DESIGN.md)、[画面台帳](screen-inventory.md)、[旧版／新版の比較](../../migration/feature-comparison.md) |
| `person` 人物管理 | M01〜M03 | [人物](features/persons.md)、[共通画面処理](common/management-errors.md) |
| `category` 科目管理 | M04〜M06 | [科目管理画面](features/categories.md)、[科目API](../api/features/categories.md)、[共通UI](../../../UI_DESIGN.md) |
| `payment-method` 支払方法管理 | M07〜M09 | [支払方法管理画面](features/payment-methods.md)、[支払方法API](../api/features/payment-methods.md)、[共通UI](../../../UI_DESIGN.md) |
| `participant` 参加者管理 | M10〜M11 | [参加者](features/members.md)、[参加者API契約](../api/features/members.md) |
| `invitation` 招待管理 | M12〜M13 | [招待](features/invitations.md)、[共通UI](../../../UI_DESIGN.md) |

管理画面の共通エラー処理と操作者情報の更新は[共通画面処理](common/management-errors.md)、WinUIの実装上の責務は[構成](../../architecture/winui.md)と[WinUIアーキテクチャSkill](../../../.agents/skills/monetail-winui-architecture/SKILL.md)を参照する。
