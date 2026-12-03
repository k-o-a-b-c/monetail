# 旧Windows版と新Windows版の機能・操作差異

[← 文書の入口](INDEX.md) | [旧版の機能一覧](01-features.md) | [計算・DB・移行境界の追加照合](legacy-new-data-calculation-audit.md) | [現WinUI・Client実装の直接照合](legacy-new-winui-implementation-audit.md) | [最終比較台帳・判定](legacy-new-final-parity-matrix.md) | [レシート実装台帳](specs/api/implementation/transactions.md)

## 目的・読み方

### 比較資料の読み分け

- 本書：機能・操作差異の入口。旧版と新版の比較観点と関連正本を参照する。
- [機能横断台帳](legacy-new-final-parity-matrix.md)：比較時点の58項目の網羅性・判定・検証候補。
- [計算・DB監査](legacy-new-data-calculation-audit.md)：24ケースの直接比較、DB・移行の非互換境界と未検証事項。
- [WinUI・Client実コード監査](legacy-new-winui-implementation-audit.md)：比較時点の実処理・イベント・テストの根拠。

比較・監査資料は当時の調査記録であり、現在の実装状況・優先順位・確定仕様は[文書索引](INDEX.md)の業務・API・DB・画面正本、実装台帳とロードマップで確認する。過去の「後続」「未実装」「次工程」は現在の作業指示ではない。

旧VB.NET／WinForms版からC#／WinUI 3＋API版へ移る際に、**維持する振る舞い、承認済みの変更、新設機能、未決定・未移行の範囲**を機能単位で見つけるための索引。旧版の操作仕様や新版のAPI契約をここで再定義しない。根拠・詳細・最新版の実装状態はリンク先の正本を優先する。

- **比較基準**：2026-11-12の`main`を対象に、[旧版機能一覧](01-features.md)・[旧版処理](architecture-legacy.md)・旧版ソース、[新版WinUI構成](architecture-winui.md)・各機能の新版正本を照合。実画面・実運用DBでの同等性確認は完了を意味しない。
- **分類**：**継承**＝維持を意図する仕様、**変更**＝新版で承認した相違（旧方式の不採用を含む）、**追加**＝新版固有の機能、**保留**＝仕様確定・移行・確認がまだ必要な範囲。「未実装」は**実装進捗**であり、機能廃止を意味しない。
- **状態**は比較時点の目安（APIのみ／WinUIまで等）であり、各正本・ソース・CIの最新結果を優先する。古い決定履歴の「未実装」見出しだけを現在の状態として引用しない。**振替については2026-11-16時点でDB・CRUD／候補／補完API・Windows ClientおよびWinUI一覧・共通フィルターは実装済み、入力／保存画面は未実装**。以降の過去時点の「未設計」「後続」記述と現在の差がある場合は[振替業務仕様](specs/business/features/transfers.md)・[API実装台帳](specs/api/implementation/transactions.md#振替api振替履歴apiの未対応差分)および各正本を優先する。旧版の挙動がコードから確認できない場合、継承や変更済みと推測しない。

## 構成・認証・共通データ

| 対象 | 旧Windows版 | 新版での扱い | 分類／状態 | 詳細 |
| --- | --- | --- | --- | --- |
| UI・データアクセス | WinFormsの`DataAccess`がローカルSQLiteへ直接SQLを発行 | WinUI 3 → 型付きWindows Client → ASP.NET Core API → SQLite。Windowsから業務SQLを直接発行しない | 変更／基盤実装 | [旧構成](architecture-legacy.md)、[新構成](architecture-winui.md) |
| 起動・DB準備 | 設定XMLで既存DBを選び、存在・構造を検査。不正時に停止し自動生成しない | サーバー運営者が`initialize-db`で**新規の空DB**を明示作成。通常起動で旧DBを変更しない | 変更／基盤実装 | [旧起動](architecture-legacy.md)、[新初期化](42-api-foundation.md) |
| 認証と本人判定 | Windows利用者名`Environment.UserName`を一部の本人判定に使用。アプリ用ログイン・家計簿権限はない | パスキーによる認証アカウント＋家計簿参加と任意の人物対応で判定。人物名の一致は使用しない | 変更・追加／認証・人物対応実装 | [旧構成](architecture-legacy.md)、[認証](specs/api/README.md#auth-api)、[人物対応](ledger-participants.md) |
| 家計簿・権限 | DBファイルと旧画面のデータを使用 | API上の家計簿作成／選択／切替、参加者ごとの管理者・編集者・閲覧者等の権限を導入 | 追加／API・基本画面実装 | [新規利用](ledger-onboarding.md)、[参加者](ledger-participants.md) |
| ID・更新競合 | 業務レコードの`seq`等の整数識別子と旧版独自の更新版・競合確認 | 家計簿スコープを持つUUID、レシート単位のrevision、再送用requestId、サーバーでの権限・競合検証 | 変更／レシートAPI・Client実装 | [旧版](architecture-legacy.md)、[レシートDB](specs/db/features/receipts.md)、[レシートAPI](specs/api/features/receipts.md) |
| 旧DBの業務データ移行 | 旧スキーマ・実データが存在 | `initialize-db`では移行しない。別工程でコピー・照合・一度きりの移行SQLを検討。既存の保存額やNULLを推測で補正しない | 保留／実DB移行未実施 | [移行](ledger-core-transition.md) |

## マスタ・入力の共通操作

| 対象 | 旧Windows版 | 新版での扱い | 分類／状態 | 詳細 |
| --- | --- | --- | --- | --- |
| マスタ管理画面 | `MasterMaintenanceForm`は空の雛形で、設定入口は非表示。マスタはDBから読み込んで利用 | 人物・支払方法・科目などの専用管理画面、API CRUD・並び順を導入。旧雛形が完成していたとは扱わない | 追加／主要管理画面実装 | [旧版機能](01-features.md)、[人物](ledger-persons.md)、[支払方法・科目](specs/business/README.md) |
| 人物・支払方法の利用可能期間 | 旧DBの支払方法には`valid_from`／`valid_to`列があるが、実際の期間フィルタ利用は未確認。旧人物マスタの期間仕様とは区別する | 新版は取引日現在の人物／支払方法期間で候補とレシート・振替の保存を検証する。振替APIで両側の期間検証を実装済み。残高側の保存接続は後続 | **追加・再設計／振替API実装済み** | [旧DB](02-database.md)、[振替API](specs/api/features/transfers.md)、[支払方法](specs/business/features/payment-methods.md) |
| 人物・支払方法の並び順 | 旧マスタ・一覧の順序を利用 | 家計簿の共通順、本人優先表示、人物別の支払方法順を明示的に管理 | 変更／管理UI実装 | [人物](ledger-persons.md)、[支払方法](specs/business/features/payment-methods.md) |
| 支払方法の表示名 | 本人以外は人物名を括弧付きで表示 | 表示の`（人物名）支払方法名`を**継承**。本人判定はWindows利用者名でなく対応人物ID | 継承＋判定変更／レシート一覧実装 | [新版の一覧](ledger-receipt-ui.md)、[旧版](01-features.md) |
| 科目・税区分 | 旧分類マスタは初期課税対象などを持ち、**レシートグループに税率、各明細に課税対象フラグ**を保存 | 新版の科目は固定の収支区分と**初期税区分**を持ち、実税率は明細側へ保存 | 変更／科目UI・DB・API実装 | [旧DB](02-database.md)、[科目・税](specs/business/features/categories.md)、[レシートDB](specs/db/features/receipts.md) |
| 日付・時刻の省略入力 | 旧版にも日付補完があるが、すべての入力境界の一致は未確認 | 日付は区切りなしの**1〜2／3〜4／6／8桁**を受理（5・7桁は不正）。過去の暦上の補完範囲、時刻補完、IME・空欄・不正値の扱いを新版仕様として確定 | 変更／Client補完・主要管理UI接続済み。実IMEは要検証 | [入力正本](59-input-controls-design.md)、[旧登録画面](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.vb) |
| Enter・Tab・IME | 旧版はWinFormsのイベント／フォーカス移動 | Enterで次、Shift+Enterで前、Ctrl+Enterで保存等を共通化。ただしIME変換・候補展開等の例外を優先。**レシート全体保存は未接続で、現段階のCtrl+Enterでは保存しない** | 変更／対応画面へ段階接続、実機確認は別 | [入力正本](59-input-controls-design.md)、[レシートUI](ledger-receipt-ui.md) |

## レシート一覧・入力・保存

| 対象 | 旧Windows版 | 新版での扱い | 分類／状態 | 詳細 |
| --- | --- | --- | --- | --- |
| レシート一覧 | 月別表示・選択／ダブルクリック編集、旧SQLite読込 | APIによる検索（年月・所有人物・支払方法・店名）と100件ごとのカーソル追加取得。単一クリックは選択、ダブルクリックで編集 | 変更／WinUI一覧実装 | [旧版](01-features.md)、[一覧・検索](ledger-receipt-ui.md) |
| 入力画面の位置 | WinFormsの専用登録フォーム | 家計簿ヘッダー下の**主領域を専用レシート入力画面に切替**。一覧を背後に残すContentDialogにしない | 変更／WinUI基本入力実装 | [入力画面](ledger-receipt-ui.md) |
| 明細フォームと一覧 | 入力フォームで明細を追加し、一覧から選んでフォームへ戻す | **フォーム入力＋読取専用一覧**とキーボード中心の連続入力を継承。1行選択で編集へ、選択解除で追加モード | 継承／WinUI画面内編集実装 | [旧版イベント](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.vb)、[明細UI](ledger-receipt-ui.md) |
| 人物の連続入力 | 明細追加・科目切替では選択人物を消さない。初回表示の実際の初期選択は不明 | 明細追加後と科目切替後も人物選択を保持。**新規最初の明細は未選択**を明示。既存編集は保存値を復元 | 継承＋明確化／明細UI実装 | [対象人物](ledger-receipt-ui.md) |
| 明細切替の未反映入力 | 一覧の選択変更でフォームが即切替、未反映値の破棄確認なし | 変更がある場合だけ「追加／更新して移動・破棄して移動・戻る」の3択。変更なしは即切替 | 変更／明細UI実装、実操作の確認継続 | [下書き](ledger-receipt-ui.md)、[DEC-160](13-glossary-decisions.md) |
| 科目メモ編集 | 科目・メモを設定して［更新］ | 選択中の科目の下にメモ欄を配置し、全体の下書きへ反映。科目削除・選択解除も新版ルールで保護 | 変更／基本UI実装、全体保存は後続 | [科目UI](ledger-receipt-ui.md) |
| 3種のメモ欄 | レシート／科目／明細のテキスト欄は1行 | 新版も**1行TextBox**。WinUIの既定複数行化や改行可能化を無承認で行わない | 継承／WinUI修正済み | [入力画面](ledger-receipt-ui.md)、[UI比較原則](../UI_DESIGN.md) |
| 初期値と店名補完 | 同店の履歴から支払方法・税設定などを候補化。店舗マスタの税端数設定は初期値に使わない | 新規は税込・切り捨てを初期選択。**店名の確定後**だけ本人支払方法・税込／税抜・端数の履歴補完を行い、手動値を保護 | 継承＋変更／補完API実装、UI自動補完は後続 | [候補・補完](ledger-receipt-suggestions.md)、[旧版](01-features.md) |
| 店名・所在地・品名候補 | 旧版はローカルの過去の店舗・品名等を候補化 | 新版はAPI部分一致・表記ゆれ吸収・元文字列保持・候補100件。IME/矢印/Enterの画面操作は別途実装・検証 | 変更／API・Client実装、候補UIは後続 | [候補仕様](ledger-receipt-suggestions.md)、[レシート実装台帳](specs/api/implementation/transactions.md) |
| 税率の保持単位 | **グループに税率、明細に課税対象フラグ**。同じグループ内の明細は同じ税率を参照 | **明細ごとに実税率**（非課税NULL／課税0%を区別）。同科目1グループに複数税率を持てる | 変更／DB・API・編集モデル実装、候補UI後続 | [旧DB](02-database.md)、[新DB](specs/db/features/receipts.md)、[税率と初期選択](ledger-receipt-ui.md) |
| 税率候補の履歴 | 旧版の税率・グループ選択に依存 | 税率履歴を全期間GETしてClientにメモリ保持、取引日により候補と科目初期値を決定。非課税科目は履歴0件でも非課税を初期選択 | 変更／履歴DB・JSON準備済み、同期CLI／GET／WinUIは後続 | [共通税率履歴](specs/business/features/tax-rates.md)、[税率同期・回帰検証](42-api-foundation.md#税率履歴の全履歴同期cli) |
| 税込／税抜・端数方式 | レシート単位で保持、同率の明細額を集約後に端数処理 | **レシート単位を継承**。APIの正式計算とWinUIの参考額表示を共通化する方針。個人別の最終端数は一部未決定 | 継承／API計算済み、WinUI正式計算表示は後続 | [計算契約](12-calculation-contract.md)、[レシート実装台帳](specs/api/implementation/transactions.md) |
| 費用区分・発生区分・周期 | 旧版には新版と同一の項目契約を確認できない | **費用区分・発生区分は明細単位、繰返し周期はレシート単位**。周期を指定してもレシートは自動生成しない | 追加／DB・API・編集UIモデル実装 | [業務・初期値](specs/business/features/receipts.md)、[レシートDB](specs/db/features/receipts.md) |
| 保存・再送・競合 | 旧版はアプリからSQLiteに親子をトランザクション保存。旧版独自の競合確認 | APIで親子・対象人物を原子的に保存し、requestIdで結果不明の再送を識別。revision／権限・マスタを保存時再検証 | 変更／API・Client実装、WinUI保存ボタン接続は後続 | [API保存](specs/api/features/receipts.md)、[レシート実装台帳](specs/api/implementation/transactions.md) |
| 流用登録 | 既存編集から確認後に**即新規保存して閉じる** | 既存編集で現在の入力から［更新］と［流用登録］を選択。流用POSTから元のID・revisionを除き、元データを変更しない | 変更／編集状態モデルあり、WinUI保存接続は後続 | [旧版](01-features.md)、[編集開始・流用](ledger-receipt-ui.md) |
| 保存済み合計・差異 | 旧版は保存合計と再計算額の不一致を強調表示し、保存値を自動補正しない | 新版DBは保存済み`total_amount`を保持し、一覧GETは`totalAmount`を返す。一方、**詳細GETは保存済み合計を返さない**ため、旧版と同じ「保存額と再計算額の差異表示」ができるかは未決定。表示だけで保存値を書き換えない | 保留／DB・APIに保存額あり、差異表示は未設計 | [旧版機能](01-features.md)、[レシートAPI](specs/api/features/receipts.md) |

## 振替・残高・集計・周辺機能

| 対象 | 旧Windows版 | 新版での扱い | 分類／状態 | 詳細 |
| --- | --- | --- | --- | --- |
| 振替の登録・流用・削除 | 専用WinForms画面・入力検証・トランザクション保存 | 新版DB・API・Windows Client書込／編集状態モデルは実装済み。WinUI専用画面の登録・更新・流用・削除は後続で、旧データ移行も別工程 | **API/Client実装・WinUI後続** | [振替業務仕様](specs/business/features/transfers.md)、[振替API](specs/api/features/transfers.md)、[振替WinUI](ledger-transfer-ui.md) |
| 残高・支払方法別残高 | 残高・評価額・メモ・全体タグ、残高登録・削除・推算 | 新版は親表・全体メモなしの独立レコード、評価額のみ許可、行版・一括PATCH | **仕様確定／未実装** | [残高API](specs/api/features/balances.md)、[残高DB](specs/db/features/balances.md) |
| 支払メモ | 複数支払方法のメモ／確認日を単一トランザクションで一括保存 | 新版は[支払メモAPI](specs/api/features/payment-memos.md)の変更分一括PATCHを採用 | 仕様確定・未実装 | [旧版機能](01-features.md)、[旧処理](architecture-legacy.md) |
| 分類・収支・残高の年次集計／内訳 | 年別・月別表、対象人物絞り込み、残高グラフ・USD換算、内訳画面 | 新版の集計仕様・UIは別工程。旧版の金額範囲超過・絞り込みと照合して決定する | 保留／業務接続は後続 | [旧版機能](01-features.md)、[旧計算](12-calculation-contract.md)、[ロードマップ](07-roadmap.md) |
| ポイント | DB表・データクラスはあるが旧画面イベント・保存読込は未完成 | 新版で採用するか未決定。旧版の実装済み機能として継承対象に数えない | 保留／採否未決定 | [旧版機能](01-features.md)、[ロードマップ](07-roadmap.md) |
| Web・スマートフォン入力 | 旧版にはアプリ認証・スマホ入力・同期機能なし | APIを共用するWeb業務画面は後続。Windows入力を先行 | 追加／Web業務入力は後続 | [旧版](01-features.md)、[ロードマップ](07-roadmap.md) |

## 画面別の追加精査（旧版イベント・操作の詳細）

先の比較表は**主要な機能境界**。以下は旧版の各画面のイベント処理と[操作ガイド](09-user-guide.md)をさらに照合して見つかった**移植時の差異・見落としやすい振る舞い**。ここで新版の採否を新たに決定しない。「要判断」は正本に新版の対応仕様が未確定、または画面の受入検証が必要という意味で、旧版の挙動を無条件に踏襲する指示ではない。

### ホーム・一覧・共通操作

| 照合対象 | 旧版ソースで確認した振る舞い | 新版仕様との関係／要確認事項 | 判定 | 根拠 |
| --- | --- | --- | --- | --- |
| 年月・タブ・ショートカット | 一覧タブでは月移動、3種の集計タブでは年移動。メイン画面で`Alt+←/→`が前後移動、一覧で`Ctrl+N`が新規レシート | 新版レシート一覧は月／全期間と前後移動を確定。**旧キー割当の継承は未確認**。年次集計画面は後続 | 一部変更・キー要判断 | [旧メイン](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm.vb)、[新一覧](ledger-receipt-ui.md) |
| 一覧の二系列と絞り込み | 旧一覧はレシートと振替を別々に表示。人物・支払方法で絞る際、振替は**移動元または移動先**の一致を採用 | 新版も振替は元／先の両側を対象とし、人物・支払方法の条件は独立AND。振替一覧GETと共通年月／人物／支払方法フィルターのWinUIを接続済み。残高履歴の実装は後続 | **振替API・一覧WinUI実装済み** | [振替API](specs/api/features/transfers.md)、[振替UI](ledger-transfer-ui.md) |
| 対象人物0人の視覚警告 | 旧一覧は**対象人物が0人の明細を1件でも含むレシート行**を薄桃色にする | 新版の明細0人保存は認めるが、**一覧GETは親7フィールドのみで、明細対象人物の情報は含まれない**。旧版同等の一覧警告を採用するか／取得方式は未決定 | 要判断・現行一覧APIでは情報不足 | [旧一覧](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_List.vb)、[一覧契約](specs/api/features/receipts.md#41-一覧get)、[明細UI](ledger-receipt-ui.md) |
| 登録・変更後の一覧復帰 | 旧版は登録・更新成功で取引年月へ表示を切替え、保存した行を再選択・スクロール。閉じる場合も競合時は一覧を再読込 | 新版は元一覧の検索条件・スクロール・選択を可能な限り維持する方針。**異なる月への登録成功・競合後の復帰先／選択結果は保存UI接続時に照合** | 一部変更・保存UI後続 | [旧一覧](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_List.vb)、[新版UI](ledger-receipt-ui.md) |
| 更新競合の対象 | 旧版はレシートだけでなく振替・残高の編集／削除でも古い更新状態を検出し、警告して中止 | 新版のレシート・振替はrevisionを照合し、振替PUT/DELETEの409最新データ返却とWindows Clientの保護は実装済み。WinUIの競合復旧・残高の実装は後続 | **振替API/Client実装・WinUI後続** | [振替API](specs/api/features/transfers.md)、[振替UI](ledger-transfer-ui.md) |

### レシート入力の細かな操作

| 照合対象 | 旧版ソースで確認した振る舞い | 新版仕様との関係／要確認事項 | 判定 | 根拠 |
| --- | --- | --- | --- | --- |
| グループの科目変更・統合 | 旧版は選択済みグループの分類を別の既存グループと同じ分類に変更すると、**既存グループへ明細を統合して元グループを削除**できた | 新版は**1科目1グループ**をDBで強制し、画面は科目の追加・削除・切替を規定。**既存グループの科目変更／統合操作を提供するかは未決定** | 変更・旧操作の採否要判断 | [旧登録](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.vb)、[新版UI](ledger-receipt-ui.md)、[新版DB](specs/db/features/receipts.md) |
| 空グループの品名初期値 | 旧版は選択したグループに明細が0件なら、品名欄へ**分類名**を自動設定する | 新版は科目追加後に品名欄へフォーカスするが、**空グループの品名に科目名を補完する規則は未確認** | 要判断 | [旧登録](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.vb)、[新版UI](ledger-receipt-ui.md) |
| 金額値引の単位 | 単価に対する値引額 | [明細全体の金額値引](12-calculation-contract.md#明細の値引計算) | **確定変更（DEC-512・未実装）** | [新版UI](ledger-receipt-ui.md) |
| 連続入力後の値引率保持 | 旧版の明細追加／更新後は単価・数量・値引額・品名・メモを初期化するが、**率値引は入力値を保持**し、対象人物も保持する。グループ選択変更時は率値引もクリア | 新版は追加成功後の**率値引0を初期値**とし、対象人物の選択だけ継承する。税率も直前の明細から無条件には継承しない | **承認済み仕様との差異**・UI検証対象 | [旧登録](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.vb)、[新版UI](ledger-receipt-ui.md) |
| 数値入力の補正 | 旧版は数量の不正値を1、値引率の不正値を0／100%超を100に補正。単価・単価値引の式（`+ - *`）が不正なら0を表示 | 新版の画面内明細編集では**不正文字列を保持してエラーとし、0/1へ黙って補正しない**。単価・値引額の整数式はClientで解析するが、失敗時の破棄規則は同一ではない | **変更**・回帰試験対象 | [旧入力](23-detail-input-validation.md)、[旧式](24-integer-money-expressions.md)、[新UI](ledger-receipt-ui.md)、[Client](../src/Monetail.Windows.Client/Receipts/ReceiptDetailInput.cs) |
| ショートカットの置換 | 旧版レシートフォームには`Ctrl+Enter`で保存、`Ctrl+T`でレシートメモへ、`Ctrl+G`でグループ選択解除・分類へフォーカスする操作がある | 新版は`Alt+Enter`で画面内明細反映、`Ctrl+Enter`でレシート全体保存、通常Enter/Shift+Enterのフォーカス移動を確定。**Ctrl+T/Gの継承は未決定**。レシート全体保存は現時点では未接続 | 一部変更・旧補助キー要判断 | [旧登録](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.vb)、[新版UI](ledger-receipt-ui.md) |
| 確認ダイアログの条件 | 旧版は**時刻00:00:00**で保存前確認、既存レシートの**日付変更**で追加確認。流用・通常登録の保存確認、削除確認も個別に行う | 新版は新規時刻00:00:00を初期表示とするが、**時刻0／日付変更時の旧確認を残すかは未確定**。新版の未保存離脱・競合・削除の確定契約とは混同しない | 要判断・全体保存UI後続 | [旧登録](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.vb)、[新版UI](ledger-receipt-ui.md) |
| 保存・流用ボタンの必須条件 | 旧版は店名・税込／税抜・支払方法・明細1件以上がないと登録／流用ボタンを無効化し、実行時にも再検証 | 新版はAPIで正式検証、画面の全体保存は後続。**無効状態・入力エラー・最初の明細なしを保存UIで再照合** | 保存UI後続 | [旧登録](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.vb)、[旧詳細](30-receipt-input-validation.md)、[新版API](specs/api/features/receipts.md) |
| 明細・グループ一覧の列 | 旧グループ一覧は分類名・メモ等、旧明細一覧は**品名・単価・明細メモ**を表示 | 新版明細一覧は**6列（品名・単価・数量・値引・税率・参考額）**で、明細メモはフォームで見る。グループメモも別欄で編集する | **変更**・画面仕様確定 | [旧登録](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.vb)、[新版UI](ledger-receipt-ui.md) |

### 振替・残高・支払メモ

| 照合対象 | 旧版ソースで確認した振る舞い | 新版仕様との関係／要確認事項 | 判定 | 根拠 |
| --- | --- | --- | --- | --- |
| 振替名による初期候補 | 旧振替フォームは**過去の振替名を候補化**し、名称確定時に未選択なら移動元を、移動元選択時に未選択なら移動先を履歴から補完 | 新版の候補GET・完全一致自動補完GETとClient編集状態は実装済み。元表記と手動選択を保護し、画面への接続は後続 | **API/Client確定・WinUI後続** | [振替UI](ledger-transfer-ui.md)、[振替API](specs/api/features/transfers.md) |
| 振替の金額と保存前確認 | 旧版は**0・負の整数金額も可**、振替金額欄にはレシートの四則式入力を適用しない。同一口座間は禁止。時刻0・編集日付変更・即時流用・削除の確認がある | 新版は正整数Int32のみ・同一支払方法不可。通常新規は確認なし、00:00・更新・流用・削除等の確認条件は振替UI正本で確定、API/DB実装済み・WinUI後続 | **契約確定・画面後続** | [振替DB](specs/db/features/transfers.md)、[振替UI](ledger-transfer-ui.md) |
| 振替の残高への影響 | 旧版の残高推算では振替の移動元を減算・移動先を加算。月別一覧の人物・支払方法フィルタも両側を対象 | 新版も元減算／先加算と変更前後の支払方法の推算キャッシュ失効・表示中残高再取得が確定。残高推算APIの契約は確定、実装・画面連動は後続 | **仕様確定／残高連動未実装** | [振替UI](ledger-transfer-ui.md)、[残高API](specs/api/features/balance-estimates.md) |
| 残高のスナップショット境界 | 旧版は指定日終了時点、翌日から対象日末まで推算 | 新版も日末値、同一家計簿・同日・支払方法で最大1件。日付全体の重複禁止は画面の案内に限定 | **仕様確定／未実装** | [残高API](specs/api/features/balances.md)、[推算残高API](specs/api/features/balance-estimates.md) |
| 推算残高の数式とデータなし | 旧AutoBalanceは直前の日末残高からレシート合計・振替元を減算、振替先を加算。基準も取引もない場合Nothing | 新版も同式、直前非NULL基準・時系列順・Int64途中超過・no_dataを区別する。振替は新版の正額契約 | **仕様確定／未実装** | [推算残高API](specs/api/features/balance-estimates.md) |
| 評価額だけの行と推算起点 | 旧登録画面は評価額だけを保存できず、`GetLastBalance`は対象日の前の**該当支払方法の最新行**を基準にできた。金額NULLの新ケースは旧実装で考慮されていない | 新版は**評価額のみの登録を許可**し、残高・評価額を独立させる（DEC-305・306・311・312）。その行の残高NULLを0円と扱わず**対象日前の直近非NULL残高（0円含む）をさらに過去へ検索し、評価額のみの登録で推算期間を区切らない**（DEC-334）。旧`GetLastBalance`の直移植は不可 | **新版の起点選択確定・実装後続** | [旧登録](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterBalanceForm.vb)、[旧SQL](../HouseholdAccountsBeta/HouseholdAccountsBeta/DataAccess/DataAccess.vb)、[新版DB](specs/db/features/balances.md) |
| 残高・推算金額の整数幅 | 旧残高・評価額・推算はVB `Integer`（符号付きInt32、−2,147,483,648〜2,147,483,647円）。途中のInt32超過も推算不可として「範囲超過」を表示 | 新版の**レシート合計と振替金額は現行C#/API・DB制約でInt32**。SQLiteの`INTEGER`は64ビットで保持可能だが、DB型だけではAPI・計算をInt64化できない。**DEC-336で確定**：残高・評価額・推算結果と累積演算のみC# `long?`／`long`（Int64）とし、レシート・振替の現行Int32制約は変更しない。途中のInt64範囲超過は「範囲超過」（DEC-335）とし、DB・API・UIはInt64の値域を厳密に扱う。Web利用時のJSON整数精度（2^53−1超）を損失なく扱うため、新残高・評価額・推算金額は**JSONの10進数文字列（DEC-337）**とし、レシート・振替のJSONは変更しない。**JSON金額は正規10進整数文字列のみ（DEC-338）**とし、前ゼロ・プラス記号・カンマ・小数・指数表記は許容しない。具体的なAPIフィールド・状態表現は[残高API](specs/api/features/balances.md)・[推算残高API](specs/api/features/balance-estimates.md)に確定済み | **Int64採用を確定・DB／API／WinUI未実装** | [旧推算](../HouseholdAccountsBeta/HouseholdAccountsBeta/Logic/Calculation.vb)、[旧範囲](27-balance-amount-overflow.md)、[新振替DB](specs/db/features/transfers.md)、[新レシートDB](specs/db/features/receipts.md)、[新計算](../src/Monetail.Calculations/Receipts/ReceiptCalculationInput.cs) |
| 推算APIの結果状態と取得単位 | 旧版は画面上で全支払方法を行単位に計算し、推算結果が`Nothing`／Int32超過の場合も表示していた | 新版は行別に`calculated`／`no_data`／`overflow`を返す（DEC-339）。対象日に有効な全支払方法を**1回のAPIリクエストで一括取得**し、他人物所有分も含む。1行の超過・データなしで他行を欠落させず、対象期間外は除外（DEC-340）。具体的なAPI URL・DTOなどは後続 | **新版の結果状態・一括取得確定、API未実装** | [新版UI](../UI_DESIGN.md)、[支払方法の候補](specs/business/features/balances.md)、[旧登録](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterBalanceForm.vb) |
| 推算の範囲超過・反映 | 旧版は推算の**途中でInt32範囲超過なら例外**、画面上は「範囲超過」と表示して転記を抑止。起点も取引もない場合は`Nothing`で、旧［反映］は空欄転記を行っていた | 新版では**データなし「—」／範囲超過「範囲超過」**を別表示、双方［反映］無効・残高手入力可、0円は反映可能（DEC-325・335）。旧の`Nothing`の空欄転記は継承しない。**金額範囲はInt64（DEC-336）**、API結果状態は[推算残高API](specs/api/features/balance-estimates.md)に従う | **仕様確定／未実装** | [旧表示](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/BalanceDisplay.vb)、[旧フォーム](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterBalanceForm.vb)、[旧範囲](27-balance-amount-overflow.md)、[新版UI](../UI_DESIGN.md) |
| 残高の行単位入力と表示 | 旧版は支払方法ごとの**残高・自動計算残高・［反映］・評価額・メモ**を一覧編集。予測と登録値の相違は行着色。範囲超過表示の文字列は［反映］しない | 新版は[残高画面](ledger-balance-ui.md)・[残高API](specs/api/features/balances.md)を参照。評価額のみ登録を許可し、推算値と手入力を分離する。 | **仕様確定／未実装** | [旧残高](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterBalanceForm.vb)、[旧契約](29-balance-input-state.md)、[旧範囲](27-balance-amount-overflow.md) |
| 支払メモの確認日と未確認表示 | 旧版は支払方法行の［反映］で確認日を**今日**に設定。確認日が今日以外または未入力の行を着色し、予測残高も参照できる | 新版の行操作・未確認行の強調・推算更新は[支払メモ画面](ledger-payment-memo-ui.md)。 | 仕様確定・未実装 | [旧支払メモ](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterPaymentMemoForm.vb)、[旧ガイド](09-user-guide.md) |
| 支払メモの終了保護と最前面 | 旧版は支払メモ画面の終了時に**Yes＝全件保存／No＝破棄／Cancel＝閉じない**。メイン画面終了中も支払メモが閉じられなければ終了をキャンセル。**最前面表示切替**あり | 新版は[支払メモ画面](ledger-payment-memo-ui.md)の右側パネル・変更分一括保存・未保存離脱保護。 | 仕様確定・未実装 | [旧メモ](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterPaymentMemoForm.vb)、[旧メイン](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm.vb) |

### 集計・内訳・表示補助

| 照合対象 | 旧版ソースで確認した振る舞い | 新版仕様との関係／要確認事項 | 判定 | 根拠 |
| --- | --- | --- | --- | --- |
| 年次の分類・収支集計 | 旧版は**12か月＋年計**。分類集計では明細対象者の部分一致／完全一致・1人のみ按分、収支集計では収入／支出／差額の表示を切り替え | 新版の期間集計API・人物按分の最終端数・表示UIは後続。**分類と明細対象者の集計条件を混同せず**決定する | 保留・計算契約要確認 | [旧ガイド](09-user-guide.md)、[旧収支](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_Expenses.vb)、[計算](12-calculation-contract.md) |
| 残高集計の切替と強調 | 旧版は**評価額の表示／USD換算／グラフ表示**を切替。自動推算のセルを着色・ツールチップ説明し、条件変更後も選択・スクロールを可能な範囲で復元 | 新版の残高集計UIと通貨換算は未設計。実データの為替レート・欠損時の扱いも移植前に照合する | 保留・集計後続 | [旧残高集計](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_BalanceStatistics.vb)、[旧ガイド](09-user-guide.md) |
| 集計表から内訳への移動 | 旧版は集計の**月セル／年計セルをダブルクリック**して、分類別または支払方法別・月または年通期の内訳画面を開く | 新版のドリルダウン入口・条件引継ぎ・明細表示切替は未決定 | 保留・集計後続 | [旧分類](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_ListStatistics.vb)、[旧収支](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_Expenses.vb)、[旧内訳](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/DetailViewForm.vb) |
| 内訳画面の粒度と金額エラー | 旧版は［明細表示］チェックで**科目グループ別／明細別**を切替。金額の範囲超過時は途中一覧を消して「集計不可／範囲超過」とし、別条件で再計算 | 新版の内訳API・切替UI・グループ参考額と明細参考額の丸め差の扱いは後続。**旧会計合計を単純な参考額合計に置換しない** | 保留・重要計算 | [旧内訳](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/DetailViewForm.vb)、[旧範囲](31-detail-view-amount-overflow.md)、[新版計算](specs/business/features/receipts.md#5-計算集計) |
| レシート一覧の範囲超過 | 旧版は一覧の再計算で範囲超過になった**該当行だけ**「範囲超過」を表示し、他行の閲覧・編集を維持 | 新版一覧GETは**保存済み合計**を返し、一覧読込では金額を再計算しない。旧版同等の一覧警告を採用するかは未決定 | 保留・一覧設計 | [旧範囲](32-receipt-list-amount-overflow.md)、[新一覧API](specs/api/features/receipts.md#41-一覧get) |

### Designer・共通入力コントロールの静的照合

旧版の`ViewForm`、`RegisterForm`、`RegisterTransferForm`、`RegisterBalanceForm`、`RegisterPaymentMemoForm`、`DetailViewForm`、`MasterMaintenanceForm`の**計7個のDesigner**と、旧版の共通日付時刻入力を確認した。**Designerの`TabIndex`は同一コンテナ内での順序であり、単純な数値の全画面ソートは不可**。実行時の有効/非表示状態やフォーカス、IME/画面倍率による順序・操作の確認は別途必要。

| 画面・観点 | 旧Designer／共通コントロールで確認できる事実 | 新版の仕様・残る確認 | 分類 |
| --- | --- | --- | --- |
| メインの入力・一覧 | 旧メインの一覧は**レシート・振替・残高の別Grid**。レシートと振替の一覧は**行選択専用・読取専用**。分類集計の対象者は`MultiSimple`選択で、初期条件は**部分一致** | 新版はレシート・振替の一覧をWinUIに実装。残高一覧は未接続のプレースホルダーで、旧集計条件のWinUIも後続 | **一覧2種実装・他は後続** |
| レシート親のTab順 | 旧`RegisterForm`は同一上段領域で概ね**日付 → 時刻 → 店名 → 所在地 → 税区分 → 税端数 → 支払方法 → メモ**の順に`TabIndex`を付与。税込税抜と端数処理はそれぞれ別の選択領域 | 新版の親情報の順序・Enter移動はDEC-171と入力共通契約を優先。**旧版のTab順を数値ごとコピーしない** | 変更・新仕様確定 |
| レシートのグループ／明細欄 | 旧グループは**分類・税率・グループメモ・追加・一覧・削除**、明細は**品名・単価・数量・単価値引・率値引・メモ・対象人物・課税対象・追加・一覧・削除**を別コンテナで配置。対象人物リストは`MultiSimple`、両一覧は単一行選択 | 新版は**実税率を明細欄に移す**ほか、費用区分・発生区分とチェックボックス形式の対象人物を追加。明細Tab順はDEC-170を正本とし、実IMEは未確認 | 変更・新仕様確定 |
| レシートの最初の使用可能状態 | 旧`DetailPanel`は**初期状態で無効**。グループを選択すると編集可能になる。旧明細の課税対象チェックは**既定でON**、数量欄は**1** | 新版も科目未選択時の明細操作制限を保護するが、税率NULL／課税0%／税率未選択を区別し、旧`TaxTarget`の既定ONをそのまま移さない | 変更・新仕様確定 |
| 表示対象外のポイント編集 | 旧レシートのポイントGridはDesignerで**`Visible=False`**。旧レシートの金額欄は**`ReadOnly=True`** | 新版にポイント入力を既実装機能として追加しない。合計は計算経路の接続後に参照表示 | 保留・実装段階に注意 |
| 旧画面ショートカットの発見可能性 | メインとレシート／振替／残高／支払メモの各Designerに**「？」ラベルのショートカット説明ツールチップ**あり。レシートでは`Ctrl+Enter`、`Ctrl+T`、`Ctrl+G`を案内、メインでは`Alt+←/→`、`Ctrl+N`を案内 | 新版の共通Enter/IMEと`Alt+Enter`を優先。**旧補助キーと操作説明の提供方法は未決定**。ショートカットは権限・保存条件を迂回させない | 旧補助UIの採否要判断 |
| 旧版の日付補完の失敗時動作 | 共通`OriginalDateTimeTextBox`は**`Validated`で補完**。存在しない日付では月を1減らして再解析し、それも失敗なら**今日**に戻す処理を持つ。未来の省略日付の過去側補完も分岐に依存 | 新版は「直近1か月/1年」「日付自体を丸めない」「無効日は共通仕様に従い補正」と明示的に整理。**旧結果と一致しない入力があるのは意図した仕様差** | 変更・新仕様確定 |
| 旧版の時刻補完 | 共通コントロールは**1〜6桁**の時・時分・時分秒を解析し、不正なら今日（時刻00:00）へ戻す。旧レシートと振替の新規フォームは日付・時刻欄を**`Date.Today`**で初期化 | 新版も時刻の補完・不正時0時を仕様化。ただし**時刻00:00で保存前に警告する旧動作は採否未決定** | 補完は継承＋再設計／確認は保留 |
| 振替の入力欄 | 旧Designerは**日付・時刻・振替名・移動元／先・金額・メモ**をそれぞれ入力欄に配置し、移動元・先は選択専用ComboBox。新規作成では両口座とも未選択、編集時は保存値 | 新版振替フォーム自体が後続。移動元/先の候補、Tab順、未選択・無効期間の保護をレシート支払方法と別に規定する | 保留 |
| 残高入力の6列 | 旧Gridは**支払方法／残高／自動計算／反映／評価額／メモ**。支払方法・推算・反映は編集不可で、残高・評価額・メモを入力。ユーザーによる行の追加・削除は無効 | 新版の入力・保存・反映は[残高画面](ledger-balance-ui.md)・[残高API](specs/api/features/balances.md)に確定済み。既存日への案内は画面、同日・同支払方法の重複拒否はAPI・DB。 | **仕様確定／未実装** |
| 支払メモ入力の5列 | 旧Gridは**支払方法／自動計算／確認日／本日反映／メモ**。支払方法・推算・反映は読取専用で行の追加・削除は不可。**「常に手前に表示」チェックは初期ON** | 新版の行編集・保存・離脱保護は[支払メモ画面](ledger-payment-memo-ui.md)。具体配置は画面実装前に確認。 | 仕様確定・未実装 |
| 集計・内訳の編集可否 | 旧メインの各年次集計Gridと旧内訳Gridは**行選択・読取専用**。内訳の`詳細を表示`チェックで粒度を切り替え。ポイントのような隠し入力画面とは異なる | 新版の集計画面は後続。セルダブルクリックからの内訳参照と、範囲超過時の表示・操作抑止を検証する | 保留 |

**旧Designerの参照**：[メイン](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm.Designer.vb)／[レシート](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.Designer.vb)／[振替](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterTransferForm.Designer.vb)／[残高](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterBalanceForm.Designer.vb)／[支払メモ](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterPaymentMemoForm.Designer.vb)／[内訳](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/DetailViewForm.Designer.vb)／[未完成マスタ管理](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/MasterMaintenanceForm.Designer.vb)／[旧日付時刻コントロール](../HouseholdAccountsBeta/OriginalControls/OriginalDateTimeTextBox.vb)。新版の参照：[共通入力](59-input-controls-design.md)／[レシートUI](ledger-receipt-ui.md)／[共通UI](../UI_DESIGN.md)。

### 履歴候補・年次集計・内訳の条件引継ぎ（追加精査）

この節は旧`DataAccess.vb`のSQLと集計画面のイベント処理を実際に突き合わせた結果。**旧版で画面の選択条件と内訳の検索条件が一致しないケース**もあり、互換性を理由に新版へそのまま移さない。新版の既決事項は変更せず、採否・設計の必要なものを明示する。

| 観点 | 旧版のコードで確定した動作 | 新版との関係／確認すること | 分類 |
| --- | --- | --- | --- |
| 店舗・所在地・品名の履歴候補順位 | 所在地・品名は一致するレシートの**取引日時`MAX(date)`**を新しい順に表示。履歴候補には現在のレシートの`update_datetime`を使用しない | 新版の3候補は**`MAX(updated_at_utc)`**を新しい順にする（DEC-217）。**古い取引日を新規登録・修正**すると候補の順位が旧版と異なる。これは承認済みの仕様差 | 承認済み変更 |
| 所在地候補の空文字 | 旧`GetShopLocationList`は`shop_location <> ''`を条件に含めるため、空文字の候補を除外 | 新版は元文字列を保持し、**空文字・空白だけの候補を除外する案は未確定**。検索欄に空候補を提示するか、履歴候補UI実装時に決める | UI要判断 |
| 品名の候補先頭 | 旧グループ選択時はDBからの品名候補一覧に**科目名を先頭へ挿入**。過去にその品名を使っていなくても候補化する | 新版の品名候補GETは保存済み明細だけを返し、科目名の追加はAPIに含めない。**UI側で科目名を候補化するか未決定**（空グループでの品名初期値とは別問題） | 要判断 |
| 店名からの科目初期候補 | 旧フォームはグループ0件の場合、**店マスタの既定科目（候補から店を選んだ場合）**、それ以外は**同店の本人履歴の先頭科目**を選択 | 新版の`receipt-autofill`は支払方法・税区分・端数方式の**3項目だけ**を返し、科目候補は含めない。旧版同様の科目初期選択をするかは別途判断 | 旧補完の移植要判断 |
| 店名による税込／税抜補完の履歴順 | 旧`GetTaxType`は同名店のレシートを**取引日降順**で選び、同日時の追加並び順は未指定。人物限定なし | 新版は**更新UTC降順・同時刻はレシートID降順**で選ぶ（DEC-220/221）。古い取引の修正後に補完が変わり得るが**承認済み差異** | 承認済み変更 |
| 店名による端数方式補完の人物範囲 | 旧`GetTaxRoundingMode`は同名店の**Windows利用者本人の支払方法を使った履歴だけ**、取引日・seq降順 | 新版は端数方式も**同一家計簿の全人物の同名店履歴**から更新UTC降順で決める（支払方法の補完だけ本人限定）。**他人物の履歴が端数方式へ反映される**のは明示された設計変更 | 承認済み変更・入力受入確認 |
| 店名による支払方法補完の履歴順 | 旧版は**Windows利用者の本人所有支払方法**を使った同店履歴を取引日降順で選ぶ（同日タイブレークなし） | 新版は**現在の対応人物ID**による所有・取引日の有効期間・書込権限を確認し、更新UTC降順・同時刻ID降順。参照条件が異なる | 承認済み変更 |
| 年次の支払者絞り込みと対象者絞り込み | 旧**分類集計**はレシートの**支払方法所有者**でまず絞り、さらに明細の**対象人物集合**で部分／完全一致を判定。**収支集計**では支払者を絞るが明細対象者集合での絞り込みを行わない | 新版の集計APIを作るとき、この**2つの「人物」概念**を混同せず別条件として設計する。集計・内訳APIは後続 | 重要・後続 |
| 「1人分」按分チェックの有効条件 | 旧分類集計の`OnlyPersonCheckBox`は**部分一致モードかつ対象人物をちょうど1人選択した時だけ有効**。旧`GetGroupStatisticsList`の内部には人数按分の処理があるが、UIから複数人同時按分は選べない | 新版で人物別集計を実装する際、**旧計算関数が複数人を扱えること**と**旧UIで選択可能だった条件**を区別して採否を決める | 後続・要判断 |
| 収支表の「収入のみ／支出のみ」からの内訳 | 旧収支表はラジオボタンで**収入または支出だけ**を集計する。しかし月／年セルのダブルクリック先には**支払方法ID・年・月だけ**を渡す。`DetailViewForm`は明細の正負を絞らず、同口座の全明細を表示 | **旧版の表示合計と内訳の範囲が食い違い得る**。新版では表の符号別表示条件を内訳へ渡すか判断し、旧版の取りこぼしを再現しない方がよい | **旧版の条件欠落・重要** |
| 分類集計から内訳への対象者条件 | 旧分類表のダブルクリックは**分類コード・年・月だけ**を内訳に渡し、**対象人物の部分／完全一致・1人按分・支払者絞り込み**を渡さない。内訳は該当科目の全レシートのグループ／明細参考額を表示 | **旧分類表と内訳が異なる数字になるケースがある**。新版で同等機能を作る際、**表示中フィルタの引継ぎ**と会計額・参考額の違いを分けて契約化する | **旧版の条件欠落・重要** |
| 収支表／残高表から内訳への支払者・期間 | 旧版は収支表・残高表のセルから同じ`DetailViewFormMode.Payment`を使用し、**口座コードと年月だけ**を渡す。年計列は`Month=0`の全年度表示 | 残高表のセルからも残高推算の明細ではなく**その支払方法のレシート明細**が開く。新版は内訳画面の用途と元セルの条件を明示してから設計する | 後続・要判断 |
| 残高年次表の月内評価額 | 旧版は同月に残高登録があればその月の最後の有効評価額を優先し、同月に評価額が1件もなければ最新残高へフォールバック。当月に残高登録がないときは、過去月の有効評価額を参照する経路がある。旧版では評価額だけを保存できなかった | 新版は支払方法に［評価額あり／なし］を持たせ、**評価額ありの方法は評価額モードで評価額だけを参照し、残高で代用しない**（DEC-305・306）。月内に残高登録があっても過去の最新有効評価額を採用できる。評価額のみの保存も可能にする。評価額なし方法は残高を参照。前年12月に登録がないときの前年比「—」はDEC-303。現行DB・APIは未対応 | **新版で意図的変更、未実装** |
| 残高年次表の予測値・確定値 | 旧版は月内に残高記録があれば**最新の登録残高（または前述の評価額）**を表示し、月末／本日でない記録を色で「予測」扱いする。登録がない月は条件付きで月末残高の自動推算を実行 | 新版で「実測月内最新値」と「月末推算値」を混同しない。旧画面の色と数字は必ずしも「月末に再推算した額」ではない | 後続・重要計算 |

**根拠**：[旧候補SQL](../HouseholdAccountsBeta/HouseholdAccountsBeta/DataAccess/DataAccess.vb)／[旧レシート入力](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.vb)／[旧メインの人物条件](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm.vb)／[旧分類集計](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_ListStatistics.vb)／[旧収支集計](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_Expenses.vb)／[旧残高集計](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_BalanceStatistics.vb)／[旧内訳](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/DetailViewForm.vb)／[新版候補・補完の正本](ledger-receipt-suggestions.md)／[新版レシート画面](ledger-receipt-ui.md)。

**移植判断の優先度**：①分類／収支集計のドリルダウンへ**どのフィルタを引き継ぐか**、②店名による科目候補・品名の科目名候補、③残高表で最新の評価額と月末推算値をどう区別して表示するか。**今回は仕様を確定せず、対象機能に取り組む際の照合条件として残す**。旧DBのデータ監査・移行SQL・計算の改修は行わない。

### 残高・支払メモ・振替の境界条件（追加精査）

この節は、旧版の入力画面・集計画面・実SQL・計算呼出経路を再確認した結果。**旧版の偶発的なUI/SQL仕様を新APIの契約として無条件に継承しない**。計算や保存値を変更するPRではなく、今後の新版業務画面に必要な比較表である。

| 観点 | 旧版で確認できる具体的な動作 | 新版で確認・判断すること | 判定 |
| --- | --- | --- | --- |
| 残高スナップショット一覧の共通フィルタ | 旧メイン画面の人物・支払方法の絞り込みはレシート／振替には適用するが、**残高一覧は`BalanceList`をそのままGridに設定**するため、人物や支払方法で絞られない | 新版は3一覧共通の年月・人物・支払方法フィルターをWinUIに実装済み。ただし残高一覧への適用は登録残高履歴API・WinUI接続後で、現状プレースホルダーには検索結果を表示しない | **共通フィルター実装／残高API・UI後続** | [旧残高](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_Balances.vb)、[振替UI](ledger-transfer-ui.md) |
| 残高入力の行集合 | 旧残高登録画面は新規・編集とも**全支払方法について行を作り**、編集時は当該スナップショットにある支払方法の残高・評価額・メモだけ復元し、他は空行。空の残高行は保存しない | 新版残高UIでは「表示される全口座」と「当日保存される口座」を分ける。**両金額未入力行は保存せず、残高か評価額を入力した同一日付×支払方法の最大1件のみ保存**（DEC-312）。画面外の口座を暗黙に0円で登録しない | 後続 |
| 残高金額の不正文字列 | 旧Gridの残高・評価額はセル検証で**整数化できない入力を`Nothing`に置換**。保存前は評価額のみ禁止・残高1行以上・金額整数を再検証する | 新レシート明細の「不正下書きを保持」と異なる。新版の残高専用入力で無効値を保持するか空へ戻すかは決め直す | 旧UIと新レシート入力の差／残高保留 |
| 残高の重複日チェック | 旧ExistsBalanceはdateと別seqで重複日を確認 | 新版は同日・同支払方法の重複をDB UNIQUE・APIで拒否。既存日への編集案内は画面で行う | **仕様確定／未実装** | [残高API](specs/api/features/balances.md)、[残高画面](ledger-balance-ui.md) |
| 支払メモ対象の支払方法 | 旧`GetPaymentMemoList`は支払方法マスタを起点に`LEFT JOIN t_payment_memo`。**支払メモ未作成の口座も全件表示**し、NULL確認日・メモは空欄になる | 新版の表示条件は[支払メモ画面](ledger-payment-memo-ui.md)。 | 仕様確定・未実装 |
| 支払メモの本人優先順 | 旧SQLのソート第1キーは`u.name = Environment.UserName`。他の本人履歴補完の`u.account_name = Environment.UserName`とは**比較列が異なる**ため、「本人優先」が同じ人物を意味する保証はない | 新版では本人対応人物優先・人物と支払方法のマスタ順を使う。[支払メモ画面](ledger-payment-memo-ui.md)参照 | 仕様確定・未実装 |
| 支払メモの閉じる確認 | 旧`Closing`は**変更有無の判定なしに毎回Yes/No/Cancelの保存確認を表示**。Yesで全行を保存する（既存メモとの差分だけのAPIではない） | 新版は変更ありの場合だけ離脱確認。正本は[支払メモ画面](ledger-payment-memo-ui.md)。 | 仕様確定・未実装 |
| 支払メモの残高表示更新 | 旧支払メモの推算額は開いた日の`UpdateDate`で取得。レシート・振替・残高の変更通知を受けた際、**当日かつ対象口座指定ならその行だけ**再計算し、日付が変わっていれば**全行**再計算する。常時タイマー更新ではない | 新版の本日分取得・再取得・保持は[支払メモ画面](ledger-payment-memo-ui.md)。 | 仕様確定・未実装 |
| 振替名の履歴候補の新しさ | 旧`GetTransferNameList`は`SELECT DISTINCT name ... ORDER BY update_datetime DESC`で名称を重複除去。名称の**複数履歴間の最新値をMAXで確定するSQLではない**ため、同一名称の安定した「最終使用順」は保証されない | 新版は同名元文字列のBINARY重複排除・MAX(updated_at_utc)降順・同時刻元文字列BINARY昇順を確定し、候補GETで実装済み。WinUI候補表示は後続 | **API実装・WinUI後続** | [振替API](specs/api/features/transfers.md) |
| 振替名・移動元からの移動先候補 | 旧版は振替名が確定した時、移動元未選択なら**名前一致かつ本人が移動元または移動先に含まれる**履歴から移動元を補完。その移動元が選択されると、移動先は**同名＋同じ移動元**の履歴から`update_datetime`降順で選ぶ（移動先の本人条件なし） | 新版は同名元表記の完全一致・更新UTC降順（同時刻ID BINARY降順）・指定元一致で両側の取引日有効性と書込権限を確認し、補完GETとClient状態モデルに実装済み。WinUI接続は後続 | **API/Client実装・WinUI後続** | [振替API](specs/api/features/transfers.md)、[振替UI](ledger-transfer-ui.md) |
| 科目グループ統合時のメモ・税率 | 旧版は既存科目に統合する際、**統合先グループの明細へ統合元明細を追加→元グループを削除**。統合元の**グループメモと税率を統合先へコピーしない**（統合先の値を保持）。旧税率はグループ単位なので、**元と先の率が異なれば移動した明細の計算税率・レシート合計も変わり得る** | 新版は実税率が**明細ごと**なのでグループ税率消失と同一ではないが、**グループメモの衝突時の扱い**は明示すべき。旧挙動を暗黙に再現しない | 旧版の情報欠落・採否要判断 |
| 為替レートの月次採用日 | 旧USD換算は`t_exchange_rates`のUSD→JPY中値から、**各月の月末日との日付差の絶対値が最小**の行を月ごとに1件選ぶ。月末の取引日がなくても、同じ月の直近日を採用する | 新版のUSD集計を設計する際、**月末レートの厳密一致が必須ではない**という旧仕様を比較。欠損・同距離のタイブレークも規定する | 後続・換算ルール |
| USD換算と月計の丸め単位 | 旧年次残高表は口座別に**`円額/当月中値`を小数2桁AwayFromZero**で表示。ただし合計行は**口座の円額を全件加算してから1回だけUSD換算**。よって合計行は口座別USD表示額の和と端数差があり得る | 新版は「表示用参考額の総和」と「集計後に換算した総額」を区別し、どちらを正とするか決める | 後続・計算境界 |
| USDレート欠損とグラフ値 | 旧年次残高表は該当月の為替中値がなければ**USD換算セルを空欄（Nothing）**。一方、グラフは値がNothingなら**0としてプロット**する | 新版では「為替データ不足」と「残高0」をグラフ上でも区別する設計を推奨。旧グラフの0を実測値と誤読しない | 旧表示上の問題・後続 |
| 年次残高の推算上限月 | 旧年次表の推算可能な月は**当年の全口座を通じた最新スナップショットの日付**から`LastMonth`を決める。全口座ごとの最終記録月ではない。当年0件の場合は前年12月に記録があれば1月を起点とする | 新版残高集計では、**口座ごとの推算可否・対象月・基準残高の有無**を別に評価するか決める。旧画面の全体上限月をそのまま人数別・口座別へ流用しない | 後続・集計範囲 |
| 残高月計で欠測口座を扱う方法 | 旧年次残高表は、口座の推算が`Nothing`でも月計の加算では`GetValueOrDefault()`、すなわち**0円を足す**。口座が未算出でも月計自体は数値で表示され得る | 新版では**未算出の残高がある月の「合計」**を確定合計として表示してよいか決める。NULLと0の意味を分ける | 後続・金額の信頼性 |

**根拠**：[旧残高一覧](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_Balances.vb)／[旧残高入力](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterBalanceForm.vb)／[旧支払メモ](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterPaymentMemoForm.vb)／[旧振替入力](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterTransferForm.vb)／[旧科目統合](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.vb)／[旧年次残高](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_BalanceStatistics.vb)／[旧SQL](../HouseholdAccountsBeta/HouseholdAccountsBeta/DataAccess/DataAccess.vb)／[旧為替SQL](../HouseholdAccountsBeta/HouseholdAccountsBeta/DataAccess/DataAccessList.vb)／[旧残高推算](../HouseholdAccountsBeta/HouseholdAccountsBeta/Logic/Calculation.vb)／[新版の支払方法順](specs/winui/features/payment-method/README.md)／[新版レシート画面](ledger-receipt-ui.md)。

**設計に戻すべき大きな差**：①USD換算の端数・為替欠損・月計、②支払メモの本人順・閉じる確認・再取得（[支払メモ画面](ledger-payment-memo-ui.md)で確定）、③残高表の全体上限月と欠測口座、④旧グループ統合で消えるメモ。**旧DB移行調査・本体改修・業務API設計はこの監査では着手しない**。

### 店舗マスタ・入力補完・税率初期選択の実コード照合

以下は旧`ReadShop`／`ReadTaxRate`のSQLと`RegisterForm`の確定イベントまで追って追加確認した事項。既存のDEC-185〜190・278、税率履歴（D4）の**新版確定仕様を変更しない**。旧仕様との差異の説明と、後続の受入試験・入力項目の判断を切り分ける。

| 項目 | 旧版の具体的な動作 | 新版との関係・確認事項 | 判定 |
| --- | --- | --- | --- |
| 新規レシートの税込／税抜初期値 | `RegisterForm_Load`の新規分岐は日付・店・支払方法等を初期化するが、**税込／税抜のラジオボタンはどちらも選択しない**。Designerにも`Checked=True`設定がなく、店名確定まで両方未選択になり得る | 新版DEC-278は**税込を初期選択**し、初期選択と手動設定を別管理する。選択がないため旧版で保存不可だった初期段階でも、新版では税込だけを理由に保存不可にならない | **承認済み変更** |
| 店名候補の構成 | 旧`ReadShop`は**自分所有または所有者NULLの店舗マスタ**を`seq,code`順に取得し、加えて**本人支払方法を使ったレシートから未登録店等を最大200件**（`MAX(r.date)`降順）追加。店舗マスタの値・履歴の両方を候補として扱う | 新版DEC-185/217は**対象家計簿の保存済みレシート履歴だけ**から部分一致候補を作り、候補文字列ごとに更新日時で並べ最大100件。店舗マスタによる別枠候補はない。旧マスタ専用店が候補に出ない可能性は**設計変更** | **承認済み変更・候補比較対象** |
| 他人の履歴と店名候補 | 旧版の**履歴由来の店名候補**は`u2.account_name = Environment.UserName`で**本人支払方法のレシートに限定**。他人所有の登録店は原則候補外、共有登録店は候補内 | 新版は**家計簿全体**の同店履歴を検索対象とし、補完される支払方法だけを本人所有に限定。他人物のレシートにしかない店名も候補になる | **承認済み変更** |
| 店名候補の上限と絞り込み順 | 旧版の履歴由来候補はSQLで**直近最大200件**に制限してからWinForms ComboBoxへ設定（動的な部分一致APIではない）。マスタ由来の候補はこの200件とは別枠 | 新版は**全履歴を文字検索→元文字列重複排除→新しい順→最大100件**。古い取引でも検索文字に合致すれば候補に現れる。上限200→100だけの単純変更ではない | **承認済み変更** |
| 店名を変更したときの所在地 | 旧`ShopNameComboBox_Validated`は旧所在地を保存し、店が変わって候補一覧を差し替えても**旧所在地が非空なら元の文字列を戻す**。既存レシート編集なら空でも保持する | 新版DEC-187は**異なる店名へ確定変更した時点で所在地をクリア**し、新店候補だけ表示。旧店舗の住所を誤って持ち越さないという意図的な変更 | **承認済み変更・重要UI受入試験** |
| 所在地候補の参照範囲 | 旧`GetShopLocationList`は店名完全一致で`t_receipts`を検索するが、**本人支払方法・人物の絞り込みはしない**。店名候補の本人限定と別のSQL規則 | 新版の所在地履歴は同一家計簿の同名店を対象にする。店名候補・所在地候補・親情報補完の**人物スコープを混同しない** | 旧・新版のスコープ確認 |
| 税込／税抜の旧補完発動条件 | 旧版は**両ラジオボタンが未選択の場合だけ**`GetTaxType(shopName)`の結果を使う。いったんどちらか選ばれると、店名を別に変えても税区分を再補完しない | 新版は税込初期選択済みでも、その由来が**初期／自動か手動か**で再補完を決める（DEC-278・186）。UIの見た目が同じ選択状態でも履歴補完の挙動は異なる | **承認済み変更** |
| 旧店舗マスタの既定科目の優先順位 | 旧版は店名のComboBox候補が**店舗マスタ／履歴`Shop`オブジェクトに選択状態として載っていればその`DefaultGroupClassificationCode`**、候補外の自由入力なら本人履歴SQL`GetDefaultGroupClassification`を使う。履歴側のJOINは**`g.seq=1`だけ**を見る | 新版の自動補完APIは科目を返さない。初期科目候補を別途採用する場合でも、**元店の選択方式で履歴対象が変わる旧挙動**や「先頭グループのみ」規則まで移植する必要があるかは要判断 | 旧補完の追加条件・要判断 |
| 旧税率の初期選択は限定的 | `SetGroupTaxRate`は取引日が**2019-10-01以上で軽減フラグなしなら10％、それ以外は8％**を選択する固定式。**1989〜2014年の3％・5％を取引日から選ぶ分岐はない**。対応する率が候補になければ税率未選択 | 新版は税率履歴`validFrom/validTo`と取引日の照合で**導入前NULL・3％・5％・8％・10％等を選択**する。**旧版の過去日入力の初期率を互換対象にしない** | **承認済み変更・歴史日付の重要テスト** |
| 旧税率マスタの候補構成 | `ReadTaxRate`は`m_tax_rate`から**`code >= '4'`**を`start_date DESC`順に読み、画面のグループ税率ComboBoxへ置く。**有効期間を取引日で絞って候補を作るわけではない** | 新版は対象日の全税区分履歴を参照し、数値の同率重複を除去、**非課税と課税0％を別候補**とする。旧コード順・対象外の古い率の混在を正としない | **承認済み変更** |
| 課税対象フラグのグループ追加時の扱い | 旧版は新規グループの［追加］成功後に`TaxTargetCheckBox.Checked = GroupClassification.DefaultTaxTarget`を設定。別グループ選択時の`ClearDetailControl(True)`は一時的にTrueへ戻し、そのまま元グループの明細へ反映するわけではない | 新版は**明細実税率**を科目の`default_tax_category_code`と日付から初期選択し、前明細の率を自動継承しない。旧チェックのON/OFFと新`Exempt`/履歴NULLを単なる同一のboolと解釈しない | **承認済み変更** |
| 旧マスタ読込のキャッシュ境界 | 旧`ReadUsers/ReadGroupClassification/ReadPaymentClassification/ReadTaxRate`は**最初の取得後はインスタンス内のリストを再利用**するが、`ReadShop`の先頭は`_ShopList IsNot Nothing`でもreturnしないため**呼出しごとに店舗一覧を作り直す**。旧版のマスタを一律「毎回DB参照」または「完全キャッシュ」と説明できない | 新版はサーバーAPIとWindows Clientの取得／保持が分離している。旧DBインスタンスのキャッシュ寿命を新版の整合・表示更新保証の根拠にしない | 実装差・更新境界 |

**参照**：[旧入力・店名確定・税率初期選択](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.vb)／[旧入力Designer](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.Designer.vb)／[旧マスタ／候補SQL](../HouseholdAccountsBeta/HouseholdAccountsBeta/DataAccess/DataAccess.vb)／[旧店マスタ](../HouseholdAccountsBeta/HouseholdAccountsBeta/Data/Master/Shop.vb)／[新版候補・自動補完](ledger-receipt-suggestions.md)／[新版税率履歴](specs/business/features/tax-rates.md)／[新版レシートUI](ledger-receipt-ui.md)。

**優先度**：①店名変更時に住所を消す新版の受入試験、②過去日での非課税／3％／5％の初期選択、③店名履歴の人物範囲と上限100件の挙動。店舗マスタそのものを新版へ追加するか、科目初期候補を自動設定するかは**利用者の別判断**とする。

### 分類集計・編集キャンセル・再通知・DB読込の交差照合

この節では、**同じ入力・選択条件で旧版の異なる画面に表示される金額／保存状態がどう変わるか**を重点確認した。既出の単なる「画面がある／ない」ではなく、特定ケースの差異と、旧版内の不整合を明示する。**旧版の不具合候補は、新版の仕様変更を直ちに指示するものではない**。

| 観点 | 旧版ソースから確認した具体的な挙動 | 新版で守るべき境界・照合点 | 判定 |
| --- | --- | --- | --- |
| 分類集計で対象人物を0人選択 | `Receipt.GetGroupStatisticsList`は、**部分一致＋選択者0人なら全明細**、一方、**完全一致＋選択者0人なら対象者未設定（0人）の明細だけ**を集計する。同じ「何も選んでいない」状態でもラジオだけで結果が変わる | 新版の人物集合フィルタで空集合を単純な「全員」と扱うと、**完全一致モードが変質する**。集計APIを設計するとき0人選択の意味を明示する。旧計算の正本でも固定済み | **重要な集計条件・後続** |
| 部分一致で複数人を選択 | 選択者の**誰か1人と一致する明細なら金額を丸ごと**集計（通常モード）。按分チェックは**部分一致かつ1人選択時だけ有効**。選択者が2人だから自動的に1/2按分することはない | 新版で「対象集合のOR抽出」と「1人分按分」は別オプションにする。UI選択人数と費用分担人数を混同しない | **重要な按分条件・後続** |
| 年次分類集計とレシート合計の端数差 | 旧分類表は**各レシートの各科目グループ参考額を月別に加算**する。一方、レシート合計は**同税率の全グループをまとめてから丸める**。例：税抜10％・19円の明細を異なる2科目へ1件ずつ登録し`floor`なら、**レシート合計41円**だが**分類集計の2科目合計40円** | 新版の分類レポートは**どの金額を正とするかを明示**し、科目参考額合計＝レシート保存合計の恒等式を置かない。新旧計算の24ケース直接対照済みの値も回帰例に使える | **重要な計算境界・後続** |
| 年次収支表とレシート会計合計の端数差 | 旧収支表の金額は**各レシートの`Incomes + Expenses`の合算**であり、`Total`の合算ではない。税抜10％・+5円／-1円の明細を同一レシートへ、`floor`なら**Total=4円**に対して**Expenses=5円、Incomes=-2円、収支表の計3円**（`half_up`なら計5円） | 新版の収支表・支払方法別集計で**会計合計と符号別合計の用途を混同しない**。現行レシート一覧の`totalAmount`を足すだけでは旧収支表を再現できない | **重要な計算境界・後続** |
| 年次集計での整数範囲超過 | 旧版は各レシート計算がInt32範囲内でも、**月・年のカテゴリ別／支払方法別加算もInt32**で行う。累積結果が範囲外になれば`UpdateStatistics`が**表の途中結果を消して「集計不可／範囲超過」**を表示する | 新版集計APIでは**レシート単体の範囲検証**と**集計結果の広い内部表現・表示範囲エラー**を区別する。正常なレシートを保存不可にしない | **重要な集計規模境界・後続** |
| 旧レシートの保存せず閉じた場合の共有状態 | 旧メインからの編集では、一覧`AccountList`内の`Receipt`インスタンスを**そのまま`RegisterForm.Receipt`へ渡す**。`RegisterForm`の科目・明細追加／更新／削除はその**同一インスタンスの`Groups/Details`を変更**する。［閉じる］だけなら`UpdateList`を呼ばないため、**DBは未保存でも一覧メモリ上のモデルに変更が残り得る**。実画面の再描画条件・発生率は未実測 | 新版は**画面内下書きとAPI保存済みレシートの分離**、未保存破棄時にサーバー値へ戻す契約を維持。旧版の無確認破棄・モデル共有を互換対象にしない | **旧版の状態漏れリスク・新版で回避** |
| 旧版の保存失敗後のモデルID | 旧`RegisterReceipt`はDBトランザクション**開始後、INSERT前に`receipt.Seq=MAX(seq)+1`と子Seqを元オブジェクトへ設定**する。SQLエラーでロールバックされても、**メモリ上の採番は自動的に元へ戻らない**。振替の`RegisterTransfer`も同様。失敗後の画面で再送できるかはエラー経路次第 | 新版APIはサーバー側の確定応答で識別子／更新版を受け取る契約。**失敗と結果不明を分離**し、成功していないローカルモデルを確定済み扱いにしない | **旧版の失敗境界リスク** |
| 旧振替編集の支払メモ残高再通知 | `ViewForm_List.TransferModifyButton_Click`は成功後に**編集後の移動元・先だけを`UpdateNotify`へ渡す**。支払メモ`UpdateBalance`は原則渡された支払方法行だけ再計算。**移動元／先を別口座へ変更すると、以前の口座の推算残高表示が古いまま残り得る** | 新版は**変更前と変更後**の両側支払方法を失効させ、表示中の残高を再取得する方針が確定。残高API・WinUI連動は後続 | **旧版の表示更新漏れリスク・新版方針確定** | [振替UI](ledger-transfer-ui.md) |
| 負額振替の残高への符号作用 | 旧振替入力は**マイナス金額も有効**で、推算は移動元から`fee`を引き、移動先へ`fee`を足す。例：振替金額`-100`なら**移動元が+100、移動先が-100**になる。正額の通常振替と逆向きの効果 | 新版の振替は正整数Int32に限定して実装済みで、通常入力で負額を許可しない。旧データの0・負額については勝手な絶対値化や元先交換をせず、実データ棚卸し後に移行方針を別途決定する | **入力制約確定／旧データ移行後続** | [振替DB](specs/db/features/transfers.md)、[旧データ移行](ledger-transfer-legacy.md) |
| 支払メモの同時更新保護 | 旧`RegisterPaymentMemo`は**支払方法をPKとして全行UPSERTする単一トランザクション**で、レシート等にある`revision_token`の照合は**ない**。全口座分の画面を開いたまま別画面で変更しても、保存時に同じ行を上書きできる | 新版は[支払メモAPI](specs/api/features/payment-memos.md)の行版照合と一括原子性・再送保証。 | 仕様確定・未実装 |
| 旧内訳の分類SQLでの親・子の絞り込み | `GetReceipts(Year,Month,GroupCode)`の分類条件は**親の`WHERE`でなく`LEFT JOIN`のグループ`ON`句**に置く。該当分類を持たない同期間の親レシートも空の子リスト付きで読み込まれるが、`DetailViewForm`は子を列挙するため画面には通常行が出ない | 新版の分類別内訳APIでは**該当科目のあるレシートのみを効率的に取得**するか決定し、親の件数と画面の明細行数を混同しない。旧SQL方式の不要な親読込を再現しない | **DB読取の実装差・後続** |

**根拠**：[旧人物別集計](../HouseholdAccountsBeta/HouseholdAccountsBeta/Data/Data/Receipt.vb)／[旧年次分類](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_ListStatistics.vb)／[旧年次収支](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_Expenses.vb)／[旧集計例外処理](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_Statistics.vb)／[旧レシート一覧・振替後通知](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/ViewForm_List.vb)／[旧レシート入力](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterForm.vb)／[旧振替フォーム](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterTransferForm.vb)／[旧支払メモ再計算](../HouseholdAccountsBeta/HouseholdAccountsBeta/Control/RegisterPaymentMemoForm.vb)／[旧取引SQL／保存](../HouseholdAccountsBeta/HouseholdAccountsBeta/DataAccess/DataAccess.vb)／[旧残高推算](../HouseholdAccountsBeta/HouseholdAccountsBeta/Logic/Calculation.vb)／[旧計算契約](12-calculation-contract.md)／[新版入力下書き](ledger-receipt-ui.md)／[新版API](specs/api/features/receipts.md)。

**今後の重点**：①分類／収支集計を実装するとき、4種の「合計」（会計合計・符号別収支・グループ参考額・按分参考額）の定義をAPI/画面の共通契約にする、②支払メモの推算額を振替の**編集前後の全関係口座**で更新する、③旧レシート画面の保存せず閉じる操作が新版の画面下書きへ影響しないことを確認する。**旧データ移行作業は行わない**。


### 追加点検後の判断待ち（優先度順）

1. **レシート一覧**：対象人物0人の警告、保存額と再計算額の差異、再計算の範囲超過は、現行の親7フィールド一覧GETだけでは判定できない。表示の採否と必要なデータ取得設計を**別途承認**する。保存済み金額・既存APIの7フィールドをこの表だけで変更しない。
2. **レシート入力**：旧版のグループ統合、空グループの品名初期値、`Ctrl+T/G`、時刻0／日付変更確認の採否を決める。**率値引の連続入力時リセットと数値エラーの扱いは既存新版仕様を正本**とし、旧版へ無断で戻さない。
3. **振替・残高・支払メモ**：移動元／先の履歴補完、残高の指定日終了時点、支払メモの終了保護を、API設計前に仕様として定義する。
4. **集計・内訳**：明細対象者の部分／完全一致・按分、参考額と会計額の丸め粒度、年度／月／USD／ドリルダウン、範囲超過表示を旧版の固定例で照合する。

**検証境界**：上記は旧VBイベント処理／既存の旧版仕様書／新版正本の**静的照合**。全フォームのDesigner属性・Tab順・全メッセージ文言・実IME/実DB・すべての隠れた分岐を動作保証するものではない。移植時は[旧版操作ガイド](09-user-guide.md)の手動確認項目と各旧フォームのDesignerも個別確認する。未決定項目の実装や既存APIの仕様変更を、この比較表を根拠に先行しない。

## 計算・DB・移行の追加照合

旧VBと新C#の計算順序、SQLite読込・保存、旧値の新DBへの変換可能性を[別表](legacy-new-data-calculation-audit.md)にまとめた。**旧保存合計のNULLと新版NOT NULL、空科目グループの保存制約、秒未満日時、旧税率コードと実税率の対応**は、旧データを移す際に特に重要。いずれも**実DBでの出現有無は未調査**であり、旧データを補正したり新APIを変更したりする判断は行っていない。

## 実装前の旧版照合チェック（Codex・レビュー用）

対応する旧画面がある変更では、[AGENTS.md](../AGENTS.md)・[UI_DESIGN.md](../UI_DESIGN.md)に従い**旧Designer／イベント処理 → 新版正本 → 現行WinUI XAML・処理・テスト**を比較する。

1. **表示と値**：入力コントロール種別、単一行／複数行、NULL・空文字、既存値、手動選択・自動補完、初期フォーカス。
2. **キーと編集**：Enter／Shift+Enter／Tab／IME、単一クリック／ダブルクリック、選択解除、追加・更新・流用・削除、連続入力。
3. **移動・取消**：未反映明細下書きとレシート全体の未保存変更を分離。3択・2択等の適用条件と操作後の選択・入力保持。
4. **保存と金額**：親子の原子的保存、税率ごとの集計、端数・負額・Decimal／Int32境界、保存済み合計と再計算額の扱い、旧データを無断で補正しない。
5. **権限・通信**：旧版にはない認証・所属・revision・requestId、結果不明／409／401／403、キャッシュの失効を新版正本で確認。
6. **判定方法**：それぞれの差を「継承／承認済み変更／新版追加／未決定」に分類し、変更なら承認根拠、未決定なら未実装のまま残す理由をPRへ示す。自動テスト成功と旧版の実機同等性を混同しない。

## 文書の保守方針

- 本表は**比較用の道案内**。変更先の仕様本文は[INDEX](INDEX.md)の正本でだけ更新する。決定理由は必要時のみ[決定履歴](13-glossary-decisions.md)に記録し、本表に過去の判断経緯を転記しない。
- 旧版と違う操作・データ意味・廃止の判断が新たに確定したとき、**その差と参照先だけ**を本表で更新する。実装状況が変わった場合は、矛盾が生じる行の状態も更新する。
- 「仕様を継承」と書かれていても、旧版のソース・テスト未確認の挙動は未確認。特に**残高・振替・集計・支払メモ・実DB移行**は、開発着手時に機能別の追加調査が必要。網羅済み・移行済みと主張しない。
