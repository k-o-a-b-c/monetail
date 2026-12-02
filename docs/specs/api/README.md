# API契約の機能別整理・実装台帳

**対象：サーバーAPI。** 機能別にAPI契約の参照先・文書移行状況・実装状況・確定仕様との未対応差分を管理する。

**本書はAPIの実装状況・文書移行の台帳であり、外部契約の正本ではない。** API仕様は第3節の参照先、WinUIの実装状況は[画面台帳](../../screen-inventory.md)、開発の優先順位は[ロードマップ](../../07-roadmap.md)、検証・CIは[テスト台帳](../../../tests/README.md)で管理する。

**新たに確定した応答責務の変更は未実装。** 操作者の`role`・`myPersonId`を[家計簿API](features/ledgers.md)に集約し、人物・科目・支払方法の成功応答・版競合の`latest`から`currentRole`・`myPersonId`を除く。家計簿・人物・科目・支払方法・共通税区分／税率履歴・参加者・招待／参加受諾・レシート・レシート履歴・振替・振替履歴・残高・推算残高・支払メモAPIの業務エラー本文は[Problem Details](common/errors.md#業務エラー本文)とし、操作者の`permissions`を返さない。Clientは人物・科目・支払方法・参加者・招待管理・レシート・振替・残高・支払メモ書込APIの403/404検知時に家計簿APIで状態を再取得する。共通税区分・税率履歴APIは有効な認証を要求する独立した共通マスタAPIとし、家計簿参加確認を行わない。その他のHTTP成功コード、業務制約、サーバー側の認可、再送・更新版・保存の原子性は維持する。実装とAPIテスト・Windows Clientの切替が完了するまでは、新しいJSON契約と現行実装を混同しない。

## 1. API仕様書の記載範囲

- HTTPメソッド・パス・クエリ・ヘッダー、認証と認可、リクエスト・レスポンスのJSON、ステータスコード・エラーコード。
- 入力値の制約、業務ルール、検索・並び順・計算、保存の原子性、更新版照合、再送の保証など**APIが受け付け、返し、保証する内容**。
- **機能別API正本は確定した最終契約だけを記載する。** 現行コードが未対応でも、承認済みの契約を正本とし、現行との差分・実装状況・移行手順は本台帳で管理する。提案・未決定事項は正本と分離し、承認前に契約へ混入させない。
- 旧仕様・変更理由・判断経緯・実装履歴を本文に残さない。確定した要求・応答項目を漏れなく列挙し、廃止済み項目を「含めない」と列挙し直さない。ただし不正入力の拒否、禁止操作、権限制約など、最終契約として意味のある否定条件は維持する。
- 物理DBの列・索引・トリガー・運用CLIの手順は関連する正本を参照し、API仕様へ複製しない。認証・セキュリティの共通契約も別の正本を参照する。
- 実装クラスや工程・PR履歴を契約と混同しない。APIの外部契約として観測できない内部処理手順は記載しない。
- 業務APIの検証の優先順位は[共通の検証原則](common/validation.md#共通の検証原則)を参照しつつ、第6節に操作別の具体的な検証・処理の流れを記載する。共通原則へのリンクだけで省略せず、適用する認可・型検証・再送・対象・版・業務制約・原子的な確定／応答を明示する。同一段階内の個別項目順・実装構造は規定しない。
- エンドポイント表は完全なAPIパスを記載する。JSON型の表記は「文字列」「真偽値」「UUID文字列」等に揃え、JSONキー・エラーコード・リテラル値はコード表記にする。業務APIでは検証の第1・2段階を表の前で共通原則として参照し、操作別の表にはその後の適用段階と固有条件を記載する。
- 認証・全体アカウント管理APIは、[認証共通セキュリティ](auth/security.md)と機能別の正本に従う。業務APIの7章構成・検証段階・エラー形式・再送契約は適用しない。対象・関連契約、エンドポイントと認証条件、要求・成功応答の型／必須・任意／null・省略、失敗応答、操作別の検証・確定条件を必要な範囲で明示する。WebAuthn・OAuth標準の構造は標準の参照で足り、重複定義しない。既存の外部契約のない項目を文書形式の統一だけで新設しない。
- 文書移行で業務制約、API/DB、認証・セキュリティ、データ整合性、JSONの省略/null、再送・版競合の確定済み契約を変えない。

<a id="2-新しい配置方針"></a>

## 2. 配置と共通契約

```text
docs/specs/api/
  README.md                    # この移行台帳
  common/                      # 業務API共通契約の正本
    http.md                    # HTTP境界・認可・回数制限
    validation.md              # 入出力形式・正規化・検証順序
    errors.md                  # 業務エラー応答
    pagination.md              # ページング・カーソル
    concurrency.md             # 更新版・排他・原子性
    retries.md                 # 共通再送契約
  auth/                        # 認証・全体アカウント管理APIの正本（6ファイル）
  features/
    ledgers.md                 # 家計簿API（正本）
    persons.md                 # 人物API（正本）
    categories.md             # 科目API（正本）
    payment-methods.md        # 支払方法API（正本）
    tax-rates.md               # 共通税区分・税率履歴API（正本）
    members.md                 # 参加者API（正本）
    invitations.md             # 招待・参加受諾API（正本）
    receipts.md                # レシートAPI（正本）
    receipt-history.md         # 履歴候補・基本情報自動補完API（正本）
    transfers.md               # 振替API（正本）
    transfer-history.md        # 振替履歴API（正本）
    balances.md                # 残高API（正本）
    balance-estimates.md       # 推算残高API（正本）
    payment-memos.md           # 支払メモAPI（正本）
    ...                        # 機能の移行時だけ追加
```

共通契約は[HTTP境界・認可](common/http.md)、[入力・検証](common/validation.md)、[エラー](common/errors.md)、[ページング](common/pagination.md)、[更新版・原子性](common/concurrency.md)、[再送](common/retries.md)を正本とする。物理保存は[共通再送DB](../../ledger-operation-retries.md)、認証固有契約は下記の正本に従う。旧共通API文書は案内のみを残す。存在しないファイルへのリンクは作らない。機能の契約が短ければ1ファイルとし、メソッド単位・DTO単位・実装クラス単位で機械的に分割しない。

<a id="auth-api"></a>

### 認証・全体アカウント管理API

| 正本 | 契約 |
| --- | --- |
| [セキュリティ](auth/security.md) | 認証方式、HTTP、入力、エラー、回数制限、WebAuthnチャレンジ |
| [セッション](auth/sessions.md) | ログイン、本人情報、再確認、ログアウト、期限・失効 |
| [登録](auth/registration.md) | 招待登録・自己登録 |
| [パスキー](auth/passkeys.md) | 一覧・追加・改名・削除 |
| [OAuth](auth/oauth.md) | Windows向け認可・トークン交換・失効 |
| [全体アカウント管理](auth/accounts.md) | 一覧・作成・招待再発行／取消・管理メモ |

[認証DB](../../auth-db.md)、[Windows Client](../../auth-windows-oauth.md)、[Web画面](../../ledger-onboarding.md)、[運用CLIと配備](../../42-api-foundation.md)をそれぞれ正本とする。認証は業務から独立し、[フリーテキストの正規化](common/validation.md#正規化と文字数)など参照を明示した契約だけを共用する。

## 3. 機能別の実装状況・契約参照先

**実装時の参照順**：第2節の共通・認証正本と対象機能の正本 → 第3節の該当機能の未対応差分 → 対応するDB・画面正本・テスト。DEC-438〜483の標準化に関する横断差分は本節後半の個別項目を併せて確認する。外部契約は正本、現行コードの挙動と未対応差分は本台帳、決定経緯は[決定履歴](../../13-glossary-decisions.md)を参照する。実装・検証済みとは扱わない。正式リリース前はMigrationを追加しない。

**判定基準（APIのみ）**：実装済み＝対象範囲の確定API契約に対応するコードがある。一部実装済み＝実装済みのAPIがあり、確定契約への未対応部分が残る。未実装＝対象APIがない。未決定の仕様を実装済みと数えず、文書移行・WinUI接続・運用環境での検証とは区別する。状態は現行コード・関連テストと確定契約を照合して判断する。

| API機能 | API実装状況 | 実装範囲・残る差分 | 契約の参照先 | 文書移行 |
| --- | --- | --- | --- | --- |
| 認証・セッション・パスキー・OAuth | 一部実装済み | 既存の全経路あり。認証方式、本文境界・チャレンジ、エラー区分、鍵数上限などに差分 | [認証API](#auth-api)・[未対応差分](#auth-implementation) | 移行済み |
| 全体アカウント管理 | 一部実装済み | 一覧・作成・招待再発行・取消・管理メモあり。Cookie専用化・本文境界と初回入力ハッシュによる再送照合に差分。全失効・緊急復旧はCLI | [管理API](auth/accounts.md)・[未対応差分](#auth-implementation) | 移行済み |
| 家計簿 | 一部実装済み | 作成・一覧・個別参照・指定／最後の家計簿を開く。操作者情報の集約、JSON・業務エラーの統一、アカウント別順序PUT・管理行の必要時初期化、一覧の応答変更、作成と開く処理の分離、名前変更・削除APIが未対応。詳細は下記。保存用フリーテキストの共通契約への切替も未対応（DEC-383）。 | [家計簿API](features/ledgers.md)、[共通前提](../../ledger-core-principles.md)、[DB](../../ledger-core-schema.md) | 移行済み |
| 人物 | 一部実装済み | CRUD・共通順PUT・既存レシート／振替の期間検証。操作者情報の集約（上記）、表示順上限の400応答・非負のDB制約、追加・削除時の順序版の旧値条件の廃止が未対応。残高・評価額等の期間検証は各業務API実装時。保存用フリーテキストの共通契約への切替も未対応（DEC-383）。 | [人物API](features/persons.md)、[人物の画面仕様](../../ledger-persons.md)、[DB](../../ledger-person-db.md)、[共通再送](../../ledger-operation-retries.md) | 移行済み |
| 参加者・人物対応 | 一部実装済み | 一覧・役割／人物対応の更新・除外。編集専用GET廃止、一覧／競合／業務エラー応答の統一、UUID照合、一覧順、PATCHの人物不在エラー・検証順、除外時の家計簿一覧順序版更新が未対応。詳細は下記 | [参加者API](features/members.md)、[参加者管理](../../ledger-participants.md) | 移行済み |
| 招待・参加受諾 | 一部実装済み | 5操作を実装済み。成功・エラー応答の統一、再送期限判定、参加時の家計簿一覧・最終選択、受領画面の結果不明時のトークン削除・確認終了が未対応。詳細は下記 | [招待API](features/invitations.md)、[招待画面](../../ledger-invitations.md)、[DB](../../ledger-core-schema.md#ledger-invitations-storage) | 移行済み |
| 科目 | 一部実装済み | CRUD・順序PUT（同順は表示順値・順序版・行版を維持）。操作者情報の集約（上記）、POST成功応答の統一、revisionのみのPATCHの無変更成功、既存レシートを期間外にする科目期間変更の拒否、使用済み科目の収支変更拒否のHTTP 409（現行400）、追加・削除時の順序版の旧値条件の廃止が未対応。詳細は下記。保存用フリーテキストの共通契約への切替も未対応（DEC-383）。 | [科目API](features/categories.md)、[DB・管理画面](../../ledger-core-schema.md#category-master) | 移行済み |
| 支払方法 | 一部実装済み | CRUD・所有者別順序PUT・既存レシート／振替の期間検証。操作者情報の集約（上記）、POST成功応答の統一、revisionのみのPATCH・同順PUTの無変更成功、追加・削除時の順序版の旧値条件の廃止、期間競合の409応答、PATCH検証順の統一、順序版競合応答のID配列廃止、所有者別順序版のID項目名・配列順の統一、競合応答の所有者権限の保証、評価額属性が未対応。残高等の期間検証は各業務API実装時。詳細は下記。保存用フリーテキストの共通契約への切替も未対応（DEC-383）。 | [支払方法API](features/payment-methods.md)、[DB・管理画面](../../ledger-core-schema.md)、[共通再送](../../ledger-operation-retries.md) | 移行済み |
| 共通税区分・税率履歴 | 一部実装済み | 全履歴GETは実装済み。家計簿に依存しない`GET /tax-rates`への切替、参加確認の廃止、業務エラー本文の操作者情報の廃止が未対応。履歴管理は同期CLIを使用し、HTTP書込APIは対象外。詳細は下記 | [共通税区分・税率履歴API](features/tax-rates.md)、[DB・同期CLI](../../ledger-core-schema.md#shared-tax-history) | 移行済み |
| レシート | 一部実装済み | 一覧・詳細・書込・保存行focus、計算／検証・メモ正規化は実装済み。UUID・業務エラー・存在しないマスタID・未知／重複JSONキーの応答、所在地のNULL正規化・品名の空文字拒否・全階層のメモの100 UTF-16コード単位制限・税設定の文字列列挙値への統一・月指定全件取得とfocus廃止、仮登録フラグ、Clientの権限再取得は未対応。詳細は下記。保存用フリーテキストの共通契約への切替も未対応（DEC-383）。 | [レシートAPI](features/receipts.md)、[DB](../../ledger-receipt-schema.md)、[画面](../../ledger-receipt-ui.md) | 移行済み |
| レシート履歴候補・自動補完 | 一部実装済み | 2 GETの処理は実装済み。URLのreceipts配下への変更、UUID・エラー形式・補完の空店名拒否・検索文字数制限の廃止・空候補除外・所在地追加・補完履歴の選定変更・補完の取引日クエリ廃止とClient整合が未対応 | [履歴API](features/receipt-history.md)、[候補画面](../../ledger-receipt-suggestions.md) | 移行済み |
| 振替 | 一部実装済み | 5操作を実装済み。UUID・業務エラー・再送・検証順・月全件取得・保存行復帰・マスタ不整合・検索用正規化の確定契約への切替が未対応。詳細は下記。保存用フリーテキストの共通契約への切替も未対応（DEC-383）。 | [振替API](features/transfers.md)、[DB](../../ledger-transfer-db.md) | 移行済み |
| 振替履歴 | 一部実装済み | 名称候補・自動補完GETを実装済み。URL・検索語制限・検索用正規化・UUID・業務エラー・本人所有最新履歴の取得・Client期間判定への切替が未対応。詳細は下記 | [振替履歴API](features/transfer-history.md) | 移行済み |
| 残高 | 未実装 | 12列の個別レコードDB、一覧・日付指定GET・一括PATCH、行版・監査・再送・共通フリーテキスト・人物／支払方法／評価額属性の相互整合性が未対応 | [残高API](features/balances.md)、[残高DB](../../ledger-balance-db.md)、[残高画面](../../ledger-balance-ui.md) | 移行済み |
| 推算残高 | 未実装 | 一括GET・非NULL基準選択・時系列Int64加減算・同一読取スナップショット・共通エラー・Client/WinUI接続が未対応 | [推算残高API](features/balance-estimates.md)、[残高DB](../../ledger-balance-db.md)、[残高画面](../../ledger-balance-ui.md) | 移行済み |
| 支払メモ | 未実装 | GET全件・変更分一括PATCH・200最新一覧・行版・再送・権限・共通入力・DB参照保護・Client/WinUI接続が未対応 | [支払メモAPI](features/payment-memos.md)、[支払メモDB](../../ledger-payment-memo-db.md)、[支払メモ画面](../../ledger-payment-memo-ui.md) | 移行済み |
| 集計・分析 | 未実装 | 科目別・収支・残高の集計と内訳。API詳細は後続設計 | [共通UI](../../../UI_DESIGN.md)、[新旧比較台帳](../../legacy-new-final-parity-matrix.md) | 契約未整理 |
| ポイント | 未実装 | ポイント設定・取引。採用範囲・API詳細は後続設計 | [家計簿DB・モデル](../../ledger-core-schema.md) | 契約未整理 |

**更新ルール**：API契約の確定・変更、またはAPI実装の追加・完了に伴って状態／未対応差分が変わるとき、同じPRで本表の該当行だけ更新する。実装変更がなく文書だけ移行した場合は文書移行列だけを更新する。実装済みの判定はコードと必要なテストを確認し、未確認事項を完了扱いしない。文書移行やPRの進捗、テスト件数、実行ログを実装状況として転記しない。

**共通税区分・税率履歴の確定契約と現行との差分**：`GET /tax-rates`を有効な認証アカウント向けの共通マスタAPIとし、家計簿の指定・参加確認を不要とすることを利用者確認済み（2026-11-25）。現行の`GET /ledgers/{ledgerId}/tax-rates`を置き換え、旧ルートは残さない。`LedgerManagementEndpoints.cs`・`TaxRateManagement.cs`の家計簿依存を解消し、`Program.cs`の`MapPasskeyWeb`の保護対象に新ルートを追加し、既存の共通HTTP境界（固定HTTPS・ホスト検証・no-store・認証・障害応答）とアカウント単位の共有参照枠を適用する。業務エラー本文はProblem Detailsとし、現行`LedgerApiSupport.cs`の5項目形式に含まれる`permissions`を廃止する。家計簿不在・未参加を理由とする404は対象外とする。`TaxRateTransport.cs`の`ListTaxRatesAsync`・`TaxRateRequestException`と`TaxRateHistoryCache.cs`の`TaxRatesWorkspace`から不要な家計簿ID・権限情報依存を除き、呼出元とテストも整合させる。税率取得失敗を家計簿参加喪失として扱わない。Decimal文字列は同値表記を許容し、`null`と課税0%を区別する（利用者確認済み）。Decimal文字列の応答は[共通の数値形式](common/validation.md#数値)に従う。現行のInvariantCulture出力とClientの同値表記の受理を照合・検証する。401の既存認証復帰、受付時の認証、503のProblem Details、失敗時の履歴非公開・非キャッシュ、読取非変更、[Clientキャッシュ契約](../../ledger-core-schema.md#共通税率履歴の全件getメモリキャッシュ)を維持する。API・Clientのテストで、家計簿未参加・未作成でも有効な認証で取得可能、役割によらず同一全履歴、旧ルートのルーティング404、未認証・認証失効・停止の拒否、共通HTTP境界（HTTPS・ホスト・no-store）、回数制限、JSONの必須キー・型・NULL許容、Decimal同値・精度・`null`、失敗時の取得結果非キャッシュを確認する。他機能の認可・契約、DB・CLI・保存時の税率検証は変更しない。

**人物の表示順契約と現行との差分**：科目と同じ非負のInt32表示順・上限時の400 `invalid_input`（項目特定なし）を利用者確認済み（2026-11-24）。現行`PeopleManagement.cs`は`checked`による加算で上限を超えると例外となり、明示的な400拒否は未実装。`LedgerModel.cs`の人物表には表示順の非負CHECKがない。実装時は科目と同様の非負CHECKを初期DB定義に追加し、上限直前の成功・上限時の新規作成拒否・既存成功要求の再送・拒否時の行／順序版／再送記録の保持を検証する。Migrationは追加しない。

**人物・科目の順序版の責務**：順序版を照合するのは共通順PUTのみとする（利用者確認済み）。追加・削除では最新の構成に対し書込トランザクション内で末尾への追加・対象行の削除と順序版の更新を原子的に行い、旧順序版を更新条件にしない。現行`CategoryManagement.cs`の`AdvanceCategoryOrderAsync`には旧順序版条件付きUPDATEがあり、`PeopleManagement.cs`は追跡中の家計簿を更新するため`LedgerModel.cs`の順序版・家計簿行版の同時実行トークンが更新条件に影響する。対象列だけの更新等、既存のSQLite書込トランザクションによる直列化を維持して不要な条件を除く。共通順PUTの原子的な版照合、DELETEの行版照合、再送・業務制約・認可・ロールバックは維持する。`CategoryApiTests.cs`の内部順序版CAS失敗を409とする期待値は見直し、順序版更新自体の保存失敗は503で全変更を戻すことを検証する。Clientは追加・削除用の順序版競合分岐を設けない。実際の並び替え・追加・削除の同時操作、末尾追加、欠番保持、古い順序版のPUT拒否、古い行版のDELETE拒否、無関係な版の保持と全変更の原子性を検証する。支払方法の所有者別順序版についても同じ責務とする（下記）。

**人物・科目の削除可否・対象不在時の画面処理**：参照による削除可否の事前判定・表示は行わず、削除時にAPIで検証する。PATCH・DELETEの404では家計簿APIで現在の参加・権限を再確認し、必要な権限がある場合は該当マスタの一覧を再取得する（利用者確認済み）。APIの404・409契約は変更しない。[共通画面処理](../../ledger-person-conflicts.md#編集削除対象不在時の処理)に従ってClient・WinUIを整合させ、参照による拒否、対象不在、権限喪失、取得失敗、入力保持、選択解除、自動保存なしを検証する。事前照会API・応答項目・DBフラグは追加しない。

**科目の確定契約と現行との差分・確認事項**：旧科目CRUD契約では使用済み科目の収支区分変更は409で拒否すると明記されていたが、`CategoryManagement.cs`は400 `invalid_input`（`field=incomeExpense`）、`ReceiptApiSafetyTests.cs`も400を期待する。業務上の変更禁止はDEC-147で確定している。409 `category_income_expense_conflict`（`field=incomeExpense`、`latest` 省略）を利用者確認済み（2026-11-24）。API・テスト・Clientを確定契約に整合させる。実レシート参照がある科目の収支変更拒否、同値指定・未使用科目の変更許可、拒否時のデータと版の維持を検証する。画面は事前の使用済み判定・入力無効化を行わず保存時のAPI拒否を用いる（利用者確認済み）。収支区分のエラー表示・入力保持を検証し、使用済み照会API・一覧項目・DBフラグは追加しない。`CategoryPeriodApiTests.cs`の参照プローブは実レシートグループではなく、実際の使用済み判定を覆す根拠ではない。操作者情報の集約に伴う成功応答・エラー本文の切替も未対応。POSTの初回成功・再送成功は他の4操作と同じ一覧応答に統一することを利用者確認済み（2026-11-24）。現行APIのトップレベル`categoryId`とClientの`CategoryCreationInfo`は切替対象。科目一覧内のIDと再送記録の`result_id`は維持し、API・Client・関連テストを整合させる。既存取引を期間外にする科目の期間変更を拒否することも利用者確認済み（2026-11-24）。現行`CategoryManagement.cs`は期間の前後関係のみを検証し、既存レシートの取引日との照合は未実装。エラー形式も利用者確認済み（2026-11-24）。確定契約は[科目API第6節](features/categories.md#6-競合失敗応答)を参照。実レシート参照、両端日、null、片側変更、同時保存、拒否時のデータ・版保持を実装時に検証する。共通順PUTは人物APIと同様に、ID順が変わらない場合は表示順値と順序版を維持することを利用者確認済み（2026-11-24）。`CategoryOrderManagement.cs`で対応済み。同順（欠番・同順位を含む）・0件・1件では表示順値・順序版・行版を維持する。無変更でも古い版・不正な全ID集合を拒否し、確定前の認証・権限を再検証する。実際の順変更では連番・新順序版となり行版を維持する。`revision`のみのPATCHも人物APIと同じ無変更成功に統一することを利用者確認済み（2026-11-24）。現行`CategoryManagement.cs`とClientの`CategoryChanges`は変更項目なしを拒否する。API・Client・関連テストを整合させ、正しい版で200・行版と順序版の維持、古い版で409、権限・存在・業務制約の検証維持を確認する。PATCHの検証優先順位は共通検証原則に従う。科目固有の収支変更制限は期間競合の前に判定する。POST・PATCHの各属性の入力制約は維持する。同一段階内の個別項目順は規定しない。現行`CategoryManagement.cs`の検証順を変更し、複数不備が同時にある場合のエラー優先順位をテストする。人物・科目のPATCHは日付項目の省略・実値変更の有無にかかわらず変更後の期間全体と既存参照を照合する。科目の画面エラー処理はHTTP状態だけでなくtype・latestの形式で区別し、人物と同様に業務エラーでは入力を保持する。API・Client・WinUIの関連テストで確認する。実装・テストの変更は文書移行の対象外。

**支払方法の確定契約と現行との差分・確認事項**：人物・科目との6項目の統一を利用者確認済み（2026-11-24）。確定契約は[支払方法API](features/payment-methods.md)を参照。

- 操作者情報の集約は上記の確定方針に従う。POST初回・再送の成功応答も他の4操作と同じ一覧応答に統一する。現行`PaymentMethodManagement.cs`のトップレベル作成IDとClientの作成応答DTO・参照箇所を切り替える。行ID・共通再送記録の`result_id`は維持し、再送時の重複作成防止・削除後再送・権限検証を維持する。
- 現行`PaymentMethodManagement.cs`は変更項目なしのPATCHを400で拒否する。正しい版でのrevisionのみのPATCHは無変更成功（200）とし、行版・順序版を維持する。古い版・権限不足・対象不在・既存参照の期間検証は維持する。PATCHの検証順は共通検証原則と支払方法APIの固有条件に従う。現行は期間競合を評価額属性の変更制限より先に判定するため、両方が成立するときの評価額競合優先を整合させる。同一段階内の個別属性順は規定しない。複数不備が重なる場合の優先順位と、日付項目の省略・実値変更の有無にかかわらず変更後の期間全体を検証することを確認する。
- 現行`PaymentMethodOrderManagement.cs`は同順・0件・1件でも順序版更新と連番設定を行う。同順では欠番・同順位も含め版と表示順値を維持し、古い版・不正な全ID集合は拒否する。実際の順変更では連番・新順序版となり、行版・人物版・他所有者の版を維持する。`PaymentMethodOrderApiTests.cs`の同順成功期待値を更新する。
- 現行`AdvancePaymentOrderAsync`の追加・削除時の旧順序版条件を廃止する。対象所有者の最新構成に対する末尾追加・削除と新版設定を同一トランザクションで確定する。PUTの版照合とDELETEの行版照合は維持する。`PaymentMethodApiTests.cs`の内部順序版CAS失敗を409とする期待値を見直し、順序版更新の保存失敗は503で全変更を戻すことを検証する。Clientは追加・削除専用の順序版競合分岐を設けない。同時操作、独立した所有者の版、欠番、再送記録の原子性を確認する。
- 既存参照との期間競合は409 `period_conflict`（`field` は `validFrom` または `validTo`、`latest` 省略）に統一する。現行`PaymentMethodManagement.cs`・`PaymentMethodPeriodTests.cs`・`ReceiptApiSafetyTests.cs`は400を使用する。日付の形式・前後関係の不備は400のまま。実レシート・振替両側、両端日・null・片側変更・同時保存、拒否時の行と版の保持を検証する。Client・画面は[業務エラー契約](common/errors.md#業務エラー本文)の `type` と `latest` の形式で業務エラーを区別する。
- 所有者別順PUTの版競合の`latest`は`ownerPersonId`・`orderRevision`・`paymentMethods`の3項目とする（利用者確認済み）。現行の重複する`paymentMethodIds`を応答から除き、Clientは最新一覧の配列順と各行IDを用いる。要求側の`paymentMethodIds`は維持する。成功応答の`ownerOrderRevisions[]`の所有者ID項目名も`personId`から`ownerPersonId`に統一する（利用者確認済み）。人物APIの`personId`は変更しない。`ownerOrderRevisions`の配列順も`paymentMethods`の所有者順と同じ`ownerPersonId`の文字列昇順に統一する（利用者確認済み）。API・Client・関連テストで0件、欠番・同順位、他所有者情報の除外、最新順への切替、応答キーの一致、人物の設定順変更が支払方法APIの配列順・順序版に影響しないことを検証する。
- 行版・所有者別順序版の競合は、書込トランザクション内で対象所有者に対する操作権限を確認済みの場合だけ `latest` を返す。現行 `LedgerApiSupport.cs` の競合時の認可再確認を含む重複照会は共通方針に従って廃止し、所有者権限を満たさない要求は403等で拒否して情報を返さないことを検証する。
- 評価額属性のHTTP・DB契約は利用者確認済み。DEC-305〜311と[支払方法API](features/payment-methods.md)に従い、初期DBスキーマの`has_valuation`、API・Clientの`hasValuation`、書込検証・一覧と競合応答・再送同一性・行版を実装する。WinUIの評価額属性対応も後続。評価額履歴による事前照会・切替操作の無効化は行わず、保存時のAPI拒否に統一する（利用者確認済み、2026-11-24）。`payment_method_valuation_conflict` の理由表示、編集画面・入力保持を検証する。専用の事前照会API・一覧属性・DBフラグは追加しない。Migration・Snapshot・バックフィルは作成しない。省略/falseの同一性、trueとの不一致、null/文字列/数値拒否、属性変更時の行版更新・同値維持・順序版保持、既存の所有者権限を検証する。
- 残高API実装時に、評価額のみ・残高のみ・両方（0円を含む）の記録について人物（支払方法の所有者）・支払方法双方の有効期間と削除制約を適用し、人物APIの期間変更で対象記録が期間外になる場合は409 `period_conflict` とする。人物側も残高保存との同時操作・両端日・null・拒否時の版保持を検証する。支払方法側はtrue→falseの非NULL評価額記録による拒否（409 `payment_method_valuation_conflict`）を実装する。残高のみならオフへの変更可。評価額履歴のない状態でオフへの変更、評価額記録削除後の変更、オフ→オン、期間競合と評価額競合が同時にある場合の評価額競合優先、評価額保存とオフ変更・期間変更の同時操作での整合性・ロールバックを検証する。残高側のHTTPは[残高API](features/balances.md)に従う。支払メモは人物・支払方法の期間検証の対象外とする（利用者確認済み）。当該API実装時に、確認日が期間外でもメモの保存・マスタの期間変更を拒否せず、メモを自動削除しないこと、支払方法への参照による削除制限を維持することを検証する。実装・テストの変更は文書移行の対象外。

物理DBの正本は、[共通DB](../../ledger-core-schema.md)、[人物DB](../../ledger-person-db.md)、[レシートDB](../../ledger-receipt-schema.md)、[振替DB](../../ledger-transfer-db.md)、[残高DB](../../ledger-balance-db.md)を参照する。

<a id="auth-implementation"></a>

### 認証・全体アカウント管理の実装台帳

以下は確定契約と現行コード・既存テストの照合。状態はサーバーAPIの実装に対するものとし、Client・Webの差分は別記する。

| 契約 | 現行と未対応差分 | 後続の検証 |
| --- | --- | --- |
| [認証方式とHTTP境界](auth/security.md) | 固定HTTPS・Host、信頼プロキシ、Cookie属性、CSRFトークン検証、旧HTTP Origin完全一致判定、IP枠、圧縮要求415と応答圧縮／406の除外は実装済み。Cookie専用ポリシーと匿名ブラウザー専用APIのAuthorizationヘッダー拒否は未対応。既定ポリシーが有効Bearerも扱い、Cookie未認証で401を返す。自己登録・招待登録の現行Bearer経路はOrigin・CSRFを要求するがヘッダーを一律403にしない。両対応の `WWW-Authenticate` は現行のCookieチャレンジにはなく、Bearer側も汎用の `Bearer` を返す | 未認証・失効・権限不足・DB障害、Bearer＋Cookie併送、空・不正なAuthorization、401の2種類のヘッダー。根拠は `PasskeyWeb`・`AuthRequestFilter`・`SessionCookieEvents`・`DesktopTokenHandler`、`DesktopOAuthTests`・`SelfRegistrationTests`。DEC-463：`PasskeyWeb` の前後2箇所と `SelfRegistrationEndpoints.Boundary` 等の独自HTTP Origin判定を標準 `ICsrfProtection.ValidateAsync` に置換する。既存の適用条件・認証方式判別・HTTP状態・事前拒否と回数計数の順序を維持し、判定の重複を整理する。標準の自動ミドルウェアはメタデータ付き経路で検証結果を記録するだけで、後続のトークン検証によって上書きされ得るため、JSON APIで不許可を明示的に403として処理し、`IAntiforgery` の検証も必須とする。固定HTTPS・Host・信頼プロキシ、CORS非拡張、WebAuthn固有のOrigin／RP ID検証は変更しない。標準の [検証処理](https://github.com/dotnet/aspnetcore/blob/v11.0.0/src/DefaultBuilder/src/Internal/DefaultCsrfProtection.cs) と [ミドルウェア](https://github.com/dotnet/aspnetcore/blob/v11.0.0/src/DefaultBuilder/src/Internal/CsrfProtectionMiddleware.cs) を参照。`Sec-Fetch-Site` の各値、Originのみの一致／不一致、両ヘッダーなし、ヘッダー間の矛盾、CSRFトークンの欠落・不正、Cookie/Bearer/匿名、全書込メソッド、OAuth除外、プロキシ・固定Host、チャレンジ非消費、保存なし・回数枠の回帰を検証する。両ヘッダーなしの許可等は標準仕様への意図的変更として既存テスト期待値を整合させる。コード変更・実行検証未実施 |
| [独自JSON・本文](auth/security.md#本文と入力) | バインディングや個別のJSON検証は実装済み。全経路での大小文字、未知・重複キー、欠落・型、厳密なUTF-8／Unicodeの統一は未対応。改名は単一の `name` を個別に検査。自己登録verifyの未対応メディア型は現行400。JSON本文必須操作のContent-Type欠落・未対応とも415は全経路で統一する必要がある。本文不要の操作は非空本文の有無だけで拒否せず、本文を使用しない契約に揃える（DEC-442）。3項目のDEC-383は現行のTrim等から、改行除去→Trim→長さ検証への変更が必要 | 3項目の改行・Unicode・同名・境界、回復時の保存済み表示名保持、DEC-473：Content-Type欠落・未対応メディアタイプの415でチャレンジを消費せず、事前条件を満たしたverifyの非UTF-8 charset・BOM・不正UTF-8・JSON構文不正による400では単回消費すること（全5用途、正常な同じチャレンジでの再試行・再利用拒否、DB非変更）。本文不要の全経路で本文が操作・認可に影響しないこと、HTTP境界・405の `Allow`。根拠は各 `*Endpoints`、`PasskeyRenameTests`・`PasskeyEnrollmentTests`・`WebAdminAccountTests` |
| [Webセキュリティヘッダー](auth/security.md#webセキュリティヘッダー) | `PasskeyWeb.cs` の保護経路にno-store・Referrer-Policy・nosniff・CSP・Permissions-Policyを設定済み。`Program.cs` の追加保護経路に `/tax-rates` が含まれておらず、全業務APIに適用する必要がある（DEC-483）。APIのHSTSは未実装（DEC-476・477）。実配備先のヘッダーは未確認 | ASP.NET Core標準 `UseHsts()` を信頼済み転送ヘッダーの処理後に適用し、`AddHsts` の標準設定で `MaxAge = TimeSpan.FromDays(365)` とし、サブドメイン／Preloadなしとする。固定HTTPS・Host検証を維持する。直接HTTPSと信頼プロキシ経由のHTTPS、HTTPでのHSTS非付与、全業務API（`/tax-rates` を含む）・認証／管理API・Web画面・OAuth／Discoveryの成功・失敗応答の5ヘッダー、`/health` のHTTP利用維持とHTTPSのHSTS、OAuthループバック復帰と既存Web画面の動作を検証する。コード変更・実行検証未実施 |
| [ログイン・本人再確認・チャレンジ](auth/sessions.md) | 固定期限・地域補完と夏時間、本人確認5分未満、現セッションのログアウト、全用途の5分期限・用途別容量は実装済み。自己登録の現行128件をDEC-458の1,024件へ変更する必要がある。ログインの現行401、本人再確認・追加の現行403を、検証失敗の400と途中条件喪失の403に区別する必要がある。自己登録の容量超過429は実装済み。他用途では拒否が400／401／403に畳み込まれる。自己登録verifyは消費後にJSON解析する。他のverifyは外側JSONのバインディングや `credential` 型の拒否が消費より前。有効なブラウザーセッションでのログイン・招待登録・自己登録の開始／完了409の共通制御は未対応 | 期限・容量・競合とDB障害、形式不正での消費と、認証・認可／Origin／CSRF／429の事前拒否、ログイン済み状態・登録モードによる事前拒否での不消費、検証開始後のDB障害での消費、既存セッション維持。根拠は `*Challenges`、`PasskeyLoginTests`・`PasskeyReauthenticationTests`・`PasskeyEnrollmentTests`・`SelfRegistrationTests`・`SessionLifetimeTests`。DEC-457：現行5用途の `Add`／`Take`・期限切れ掃除・容量判定・識別子生成を型安全な共通のサーバーメモリ管理処理へ集約する。用途ごとに状態・容量・Cookie・開始時の紐付けを分離し、用途間の共有枠は作らない。WebAuthnオプション生成と資格情報検証は標準 `IPasskeyHandler<AuthUser>` を継続利用する。Identity 11.0.0の [`SignInManager` の状態保存・取得](https://github.com/dotnet/aspnetcore/blob/v11.0.0/src/Identity/Core/src/SignInManager.cs) はCookieのサインアウトのみでは同時再送の原子的単回消費を保証しないため、Cookieのみの方式に置換しない。既存の5分・再開始・再起動・用途／ブラウザー／アカウント／セッション／招待等の結合・事前拒否時の非消費・検証開始後の単回消費を維持し、全用途の同時取得・旧Cookie再送・容量分離・期限境界を検証する。DEC-458：全5用途それぞれ1,024件の共通上限値を使用し、保持状態は分離する。`SelfRegistrationChallenges` の128件の特例を除去し、`SelfRegistrationTests.CapacityIs429AndDoesNotAffectInvitationChallengeCapacity` の上限を整合させる。全用途の1,024件までの保持、次の開始の429、期限切れ・単回消費・再開始による枠の回復、他用途への非影響を検証する。新規DB・外部依存・分散キャッシュは不要。具体的な共通型の構成は実装時に最小限に設計する。コード変更・実行検証未実施 |
| [招待・自己登録](auth/registration.md) | 2モード、招待の用途・期限・成功時の消費、復旧時の認証ID／表示名／ロール保持、登録成功後の明示ログイン、自己登録の原子的な保存は実装済み。DEC-456により現行の永続24時間成功枠と専用DB表を廃止する必要がある。自己登録開始IP枠は現行の直近10分5回・4,096キーの独自管理から、DEC-455の固定10分5回・標準のIP別状態管理へ置き換える必要がある。処理中のセッション・認可条件喪失と無効な開始入力の新しい応答区分は全経路で未統一。表示名未設定の登録済みアカウント向け復旧分岐を除去する | 既存の `SelfRegistrationStorageTests`・`PasskeyEnrollmentTests`・`AuthenticationRevocationTests` の隔離DB・ロールバック検証を利用し、本文の厳密化と新エラー区分を追加。自己登録の開始・完了ともに招待制かつログイン済みでは403、公開制かつログイン済みでは409となり、現在のセッションとDBを変更しないことを検証する。`SelfRegistrationAttemptLimiter` を .NET 標準の `PartitionedRateLimiter`／`FixedWindowRateLimiter`（[Microsoft ASP.NET Core 11：固定窓・パーティション](https://learn.microsoft.com/aspnet/core/performance/rate-limit?view=aspnetcore-11.0)）に置き換え、`SelfRegistrationEndpoints.Boundary` 等での既存の事前判定・モデル結合前の計数を維持する。独自のIP保持上限・掃除処理は除去し、状態管理を標準機能に委ねる。`SelfRegistrationTests` 等で5回許可・6回目429・窓更新・IP分離・入力不正の計数・完了の非計数・既存の認証共通20回枠との独立・登録モードとOriginの拒否・再起動・チャレンジ契約の非変更を検証する。DEC-456では `SelfRegistrationService` の24時間件数判定・48時間経過行削除・成功記録追加と `SelfRegistrationCompletion`・`ApiDbContext` の専用表／DbSet／索引を除去する。新規DBに専用表がないこと、他のアカウント作成・業務再送記録が維持されること、旧全体件数枠で拒否されないことを確認し、アカウント・パスキー・有効化の原子性、単回チャレンジ、並行登録・重複鍵の拒否、認可・既存IP枠・保存障害時503の回帰検証を維持する。`SelfRegistrationStorageTests`・`SelfRegistrationTests`・`SelfRegistrationTestApp` と、`DesktopOAuthTests`・`PasskeyEnrollmentTests` の専用表依存を整理し、廃止契約のテストのみ除去または置換する。標準の時間管理に合わせて既存テストを整合させる。Migrationは追加しない。実行検証未実施 |
| [パスキー管理](auth/passkeys.md) | 一覧、追加・改名・削除、最後の鍵の削除拒否、削除時の全セッション失効、AAGUIDによる初期名は実装済み。一覧の同一登録日時での資格情報IDによる第2ソートキー、20個の上限、開始・確定時の上限検証、上限超過の409は未対応。名前のない既存パスキーの読取時補完や表示名未設定の登録済みアカウント向けの追加拒否分岐は現行契約の正常データに不要。現在名と同一の改名はDB非変更を既存テストで確認。資格情報IDの重複拒否・確定時の一意性は全登録経路での適合を要確認 | 登録日時が同じ鍵の安定したID順、19→20、20での追加拒否、並行追加、上限での改名・削除、同一名改名のDB非変更、全登録経路での同一・別アカウントの資格情報ID重複と並行登録の拒否。既存根拠は `PasskeyManagementTests`・`PasskeyRenameTests`・`PasskeyNamingFlowTests` |
| [全体アカウント管理](auth/accounts.md) | 一覧・登録状態4種類、招待の再発行・取消、メモ、作成での二重保存防止と初回だけのURL公開は実装済み。同一管理者の異なるメモでも現行200を返す。認証用成功記録に初回入力ハッシュがなく、同一管理者・同一入力のみ200とする照合および不一致再使用の422（DEC-445）は未対応。別管理者の不一致再使用は現行409であり、422へ変更する必要がある。管理APIの対象認証IDは現行の文字列パスから標準UUIDルート制約とUUID値照合に変更する（DEC-480）。招待取消は対象アカウントの存在確認を行わず該当する招待だけを失効する現行処理を維持（DEC-481） | UUIDの受理形式・表記差・形式不正パス404・全桁ゼロの通常処理、既存の認証・認可・各操作の存在確認とDB非変更、招待取消の有効招待あり／なし・アカウント不存在・形式不正パス・全桁ゼロ・再取消、CLI緊急復旧リンクの維持、正規化等価、異内容・別管理者の422、メモ編集後の元の入力による再送、権限の喪失、同時実行とDB非変更。根拠は `AccountCreationRequest`・`AdminAccountProvisioningService`、`AdminAccountCreationTests` と `WebAdminAccountTests.CreationReplayDoesNotOverwriteNoteOrRedisplayUrlAndRejectsOversizedNote` |
| [OAuth](auth/oauth.md) | 公開クライアント、S256、ループバック、独立セッション、固定期限、認可コードと更新トークンのローテーションは実装済み。OpenIddict 7.10.0は使用済み更新トークンに既定30秒の猶予を持つ。Monetailは既定値を上書きしていない。隔離HTTP確認でも更新直後の旧トークンが200になったため、DEC-475の猶予なし契約への変更が必要。認可コードの再利用および更新トークンの現行猶予外再利用では標準処理が認可と関連トークンを失効させる。認可・トークンのDB照合は有効化済み。出典は [7.10.0の設定](https://github.com/openiddict/openiddict-core/blob/7.10.0/src/OpenIddict.Server/OpenIddictServerOptions.cs#L298-L302)・[標準検証ハンドラー](https://github.com/openiddict/openiddict-core/blob/7.10.0/src/OpenIddict.Server/OpenIddictServerHandlers.Protection.cs#L1249-L1295)・`DesktopOAuth.cs` | `DesktopOAuthTests.RefreshTokenReuseRevokesTheAuthorizationWithoutSigningOutTheBrowser` は1分経過後の拒否・同じ認可の失効と元ブラウザー維持を確認。`DesktopOAuthTests.WrongVerifierAndCodeReplayAreRejectedByStandardOAuthValidation` はコードの再利用拒否までを確認。コード再利用時の400 `invalid_grant`、発行済みアクセス・更新トークンの拒否、元ブラウザー・別Windowsセッションの保持を追加検証する（DEC-474）。`DesktopOAuth.cs` のOpenIddict標準設定 `SetRefreshTokenReuseLeeway(null)` で猶予を無効化する（DEC-475）。正常な更新と新トークン発行、使用直後を含む再利用拒否と関連認可・トークン失効、同時要求、別Windowsセッションの保持、固定期限の維持、更新応答喪失からの再認可を追加検証する。独自のトークン管理やClientの自動再送は追加しない。コード変更・追加実行検証は未実施 |

**開発期間中の認証互換処理（DEC-435）**。登録済みアカウントの表示名は必須、未登録アカウントだけnullとする。`SessionValidator`、`/auth/me` のDTO、`AdminProvisioningService.RegisteredAccounts` の履歴依存判定、復旧時の表示名null分岐、パスキー名の読取補完、Client・Webの旧認証データ向け表示・受信処理と関連テストを最終契約に整合させる。初回登録、停止、復旧、管理一覧、本人情報、家計簿参加で正常な状態を検証する。現行コードは未変更。旧Windows版の業務データ引継ぎ、既存ファイルの安全な拒否、運用中の停止・復旧は別契約として維持する。

**Windows Clientの別差分**。[Clientの正本](../../auth-windows-oauth.md)に対し、`ClientSession` にインスタンス内の排他、保存値の照合、DPAPIファイルの原子的置換がある。プロセス間を含めた同一認証情報の排他は未対応。現行の更新処理は新しい更新トークンの欠落時に旧トークンを引き継ぎ、使用済みと同一の値を拒否しない。プロセス間の競合、置換・失効時の再照合、欠落・同一値の拒否を後続のClient検証とする。

**Web画面の別差分**。画面の入出力と表示は[登録・管理画面の正本](../../ledger-onboarding.md)を参照。現行の `Login.js`・`AdminAccounts.js` は401で失効を案内し、管理画面は入力ダイアログの要求IDを保持する。管理HTML・JSの現行認可は既定のCookie・Bearer対応で、未認証401（`WebAdminAccountTests.HtmlScriptAndListRequireCurrentGlobalAdminWithoutRecentVerification`）。確定契約のCookie専用・未認証403、Authorizationヘッダー拒否への切替は未対応。招待制の自己登録画面への直接アクセス拒否も回帰検証する。400／403／409／422と本文不要操作への接続、入力修正と再送時のIDの使い分けを後続で確認する。[Cookie専用APIの403からの復帰](../../ledger-onboarding.md#cookie専用apiの403からの復帰)に従い、本人情報の401、200での本人変更・権限不足・本人確認期限切れ・その他の拒否、503／通信障害を区別し、書込を自動再送しないことを検証する。実ブラウザー／実パスキーデバイスは本文書整理で再検証していない。

**未決定事項**。利用者自身の全鍵紛失からの復旧、退会と共有家計簿の管理者・履歴、全体のロール変更や停止・削除のHTTP経路、一般公開時の追加濫用対策と複数プロセスでのチャレンジ／IP枠は別設計。運営者のCLI復旧と区別する。

### 認証仕様の外部標準との照合

- **規範要件**。[RFC 9110 §§12.5.3、15.5.2](https://www.rfc-editor.org/rfc/rfc9110.html)・[RFC 6750 §3](https://www.rfc-editor.org/rfc/rfc6750.html#section-3) の415／401通知を該当するHTTP境界に適用。[RFC 8259 §§4、8](https://www.rfc-editor.org/rfc/rfc8259.html#section-8) はUTF-8・送信時のBOM禁止を規定し、重複拒否・大小文字の区別・受信BOMの拒否はMonetailの明示契約。OAuthフォームへ独自JSON検証を適用しない。
- **WebAuthn・OAuth**。[WebAuthn Level 3 §§7.1、7.2](https://www.w3.org/TR/2026/REC-webauthn-3-20260825/#sctn-registering-a-new-credential) と [ASP.NET Core 11 Identityのパスキー](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/passkeys?view=aspnetcore-11.0) で、チャレンジ、Origin／RP ID、UV、標準の作成・検証の境界を照合。資格情報IDの重複拒否はWebAuthn Level 3 §7.1の推奨事項をMonetailの契約として採用する。[RFC 8252 §§7.3、8.1](https://www.rfc-editor.org/rfc/rfc8252.html#section-7.3)、[RFC 7636 §4](https://www.rfc-editor.org/rfc/rfc7636.html#section-4)、[RFC 6749 §§4.1、5、6](https://www.rfc-editor.org/rfc/rfc6749.html#section-4.1)、[RFC 9700 §4.14.2](https://www.rfc-editor.org/rfc/rfc9700.html#section-4.14.2) に照らし、ループバックのポート例外、S256、標準エラー、固定期限とローテーションを確認。認可コードの再利用時の関連トークン失効はRFC 6749 §4.1.2の推奨に従う（DEC-474）。更新トークンは再利用猶予なしとする（DEC-475）。いずれもOpenIddict標準処理を使用する。新契約の実行検証は未実施。
- **設計上の参照**。[Microsoft API設計指針](https://learn.microsoft.com/en-us/azure/architecture/best-practices/api-design) のHTTP状態と操作境界、[ASP.NET Core 11 CSRF対策](https://learn.microsoft.com/en-us/aspnet/core/security/anti-request-forgery?view=aspnetcore-11.0) のCookie＋ヘッダー検証を確認。業務APIの再送・エラー形式を認証に一律適用しない。
- **セキュリティ評価**。[OWASP API Security Top 10 2023](https://github.com/OWASP/API-Security/blob/master/editions/2023/en/0x11-t10.md) のAPI1・API2・API4・API5を、鍵の所有者、認証、制限、全体Adminの境界に対応付けた。ASVS **5.0.0**はLevel 2を目安とし、[V2 2.2.1](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x11-V2-Validation-and-Business-Logic.md)（入力）、[V3 3.3.1–3.3.4・3.5.1](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x12-V3-Web-Frontend-Security.md)（Cookie・CSRF）、[V7 7.2.1・7.3.2・7.4.1–7.4.2・7.5.1](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x16-V7-Session-Management.md)（サーバー照合・固定期限・失効・本人再確認）、[V10 10.1.2・10.2.1・10.4.1–10.4.6・10.4.8](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x19-V10-OAuth-and-OIDC.md)（相関、復帰先、コード、再利用、PKCE、固定期限）を仕様・現行コード・参照テストで点検した。7.3.1の無操作タイムアウトはDEC-433の確定方針と異なり、適合とは扱わない。7.5.2の個別セッション一覧・選択失効は本契約外。[V3 3.4.1・3.4.3–3.4.6](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x12-V3-Web-Frontend-Security.md) について、HSTSはDEC-477の365日で3.4.1の期間要件に合わせるが、Level 2以上のサブドメイン適用とは異なる。既存ヘッダーは保護経路を対象とし、全応答への適用やCSPの要件を含む完全適合は未確認。実機の認証器構成、実配備のTLS設定・ログ、全ASVS要件の実証は対象外であり、全面適合を示さない。

### 参加者APIの未対応差分

利用者確認済み（2026-11-26）の確定契約は[参加者API](features/members.md)を参照する。

- `LedgerManagementEndpoints.cs`・`MemberManagement.cs` の編集専用GETを廃止し、`MemberEditResponse`・`PersonCandidate`の応答を整理する。PATCH・DELETEの版競合の`latest`は最新参加者1件に統一する。現行は編集情報と候補を返す。
- `LedgerApiSupport.cs` の参加者一覧トップレベル`currentAccountId`・`currentRole`、参加者行の`personDisplayOrder`・`personName`・`joinedAtUtc`、業務エラーの`permissions`を廃止する。内部の順位値とDBの参加日時は配列順の判定に引き続き使用する。対応済み参加者の同順位時は現行の参加日時・アカウントID順から人物ID順に変更する。未対応者の参加日時・アカウントID順と本人先頭は維持する。パスの`accountId`を文字列一致からUUID値照合へ変更する。
- PATCHで本文の`personId`が同一家計簿に存在しない場合は、現行の404 `not_found`から400 `invalid_input`（`errors` のキーは `personId`）へ変更する。役割・人物IDの入力検証を本人の役割変更禁止より先に行うことも利用者確認済み（2026-11-26）。PATCHの型・必須項目検証は共通検証原則に従って対象の存在・版一致より先に行う。本人の役割変更禁止、人物の存在・重複対応の固有条件とDELETEの本人除外禁止優先・専用コードは維持する。DELETEは本人除外とrevisionの形式不備が重なる場合も403 self_exclusionとなることを検証する。
- 除外時の対象アカウントの家計簿一覧順序版更新は未実装。[家計簿API](features/ledgers.md)に従い同じトランザクションで実装する。
- 参加者の`displayName`はNULL不可とすることを利用者確認済み（2026-11-26）。一覧・競合応答の現行nullable DTOとClientの読み取り・表示名未設定の表示処理を確定契約に整合させ、正常な登録済み参加者の表示名が返ること、ClientがNULLを正常応答として受理しないことを検証する。未登録アカウントのNULL許容は維持する。[認証仕様](README.md#auth-api)に従い、登録済みアカウントの表示名は非nullとする。
- `ParticipantTransport.cs`・`ParticipantsWorkspace.cs`・`ParticipantsManagementViewModel.cs`等を新契約に整合させる。認証済みアカウントID（`ManagementContext.AccountId`）による本人判定、既存の人物APIと参加者一覧の照合による対応人物名の表示・候補生成、家計簿APIによる操作者情報の再取得、最新参加者1件の競合表示へ切り替える。PATCH・DELETEの404ではAdmin権限が残る場合に参加者一覧を再取得する（利用者確認済み）。[共通画面処理](../../ledger-person-conflicts.md#編集削除対象不在時の処理)に従う。編集入力保持・明示的な最新情報への切替・401復帰・自動保存なしを維持する。既存コードの維持を前提とせず、不要になるDTO・ルート・処理は削除する。
- `LedgerManagementTests.cs`・`ParticipantsWorkspaceTests.cs`・関連Presentation／WinUIテストを整合させる。旧ルート廃止、成功と競合のJSON項目（参加者行5項目）、人物マスタを用いた対応人物名の表示、UUID表記差、本人先頭・人物同順位・未割当同日時、選択候補（未対応・本人対応・他者対応・有効期間外）、403/404時の操作者情報取得、PATCH・DELETEの404後にAdmin権限が残る場合の参加者一覧再取得・対象不在時の選択解除と操作停止、再取得失敗・権限喪失時の処理、同一家計簿に存在しない人物IDの400（他家計簿のIDを含む）、複数不備時の検証優先順位、本人操作禁止の403、更新版と重複割当の競合、無変更版保持、除外時の順序版・ロールバック、同時除外・権限喪失時の情報非公開を検証する。DB構造・招待API自体は変更対象外。文書移行時点ではコード・テストは変更しない。

**未決定の画面処理（承認前は実装対象外）**：参加者一覧と人物マスタを別要求で取得するため、対応人物IDが人物マスタに存在しない場合の表示・再取得、および更新版競合の最新参加者を採用するときの候補更新方法を別途確定する。既存の入力保持・自動保存禁止・APIによる最新の業務制約検証は維持する。

### 招待・参加受諾APIの未対応差分

- DEC-353・430：管理3操作の成功応答は[招待API](features/invitations.md#5-成功応答識別と並び順)に従う。新規発行・再発行201、同一成功要求の再送200、現在の一覧、失効済み結果の再送拒否を維持し、URLは初回成功時のみ返す。業務エラーはProblem Detailsに統一し `permissions` を廃止する。招待管理の403/404は家計簿APIで現在の状態を再取得する。受領側のトークン不在・失効エラーは家計簿参加喪失として扱わない。
- 新規参加時の家計簿一覧・順序版・最終選択・成功応答の共通化は[家計簿APIの未対応差分](#家計簿apiの未対応差分)と一体で変更する。既存参加者の非消費・無変更、再参加の初期役割・人物未設定、同時参加・取消との競合、参加確定時の招待状態の検証を維持する。
- DEC-354の認証再検証順はDEC-362で変更する。preview・acceptでは受付時の認証を通過してからJSON・`token`を検証し、業務処理中に認証を再検証しない。発行再送では `InvitationActive` と `InvitationsAsync` が別々に現在時刻を取得しているため、再送結果の存在確認後に応答一覧用の基準UTC日時を決め、再送結果と一覧の期限判定に共用する。新規参加確定前の最新時刻による期限再検証は維持する。受付時の認証失効とトークンの型不備の重複、期限直前・一致・直後、および再送の有効性確認から一覧取得までの期限到達でも成功応答の一覧に対象招待IDが含まれ、URLはnullであることをテストする。
- `LedgerManagementTests.cs` の発行結果単独オブジェクト参照・最終選択更新の期待値・ナビゲーション障害のロールバックテストを新契約へ整合させる。管理3操作のJSONキー・型・空配列、同時発行・同一要求再送・異なる操作／本人／家計簿、失効済み再送、取消再送、期限境界、複数不備時の優先順位、受付時の認証拒否・業務処理時の認可拒否と秘密値非公開、共有回数枠、トークン欠落・null・型違いと空文字列・不在の区別、previewなしのaccept、使用者ID・使用日時の同時設定を検証する。参加に伴う順位値上限・順序版更新失敗時のロールバックは家計簿APIの未対応差分と一体で検証する。
- `ParticipantsWorkspace.cs`・`ParticipantsManagementViewModel.cs` と関連Transport・Client／Presentation／WinUIテストを一覧応答・権限再取得へ整合させる。発行・再発行・取消成功後の一覧再GET不要、最新発行順、同一要求ID保持、401復帰と自動保存なしを維持する。初回URLのみ利用可能とし、一覧からの再コピーを廃止する。管理書込の404後にAdmin権限が残る場合の一覧再取得と対象不在処理を確認する。
- DEC-355で利用者確認済み（2026-11-26）：[招待画面](../../ledger-invitations.md#家計簿の参加確認結果未実装)に従い、結果不明時でも招待が利用不能と確定したらトークンのみ削除し、本人・家計簿の確認用IDを保持する。現行 `LedgerInvitation.js` はトークンを必須として復元し、acceptの失効エラーでも保持する。DEC-356で利用者確認済み（2026-11-27）：利用不能の確定後に同一アカウントで実行した家計簿個別GETが200なら参加成功、404なら参加失敗として確認を終了し、一時保存をすべて削除する。トークン保持中の404では確認を継続する。トークンなしの結果不明記録の復元、accept再送の抑止、利用不能確定前後の404の区別、確定後の200・404での全削除と画面表示、401・503・通信障害時の保持、確認終了前の別リンク・別アカウントによる上書き防止、確認終了後の新しい招待の受付を関連ページ／Nodeテストで確認する。この受領画面の確認処理に伴う追加のDB・API変更は行わない。

### 家計簿APIの未対応差分

- 現行の `LedgerResponse`・Clientの `LedgerInfo` は4項目。全家計簿オブジェクトの `myPersonId` 追加とClient共通状態の切替、人物・科目・支払方法APIからの操作者情報の除去が必要。
- 現行一覧は名前・ID昇順の配列。アカウント別順序と順序版、一覧の `{ledgers, orderRevision}` 形式、並び順PUT、作成・招待参加・参加解除と順序版の原子的更新は未実装。作成・参加履歴がないアカウントにも有効な初期順序版を持たせ、空一覧でも返す契約への変更を含む。[家計簿一覧順序・最終選択のDB保存構成](../../ledger-core-schema.md#ledger-navigation-storage)に従い、既存 `ledger_navigation` を再構成し、参加行に順位値を持たせる。認証側のテーブル・アカウント作成は変更しない。管理行の必要時初期化、同時初期化での同一版、参加0件でも管理行保持、家計簿削除時の最終選択NULL化と影響アカウントのみの版更新、初期化・書込障害時の整合性を検証する。Migrationは追加しない。家計簿にも[DBの表示順管理](../../ledger-core-schema.md#master-order-storage)の共通規則を適用する。作成・招待参加の順位値上限超過時の400 `invalid_input` と全変更のロールバック（招待消費なし）、成功再送時の新規採番なし・家計簿自身の更新版の維持（改名・並び替え・役割変更後の現在一覧）、欠番・同順位時のID順、実際の順変更時の連番、同順保存（0件・1件でも版と全ID集合を照合）・名前変更時の順位値保持、家計簿削除・参加解除時の残存順位値と相対順の維持を検証する。
- 作成POSTの現行DTOは未知キーを拒否するが、キーの大文字小文字・重複の検証は確定契約に未対応。要求IDはIdempotency-Keyヘッダーへ統一し、標準Guid処理を使用する。UUID表記差で同一要求と判定し、空UUIDをヘッダーで拒否することを検証する。業務400/401/404/409/422/503の本文統一も未対応。受付前の共通HTTP境界は変更しない。
- 作成POSTを開く操作から分離し、初回201・再送200を維持し、いずれも一覧と順序版を返す契約に統一する（利用者確認済み）。初回201のLocationヘッダーは[共通のLocation契約](common/http.md#作成成功のlocation)に従い維持する。API・Client・関連テストを整合させる。現行の作成・再送による最終選択更新を廃止し、Clientの作成成功後の遷移・一覧更新は[画面仕様](../../ledger-onboarding.md#所属0件の家計簿作成画面)に従う。作成後のopen失敗は確定済み作成を取り消さない。作成・再送時の最終選択維持、同時作成、作成確定後のopen失敗、管理画面での非切替を検証する。初回作成画面では初回成功・再送成功ともに一覧1件の場合の自動openと、複数件の場合の選択画面への遷移を検証する。
- PATCH未実装。成功時は200で更新後の操作者の家計簿一覧・順序版を返す（無変更成功を含む）。Admin限定の名前変更、名前の正規化・同名許容、行版照合・実値変更時のみ新版設定・`revision`のみのPATCHを含む無変更成功、競合時の最新家計簿オブジェクト、業務記録の有無によらない改名、順序版等の非変更を検証する。
- DELETE未実装。成功時は200で削除後の操作者の家計簿一覧・順序版を返す。4業務記録による削除制限（業務記録登録との競合を含む）と参照制約409・保存先障害503の区別、関連するマスタ・参加・招待・順序・最終選択の原子的削除、認証アカウント・共通税率・要求成功記録の保持が必要。残高・支払メモの参照保護は各業務データの実装と整合させる。画面の具体的な遷移は別途設計する。
- 既存の `LedgerApiTests`・`LedgerNavigationTests`・`LedgerRateLimitTests` の作成、再送、認可、失敗ロールバック、回数制限の保証は維持する。最終選択のテストは作成・再送・招待参加では非変更、有効な家計簿のopen成功時に保存し、対象家計簿の削除時に除去する確定契約に整合させる。現行の招待受諾の最終選択更新を廃止し、履歴の有無を問わず成功・失敗・既存参加者の受諾で最終選択が変わらないことを検証する。新しいDTO・順序・削除・競合・同時操作、他アカウントへの影響、Clientの403/404再取得を追加検証する。複数の不備が重なった場合の検証優先順位、受付時の認証と業務処理時の参加・操作権限の確認、書込トランザクション内の認可・整合性違反と全変更のロールバック、最後のAdminでも家計簿の削除条件を満たせば削除できること、招待参加の `ledger` の共通形式と参加・除外時の順序版更新を検証する。
- 新規契約の物理DB構成とWindowsの名前変更／並び順／削除画面は別途設計・レビューする。削除は独自の成功再送保証を設けず、`Idempotency-Key`不要、削除済みの家計簿への再送は404とする。削除後の再送で他の家計簿が変更されないことと、成功記録を追加しないことを検証する。削除には直近のパスキー本人確認を要求せず、有効な認証・対象家計簿のAdmin権限を検証する。[削除確認の画面要件](../../ledger-onboarding.md#家計簿の削除確認)を適用する。実装前に必要性を確認し、未承認の追加契約を実装しない。

### マスタAPIの配列順と表示順値の責務

家計簿・人物・科目・支払方法はサーバーで保存順に整列した配列を返し、配列順をClientの基準とする（利用者確認済み）。人物・科目・支払方法の現行応答および行版競合の `latest` に含まれる `displayOrder` は廃止する。順序版競合の配列も同じ応答形式に統一する。DBの表示順値・採番・上限・欠番・同順位の扱いと順序版、全ID配列による保存は維持する。家計簿にも表示順管理の共通規則を適用し、テーブル構成は[家計簿一覧順序・最終選択のDB保存構成](../../ledger-core-schema.md#ledger-navigation-storage)に従う。

- APIのDTO・投影とClientの `PersonInfo`・`CategoryInfo`・`PaymentMethodInfo` および各Transportのパース・検証を切り替える。Clientのキャッシュと各画面で受信配列順を保持し、`DisplayOrder` による再ソートを除く。本人優先は安定した並び替え、絞り込みは相対順の保持、支払方法の所有者グループ順は人物配列の順に基づく。並び順編集は全期間の保存順を使用し、画面固有の表示順をそのまま書き戻さない。
- API・Client・表示関連テストで、成功／再送／版競合のJSON項目、保存順と同順位時のID順、追加・削除・並び替え、空配列、本人優先・有効期間フィルター、所有者別の順序と版の独立性を検証する。DBの順位値を検証するテストは維持する。参加者APIの応答・配列順の変更は上記の参加者APIの未対応差分で扱う。

**レシート・履歴候補の確定契約との差分（利用者確認済み・2026-11-27以降）**：

- DEC-371・374の仮登録フラグは未実装。[レシートAPI](features/receipts.md)・[DB](../../ledger-receipt-schema.md)・[画面](../../ledger-receipt-ui.md)に従い、親の列とCHECK、POST／PUTの必須真偽値、一覧／詳細／409のlatest、Clientのモデル・送受信・編集状態・一覧表示を整合させる。欠落・null・型不正の400（`errors` のキーは `isProvisional`）、true／falseの往復、フラグだけの変更時の更新版更新・同値PUTの版保持、同一再送と異なるフラグによる422 `request_conflict`、通常登録と同じ認可・入力検証・金額計算・集計対象・原子性、履歴候補・自動補完への包含、流用登録で現在の編集値の仮登録状態をPOSTに反映することを検証する。既存DBと成功再送記録の互換性は実装前に確認し、必要なデータ是正は別途承認を得る。Migrationや既存DBの自動更新は行わない。仮登録の絞り込みおよび要確認一覧（仮登録、対象人物0人の明細を含むレシート等の抽出）は後続開発とし、今回のクエリ・専用API・警告専用フラグ／テーブルは追加しない。

- レシート／履歴APIのパス・本文・クエリのUUIDを共通契約に、応答とLocationを共通UUID契約に揃える。現行 `ReceiptPayload.cs`・`ReceiptEndpoints.cs`・`ReceiptHistoryEndpoints.cs`・`ReceiptListQuery.cs` 等はD形式を使用し、不正パスを400とする。Clientの送受信も整合させる。全桁ゼロの本文／クエリは400、パスは通常の認可・存在確認。DB形式、生成UUID版は維持。
- 業務エラー・503のProblem Details、未知・重複JSONキーの項目特定なし、入力エラーの `errors` の配列パスを検証する。現行の `permissions` と `reason` をレシート／履歴APIの契約から除き、PUTのマスタ不整合は400 master_changedへ変更する。Clientの403／404時の家計簿個別GET、入力保持・保存不可、[DEC-376のfield別マスタ再取得](../../ledger-receipt-ui.md#マスタ不整合による保存拒否)を整合させる。全対象fieldで該当マスタだけを再取得すること（paymentMethodIdは支払方法・人物の両方）、入力保持・自動保存なし、再取得失敗時の読み取り専用・明示再試行・成功後の編集復帰を検証する。現行の参照マスタ不存在404を400 invalid_inputへ変更（`errors` のキーは入力パス）。他家計簿の有無を漏らさず、対象レシート・既存子IDの不存在404は維持。 DEC-373に従い、全階層（段階4）の未知・重複JSONキーは項目の特定不要、定義済み項目の型不正・必須キー欠落は具体的な項目パスとする。関連テストで検証する。
- DEC-370に従い、月指定の一覧GETは件数制限なし・`nextCursor=null`、全期間は従来の100件カーソル取得とする。月指定での `cursor` は400 `invalid_input`（`errors` のキーは `cursor`）、廃止した `focusReceiptId` も未知クエリとして400とする。`ReceiptListQuery.cs`・`ReceiptListManagement.cs` のレシート専用focus分岐・SQLを除き、Clientのクエリ・応答検証（100件上限は全期間のみ）・保存行探索・focusの404復帰／先頭復帰UIを整理する。DEC-377に従い、保存成功後は取引月へ切り替え、不一致の人物・支払方法・店名条件だけ解除して月全件を取得し、対象IDを選択・表示する。一致条件の保持、共通キーワード解除時の振替側との同期、全期間から月指定への切替、失敗・競合・取消・結果不明時の条件保持を検証する。振替の月指定・保存行復帰の切替は下記の振替API差分を参照。月指定0件・100件超・300件超・64KiB超の応答、月境界、複合検索・同日時順、全期間の後続／不正カーソル、月指定のcursor拒否、保存行の選択・中断復帰・古い応答の破棄を検証する。月指定の件数・通信量の実測とClientの応答サイズ制限を確認し、追加の業務件数上限は設けない。
- DEC-369に従い、税設定のAPI・DBの値を文字列列挙値 `Inclusive`／`Exclusive`・`Floor`／`HalfUp` に統一する。`tax_inclusion_mode` のTEXT化と両列のCHECK、書込・詳細・競合・自動補完応答、Client DTO・画面・共通計算の型を整合させ、C#内部はenumを用いる。JSON数値・null・型不正は入力表現の検証で拒否し、文字列の未定義値は列挙値の業務検証で拒否し、大小文字違いは共通列挙値契約（DEC-443）に従い同値とする。自動補完の履歴なしのnullは維持する。4組の設定の往復・エラー優先順位・同値更新・再送・旧VBとの計算照合を検証し、計算式・期待金額は変更しない。旧Windows版は変更しない。既存新版DBの値変換と成功記録のハッシュ互換性は実装前に照合し、必要なデータ是正は別途確認する。正式リリース前のMigrationは追加しない。
- レシート・科目グループ・明細の各メモはDEC-368の上限を維持し、DEC-383の共通契約へ切り替える。上限超過の400 `invalid_input`（`memo`・`groups[i].memo`・`groups[i].details[j].memo`）、100/101 UTF-16単位・サロゲートペア・入力保持・原子性を検証する。
- 品名の必須値検証はDEC-367をDEC-383の正規化後の空判定に整合させる。`ReceiptValidation.cs` とClientの明細追加・更新に適用し、400 `invalid_input`（`groups[i].details[j].name`）と古い版との競合時の409を確認する。
- 所在地・メモの空文字とnullの同値、旧保存値の空文字のNULL応答は維持し、入力はDEC-383の共通契約へ切り替える。既存成功記録のハッシュとの互換性・無変更PUT・旧データの非自動更新を検証する。
- 成功済みPOST／PUT／DELETEの再送は現在の認証・参加・書込ロールと同一性だけを検証し、既存処理を繰り返さない。現行 `ReceiptManagement.cs` の再送分岐はこの方式。所有者変更・Viewer・参加喪失・対象削除後の成功再送、異内容の409、成功記録と業務データの原子性を回帰確認する。
- 履歴候補・自動補完のURLを家計簿直下の `receipt-suggestions`・`receipt-autofill` から `receipts/suggestions`・`receipts/autofill` に変更する。`ReceiptHistoryEndpoints.cs`・Client・関連テストのURLを整合させる。詳細取得等との区別はUUIDルート制約を使用し、独自の分岐は追加しない。旧URLの互換ルートは設けない。振替履歴APIのURL変更は下記を参照。
- `ReceiptHistoryQuery.cs` の自動補完空店名を400へ、候補検索の空文字・空白のみを除外へ変更する。履歴候補検索・基本情報自動補完の `shopName`・`q` の100 UTF-16コード単位制限を廃止する。保存時の店名・所在地・品名の制限はDEC-383に従う。関連テストでは100単位超の検索語・店名が文字数だけを理由に400にならないことを確認する。DEC-364に従い、`ReceiptHistoryManagement.cs` の本人所有履歴は有効期間で絞らず最新1件を選び、その所在地を応答に追加する。DEC-366に従い、`ReceiptHistoryQuery.cs`・Clientの補完要求から `transactionDate` を廃止し、店名だけを受け付ける。APIでは書込ロールのみ選定後に判定し、Viewerなら支払方法だけ`null`とする。支払方法・所有人物の有効期間によるAPI側の絞り込み・判定を廃止する。Clientは取得済みマスタと適用時の取引日で両者の有効期間を確認し、不適合・マスタ不明なら補完しない。古い有効な支払方法へフォールバックせず、保存時の最新マスタ・権限の検証を維持する。税設定は従来どおり全人物の最新同名店履歴から取得する。本人・他人物の履歴の混在、本人の最新が期間外でもAPIはそのIDを返すこと、Clientでは補完せず古い有効履歴へ戻らないこと、期間の両端、マスタ不明、取引日変更中の応答を適用時の日付で判定し日付だけで再取得しないこと、店名のみの要求成功・旧取引日クエリ400、本人対応なし・Viewer・履歴なし、所在地の`null`・空文字のNULL統一と既存保存値の保持、同時刻のID順を検証する。Client DTOと画面の所在地適用・古い応答破棄・手動操作保護を整合させる。追加DB列やAPIは不要。
- `ReceiptApiSafetyTests.cs`、`ReceiptApiTests.cs`、`ReceiptListFocusTests.cs`、`ReceiptHistoryInputTests.cs`、`ReceiptHistorySearchTests.cs`、`ReceiptAutofillTests.cs`、Clientの読取・書込・競合・フォーカス・編集状態テスト等を更新・追加して確定契約を確認する。既存コード維持を前提としないが、レシートと振替で共有するUUID・カーソル・エラー処理の変更により、振替の確定契約に反する変更を行わない。DB構造は確定した変更範囲に限定し、認証・共有制限・既存データは維持する。
- レシートの検証順は下記の共通検証原則に整合させる。現行はJSON読取後に参加・書込ロールを確認してから許可キーと個別項目を検証している。DEC-452に従いJSON本文の検証を参加・書込ロール確認後に集約する。現行の `ReceiptPayload.Canonical` は不正なDecimal文字列を `invalid:` 付きでハッシュ化し、実際の入力拒否は後段に委ねている。日時・Decimal形式／表現可能性は再送・版照合前の入力検証へ整合させる。整数の表現可能性・保存値範囲を版照合前に検証する。古い版と形式不備・入力表現不能・率の業務範囲外・数量等の保存値範囲外が重なると400になることを検証する（DEC-449）。正常値の再送同一性・所有者・版・マスタの契約は維持する。
- 文書移行ではコード・テストを変更しない。人物按分の新版最終丸め・人物別期間合計、URL全体の独自バイト上限、検索性能保証値、旧版100文字超名称の移行は未決定であり、今回のAPI仕様には追加しない。
- 詳細GETの全階層と更新版の整合性は現行 `ReceiptManagement.cs` の `GetReceiptAsync`・`ReceiptGraphAsync` と `LedgerApiSupport.cs` の `InLedgerAsync` に基づく既存の取得保証として維持する。 一覧・詳細・履歴候補・自動補完の取得障害時は部分的な成功応答を返さないことも関連テストで確認する。
- レシート一覧・履歴APIのクエリ名の照合は共通クエリ契約に従う。一覧の空文字メモのNULL正規化、計算範囲超過時の明細／科目グループ／レシート全体の `errors` のキー（それぞれ `groups[i].details[j]`／`groups[i]`／`groups`）は現行契約・実装に沿って維持する。関連テストで確認する。
- DEC-375：既存科目グループの科目変更を禁止する。現行 `ReceiptPersistence.cs` は未使用の科目への変更を許容するため、既存 `groupId` に異なる `categoryId` を指定した新規PUT要求を版照合後に400 `invalid_input`（`errors` のキーは `groups[i].categoryId`）で拒否するよう整合させる。同じ科目の既存グループID維持、明細ID維持での科目間移動（既存／新規の移動先）、不要グループ削除、既存科目への別既存ID指定で両400条件が成立するときの許容される `errors` のキー集合、未知・他レシートの子IDの404、古い版の409優先、失敗時の全階層・版・成功再送記録の不変を検証する。成功済み同一要求の再送保証は維持し、新しいDBトリガー等は必須としない。

**クエリ名・値の個数の検証（DEC-372・441・471）**：[共通検証原則](common/validation.md#共通の検証原則)に従い、全業務APIでクエリ名の大小文字を区別せず、未知・重複クエリを400 `invalid_input`（`errors` のキーは該当クエリ名）とする。ASP.NET Coreの標準 `IQueryCollection` と同じ名前照合を用い、許可名と値の個数を検証する。現行の `ReceiptListQuery.cs`・`ReceiptHistoryQuery.cs` は許可名を大小文字区別で比較しているため整合させる。クエリを定義していない操作を含む全業務APIの現行対応状況は未照合。各APIの実装時に照合し、未対応箇所と関連テストを整合させる。通常要求の成功、クエリ名の大小文字違いの受理・同値照合、大小文字違いを含む重複・未知クエリの拒否、カーソル・要求同一性、クエリ値の既存契約、参加・基本操作権限とのエラー優先順位、拒否時に書込・再送記録が変更されないことを確認する。認証・OAuth固有APIは対象外。実行検証は未実施。

### 振替API・振替履歴APIの未対応差分

正本は[振替API](features/transfers.md)・[振替履歴API](features/transfer-history.md)。既存7操作とClient接続はあるが、以下は利用者承認済みの最終契約への切替差分。コード・テスト・DBは今回変更しない。

- UUID：現行の要求ID（旧JSON `requestId`、確定契約では `Idempotency-Key`）／`revision` のv4限定を廃止し、入力・応答・Locationを共通UUID契約に揃える。本文／クエリの全桁ゼロ拒否、パスのUUIDルート制約を適用する。UUID値として同一性を比較し、DB表記と生成規則は維持。TransferEndpoints.cs、TransferCreateInput.cs、TransferUpdateInput.cs、TransferDeleteInput.cs、TransferListQuery.cs、TransferAutofillQuery.cs、Client Transport、関連テストを照合する。
- 業務エラー：permissionsを除くProblem Details（503も共通形式）、未知／重複JSONキーの項目特定なし、未知クエリ拒否、入力支払方法不存在の400、PUTの期間不整合master_changedとfield指定を実装する。Clientは403／404で家計簿APIから参加・ロール・本人対応を再取得、master_changedでは人物・支払方法を再取得して入力保持・自動保存なし。TransferUpdateInputTests.cs、TransferUpdateAccessTests.cs、TransferUpdateSafetyTests.cs等で検証する。
- 検証順・再送：共通原則の段階に整合し、Int64表現可能性とInt32保存値制約を分離。POST／PUTの成功再送における所有権再検証を廃止し、DELETEと同じ現在の参加・書込ロール・要求同一性のみで元の成功を返す。新規要求の両側（PUTは旧新）の所有権・期間、版・原子性を維持。TransferCreateManagement.cs、TransferUpdateManagement.cs、TransferDeleteManagement.cs、TransferUpdateReplayTests.cs、TransferDeleteReplayTests.cs等を照合する。共通認証1回化も下記に従う。UUID表記・受理形式・入力解析の変更で既存成功記録の要求ハッシュとの互換性を壊さないことを実装前に照合し、既存の成功記録による再送・元の結果ID・業務データ不変を検証する。
- 一覧：TransferListQuery.cs・TransferListManagement.csの月指定100件制限とfocusTransferId分岐を除去し、月指定全件・全期間100件へ。月のcursor指定と未知のfocusTransferIdは400。全期間カーソルの家計簿・検索条件・改ざん保護・再起動後利用を維持する。既存永続Data Protection鍵と振替専用purpose Monetail.TransferList.Cursor.v1を利用する現行方式を基本に、契約を満たす単純な構造を選ぶ。Clientの保存行300件探索・focus専用復帰・［先頭に戻る］を除去し、月全件取得からIDで選択・表示する。TransferListFocusTests.cs、TransferListFocusSecurityTests.cs等を新契約に整合させ、月100件超／300件超・月境界・条件AND・全期間継続・不正カーソル、保存後不一致条件のみ解除、旧応答破棄、応答サイズを検証する。
- 候補・補完：旧transfer-suggestions／transfer-autofillをtransfers/suggestions／transfers/autofillへ切替、互換ルートなし。検索語上限を廃止し、保存名上限・元文字列完全一致・候補最大100件は維持。レシート履歴と同様に空文字・空白のみの候補を除外する。DEC-382に従い、振替一覧と振替名候補の部分一致検索をレシートと同じUnicode NFKC・かな種統一・言語非依存の大小文字非区別へ切り替える。既存のレシート検索用正規化処理の再利用を優先し、実装の重複を避ける。両APIで全角／半角英数字・半角カタカナ／全角カタカナ／ひらがな・英字大小・互換文字の一致、濁点・空白の非除去、元文字列保持、元文字列単位の候補重複除去と完全一致による自動補完、ページング前の全対象検索を検証する。カーソルの検索条件への結び付けは維持し、Clientの送信文字列・DB保存値・再送同一性を検索用に正規化しない。transactionDateを廃止。Adminは少なくとも片側本人、Editorは両側本人の最新同名履歴を選び、本人対応なしは補完なし、Viewerは403。参加・書込ロール、全クエリの検証を先に行い、本人対応なしのAdmin／Editorでは有効な形式の不存在指定元も含め200両nullとする（実在・所有者権限確認・履歴検索なし）。本人対応ありでは指定元の不存在400、所有者権限不足403を確認する。指定元の絞り込みを維持し、期間はClientのマスタと応答適用時の日付で判定して古い履歴へ遡らない。日付変更のみで再取得しない。TransferSuggestionsQuery.cs、TransferAutofillQuery.cs、TransferAutofillManagement.cs、TransferAutofillInputTests.cs、TransferAutofillSelectionTests.cs等とClientの段階補完・入力保護を整合させる。両ID同一履歴、同時刻順、本人片側／両側／なし、他家計簿、手動値保持、無効な最新履歴、マスタ不明、期間の両端、応答待ち中の日付変更、日付だけの変更で再取得しないこと、指定元とエラー優先順位を検証する。
- 既存コードの維持を前提とせず、確定仕様を満たす最も簡潔な構造へ置換・整理する。DB構造・保存済みデータ・書込権限・共有認証／回数制限・再送記録を維持する。関連API・Clientテストは実装時に切り替える。今回の照合はソース確認であり、ビルド・テスト再実行はしていない。

**保存用フリーテキストの共通契約（DEC-383・未実装）**：正本は[共通API](common/validation.md#保存用フリーテキストの共通契約)・[共通入力](../../59-input-controls-design.md#保存用フリーテキストの入力)。家計簿名・人物名・科目名・支払方法名・店名・所在地・品名・振替名・レシート各階層・振替・残高のメモ、支払メモに適用する。現行の個別Trim・空文字／空白判定・メモ改行拒否を共通処理へ置き換え、APIとClientの正規化・検証・無変更判定・再送照合を一致させる。各対象の必須／任意、CR/LF/VT/FF/NEL/U+2028/U+2029の除去、CRLF、前後空白、空白のみ・改行のみ、内部空白、100/101 UTF-16単位、サロゲートペア、入力保持、同名競合、更新版と再送の優先順位、原子性、既存記録の非変更を検証する。WinUIでは標準の1行入力を維持し、貼り付け時に全行の改行を除去する。IME・候補確定・カーソル・選択の動作を確認する。店名・振替名の確定時の保存用正規化、正規化後の不正値で補完要求しないこと、確定名と補完・関連履歴の完全一致キーの一致、旧保存値の前後空白や改行を含む場合の実値変更・新版発行、任意値の旧空文字とnullの無変更判定、PATCH省略項目の保持を検証する。検索語や完全一致検索キー、認証情報等は保存用に正規化しない。既存の非正規化データ（名前の重複・空・長さ超過を含む）と成功再送記録のハッシュ互換性を実装前に調査し、必要な物理整備・衝突処理・旧ハッシュ互換方式は利用者確認後に決定する。DB構造・保存済みデータを無断で変更しない。未整理機能の保存用文字列・認証管理メモ等は今回の対象に含めない。

**共通検証原則への整合（利用者確認済み・2026-11-27）**：正本は[共通HTTP境界・認可](common/validation.md#共通の検証原則)。整理済み14機能（家計簿、人物、科目、支払方法、税率履歴、参加者、招待、レシート、レシート履歴、振替、振替履歴、残高、推算残高、支払メモ）に適用する。未移行機能の検証順は機能別仕様を整理する際に照合し、今回の変更で既存実装を一括変更しない。

**業務APIの認証・認可の単純化（DEC-362・363・利用者確認済み）**：正本は[共通HTTP境界・認可](common/http.md#共通http境界認可)。全業務API（振替・後続の残高等を含む）に適用する。現行の業務処理内・確定前のセッション／アカウント再検証、参照・自動補完の応答前の参加・権限再検証、書込・競合応答の認可の重複照会を廃止する。参加・ロール・本人対応を一度取得して要求内で利用し、対象の個別権限と書込の整合性は同一書込トランザクションで保証する。`authentication_changed` の業務応答は不要になる。招待の期限・使用済み・取消状態、最後の有効なAdminの保護、認証・全体アカウント管理等の個別の安全性要件は維持する。既存の業務APIと関連テストは未対応。受付時失効は401、受付後の失効・停止のみで通常の成功要求を拒否せず次の要求を401とすること、認証済みアカウントによる参加・権限確認、他家計簿情報の非公開、書込の競合・ロールバックを検証する。現行 `LedgerApiSupport.cs` の `InLedgerAsync`・`RequireMemberAsync`、レシート／振替の書込・競合処理、補完処理、支払方法等の重複照会を整理する。自動補完は取得時点の認可に基づく候補を返し、途中のロール・人物対応変更による専用のnull化／拒否は廃止する。次の要求・保存では最新の権限を確認する。既存の途中変更テストは新契約に整合させ、認可の成立時点と書込の並行更新安全性を検証する。認証APIの個別契約とClientの認証復帰は変更しない。

- 現行の人物・科目・支払方法・参加者等の更新／順序保存は個別の型検証と版照合の順を共通原則へ整合させる。家計簿の未実装の書込操作も同じ原則で実装する。参照・招待は不要な段階を設けない。
- 同一段階のエラー順に依存するテストは、明示した固有条件を除き、正しいエラーの集合・データと版の不変を検証する。[共通仕様の検証項目の分類・代表例](common/validation.md#共通の検証原則)に従い、認証／参加／権限と入力不備、型・UUID・日付形式不備と古い版、正しい型の業務値不備と古い版、同一再送と対象／版の変化、トランザクション内の認可・整合性の保証を影響範囲で検証する。既存の固有の再送・認可・競合保証はDEC-362・363の確認時期の変更を除き維持する。
- コードの共通化や段階ごとのクラス作成を必須としない。単純な処理で契約を満たし、実装・テストの切替は後続作業とする。

### 残高・推算残高の実装工程と検証

- DB／支払方法属性：12列・複合PK/FK・UNIQUE・CHECK・監査・初期化、人物・支払方法の期間変更／削除、評価額あり→なしとの相互競合を検証する。Migrationは追加しない。
- 残高API：月指定全件、条件一致100登録日、同日分割なし、カーソル改ざん・条件不一致、対象日選定とレコード取得の同一読取スナップショット、日付指定の全件取得、全要素の認可が版照合に先行すること、行単位の所有者・版照合、追加／更新／日付・支払方法変更／削除／無変更の混在、一意制約の配列順、途中失敗全件ロールバック、メモのみの拒否、無操作行およびID・版・両金額がnullでメモのみの不正行における形式・基本書込権限の検証と個別マスタ照合の省略、無変更更新・無操作行のみの成功再送記録、本人対応なしEditorの新規無操作要求拒否と成功再送保証、IDと版の組み合わせの段階4検証、全階層の未知・重複JSONキーの段階4検証と項目特定不要、配列0件・ID重複・メモのみ・クエリ併用違反の `errors` のキー、年月・日付の両端とGET応答の必須キー／型、マスタ不整合時の400 invalid_input、共通再送と並行要求を検証する。
- 推算API：非NULLの直前基準、同日除外、評価額のみの行の無視、基準残高のみのcalculated、0／no_data、仮登録を含むレシート、符号付き取引・日末境界・最小最大日、同時刻の決定順、途中Int64超過、対象日有効期間、全行スナップショット・全体障害と行状態の区別を検証する。支払方法ごとに基準残高・取引のSQLを繰り返すN+1方式を避け、必要な基準残高・レシート・振替を一括取得して支払方法別に計算する。途中オーバーフローの検出順序を維持し、代表的な支払方法数・取引量・基準残高なしの履歴量でSQL実行回数・実行計画・応答時間・メモリ使用量を検証する。SQLの具体的な本数・性能上限値は固定しない。
- Client／WinUI：既存画面仕様を守り、残高画面の取得・保存・削除・競合・再送・401復帰・書込403/404時の家計簿API再取得と操作権限の再評価・入力保持・遅延応答破棄を検証する。具体的な日付変更時の下書き引継ぎ、画面での競合復旧詳細・入力中の金額書式・列幅は画面実装前に別途確認する。支払メモとの連携は[支払メモ画面](../../ledger-payment-memo-ui.md)に従う。既存の実装・テストはこの文書整理で変更しない。

### 支払メモの実装工程と検証

- DB/API：複合PK/FK、両null削除、期間外保存・期間変更、削除制限、全件GET、全対象認可、同一ID重複、版競合（新規競合・他端末削除・再登録）、正規化・無変更、監査4列（更新時の作成監査保持を含む）、全件ロールバック、同一要求再送と異内容拒否、権限喪失、200最新一覧の一貫性、マスタの値・更新版・順序版・表示順および他業務記録・他家計簿の非変更、GETの同一読取スナップショット・取得障害、確定後応答喪失、共通HTTP境界・エラー優先順位を検証する。専用再送表・Migrationは不要。
- Client/WinUI：差分一括保存、200応答で更新版反映、失敗時入力保持・結果不明の不変要求の同一再送と編集制限・離脱確認、401認証復帰、403/404時の家計簿再取得・権限とマスタ再評価、競合行解消、未保存離脱（利用者によるログアウト・接続先切替を含む）、記録内移動・折りたたみ、期間外記録の表示と削除後非表示、本日推算の再取得・失敗時表示・遅延応答破棄を検証する。本人優先・マスタ順、未確認行の強調（テーマ・色以外の識別）、日付切替・マスタの有効期間変更で期間外になる未保存行の表示保持と再評価、一部書込不可行の入力保持・明示破棄・残りの一括保存を検証する。パネルの具体幅・狭幅時の挙動・開閉状態の保持、具体的な強調表現は画面実装前に確認する。現行製品コード・テストは文書整理では変更しない。

**400と422の使い分け（既存契約維持）**：[RFC 9110 §§15.5.1・15.5.21](https://www.rfc-editor.org/rfc/rfc9110.html#section-15.5.1)に従い、通常の要求形式・入力値・入力参照先の不備は400を維持する。構文と意味の不備をHTTP状態で細分化せず、標準入力検証とProblem Detailsの問題種別・errorsを使用する。要求IDの不一致再使用はDEC-445の422、更新版・同名・参照等の既存409と認証固有契約を維持する。正本は[共通エラーコード](common/errors.md#共通エラーコード)。外部契約の追加変更はなく、実行検証は未実施。

**入力エラー応答（DEC-450）**：正本は[共通エラー応答](common/errors.md#エラー箇所の指定)・[共通の検証原則](common/validation.md#共通の検証原則)。業務 `invalid_input` の項目特定は `HttpValidationProblemDetails`／`Results.ValidationProblem` 等の標準 `errors` 形式へ切り替える。項目パスは既存契約を維持し、1件以上のエラーを許容するが全件収集は要求しない。項目を特定しない不備は従来の一般説明を許容する。業務の他の問題種別の `field`・`latest`、HTTP境界・認可・再送・版の順序は維持する。認証の入力エラーもDEC-464に従う。Client／WinUIの項目特定・メッセージ表示・入力保持、単一／複数項目・配列パス・未知キー・不正応答、他種別との優先順位・認可・原子性を照合する。標準機能の設定、全経路の実装照合・実行検証は未実施。

**入力値の検証順序（DEC-449）**：正本は[共通の検証原則](common/validation.md#共通の検証原則)。入力だけで完結する型・値域・文字数・列挙値・配列・組み合わせの検証は原則として段階4に集約する。再送照合・個別認可を先行させる既存契約は維持し、必要な検証は段階6で版照合前に行う。現在値との合成・参照・マスタ・同名・DB依存計算は版照合後。ASP.NET Core／System.Text.Jsonの標準バインディング・検証機能を優先するが、認可と再送・エラー箇所・問題種別の優先順位を維持する。古い版と入力値不備で400、DB依存制約と古い版で409、成功再送と不一致再使用、権限不足、全件原子性を検証する。認証固有の契約は変更しない。全経路の実装照合・実行検証は未実施。

**応答圧縮の標準化（DEC-448）**：正本は[形式と選択](common/http.md#形式と選択)・[応答形式](common/http.md#応答形式が受理されない場合)。`BusinessResponseFormat.cs` の独自Accept-Encoding解析、400・406判定、応答形式専用のフィルター・例外・書込確定前チェックを廃止する。適用範囲の判定や要求圧縮の境界処理まで削除しない。標準圧縮機能に形式選択を委ね、圧縮不可の場合は非圧縮を返す。Problem Detailsの圧縮適用、秘密情報・Cookie・認証APIの除外、要求の415・413・展開不正400、既存の認証・認可・業務応答・原子性・再送を検証する。Accept-Encodingのみによる拒否や業務DB非変更を要求するテストは見直し、正常な業務処理と応答、必要時初期化を確認する。未定義の406はClientの想定外応答として既存の結果不明処理に従う。標準ミドルウェアの設定・全経路の実装照合・実行検証は未実施。

**圧縮開始サイズ（DEC-447）**：正本は[形式と選択](common/http.md#形式と選択)。要求・応答の1 KiB固定閾値を外部契約から除き、送信側の実装上の最適化に委ねる。標準圧縮機能を優先し、サイズ選択だけの独自バッファリングは追加しない。Clientの要求圧縮と標準ミドルウェアの応答圧縮を照合する。固定境界を要求するテストは見直し、任意の本文サイズでの正常な受理、標準の形式選択、秘密情報の除外、受信・展開上限、業務処理の原子性を検証する。圧縮レベルとzstdのみの採用は維持。最適な閾値の性能測定・実行検証は未実施。

**HTTP圧縮（DEC-394・API側実装済み）**：正本は[HTTP本文の圧縮](common/http.md#http本文の圧縮)。APIは有効なBearerの対象JSONにzstdを適用し、応答形式の選択、認証などの境界拒否の優先順位、受信・展開後各64 KiB、RFC 9659の最大8 MiBウィンドウを共通HTTP境界で扱う。現行は本文付き成功を返せない書込の確定前チェックを持つが、DEC-448に従い廃止する。レシート・振替の本文なし成功は従来どおり返す。家計簿一覧GETの管理行の必要時初期化およびDELETE要求の本文からクエリへの移行（DEC-422）は別の未対応差分。現行DELETEの要求圧縮は拒否する。Windows Clientの圧縮・展開と受信上限は後続工程。検証は[テスト記録](../../../tests/README.md#apiのhttp圧縮)を参照。

**UUID通信形式（DEC-438・一部未対応）**：正本は[UUID](common/validation.md#uuid)。認証・業務APIの送受信、Location、エラー・競合応答内のUUID、Web管理画面・Windows Clientを照合する。現行は認証ID・家計簿等のN形式出力、レシート・振替のD形式処理、参加者の文字列照合、Clientの独自コンバーター等が混在する。標準Guid解析とJSON処理を優先し、不要な独自形式処理を削除する。DB表記・既存ID・生成版・認可・検証順・失敗応答は維持する。入力経路別の標準受理形式、大文字・小文字・同値・空UUID、Location・本人／参加者IDの一致、既存成功再送記録のハッシュ互換性・カーソルの条件照合・Clientの認証復帰を検証する。全経路の実装照合と.NET 11での実行検証は未実施。

**日付・日時の共通形式（DEC-395・439）**：正本は[日付・日時](common/validation.md#日付日時)。業務・認証APIのUTC日時は標準JSON日時処理を優先し、秒精度・末尾Zへの固定変換を不要とする。現行招待API・認証API・ClientのUTC日時のシリアライズと読取を照合し、`Z`／`+00:00`、小数秒あり／なしのUTC値を扱えること、既存の保存精度、期限判定と境界条件を維持することを検証する。暦日・年月・ローカル取引日時の確定契約は維持し、年の両端、閏日、実在しない日付・時刻、固定桁、取引日時のオフセット・小数秒拒否、エラー優先順位を検証する。現行実装・テストとの全件照合・実行検証は未実施。

**成功再送記録の保持（DEC-074の維持）**：正本は[共通再送](common/retries.md#成功記録保持)・[再送記録DB](../../ledger-operation-retries.md)。古い要求の再実行防止を優先し、無期限保持・自動削除なし・応答本文非保存を維持する。期限管理・削除ジョブ・期限切れによる新規実行は導入しない。外部契約・DB構成の追加変更なし。実容量の測定は未実施。

**Clientの応答検証（DEC-453）**：正本は[Clientの応答検証](common/validation.md#clientの応答検証)・[共通再送](common/retries.md#clientの再送通信失敗)。APIの出力・入力制約は変更せず、ClientのMonetail独自JSON応答は標準デシリアライズと未知項目の無視を優先する。必須キー、型、null、重複キー、数値精度、不正Unicode、HTTP状態・問題種別、要求対象の対応、必要な整合性・本文上限・書込結果不明時の保持を検証する。Clientでは `UnmappedMemberHandling=Skip`、`AllowDuplicateProperties=false`、必須項目・null許容設定等の標準機能を優先し、API要求用設定と区別する。標準機能で保証できない配列内null等の必要な検証は残す。既存の全応答経路・業務再検証を照合し、安全性に不要な重複処理を整理する。認証固有プロトコルは維持。全経路の実装照合・実行検証は未実施。

**JSON本文の検証順序（DEC-452）**：正本は[共通の検証原則](common/validation.md#共通の検証原則)。基本認可後の段階4にJSON構文・文字コード・Unicode・全階層の構造／キー・型・必須項目の検証を集約する。Content-Typeの415・圧縮・本文上限・受付時認証のHTTP境界は維持する。標準デシリアライズを優先し、基本認可をバインディングより前に保証する。書込トランザクション内の認可、認証固有のチャレンジ消費、再送・個別認可・版・入力制約は維持する。未参加と構文不正の404、基本権限不足と未知キーの403、認可済み要求の400、書込非変更を確認する。実装経路・採用版での動作・実行検証は未確認。

**JSONキー検証の標準機能優先**：認証・業務APIの要求側の大小文字区別・未知／重複キー拒否は既存契約を維持する。Clientの応答側はDEC-453に従う。 [.NET 10の厳密なJSON設定](https://learn.microsoft.com/ja-jp/dotnet/core/whats-new/dotnet-10/libraries#strict-json-serialization-options)（`PropertyNameCaseInsensitive=false`、`UnmappedMemberHandling=Disallow`、`AllowDuplicateProperties=false`）を優先し、必要に応じて `JsonDocumentOptions` の標準機能も比較する。`Strict` プリセットはnull許容注釈と必須コンストラクタ引数にも影響するため、camelCase、必須／省略／null、PATCHの項目存在判定、認証固有のWebAuthn標準オブジェクト等を確認して、適合する設定のみ採用する。業務APIはDEC-452に従い全階層の本文検証を段階4に集約し、認証APIは固有の検証順序に従い、既存の入力制約・失敗応答・認可・再送契約を維持し、必要な個別検証以外の重複処理を削除する。全経路の置換可能性と実行検証は未確認。

**問題種別URI（DEC-451）**：正本は[業務エラー本文](common/errors.md#業務エラー本文)。RFC 9457 §3.1.1に従い共通エラー仕様書の固定HTTPS URIを使用する。共通・機能固有の全問題種別のアンカー、API・ClientのURI全体の照合、認証のabout:blank、実行時にGitHubアクセスを行わないことを確認する。HTTP状態・エラー内容・認可・原子性・再送は維持する。GitHub上のアンカー表示と実行検証は未実施。

**Problem Details（DEC-444）**：正本は[業務エラー](common/errors.md#業務エラー本文)・[認証共通](auth/security.md#検証順序とエラー応答)。`LedgerApiSupport.cs` の業務例外、障害応答、認証独自JSON、Client／Webのエラー解析をRFC 9457へ整合させる。ASP.NET Coreの `Results.Problem`／`IProblemDetailsService` 等を優先し、`type` のURI、HTTP状態とstatusの一致、title/detail、DEC-450・464の入力エラー用errors、業務の他の問題種別で必要なfield、競合時必須latest（個別契約のnull含む）、未知拡張の無視、異常応答、圧縮・401認証ヘッダー・HTTP境界の本文なし応答を検証する。呼出側は[共通の応答検証](common/validation.md#clientの応答検証)と認証・業務の各契約を使用し、新たな独自検証を追加しない。認証はHTTP状態による分岐と安全な説明を維持し、OAuthには適用しない。DEC-464：認証・全体アカウント管理の項目別入力エラーも標準 `HttpValidationProblemDetails`／`Results.ValidationProblem` 等に統一し、旧契約の `field` を `errors` に置き換える。`type=about:blank`、必須4項目、項目を安全に特定できない場合のerrors省略、HTTP状態・本文なし拒否・WWW-Authenticateを維持する。成功応答はDEC-467を含む個別契約に従う。アカウント列挙、パスキー／招待検証結果などの詳細を開示しない。Web・Client・テストで旧message依存、detail表示、項目単位の説明、複数エラー、未知拡張、標準の既定typeやtitleとの整合、入力保持、OAuth非変更を検証する。個別の成功応答契約・認可・再送・競合解消・データ整合性を維持する。全経路の実装照合・実行検証は未実施。

**認証完了の成功応答（DEC-467）**：正本は[認証共通](auth/security.md#json応答とクエリ)・[セッション](auth/sessions.md)・[登録](auth/registration.md)・[パスキー](auth/passkeys.md)。現行の `PasskeyLoginEndpoints`・`PasskeyReauthenticationEndpoints`・`PasskeyEnrollmentEndpoints`・`SelfRegistrationEndpoints`・`PasskeyManagementEndpoints` の各完了成功は200＋message。5つのverify成功を標準 `Results.NoContent()` に変更する。`PasskeyClient.js` の `send` は既に204を本文解析なしで扱い、`Login.js`・`Enrollment.js` と共通の `authenticate` はverifyの戻り値に依存しない。既存の画面案内と遷移、ログインのCookie発行、本人再確認日時、登録後の明示ログイン、追加時のセッション保持、チャレンジ消費、保存・エラー条件を維持する。開始オプション・本人情報・一覧・招待発行・OAuthのデータ付き応答は変更しない。全5経路の204・空本文・必要なCookie・既存成功副作用、拒否時の非変更、Webの204処理と関連テストを照合する。コード変更・実行検証未実施。

**JSON列挙値（DEC-443）**：正本は[JSON列挙値](common/validation.md#json列挙値)。役割・収支区分・税設定・周期の入力は大小文字非区別、出力は定義名称に統一する。標準 `JsonStringEnumConverter`（`allowIntegerValues: false`）を優先して利用可能な範囲を確認する。標準変換が数値文字列・前後空白・複数名称・未定義値を受理する場合や、名称検証を版照合前に移す場合には、標準の名前照合などを使用して個別契約を維持する。入力型・名称の許容値を版照合前に検証し、権限の実値変更・無変更・同一要求・不正値・古い版との優先順位を検証する。税区分コードはマスタ識別子であり対象外。認証固有の値・DB契約・既存の計算を維持する。全経路の実装照合、採用版での変換動作・実行検証は未実施。

**数値の共通形式（DEC-396）**：正本は[数値](common/validation.md#数値)。Int32整数・Int64金額文字列・Decimal文字列の既存契約を集約し、JSON整数の小数・指数表記の拒否を明示する。既存の保存範囲・金額単位・計算精度・同値判定・再送照合は変更しない。API／Clientの現行実装を照合し、JSON型・整数表記（100／100.0／1e2／文字列）、Int32／Int64境界、Int64金額文字列の標準解析・同値表記・正規出力（DEC-466）、Decimalの同値表記・表現不能値、0とnull、古い版とのエラー優先順位、再送同一性を検証する。実装・テストとの全件照合は未実施。

**Int64金額文字列（DEC-466）**：正本は[数値](common/validation.md#数値)・[残高API](features/balances.md)。標準 `long.TryParse` の `NumberStyles.AllowLeadingSign` と `CultureInfo.InvariantCulture` を優先し、末尾NULを無視する標準解析の挙動に対して制御文字拒否を維持する。残高・評価額・推算残高のJSON文字列／null、値域・計算精度・正規出力、解析後の整数値による無変更・再送判定を維持する。API・Client・テストで `+123`・`00123`・`-0` の許容、空白・桁区切り・小数・指数・全角数字・制御文字・JSON数値・範囲外の拒否、Int64両端、0とnull、同値再送・異値422、版照合前の入力検証を確認する。DB・業務計算は変更しない。実装・実行検証未実施。

**共通エラーコード（DEC-397・コード名の変更は実装未対応）**：正本は[共通エラーコード](common/errors.md#共通エラーコード)。既存9種類と以下の統一後3種類を共通定義とする。API／Client／WinUIの分岐・関連テストを旧コードから切り替え、旧コードを最終契約として残さない。旧コードの互換動作は新設しない。HTTP状態・成立条件・認可・エラー箇所・latest・エラー優先順位は維持し、エラー箇所の表現は[Problem Detailsの共通契約](common/errors.md#エラー箇所の指定)に従う。旧コードの使用箇所は実装時に検索・照合する。
- `duplicate_person_name`・`duplicate_category_name`・`duplicate_payment_method_name` → `duplicate_name`
- `ledger_referenced`・`person_referenced`・`category_referenced`・`payment_method_referenced` → `referenced`
- `person_period_conflict`・`category_period_conflict`・`payment_method_period_conflict` → `period_conflict`

既存の同名範囲（支払方法の所有者単位等）、削除制約、既存記録との期間競合、各エラーのfield・latest、400との区別、拒否時のデータ・版の保持、認証・認可、Clientのエラー処理・入力保持を検証する。レシート・振替のmaster_changedや残高の通常invalid_inputの適用範囲、機能固有コードは変更しない。実装・テストとの全件照合は未実施。

**Clientの通信制限（DEC-398・業務APIの受信上限変更は実装未対応）**：正本は[Clientの通信制限](common/http.md#clientの通信制限)。現行のMonetailApiClient.csの通常読取は64 KiB、レシート・振替の一覧／詳細はストリーム読取で明示上限なし。業務APIの成功・エラーの受信／展開後上限を16 MiBに統一する。10秒の通信タイムアウトは維持し、認証固有の制限は変更しない。圧縮・非圧縮、Content-Length既知／不明、上限直前／一致／超過、破損・切断、受信・展開中のタイムアウト、書込結果不明時の再送、途中までの結果の非採用、認証復帰を検証する。全件取得・ページング契約は維持し、想定実データで容量・所要時間を確認する。実装・テストは未変更。

**更新版の方式の見直し（既存契約維持）**：[RFC 9110 §§8.8.3、13.1.1](https://www.rfc-editor.org/rfc/rfc9110.html#section-13.1.1)のETag・If-Matchと比較し、行ごとの更新版・独立した順序版・一括更新の全対象版照合・圧縮形式からの独立性を優先して、[更新版](common/concurrency.md#更新版)の既存契約を維持する。If-Matchの複数タグは代替条件であり、複数行の全版一致とは異なる。ETag／If-Matchへの置換や併用は行わない。UUID v4のrevision／orderRevision、JSON・クエリによる指定、409 revision_conflictとlatest、認可・再送・版の原子的照合・無変更時の版保持を維持し、必要なDBトランザクションと版照合処理を共通化できる範囲で簡素化する。全経路の実装照合・実行検証は未実施。

**リソース消費対策の実装時検証（DEC-478）**： [OWASP API Security Top 10 2023 API4](https://owasp.org/API-Security/editions/2023/en/0xa4-unrestricted-resource-consumption/) を参照し、認証・業務APIの既存の本文サイズ、展開上限、回数、全件取得・ページング、Client受信上限・タイムアウトを維持する。実装時に大量データの全件取得・月指定一覧・一括書込・推算残高計算、同時要求について負荷試験を行い、応答時間・CPU・メモリ・DB負荷・既存制限の有効性を確認する。必要な追加制限は測定結果に基づき利用者に確認し、ASP.NET Core標準の要求タイムアウト・同時実行数制限を優先する。現時点では新たな制限値やページングを確定しない。負荷試験は未実施。

**HTTP境界エラーの優先順位（DEC-482）**：正本は[共通HTTP](common/http.md#本文上限と拒否)。要求圧縮形式・本文上限・展開破損・Content-Typeの複数不備に固定の優先順位を要求せず、標準処理を優先する。単独不備のHTTP状態、実際の415拒否理由に応じたAccept-Encoding／Accept-Patch、未対応圧縮の非展開、逐次上限検出、認証・回数制限・認可、チャレンジ非消費、業務データ・成功再送記録の非変更を検証する。複合不備について特定の境界エラーだけを必須とするテストは見直し、認証固有の検証順とOAuth応答、業務検証段階は維持する。コード変更・実行検証未実施。

**PATCH対応形式の通知（DEC-479）**：認証・全体アカウント管理・業務APIのPATCHのContent-Type欠落／未対応メディアタイプによる415に `Accept-Patch: application/json` を追加する。正本は[共通HTTP](common/http.md#patchの対応形式通知)。全PATCH経路で共通のHTTP境界を優先し、圧縮形式拒否の415の `Accept-Encoding` との区別、他メソッドへの非適用、既存の認可・検証順・正常応答・DB非変更を検証する。通知専用OPTIONS・新規パッチ形式・Client自動再送は追加しない。現行実装の全経路照合・コード変更・実行検証は未実施。

**PATCH形式の見直し（既存契約維持）**：[RFC 5789 §2](https://www.rfc-editor.org/rfc/rfc5789.html#section-2)の部分更新・原子性に従い、[行属性のPATCHと無変更](common/concurrency.md#行属性のpatchと無変更)と機能別契約のJSON形式（application/json）を維持する。[RFC 7396 §2](https://www.rfc-editor.org/rfc/rfc7396.html#section-2)のJSON Merge Patchはnullによるメンバー削除・配列全体の置換を基本とするため、明示nullを未設定値として保持する行属性や、残高・支払メモの変更分一括処理に適さない。RFC 6902のJSON Patchも導入しない。必須revision、項目の省略と明示nullの区別、項目単位の認可、既存の検証順・無変更判定・版照合・全件の原子性を維持する。標準JSON処理と型付き入力を優先し、汎用パッチ処理基盤を追加しない。実装の全経路照合・実行検証は未実施。

**マスタの共通契約**：既存の確定契約を[マスタの共通業務制約](common/validation.md#マスタの共通業務制約)と[マスタと家計簿一覧の変更・並び順](common/concurrency.md#マスタと家計簿一覧の変更並び順)へ集約。新しい業務仕様は追加しない。個別の同名判定範囲・参照元・権限・固有属性・応答・再送・実装差分は機能別契約と既存台帳記載を維持する。

**カーソル共通契約（DEC-454）**：検索語の条件照合は検索処理と同じ正規化済み条件を使用し、省略／空文字を同値とする。検索語の空白保持・濁点の非除去、異なる検索条件の拒否、他機能・他家計簿への流用防止は維持し、[ページング](common/pagination.md)に集約。保護方式は[API構成](../../architecture-api.md#一覧カーソルの保護)。現行レシート・振替のData Protection・SHA-256・機能別purposeを確認済み。月指定のcursor拒否を400 invalid_inputへ揃える変更は既存台帳のとおり未対応。残高の実装を含め、UUID表記差・クエリ順・検索語の同値表記（全半角・かな種・英字大小文字）・省略／空文字の受理、空白のみと空文字・異なる検索語の不一致、別機能／家計簿・改ざん・永続鍵・境界行削除・認可・月指定拒否を検証する。実行テスト未実施。

**読取整合性（DEC-399）**：正本は[読取整合性](common/concurrency.md#読取整合性)。全業務APIで1応答のDB取得結果を同じスナップショットに揃え、単一SQLで十分な場合は追加の読取トランザクションを設けない。複数SQLが必要な場合は同じ読取トランザクションを使用し、通信完了まで保持しない。既存のInLedgerAsync・マスタ一覧と順序版・レシート詳細・履歴自動補完・新規残高関連APIの実装を照合し、認可の重複確認を除去する既存確定差分と合わせて、並行更新時の応答整合性・取得障害時の非公開・ページ間の独立・通信前のトランザクション解放・書込応答との区別を検証する。必要な範囲だけ変更し、共通の書込原子性・認可・再送を維持する。実装の全件照合・実行テストは未実施。

**Clientの再送・通信失敗（DEC-400）**：正本は[Clientの再送・通信失敗](common/retries.md#clientの再送通信失敗)。全業務APIの通信失敗・429・503の自動再試行を行わず、明示再試行とする。通常の先読み・自動補完・既存認証復帰や権限再確認は維持する。Clientの送信境界・各Workspace・画面の再試行経路を照合し、通信断・タイムアウト・送信後取消・不正応答・429・503、結果不明要求のID／版／内容の維持、同一再送、要求IDを持たない操作の個別復旧、確定エラー後の再送、401／403／404／409／422の処理、読取条件変更・連続操作・重複送信防止を検証する。個別の入力保護・復帰・保持寿命は既存画面契約を維持する。実装全件照合・実行テストは未実施。

**検索用正規化の共通化**：既存確定契約を[検索用正規化](common/validation.md#検索用正規化)に集約し、レシート・振替の一覧／履歴候補／自動補完から参照する。検索語の空白保持、独自文字数上限なし、元文字列の完全一致・重複除去・空候補除外、ページング前の条件適用、保存・再送の照合との分離を維持する。カーソル照合はDEC-454に従い検索用正規化を共有する。現行のReceiptSearchText.Normalizeを確認済み。振替への共通方式適用・旧履歴クエリ100文字制限・空候補除外などの既存実装差分は各台帳記載に従う。新規業務仕様は追加しない。実行テスト未実施。

**要求IDの不一致再使用（DEC-445）**：正本は[共通再送](common/retries.md#要求の識別再送)・[業務エラー](common/errors.md#共通エラーコード)・[認証アカウント](auth/accounts.md#作成再送と招待管理)。成功記録のある要求IDの不一致再使用は422とし、業務エラーのtypeは `https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#request_conflict` を維持する。認証側は既存の安全な説明とHTTP状態による分岐を維持する。RFC 9110 §15.5.21およびIETF Idempotency-Key草案の分類を参考とする。API・Client・Web・テストの409依存箇所を照合し、異なる操作者・操作・対象・正規化済み内容、既存の認可・同一成功再送・原子性・元要求情報の非開示・結果不明要求の保持を検証する。その他の409・保存・保持期間は変更しない。全経路の実装照合・実行検証は未実施。

**要求IDのヘッダー化（DEC-446）**：正本は[Idempotency-Keyヘッダー](common/retries.md#idempotency-keyヘッダー)。再送対象の9業務機能と認証アカウント作成POSTで、要求IDをJSON・クエリではなくHTTPヘッダーに指定する。IETF草案の単一Structured Field Stringを使用し、標準ヘッダー取得・Guid解析を優先する。認証・基本権限・JSON共通検証と段階4の入力検証、欠落／複数値／不正構文／空UUID、`errors` のキー `Idempotency-Key`、同値UUID・同一成功再送・422の不一致再使用・同時再送・書込原子性・Client／Webの送信処理を検証する。成功記録の物理保存、保持期間、対象操作、認可、応答契約は維持する。全経路の実装照合・実行検証は未実施。

**要求IDの生成・新規操作（DEC-401）**：正本は[要求の識別・再送](common/retries.md#要求の識別再送)。再送対象9機能の新規操作ではClientがUUID v4を生成し、確定エラー修正後の新規操作でも新しいIDを使用する。結果不明時の同一要求ID・対象・版・内容（個別契約で必要な配列順を含む）の保持と明示再送を維持。APIのUUID受理形式・成功記録の保持・個別の再送同一性・認可・成功応答は変更しない。Client／画面の要求ID生成・確定拒否後の修正・結果不明時の再送・後続拒否応答・認証復帰・重複操作を照合し検証する。実装全件照合・実行テストは未実施。

**不存在時のエラー分類**：既存確定仕様を[対象・参照先・検索条件の不存在](common/errors.md#対象参照先検索条件の不存在)に整理。操作対象404、入力参照先400、単なる絞り込み条件は0件応答とする。支払メモの対象支払方法、所有者別順PUTの対象人物、レシートの既存子IDは操作対象。認可の優先順位、実在確認を省略する入力、版競合、成功再送、招待、マスタ不整合等の個別契約を維持。HTTP状態・問題種別・field・latestの意味を維持。実装照合・実行テストは未実施。

**本文不要操作・Decimal文字列（DEC-403・440・442）**：本文不要の認証・業務APIではClientは本文を送信せず、APIは本文を操作入力として使用しない。非空本文のみを理由とする拒否・独自読み捨ては不要とし、Kestrelの標準処理を優先する。DELETEはDEC-422のクエリ契約に従う。本文なし・0バイト・`{}`・`null`・空白・非JSON・サイズ不明の本文で、HTTP境界の制限を満たす場合に操作・認可・再送結果が本文に依存しないこと、サイズ上限・圧縮拒否・認証／認可の既存契約を検証する。Decimal文字列は同値の入力表記を許容し、応答は標準十進表記とする。出力専用の末尾ゼロ除去を不要とし、標準の数値文字列出力を優先する。入力の厳密な表現可能性検証と要求ハッシュの既存互換性は維持する。レシート・税率履歴のAPI／Clientで先頭符号・前ゼロ・小数点のみの不正値・指数・空白・JSON数値・表現不能値・負のゼロ・小数末尾ゼロ・`null`、正確な数値の保持・再送／無変更判定・版競合との優先順位を照合し検証する。正本は[JSON・クエリ](common/validation.md#jsonクエリ)・[数値](common/validation.md#数値)。実装照合・実行テスト未実施。

**ClientのHTTP境界エラー・JSON文字コード（DEC-406・DEC-408）**：正本は[共通再送](common/retries.md#clientの再送通信失敗)・[JSON・クエリ](common/validation.md#jsonクエリ)。圧縮データ不正400・413・415の通知、自動再送／非圧縮への自動切替なし、認証状態・入力保持、業務JSON本文のない拒否、過去の結果不明要求との区別を検証する。BOMなしUTF-8の要求・応答、charset省略／UTF-8／他の文字コード、BOM・不正UTF-8・置換なし、展開後の検証、段階4の400（項目特定不要・latest省略）、応答異常時の結果不明処理をAPI／Clientで照合する。認証・業務APIとも[RFC 8259 §§8.1–8.2](https://www.rfc-editor.org/rfc/rfc8259.html#section-8)のUTF-8・送信BOM禁止と既存の受信BOM拒否を維持する。`System.Text.Json` と厳密な `UTF8Encoding` 等の標準機能を優先し、標準処理で保証できない箇所のみ追加検証する。キー・値・入れ子・未使用項目も含む不正UTF-8／不正Unicodeの拒否、置換なし、認証固有の応答・検証順序を確認する。全経路の置換可能性・実行テスト未検証。旧保存空文字、成功応答形式、候補検索、競合認可、ID生成の共通化は既存契約の移記であり、新規実装要件は追加しない。

**HTTP境界・応答処理の補足（DEC-409〜415）**：正本は[HTTP圧縮](common/http.md#http本文の圧縮)・[JSON・クエリ](common/validation.md#jsonクエリ)・[共通エラー本文](common/errors.md#業務エラー本文)・[Clientの再送・通信失敗](common/retries.md#clientの再送通信失敗)。圧縮データ不正の本文なし400と正常な業務400・不正な400応答の識別、認証／回数制限／要求圧縮／本文上限等の境界拒否、業務エラー、本文なし成功、Accept-Encodingの標準動作（DEC-448）、Clientのzstd/identity指定、想定外HTTPエラー・未定義の成功状態・不正JSON／展開失敗時の入力保持と結果不明・同一再送を検証する。本文不要操作で既知／不明長の本文を操作に使用しないこと（DEC-442）、既存HTTP境界の維持、JSON成功のapplication/json・Problem Detailsのapplication/problem+json、charset、圧縮時のContent-Type保持、正しいUnicodeエスケープ・絵文字・単独／不正サロゲート（キー・値、入れ子を含む）の段階4拒否と置換なし、応答異常を検証する。独自JSONパーサー・独自ヘッダー・新規エラーコード・GET専用本文上限は追加しない。機能別の業務契約は維持する。APIの圧縮・形式選択の検証は上記の実装記録を参照。本文不要操作の新契約を含む差分は実装照合・実行テスト未実施。

**401の認証ヘッダー（DEC-416）**：正本は[認証共通契約](auth/security.md#401応答の認証ヘッダー)。現行 `DesktopTokenHandler.HandleChallengeAsync` は一律 `Bearer` を返し、`SessionCookieEvents.RedirectToLogin` と `PasskeyWeb` の認証失敗による早期401経路はヘッダーを付けていない。Cookie・Bearer両対応の保護APIで、認証情報なし・Cookie失効・無効／期限切れ／失効Bearerの401、認証DB障害503、権限不足403、Cookieへのフォールバック禁止、本文省略時のヘッダー維持、既存Clientの認証復帰を照合・検証する。Cookie専用経路・OAuth固有応答は対象外。コード照合は上記経路のみ、実行テスト未実施。

**405のAllowヘッダー（DEC-417）**：正本は[共通HTTP境界・認可](common/http.md#共通http境界認可)。現行 `PasskeyWeb` は標準の `UseRouting` を使用し、振替APIテストに未対応メソッドの405・非変更確認がある。標準ルーティングの405に正しい `Allow` が付くこと、既存の認証・認可・404・非変更が維持されることを確認する。現行のヘッダー出力・全経路の照合・実行テストは未確認。独自メソッド管理や業務エラーコードは追加しない。

**作成成功のLocation（DEC-418）**：正本は[共通HTTP契約](common/http.md#作成成功のlocation)・[家計簿API第5節](features/ledgers.md#5-成功応答識別と並び順)。現行 `LedgerEndpoints` は初回作成で `Results.Created` に個別URLを指定しており、再送は `Results.Ok`。既存ヘッダーを維持し、家計簿一覧JSONへの応答変更後も新規作成IDとLocationの一致、共通UUID契約の出力形式、個別GETの取得、再送200と非変更を検証する。レシート・振替の既存Location契約も維持する。人物・科目・支払方法・招待への個別GET追加は不要。実行テスト未実施。

**要求Content-Type（DEC-419・437・468・473）**：正本は[共通入力・検証](common/validation.md#jsonクエリ)。現行 `LedgerApiSupport`・`ReceiptPayload` の `HasJsonContentType` は `+json` も受理し、不適合時に入力エラーを返す。業務APIのJSON本文をapplication/jsonに限定し、欠落・他のメディアタイプは415、既存の文字エンコーディング不正は400とする。既存の圧縮境界・本文不要操作・認証固有の契約を維持する。認証・業務APIとも標準のHTTPメディアタイプ／charset解析機能を優先し、現行のapplication/json限定・欠落／未対応415・文字エンコーディング不正400を維持する。標準の `HasJsonContentType` のみでは +json も許容するため、必要な許可条件は残す。OAuthフォーム・WebAuthn標準オブジェクトの固有契約には独自検証を機械的に適用しない。全業務書込・認証独自JSONの受付処理、Clientの415通知、非変更を照合・検証する。現行コード照合は上記箇所のみ、全経路の置換可能性・実行テスト未検証。

**415のAccept-Encoding（DEC-420）**：正本は[HTTP本文の圧縮](common/http.md#本文上限と拒否)。HTTP圧縮実装時に、未対応・多重圧縮と圧縮対象外の415で要求の受理可能形式を通知し、Content-Type不適合の415には付与しないことを検証する。本文省略時の通知、DEC-482の境界エラー相互の優先順位、Clientの自動再送・自動切替禁止を維持する。圧縮理由の415のヘッダーを実装し、対象内外・多重圧縮およびContent-Type不適合との区別をHTTPテストで検証する。

**429・503のRetry-After（DEC-421）**：正本は[共通HTTP契約](common/http.md#retry-after)・[共通再送](common/retries.md#clientの再送通信失敗)。現行 `LedgerRateLimits` は標準の固定窓リミッターを使うが、Retry-After付与処理は当該コードにない。標準の拒否時メタデータを利用し、書込・参照の独立した枠で残り秒数の切り上げ、429の本文省略時の付与、保存先・認証DB障害503での非付与、既存の制限・非変更・明示再試行を検証する。DEC-465により[認証共通契約](auth/security.md#retry-after)にも適用する。現行 `AuthenticationAttemptLimiter` の拒否時は429のみであり、`SelfRegistrationEndpoints.Boundary` の追加枠拒否も同様。DEC-455の標準固定窓への置換と合わせ、拒否した `RateLimitLease` の `MetadataName.RetryAfter` 等の標準メタデータを用いて非負秒数（端数切り上げ）を付与する。独自の時刻計算・新規カウンターは追加しない。認証共通20回／分、自己登録開始5回／10分、OAuth認可・交換の早期拒否、独立枠・既存計数順序、本文なしでもヘッダー付与、チャレンジ容量429・保存先障害503では非付与、チャレンジ非消費・DB非変更、Client自動再送なしを検証する。コード照合は上記経路のみ、実行テスト未実施。

**DELETE要求のクエリ化（DEC-422）**：正本は[共通入力・検証](common/validation.md#delete要求)および対象7機能別API。現行の `LedgerManagementEndpoints`・`ReceiptEndpoints`・`TransferEndpoints` は削除の入力をJSON本文から読み取る。API・Clientの対象経路をクエリ指定へ揃え、本文を操作入力に用いない。家計簿DELETEは未実装。認可・クエリの段階4・本人除外禁止の優先順位・UUID同値・版競合・同一成功再送・異内容再送・非変更・応答圧縮の独立性を検証する。招待取消DELETE・認証固有契約・DBの再送記録は維持。全実装照合・実行テスト未実施。

**家計簿招待トークンの保存保護（DEC-426〜432）**：正本は[DB保存構成](../../ledger-core-schema.md#ledger-invitations-storage)。現行の平文 `token` をSHA-256の `token_hash` に置き換え、平文・復元可能な暗号文を保存しない。発行時のみリンクを返し、再コピーは廃止する。旧招待の取消と新規発行を原子的に行う再発行、同一成功要求の再送による二重発行防止とURL非返却を利用者確認済み。再発行は既存の発行POSTへの任意の `replaceInvitationId`（UUID）追加で行い、他の招待を変更しない。既存の要求ID再送管理を利用し、再発行対象を要求同一性に含める。再発行対象は有効招待のみ。不存在・他家計簿は404、使用済み・取消済み・期限切れは既存の状態別409とする。同一成功要求の再送照合は旧招待の状態検証に先行する。API正本は[招待API](features/invitations.md)。一覧GET・取消DELETEは `invitations` のみ、発行POSTは `invitations`・`invitationId`・`url` を返し、URLは初回201のみ、同一成功要求の再送200はnull。一覧要素からURLを除く。[画面正本](../../ledger-invitations.md#winui-3の招待管理画面)に従い、初回発行・再発行成功時のみURL表示用ContentDialogを開き、明示コピー・閉じる操作と閉じた後のURL破棄、一覧の再発行・取消、旧リンク失効の事前確認を検証する。結果不明時は同じ要求ID・対象で明示再送し、200・url=nullなら一覧を更新しURL取得不能を通知する。発行済み招待を利用者が指定して再発行し、自動再発行・専用復旧画面・URL再表示を行わないことを検証する。ハッシュによる照合・一意制約、秘密値非保存、期限・取消・使用済み・権限、発行／再発行と成功記録の原子性を検証する。正式リリース前のMigration不要方針とアカウント登録招待の契約は維持する。実装・実行テスト未実施。

**招待トークンの生成・ハッシュ共通化（DEC-461）**：`AdminProvisioningService` と `InvitationManagement` の乱数生成・パディングなしBase64URL符号化、および認証招待のSHA-256計算と家計簿招待のハッシュ保存／照合（上記確定契約）を最小限の共通処理に集約する。標準 `RandomNumberGenerator.GetBytes(32)`・`WebEncoders.Base64UrlEncode`・`SHA256.HashData` を使用し、トークン文字列のUTF-8バイトを変換・トリムせずにハッシュ化する。認証招待の発行・検証経路と家計簿招待の発行・preview・acceptの経路を照合し、形式・一致／不一致、用途分離、期限、取消・再発行、単回消費、保存の原子性、秘密値非保存・非開示を既存契約に従って検証する。用途別のDB・管理処理は分離したままとし、Identityの保護トークンや追加ライブラリへの置換は行わない。API外部契約は変更しない。コード変更・実行検証未実施。

## 4. 共通契約の整理結果

共通契約は次の6文書を正本とする。機能固有の条件・応答・例外は各機能別APIに残す。認証・アカウント管理APIの固有契約とDB・画面の責務は既存の各正本に従う。

| 正本 | 対象 |
| --- | --- |
| [HTTP境界・認可](common/http.md) | 認証・認可・回数制限・圧縮・通信制限 |
| [入力・検証](common/validation.md) | UUID・日付日時・数値・JSON・クエリ・検証順・フリーテキスト・マスタ制約・検索用正規化 |
| [エラー](common/errors.md) | 共通エラー本文・コード・HTTP状態 |
| [ページング](common/pagination.md) | 全期間の継続取得・カーソル |
| [更新版・原子性](common/concurrency.md) | 行版・順序版・無変更・書込の原子性・読取整合性 |
| [再送](common/retries.md) | 要求同一性・成功記録・Clientの明示再試行 |

## 5. 既存の重複と整理先

| 既存文書 | API契約として移行する項目 |
| --- | --- |
| [旧参加者API](../../ledger-person-api-contract.md) | 参加者3操作は[正本](features/members.md)へ移行済み。旧文書は参照案内 |
| [人物の画面仕様](../../ledger-persons.md) | APIの名前・期間・削除制限・権限は[正本](features/persons.md)を参照し、本書は画面・後続業務の判断を維持 |
| [人物の競合](../../ledger-person-conflicts.md) | 画面の競合・権限喪失・再送時の動作。API契約は[人物API](features/persons.md)・[参加者API](features/members.md)・[家計簿API](features/ledgers.md)を参照 |
| [家計簿DB・モデル](../../ledger-core-schema.md) | 科目APIは[正本](features/categories.md)、支払方法APIは[正本](features/payment-methods.md)へ移行済み。税率履歴APIも[正本](features/tax-rates.md)へ移行済み。物理DB・管理画面は既存正本に残す |
| [家計簿招待](../../ledger-invitations.md) | 招待5操作は[正本](features/invitations.md)へ移行済み。画面は既存文書、招待テーブルは[DB正本](../../ledger-core-schema.md#ledger-invitations-storage)を参照 |
| [旧レシートAPI](../../ledger-receipt-api.md) | [正本](features/receipts.md)へ移行済み。旧見出しは参照案内、計算は計算契約 |
| [履歴候補画面](../../ledger-receipt-suggestions.md) | [履歴API](features/receipt-history.md)へ移行済み。候補入力・自動補完の画面操作を維持 |
| [旧振替API](../../ledger-transfer-api.md) | [振替API](features/transfers.md)・[振替履歴API](features/transfer-history.md)へ移行済み。旧見出しは参照案内 |
| [旧残高API](../../ledger-balance-api.md) | [残高API](features/balances.md)・[推算残高API](features/balance-estimates.md)へ移行。旧見出しは参照案内 |

## 6. 機能単位の移行

1. 既存正本と現行API実装・APIテストを照合し、メソッド・パス・要求・応答・制約・権限・エラー・更新版・再送・原子性の欠落を探す。確定/提案/未決定、実装/未実装を分ける。
2. 機能別正本に確定した最終API契約だけを整理する。共通の外部契約はリンクし、推測で新しい値や規則を追加しない。現行との差分や実装状況は本台帳へ記載する。
3. 旧文書の節と新文書の節との対応を確認し、未移行の契約や食い違いを台帳に記録する。正本のレビューでは、確定事項の欠落・意味の変更・重複・旧仕様や実装状況の混入・参照切れがないことを確認する。
4. 承認後に**対象機能の正本だけ切り替える**。[文書INDEX](../../INDEX.md)の契約参照先を更新し、旧文書の当該API契約の重複を案内に置き換える。
5. 第3節の文書移行列を更新する。実装状況は実際のAPI実装と確定契約の差分が変わった場合だけ更新する。API/DBの実装変更を伴わない文書整理では、ビルドやAPIテストの未実施を未実施と報告する。

**家計簿API**（8操作）、**人物API・科目API・支払方法API**（GET/POST/PATCH/DELETE・順序PUT）、**共通税区分・税率履歴API**（全件GET）は移行済み。**参加者API**（3操作）、**招待・参加受諾API**（5操作）、**レシートAPI**（5操作）、**レシート履歴API**（2操作）、**振替API**（5操作）、**振替履歴API**（2操作）、**残高API**（GETの2モード・PATCH）、**推算残高API**（一括GET）、**支払メモAPI**（GET・一括PATCH）も移行済み。共通業務API契約は第4節の6正本へ移行済み。認証固有契約は[認証APIの6正本](#auth-api)へ移行済み。物理DBは[認証DB](../../auth-db.md)を参照する。


### 共通契約の文書整理で維持する未確定事項

- 全体のアカウント停止と家計簿管理者保護の関係、緊急時の家計簿管理者復旧は別途具体化する。既存の全失効コマンドに家計簿参照を追加しない。
- 認証アカウント作成用 `auth_account_creation_requests` との統合は未決定であり、今回の業務再送契約の対象外。共通化による認証から家計簿への依存は作らない。
- 再送記録の有限保持への変更は未決定。記録が増える場合は保証期間・期限後の要求の扱いと併せて再評価する。現在の無期限保持は維持する。
