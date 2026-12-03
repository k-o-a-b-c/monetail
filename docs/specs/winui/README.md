# 新WinUI 3の機能別仕様

Windows 11／WinUI 3の画面と操作を対象とする。[画面台帳](screen-inventory.md)で画面IDと実装状況を確認する。

## 分割の原則

- **機能別を基本単位**とする。画面一覧・入力・保存など、同じ機能に属する操作をまとめる。
- 機能内の独立した画面・操作フロー（例：レシート一覧、レシート編集）は、十分に大きい場合だけ別ファイルに分ける。単純な機能を画面・ロジックごとに機械的に細分化しない。
- **画面仕様**には表示、初期状態、フォーカス、操作、遷移、読み込み・空・エラー状態を書く。**Windows側の振る舞い**には入力補完、編集状態、保存結果の扱い、競合・認証復帰などを書く。ただし重複する業務規則は一か所だけに置く。
- API・DB・認証・計算などWinUI固有でない契約は既存正本をリンクするだけにし、WinUI側へ複写しない。実装クラス（Page / ViewModel / Client）の配置を機能仕様で固定しない。
- 共通操作・見た目・キー操作は共通仕様へ寄せ、機能別には例外や追加条件だけを書く。
- 既存の確定事項は変更しない。「確定済み」「提案」「未決定」を区別し、旧Windows版の挙動を無断で新WinUIの確定事項にしない。

## 画面別の参照先

共通操作は[UI設計](../../../UI_DESIGN.md)・[入力コントロール](common/input.md)を参照する。

| 機能 | 対応画面（[画面台帳](screen-inventory.md)） | 正本・関連資料 |
| --- | --- | --- |
| `connection` 接続先・接続失敗 | A01〜A03、M14 | [Windows接続](features/connection.md)、[Windows認証](../../architecture/windows-authentication.md) |
| `authentication` ログイン・ログイン情報 | A04〜A05、M15 | [Windows接続](features/connection.md)、[Windows認証](../../architecture/windows-authentication.md)、[新規利用](features/ledger-onboarding.md) |
| `ledger` 家計簿選択・作成・切替 | A06〜A08 | [新規利用](features/ledger-onboarding.md)、[家計簿API](../api/features/ledgers.md) |
| `record-home` 記録ホーム・共通フィルター | R01 | [振替WinUI](features/transfers.md)、[共通UI](../../../UI_DESIGN.md) |
| `receipt` レシート一覧・登録・編集 | R02〜R03 | [レシートWinUI](features/receipts.md)、[候補](features/receipt-history.md)、[レシートAPI](../api/features/receipts.md) |
| `transfer` 振替一覧・登録・編集 | R04〜R05 | [振替WinUI](features/transfers.md)、[振替API](../api/features/transfers.md) |
| `balance` 残高一覧・登録・編集 | R06〜R07 | [残高画面](features/balances.md)、[残高API](../api/features/balances.md)、[推算残高API](../api/features/balance-estimates.md)、[画面台帳](screen-inventory.md) |
| `payment-memo` 支払メモ | 記録画面内の共通パネル（独立画面IDなし） | [支払メモ画面](features/payment-memos.md)、[画面台帳](screen-inventory.md) |
| `analytics` 科目別・収支・残高集計と内訳 | R08〜R09 | [共通UIの集計](../../../UI_DESIGN.md)、[画面台帳](screen-inventory.md)、[旧版／新版の比較](../../migration/feature-comparison.md) |
| `person` 人物管理 | M01〜M03 | [人物](features/persons.md)、[共通画面処理](common/management-errors.md) |
| `category` 科目管理 | M04〜M06 | [科目管理画面](features/category/README.md)、[科目API](../api/features/categories.md)、[共通UI](../../../UI_DESIGN.md) |
| `payment-method` 支払方法管理 | M07〜M09 | [支払方法管理画面](features/payment-method/README.md)、[支払方法API](../api/features/payment-methods.md)、[共通UI](../../../UI_DESIGN.md) |
| `participant` 参加者管理 | M10〜M11 | [参加者](features/members.md)、[参加者API契約](../api/features/members.md) |
| `invitation` 招待管理 | M12〜M13 | [招待](features/invitations.md)、[共通UI](../../../UI_DESIGN.md) |

管理画面の共通エラー処理と操作者情報の更新は[共通画面処理](common/management-errors.md)、WinUIの実装上の責務は[構成](../../architecture/winui.md)と[WinUIアーキテクチャSkill](../../../.agents/skills/monetail-winui-architecture/SKILL.md)を参照する。

## 1機能ずつの移行手順

1. 対象機能の既存正本、画面台帳、現行WinUI・Client実装、必要に応じて旧Windows版を照合し、**確定済み・提案・未決定**を分類する。決定履歴は疑義のある決定番号だけ確認する。
2. 新しい機能別仕様に、**対象範囲・表示／入力・操作フロー・状態遷移・エラー／復旧・受入条件・未決定事項**を整理する。業務契約は既存正本へリンクし、同じ規則を二重記述しない。
3. 旧節と新節を対応付け、確定事項の欠落・意味の変更・参照切れをレビューする。矛盾・不明点は解消を推測せず、未決定として確認する。
4. **レビュー・了承を得てから、対象機能単位で正本を切り替える。** `docs/INDEX.md` と画面台帳のリンクを更新し、移行済みの重複と案内専用文書を削除し、新正本へ直接リンクする。異なる機能の正本やAPI契約は触らない。
5. この索引の該当する参照を更新する。検証条件は[tests/README.md](../../../tests/README.md)に従い、未実施の確認は未実施と報告する。

### 正本切替の完了条件

- 対象機能の**確定済み操作・初期値・保存／削除・競合／401・権限・未保存保護**に欠落と意図しない変更がない。
- 同じ規則を新旧の2か所で保守せず、画面台帳と `docs/INDEX.md` から正本へ到達できる。
- 提案・未決定は確定事項に混入せず、受入条件から実装・テスト範囲を判断できる。
- 文書整理だけのPRで、WinUI・Client・APIコードや業務契約を暗黙に変更しない。

科目・支払方法は旧DB文書から管理画面本文を移管済み。共通UI・Clientの契約や実装との横断照合は後続とし、全面移行済みとは扱わない。人物管理など残りの機能は個別に移行する。
