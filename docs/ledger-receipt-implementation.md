# レシート機能：Codex実装の入口

本書は**実装範囲と文書の読み分け**を示す作業ガイドであり、既存の業務契約を再定義しない。仕様が「確定」「提案」「未決定」のどれかを見極め、未承認部分を推測で固定しない（[AGENTS.md](../AGENTS.md)）。

## 参照先（必要な工程だけ読む）

| 実装対象 | 主な正本 | 追加で確認 |
| --- | --- | --- |
| DB4表・SQLiteモデル | [レシートDB](specs/db/features/receipts.md) | [既存の初期化方式](42-api-foundation.md#db初期化登録復旧コマンド)、[科目DB](specs/db/features/categories.md)、[支払方法DB](specs/db/features/payment-methods.md) |
| 計算・保存/読取API | [レシートAPI](specs/api/features/receipts.md) | [計算契約](12-calculation-contract.md)、[再送契約](specs/api/common/retries.md) |
| 一覧GET・カーソル | [レシートAPI](specs/api/features/receipts.md) | [画面の一覧操作](ledger-receipt-ui.md) |
| 候補GET・店名補完 | [履歴API](specs/api/features/receipt-history.md) | [レシートAPI](specs/api/features/receipts.md) |
| Windows Client・WinUI | [レシート画面](ledger-receipt-ui.md) | [共通UI](../UI_DESIGN.md)、[入力コントロール](59-input-controls-design.md)、[履歴候補](ledger-receipt-suggestions.md) |

**重要：DB初期化・Migrationの運用境界は[API起動・DB初期化](42-api-foundation.md#db初期化登録復旧コマンド)に従う。**

## 実装PRの推奨分割

| PR単位（原則独立） | 対象範囲 | 最小の受入確認 |
| --- | --- | --- |
| 1. DBモデル・初期化 | レシート4表、複合FK/索引/CHECK、`ApiDbContext`・`DatabaseSchema`の初期化／構造検証 | 空DBの初期化と再検証、FK／CHECK、家計簿間参照拒否、**Migration未生成** |
| 2. 計算と検証 | 税率別合算、値引、Decimal計算、Int32境界、保存条件 | 正負・非課税/0%・複数税率・端数方式の固定期待値、範囲外拒否 |
| 3. 詳細GET・書込 | 詳細GET、POST/PUT/DELETE、版、要求IDの再送保証、権限 | 原子的ロールバック、既存子ID維持、409の`latest`、DELETE再送、403/404 |
| 4. 一覧GET | 月/全期間・支払者/支払方法・店名、要約（仮登録を含む。項目はレシートAPI第5節）、月指定全件・全期間100件カーソル | 同日時ID順・月指定全件・全期間のページ境界・条件不一致の`400 invalid_cursor`・家計簿分離 |
| 5. 履歴候補・補完API | `receipts/suggestions`・`receipts/autofill` | 店名完全一致／候補部分一致の区別、表記ゆれ、更新UTC順、入力・権限・エラー |
| 6-A. Windows Client読取 | 一覧/詳細/候補/親情報補完のTransport・Workspace・型付きDTO | NULL/Decimal/整数/ローカル日時、検索条件とカーソル保持、認証更新/別アカウント、64KiB超の100件 |
| 6-B. WinUI一覧・キャッシュ | 記録ホームの実API一覧、複合検索、追加読込、家計簿別マスタキャッシュ | 0件/エラー/月指定全件・全期間の初回300件上限と明示続行、旧応答破棄、管理画面更新の反映 |
| 6-C. Windows Client書込 | POST/PUT/DELETE、不変要求・再送、空成功本文、型付きエラー/大きな409 | 同一要求ID/本文/版、認証更新、全階層latest、NULL/Decimal/整数、通信結果不明 |
| 6-D1. 編集状態モデル | UI非依存の親/科目/明細/人物、未反映下書き、更新/流用登録用スナップショット | ID維持/除外、未変更判定、切替3択、失敗時の入力保持 |
| 6-D2. WinUI基本入力 | 親情報4行・科目領域・詳細GET・同一Window内遷移・離脱保護 | 新規初期値/既存値保持・二重起動/旧応答拒否・一覧状態復帰・保存無効 |
| 6-D3. WinUI明細編集 | 明細フォーム/一覧、画面内CRUD・流用・上下移動、対象人物、未反映3択 | 入力保持・取消/検証失敗・連続削除防止・ID/選択維持・保存API未呼出 |
| 6-D4（D4-0・A・B・C・CLI実装済み）. 税率・正式計算接続 | 税率履歴の読取経路・既存計算の共用化・WinUI候補/参考額/合計表示 | 期間端点・重複率・非課税/課税0%・Decimal/Int32・入力値保持・API保存なし |
| 6-D5以降（分割案・未実装）. WinUI保存・候補 | 保存/競合/認証復帰、履歴候補/自動補完、実API受入 | 不変要求ID/再送、未反映下書き保護、IME・キーボード、認証/権限、実機検証 |

実装状況は[API実装台帳](specs/api/README.md)・[画面台帳](screen-inventory.md)を参照する。実装工程は検証の単位を示すもので、現行の未対応差分は実装台帳に従う。

作業をまとめて1PRにせず、**確定済みのDB初期化・認証・権限・API契約を守り、既存コードの維持を前提とせず、最もシンプルで保守しやすい構成を選ぶ。工程ごとの受入テストを通してから次へ進む**。具体的な実装ファイルやテスト実行範囲は[tests/README](../tests/README.md)を参照。CI成功と実Windows画面・実運用DBでの検証は区別する。

## レシート401認証復帰の実装境界

PR #189の遷移構造を利用し、[DEC-268・269・267](ledger-receipt-ui.md#401再認証と元の画面復元dec-268)の認証退避・同じ本人/家計簿/接続先への復帰・マスタ/税率再取得・読み取り専用/手動再試行を接続済み。PR3の入力Page化では、同じReceiptEditorPage/既存VM/実コントロールをNavigateせず保持する。通常離脱ではPageを解放し、詳細GET・自動保存・自動再送は行わない。構成は[WinUI正本](architecture-winui.md#pr3入力pageへの移管)を参照。異なる本人/接続先・終了時は破棄する。保存APIは未接続のため、**保存操作起因の401、未完了の書込要求保持、保存結果不明・409 UIは後続で検証/実装する**。通常の離脱確認と明細下書きの3択は維持する。

## 工程6-D4の実装前整理（調査済み事実と分割案）

**D4-0・D4-A・D4-CLI・D4-B・D4-Cは実装済み。** 税率履歴APIの正本は[共通税区分・税率履歴API](specs/api/features/tax-rates.md)、DBは[税率履歴DB](specs/db/features/tax-rates.md)、CLIは[全履歴同期CLI](ledger-core-schema.md#税率履歴の全履歴同期clid4-cli実装済み)、キャッシュは[Clientキャッシュ](ledger-receipt-ui.md#全家計簿共通の税率履歴キャッシュ方針確定d4-aで実装)、計算は[計算契約](12-calculation-contract.md)、画面は[レシートUI](ledger-receipt-ui.md)を参照する。登録用の全期間JSONは[`config/tax-history.json`](../config/tax-history.json)にあるが、初期DBへ自動投入しない。

### 現状確認（工程6-D4-Cまで）

- **D4-0**：課税区分の履歴`rate:null`を許可し、`Exempt`はNULL必須。期間重複禁止と最新スキーマでの新規DB初期化を維持。
- **D4-A・D4-CLI**：税率履歴の全件GET、Clientの接続先/アカウント別キャッシュ、全履歴同期CLIを実装済み。CLIはdry-run/明示apply、削除ガード、トランザクションを備える。
- **D4-B・D4-C**：API/Clientの共通`Monetail.Calculations`による正式計算と、WinUIの候補・初期選択・参考額/合計表示を実装済み。計算不能時は未計算とし、入力を変更しない。
- **未接続**：レシート全体保存と履歴候補UI。保存ボタンは接続まで無効。集計の未決定事項は[計算契約](12-calculation-contract.md#新レシートの明細別税率と計算境界)を参照。

### 推奨する小PRの境界（D4-0・D4-A・D4-CLI・D4-B・D4-C実装済み）

完了済み工程のPR分割表・計測・テスト結果はGit履歴と[テスト記録](../tests/README.md)を参照する。今後の実装では以下を回帰条件とする：履歴0件の`Exempt`初期非課税、課税履歴`rate:null`の非課税選択と履歴行欠落時の未選択の区別、課税0%との区別、境界日・期間間隙・同率異区分、保存済み税率と下書き保持、CLIのdry-run/削除ガード/同値再適用/全件ロールバック。API保存は画面接続まで実行しない。

### D4着手前の実装境界（確認済み/後続）

当初の日付指定GETと追加入力だけのCLI案は採用しない。現在は**全件GETと全履歴同期CLI**を使用し、取引日の候補解決はClientキャッシュで行う。正式計算はAPIとClientの同一実装を使用する。確定したデータ契約や制限は以下の正本へ一本化する。

### 税率履歴：全件GETと全履歴同期CLI（仕様確定）

#### 1. 全件GETの応答JSON（D4-A実装済み）

[共通税区分・税率履歴API](specs/api/features/tax-rates.md)を正本とする。履歴の例示値は運用DBへの自動投入を意味しない。

#### 2. 管理CLI：将来の改定まで扱う全履歴同期（D4-CLI実装済み）

`sync-tax-rates`は入力JSONを部分追加ではなく**全区分・全期間の希望状態**として扱う。dry-run、明示apply、削除の`--allow-delete`、同値再適用時のID/revision保持、最新DBとのトランザクション内再照合・原子的反映を含む契約は[税率履歴同期CLI](ledger-core-schema.md#税率履歴の全履歴同期clid4-cli実装済み)を正本とする。運用は[DB初期化・管理コマンド](42-api-foundation.md#db初期化登録復旧コマンド)を参照し、API停止・バックアップ後に明示実行する。

#### 3. Clientキャッシュ・受入条件（仕様確定）

キャッシュの取得・保持・破棄・再取得は[Clientキャッシュ契約](ledger-receipt-ui.md#全家計簿共通の税率履歴キャッシュ方針確定d4-aで実装)、税率候補・入力保持は[レシート画面](ledger-receipt-ui.md#税率候補正式計算の画面接続工程6-d4-c実装済み)を参照する。履歴NULLの起源は明細`taxRate:null`に保存しない。

## DB実装の判断境界

[DB4表の物理設計](specs/db/features/receipts.md)を確定仕様とし、未決定事項・実装差分は[業務DB実装台帳](specs/db/implementation/business.md#レシート)で扱う。未承認の仕様は独断で追加しない。

| 区分 | 例と対応 |
| --- | --- |
| **確定済み・必須** | 家計簿単位の複合PK/FK・家計簿間参照禁止、子ID維持、同一レシート内の同一科目1グループ、監査アカウント・マスタ参照のRESTRICT FK、レシート内部のCASCADE FK（[DB正本](specs/db/features/receipts.md#保存削除時の整合性)）、周期・金額・列挙値の検証、明細ごとの実税率、**初期DB作成は最新モデルで行いMigrationを使わない**。既存の決定と文書の要件として実装 |
| **物理設計案・承認確認** | 確定DB正本にない列・制約・業務挙動に影響する変更は独断で追加しない。必要なら実装前に採用可否を確認 |
| **性能・内部実装の選択** | キーセット一覧の`(ledger_id,transaction_at,id)`索引はDEC-231との整合を必須とする。支払方法条件に対する追加複合索引は**候補**であり、正しさの仕様とは別。実行計画・回帰テストで必要性を示し、追加する場合はPRに理由を記載。独自のユーザー向け制限やDB列は増やさない |

## PR工程別・実装前確認と受入検証

PR #135の「実装前に残る確認事項」を工程別に整理した一覧。**確定規則の正本をここへ複製するものではない**。右列の未決定・保留条件を確認済みと誤認しない。

| 元の論点 | 実装時期と必要な確認 |
| --- | --- |
| 取引日時の詳細書式 | **DB・詳細/一覧API（PR1・3・4）**：APIはDEC-253のローカル日時`yyyy-MM-ddTHH:mm:ss`、DBは[共通DB仕様](specs/db/common.md#日付時刻日時の保存)の標準マッピング。入力形式はAPIで検証し、監査日時UTCと区別する |
| 旧版`total`がNULLのデータ | **旧DB引継ぎ時**：新DBの`total_amount INTEGER NOT NULL`は確定。旧実データのNULLを**自動0変換しない**。個別対応を要する |
| 主キーとID一意性 | **DB（PR1）**：全4表が`ledger_id`を含む複合PK。レシート・グループ・明細のID単独UNIQUEは設けず、複合FKによる家計簿分離をテスト |
| 監査アカウント参照と削除 | **DB（PR1）**：作成者・更新者を認証アカウントへRESTRICT FK。将来のアカウント物理削除/退会の業務設計は対象外 |
| 複数税率グループの参考額・人物按分 | **計算（PR2）・後続集計機能**：[計算契約](12-calculation-contract.md#新レシートの明細別税率と計算境界)の集計境界・未決定事項に従う。0～3人、正負、税率混在、税込/税抜、端数方式の固定例で検証する |
| 有効期間変更後の再編集 | **保存API（PR3）**：[レシートAPI第3・6節](specs/api/features/receipts.md)と[API実装台帳](specs/api/README.md)のマスタ不整合・有効期間の契約と受入条件に従う |
| レシート一覧・詳細・保存API | **API（PR3・4）**：[レシートAPI](specs/api/features/receipts.md)と[API実装台帳](specs/api/README.md)の受入条件を使用する。未承認の追加エラーやパラメータを作らない |
| 旧Windows版データの引継ぎ | **別工程**：実データ検査まで保留。旧グループ税率・課税対象フラグを新明細の税率へ対応付け、同じ科目のグループを統合する必要がある。現行のDB初期化へ混ぜない |
| 候補`AutoSuggestBox`の矢印・Tab・Esc・Enter | **WinUI（PR6）**：プレビューと業務値確定の分離、自由入力復元、次欄移動、IME確定、二重イベントを実画面で検証。[レシート候補](ledger-receipt-suggestions.md)と[Microsoft仕様](https://learn.microsoft.com/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.controls.autosuggestbox)を参照 |
| Enterのコントロール別扱い | **WinUI（PR6）**：共通入力契約59の`ComboBox`は候補確定時に移動しないが、レシートの`AutoSuggestBox`はDEC-196で確定後次欄へ移動。コントロールを混同せず、IME確定・入力確定の順序を検証 |
| 履歴候補検索・負荷 | **候補API（PR5）**：[履歴API](specs/api/features/receipt-history.md)と[API実装台帳](specs/api/README.md)の受入条件を使用する。検索計画・索引・負荷は計測し、キャンセル・古い応答の破棄も確認する |

**今回の対象外（将来の別判断）**：必須の店舗マスタ、明細の税区分コード・別の課税対象フラグ、グループ専用表示順、明細の周期列、旧ポイント明細（`t_receipt_points`）、週/月/年から次回入力候補を計算する月末・曜日・営業日ルール。現時点では周期を保存するだけ。これらの機能を先取りしてDBに追加しない。

## 未決定・後続検証（独断で確定しない）

- 物理設計で未承認の列・制約の採用可否は、上記**DB実装の判断境界**に従う。性能索引はユーザー向け仕様と区別し、必要性を計測してPRで説明する。
- API・計算・旧データ移行に関する未決定事項は[API実装台帳](specs/api/README.md)および上記の工程別参照先に従う。画面上の標準コントロール差異やIME／フォーカスは実機で検証する。
- 旧Windows版DBの実データ移行（`total=NULL`等）。**新API DBの現行モデル初期化**と**旧Windows版からの業務データ移行**は別工程。
- Migrationの設計時実行環境の実装差分は[共通の実装台帳](specs/db/implementation/auth.md#migrationの設計時実行環境認証業務共通)を参照する。
