# 文書の入口と更新先

変更対象の正本を選び、他の文書からは正本へ直接リンクする。API・DB・WinUI・Webの実装状況・未対応差分は各台帳、検証結果は対象PR・CIで管理する。

## 新版の仕様

| 内容 | 正本・更新先 |
| --- | --- |
| 製品概要 | [目的・基本概念・機能](specs/business/product-overview.md) |
| 業務規則・計算・権限 | [業務仕様](specs/business/README.md) |
| 認証・アカウント管理、業務API、実装台帳 | [API仕様](specs/api/README.md) |
| DB共通・機能別仕様、実装台帳 | [DB仕様](specs/db/README.md) |
| WinUIの共通仕様・機能別仕様・画面台帳 | [WinUI仕様](specs/winui/README.md)・[画面台帳・未決定事項](specs/winui/screen-inventory.md) |
| Webの共通仕様・機能別仕様・画面台帳 | [Web仕様](specs/web/README.md)・[画面台帳](specs/web/screen-inventory.md) |

## 新版のアーキテクチャ

- [APIの責務・依存・目標構成](architecture/api.md)
- [WinUI 3とWindows Clientの構成](architecture/winui.md)・[Windows Clientの認証・保存・復元](architecture/windows-authentication.md)
- [リポジトリ配置とCI](architecture/repository.md)

## 配備と運用

- [配備共通要件](deployment/README.md)・[DockerとTailscale Serveの構成例](deployment/docker-tailscale.md)
- [API起動・DB初期化・管理CLI・復旧](deployment/api-operations.md)

## 旧Windows版とデータ引継ぎ

旧Windows版の資料はVB.NET／WinForms版の動作・DB・検証記録を調べるために使う。新版の仕様は上記の各正本を参照する。

- [旧版資料の入口](legacy/README.md)
- [新旧比較の入口](migration/feature-comparison.md)・[旧DBから新版への引継ぎ](migration/legacy-database.md)

引継ぎに必要な差分は上記で確認できる。過去の比較・監査の原文と当時の実装状況は[固定リンク](history/README.md#新旧比較と新版の検証)を参照する。

## 検証と判断履歴

- [テスト・CIの正本](../tests/README.md)
- [決定記録](history/decisions.md)・[設計・検証の履歴](history/README.md)

DEC番号は必要な判断を探す識別子として使う。過去の判断を参照する際は判断時点の条件を確認する。

## ロードマップ

### 進め方

Windows版の操作とデータ保全を尊重し、Webでの業務入力より先にWindows版をAPIへ接続する。Web化は必須とし、Web入力はレシート、次に振替を優先する（DEC-024）。

### 現在地と次の作業

- 認証は招待制を既定とし、設定で有効にする自己登録もAPIとWeb画面に対応済み。認証ライブラリの独立化は工程1-Aで実装した。認証契約への未対応差分は[認証の実装台帳](specs/api/implementation/auth.md)、構成の後続工程は[API構成](architecture/api.md#apiの責務と依存)を参照する。 次の認証改善案と検証待ちは[Authentication改善バックログ](architecture/authentication-backlog.md)を参照する。
- WinUIは接続・ログイン・家計簿選択／作成／切替と、人物・科目・支払方法・参加者・招待の管理画面を実装している。記録ホームではレシート・振替・残高の一覧、各専用画面での入力・保存・削除に対応する。4画面共通の支払メモパネルで確認日・メモを保存できる。年次科目別・収支・残高集計と、科目別・収支の集計内訳を参照できる。確定契約への差分と進捗は[画面台帳](specs/winui/screen-inventory.md)・[API実装台帳](specs/api/README.md#3-機能別の実装状況契約参照先)・[DB実装台帳](specs/db/README.md)を参照する。
- Webは登録・ログイン・アカウント管理と家計簿招待の受領・参加確認を提供する。通常ログインから家計簿選択・初回作成・記録ホームへ進み、[レシート](specs/web/features/receipt-entry.md)と[振替](specs/web/features/transfers.md)の月一覧・閲覧・新規登録・編集・削除を利用できる。

### 今後の整備工程

以下は新版の残作業を引き継ぐための工程計画。業務仕様の変更や実装の包括承認ではない。各工程の開始時に最新main・関連PR・各実装台帳を照合し、既に適合しているコード・テストを再利用する。独立した作業は並行可能とし、依存する工程の順序は維持する。未決定仕様は先に相談し、実装前設計・レビュー・承認・検証はAGENTS.mdに従う。

| 段階 | 範囲・順序 | 現在地 |
| --- | --- | --- |
| D | Domainの業務型・共通ルールの整備 | D-1〜D-5の共通処理を実装・接続。D-6の残高登録・評価額判定はA-11、推算はA-12でAPIへ接続。D-7の支払メモはA-13でAPIへ接続。[D-8の横断点検と保存文字列の整合修正を完了](https://github.com/k-o-a-b-c/monetail/pull/485)。残高と支払メモの画面はW-8／W-9で接続。科目別・収支・残高集計のAPI／画面はF-1で接続 |
| DI | API・Windowsの依存関係と寿命の整理 | DI-1は既存APIの標準登録・同一Scoped DbContextと実HTTPホスト／テスト構成を点検。DI-2・DI-3は[WindowsのWindow単位の合成・解放](architecture/winui.md#接続と認証)を実装 |
| A | 業務API・DBの確定仕様への適合と内部構造整理 | A-1〜A-13の各機能に続き、A-14で[HTTP・機能台帳](specs/api/README.md#3-機能別の実装状況契約参照先)と[DB](specs/db/implementation/business.md#更新版順序版の生成と照合)を横断照合。行属性と並び順のDB更新条件を分離した。Windows側の受信・送信前検証はW-1、実際の画面への接続は各W工程 |
| W | Windows Client・Presentation・WinUIの確定仕様への適合 | 後続（同時変更が必要なAPI契約はAで同期） |
| F | 集計・分析、データ点検、未決定機能 | F-1・[F-2](https://github.com/k-o-a-b-c/monetail/pull/590)の確定範囲を実装。F-3のポイント専用機能は保留 |
| B | Web業務画面 | [レシート](specs/web/features/receipt-entry.md)・[振替](specs/web/features/transfers.md)の閲覧・入力を先行。マスタ整備はWindowsを使用 |
| R | 横断品質確認・データ引継ぎ・配備・リリース準備 | 後続 |

#### D：Domain

`Monetail.Domain`の実装範囲・接続先は[業務型・共通計算の参照関係](architecture/api.md#業務型共通計算の参照関係)を参照。BCLのみへの依存を維持し、DB・HTTP・認証・UI・通信状態を持ち込まない。標準型と既存ルールを優先し、共用の実益がある型・処理に限定する。最新の認可・参照整合性の保証はAPI側に残す。

| 工程 | 作業範囲 |
| --- | --- |
| D-1 | [PR #443](https://github.com/k-o-a-b-c/monetail/pull/443)で実装。API・Windowsで7種の業務enumを共有し、通信・DB形式を維持 |
| D-2 | 保存用文字列・検索・入力検証・有効期間・取得済み情報による業務権限判定 |
| D-3 | 家計簿・参加者・招待・人物・科目・支払方法・共通税率の業務ルール |
| D-4 | レシートモデル、保存用検証と計算の責務分離、税・値引・金額計算 |
| D-5 | 振替の業務モデル・検証・資金移動・検索条件 |
| D-6 | 残高・評価額の登録可否と推算残高の計算 |
| D-7 | 支払メモの業務ルール |
| D-8 | 公開範囲・不要な抽象化・依存・重複・Domain単体テスト・構成文書の横断レビュー |
| D-4の追加整理 | レシート計算の入力・検証済み値・結果を分け、APIの数値文字列検証とWindowsの実表示／保存準備の入口にテストを揃えた。外部契約・計算式は変更しない |

全体レビューの残件は、W-6に入る前の必須工程を増やさず、関連機能と一緒に扱う。

- **W-6（レシート）**：税率履歴は受信時に一度だけDomain型へ変換し、期間成立条件を共用した。キャッシュの寿命・共有取得・取消と各入力境界のエラー順は維持する。保存時の既存グループの科目変更禁止は永続化時に直接比較し、実APIで検証する。実保存から記録ホームへ戻る際、検索条件が同じ振替一覧では中断した取得だけを再開する（[申し送り](specs/api/implementation/transactions.md)）。
- **W-8（残高）の前**：推算の基準・対象期間・取引順は既存のSQLite読取、加減算と途中オーバーフロー・0円／データなしはDomainの `Apply` を実装経路とする。テスト専用のLINQ版と入力3型は削除済み。基準・期間・同日時の取引順は[実SQLite・HTTPのAPIテスト](../tests/Monetail.Api.Tests/BalanceEstimateApiTests.cs)、順序確定後の金額適用は[Domainテスト](../tests/Monetail.Domain.Tests/BalanceEstimateCalculatorTests.cs)で検証する。
- **集計・API内部**：数値範囲判定はF-1で実際の共通性を確認する。残る型別名は関連コードを触る際だけ整理する。家計簿サービスの機能別分離は[API内部の後続作業](architecture/api.md)として、認可・再送・原子性に影響する変更を別に設計する。

#### DI：依存性注入と構成

- DI-1：APIの標準DI登録、Service/Handlerの依存と寿命、実行時・テスト時の構成を点検する。既存の認証ライブラリとのScoped DbContext共有を維持する。
- DI-2：Windowsの起動・接続先・認証セッション・業務Client・キャッシュ・Window/Page/ViewModelの生成、差替え、破棄を調査し、標準DIによる構成を設計する。認証復帰、本人・接続先の隔離、編集中データ・再送要求の保持を維持する。
- DI-3：合成箇所と寿命を検証し、不要な生成・仲介・参照を整理する。状態を持たないDomainの純粋処理までDI対象にする必要はない。具体的なDI構成は事前設計で決める。

#### A：業務API・DB

[API構成](architecture/api.md)と[API実装台帳](specs/api/README.md#3-機能別の実装状況契約参照先)、[DB実装台帳](specs/db/README.md)を基準に、確定仕様への適合と機能別の責務整理を一体で行う。既に対応した差分を繰り返さない。認証ライブラリは原則変更しない。

| 工程 | 作業範囲 |
| --- | --- |
| A-1 | 共通HTTP境界（認証受付・認可境界・圧縮・本文制限・応答） |
| A-2 | 共通業務基盤（入力・エラー・UUID・再送・版照合・原子性・共通処理） |
| A-3 | 家計簿。[A-3-1](https://github.com/k-o-a-b-c/monetail/pull/522)で一覧・順序版・作成と開く操作を整備。A-3-2で本人の並び順PUTとWindowsの順序変更を実装。A-3-3で名前変更PATCHとWindowsの編集ダイアログを実装。[A-3-4](https://github.com/k-o-a-b-c/monetail/pull/531)で家計簿削除とWindowsの確認・一覧復帰を実装 |
| A-4 | 参加者・家計簿招待。[A-4](https://github.com/k-o-a-b-c/monetail/pull/532)で参加者管理の単一選択・対象不在時の一覧復帰に対応し、更新・除外の原子性を検証。招待の管理と受領は[実装台帳](specs/api/implementation/ledger-management.md)を参照 |
| A-5 | 人物・科目。[A-5-1](https://github.com/k-o-a-b-c/monetail/pull/533)で、支払方法を含む3マスタの成功応答から操作者情報を除き、Windowsは家計簿APIから取得した権限を使う。[A-5-2](https://github.com/k-o-a-b-c/monetail/pull/534)で人物追加の表示順上限、人物・科目の保存後の選択解除、3マスタの編集・削除対象不在時の復旧に対応。残る機能別の差分は[マスタ実装台帳](specs/api/implementation/masters.md)を参照 |
| A-6 | [A-6](https://github.com/k-o-a-b-c/monetail/pull/535)で支払方法の評価額属性と所有者別並び順の対象不在時の復旧に対応。共通税率の全履歴GETは実装済み。評価額記録に依存する制約はA-11で実装（[マスタ実装台帳](specs/api/implementation/masters.md)） |
| A-7 | レシート本体・計算・子データ整合性・一覧。A-7-1で月指定全件取得と保存行の選択を簡素化。A-7-2〜5で仮登録・税設定・保存文字列・作成時の保存IDを整備。A-7-6でレシート内部の親子削除をDBのCASCADEに統一。書込画面の接続はW-6で対応（[実装台帳](specs/api/implementation/transactions.md)） |
| A-8 | レシート履歴・自動補完。既存の2 GETと検索・補完の選定を維持し、Windows Clientの応答受信を共通HTTP・JSON契約に適合。W-6で3欄の候補表示・店名確定時の補完と手動入力の保護を接続済み |
| A-9 | 振替本体・一覧 |
| A-10 | 振替履歴候補・自動補完の2 GETとWindowsの共通応答受信。振替入力での操作・復旧はW-7を参照 |
| A-11 | 登録残高の月／日付／全期間GET、変更行の一括PATCH、マスタ・家計簿の参照保護を実装。Windowsの月／全期間一覧と残高入力の日付指定・一括書込を接続（[実装台帳](specs/api/implementation/balances.md)） |
| A-12 | 指定日の推算残高GETを実装。登録残高・レシート・振替・対象マスタは同じ時点の取得。Windowsの残高入力に接続（[実装台帳](specs/api/implementation/balances.md)） |
| A-13 | 支払方法別の確認日・メモの全件GET、変更分一括PATCH・再送と削除の参照保護を実装。Windowsの共有パネルから接続済み（[実装台帳](specs/api/implementation/balances.md)） |
| A-14 | [横断レビュー](specs/api/README.md#業務apiの横断照合a-14)。列挙名称の受付・再送を修正し、一覧と一括書込の同時実行を検証。DBの順序版と行版の更新条件を分離し、4種類の並び替えと家計簿名変更で発行SQLを照合 |

APIの変更に不可欠なWindows Client・既存画面・テストの同期は同一工程で行い、恒久的な互換層は作らない。残高・支払メモの追加に伴う家計簿・人物・支払方法等の参照制限も対応工程で更新する。通常のリリース前開発ではMigrationの生成・適用や既存DBの自動変更を行わない。

#### W：Windows Client・Presentation・WinUI

[WinUI構成](architecture/winui.md)と[画面台帳](specs/winui/screen-inventory.md)を基準に、既存実装を確定画面仕様に適合させる。標準WinUI機能、既存の編集状態、認証復帰とデータ保全を優先する。

| 工程 | 作業範囲 |
| --- | --- |
| W-1 | ClientのAPI契約・Domain利用・通信・権限・キャッシュ・復帰の整合。[実装済み業務操作の受信境界と送信前の容量確認](specs/api/implementation/http.md#clientの通信制限dec-398)を統一。参加者変更の保存直後に権限再確認で認証が切れた場合も、保存要求を繰り返さず復帰する |
| W-2 | Shell/MainWindow・ナビゲーション・共通入力・一覧・通知・ダイアログ・画面寿命の整理 |
| W-3 | 接続・認証・家計簿一覧・作成・選択・切替・管理。家計簿一覧の4操作はView／Presentationへ分離済み。残る範囲は[画面台帳](specs/winui/screen-inventory.md) |
| W-4 | 人物・科目・支払方法・参加者・招待管理。3マスタの任意期間・操作通知、参加者・招待の失権時の復帰、[支払方法追加中の権限変更](https://github.com/k-o-a-b-c/monetail/pull/565)まで対応。次はW-5記録ホーム。実機等の未確認範囲は[画面台帳](specs/winui/screen-inventory.md)を参照 |
| W-5 | 記録ホームの3一覧・共通フィルター・選択・表示位置。レシート・振替の共通検索、候補期間、同条件再検索の選択維持、ホームの2境界の調整・比率復元とリセット、レシート・振替の追加取得時の重複排除、振替書込成功後の一覧復旧に対応。残高一覧と書込復帰はW-8で対応 |
| W-6 | レシート入力候補の期間・権限判定と不適合の表示に対応。全体保存・削除・一覧復帰、店名・所在地・品名の履歴候補と店名確定時の自動補完を接続済み。残る画面差分は[画面台帳 R03](specs/winui/screen-inventory.md)を参照 |
| W-7 | 振替名の候補確定・新規保存時の補完を共通操作へ揃え、不正入力と選択を保持。残高連動はW-8、実機受入はW-10（[画面台帳 R05](specs/winui/screen-inventory.md)） |
| W-8 | 残高一覧（[R06](https://github.com/k-o-a-b-c/monetail/pull/576)）と専用入力（R07）を接続。日付指定GET・推算の表示と反映・変更行の一括保存／削除と記録ホーム復帰に対応。支払メモと独立した専用入力（[画面台帳](specs/winui/screen-inventory.md)） |
| W-9 | 記録内4画面の支払メモ共有パネルを接続。本日推算・変更行の一括保存と競合／認証復旧、左右の離脱確認、幅・開閉の保存に対応。横断的な実機受入はW-10 |
| W-10 | [Windows横断受入](../tests/windows-acceptance.md)で画面別の自動検証と実機手順を整理。[未署名MSIXの組み立て・検査](../deploy/windows/README.md)と、[署名・公開の手動フロー](deployment/windows-release.md)、実機導入を区別する。実端末でのIME・アクセシビリティ・高DPI、署名済み配布は未検証 |

#### F・B・R：後続機能とリリース準備

| 工程 | 作業範囲 |
| --- | --- |
| F-1 | **完了**：集計・分析（科目別・収支・残高・内訳）。確定済みの明細対象人物の一致・1人分の個別グループ表示額と期間参考額と残高集計の月末値・前年比の共通比較月・前年12月基準、行の差額と月別・前年比合計、収支の科目区分別税計算と期間合計、通常の科目別金額と全科目の計はDomainで先行実装。[年次科目別](specs/api/features/category-report.md)・[収支](specs/api/features/cash-flow.md)・[残高](specs/api/features/balance-report.md)は[Windowsの表](specs/winui/features/analytics.md#表示条件と年次集計表)まで接続。[科目別の内訳](https://github.com/k-o-a-b-c/monetail/pull/586)と[収支の内訳](https://github.com/k-o-a-b-c/monetail/pull/588)に対応。[残高表](specs/winui/features/analytics.md#年次残高表dec-560)は参照のみ |
| F-2 | [データ点検](specs/winui/features/record-home.md#データ点検r10)：レシート（仮登録・対象人物0人）と残高差異を[点検API](specs/api/features/inspections.md)で取得し、既存編集へ接続 |
| F-3 | **保留**：ポイント専用の設定・取引を今回は実装せずB-1へ進む。旧DBの記録は[移行時の事前検査](migration/data-calculation-audit.md#3-新たに見つかった移行時の重要差異と事前検査)で確認する |
| B-1 | Web認証・管理・家計簿招待を維持し、通常ログイン後の[家計簿選択・月一覧・レシート新規登録](specs/web/features/receipt-entry.md)の画面契約を確定 |
| B-2 | [新規登録](https://github.com/k-o-a-b-c/monetail/pull/591)に続いて、月一覧からの[閲覧・編集・削除](https://github.com/k-o-a-b-c/monetail/pull/592)を実装。取引全体の流用登録はB-4、明細単位の流用・履歴候補は後続 |
| B-3 | [Webの振替月一覧・閲覧・新規登録・編集・削除](https://github.com/k-o-a-b-c/monetail/pull/593)を既存APIに接続 |
| B-4 | [レシート](specs/web/features/receipt-entry.md#取引全体の流用登録)・[振替](specs/web/features/transfers.md#取引全体の流用登録)の編集画面から取引全体を流用登録。その他の業務画面は範囲確定後に整備 |
| R-1 | 全体の仕様適合・認証認可・データ整合性・依存・性能・テスト・ドキュメントの最終確認 |
| R-2 | 旧版データ引継ぎの設計・リハーサル、実データ照合 |
| R-3 | API/Windows/Webの配備・配布、バックアップ復旧・切替・ロールバックの検証、リリース判断 |

工程の完了時は上表の現在地と次工程を更新し、対応PRへのリンクを残す。進行中のPR・個別の未対応差分・試験結果はそれぞれPR・実装台帳・CIを正本とし、このロードマップに転記しない。段階を終えるまで他の独立作業を禁止するものではなく、順序の変更が必要なら理由を明示して相談する。

### 残る確認・保留

- 実Windowsでの操作、実レシート・実DBとの照合、実配備の切替・ロールバックとバックアップ復旧の確認。自動検証の範囲は[テスト・CI](../tests/README.md)を参照する。
- 旧Windows版DBからの一度きりの[データ引継ぎ](migration/legacy-database.md)と、そのリハーサル。
- レシート明細1行の流用、レシート・振替の履歴候補・自動補完など、残るPC／スマートフォンのWeb業務入力。ポイント専用機能は必要になった段階で採用範囲を相談する。

完了済みの作業や過去の候補は[履歴](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/history.md#note-07)へ保存した。履歴に残る未実施確認を完了済みとみなさない。検証方法・方針は[tests/README.md](../tests/README.md)、実行結果は対象PR・CIで管理する。
