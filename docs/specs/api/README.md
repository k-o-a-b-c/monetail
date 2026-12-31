# API契約の機能別整理・実装台帳

**対象：サーバーAPI。** 機能別にAPI契約の参照先・文書移行状況・実装状況・確定仕様との未対応差分を管理する。

**本書はAPIの実装状況・文書移行の台帳であり、外部契約の正本ではない。** API仕様は第3節の参照先、WinUIの実装状況は[画面台帳](../winui/screen-inventory.md)、開発の優先順位は[ロードマップ](../../INDEX.md#ロードマップ)、検証・CIは[テスト台帳](../../../tests/README.md)で管理する。

**確定契約との差分**は第3節の機能別・共通実装台帳を参照する。新しいJSON契約と現行実装を混同しない。

## 1. API仕様書の記載範囲

- HTTPメソッド・パス・クエリ・ヘッダー、認証と認可、リクエスト・レスポンスのJSON、ステータスコード・エラーコード。
- 入力値の制約、業務ルール、検索・並び順・計算、保存の原子性、更新版照合、再送の保証など**APIが受け付け、返し、保証する内容**。技術に依存しない規則を[業務仕様](../business/README.md)へ移行した場合はその正本を参照し、API固有の表現・検証順序・失敗応答・保証を維持する。未移行の規則は既存正本に残す。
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
  README.md                    # 仕様・実装台帳の入口
  implementation/              # 実装差分・検証事項の分割台帳（外部契約ではない）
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
    cash-flow.md               # 年次収支集計API（正本）
    ...                        # 機能の移行時だけ追加
```

共通契約は[HTTP境界・認可](common/http.md)、[入力・検証](common/validation.md)、[エラー](common/errors.md)、[ページング](common/pagination.md)、[更新版・原子性](common/concurrency.md)、[再送](common/retries.md)を正本とする。物理保存は[共通再送DB](../db/features/operations.md)、認証固有契約は下記の正本に従う。存在しないファイルへのリンクは作らない。機能の契約が短ければ1ファイルとし、メソッド単位・DTO単位・実装クラス単位で機械的に分割しない。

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

[認証DB](../db/README.md#認証db)、[Windows Client](../../architecture/windows-authentication.md)、[Web画面](../web/README.md)、[運用CLIと配備](../../deployment/api-operations.md)をそれぞれ正本とする。認証は業務から独立し、[フリーテキストの正規化](common/validation.md#正規化と文字数)など参照を明示した契約だけを共用する。

## 3. 機能別の実装状況・契約参照先

**実装時の参照順**：第2節の共通・認証正本と対象機能の正本 → 下表の対象機能の実装台帳 → 共通差分の必要箇所 → 対応するDB・画面正本・テスト。DEC-438〜487の横断変更は[HTTP境界・通信](implementation/http.md)・[JSON・業務契約・再送](implementation/contracts.md)を参照する。決定経緯は[決定履歴](../../history/decisions.md)にあり、実装・検証済みとは扱わない。DB初期化・Migrationの運用境界は[DB初期化](../../deployment/api-operations.md#db初期化登録復旧コマンド)に従う。

**判定基準（APIのみ）**：実装済み＝対象範囲の確定API契約に対応するコードがある。一部実装済み＝実装済みのAPIがあり、確定契約への未対応部分が残る。未実装＝対象APIがない。未決定の仕様を実装済みと数えず、文書移行・WinUI接続・運用環境での検証とは区別する。状態は現行コード・関連テストと確定契約を照合して判断する。

| API機能 | API実装状況 | 実装台帳・検証事項 | 契約の参照先 |
| --- | --- | --- | --- |
| 認証・セッション・パスキー・OAuth | 一部実装済み | [認証・全体アカウント管理](implementation/auth.md) | [認証API](#auth-api) |
| 全体アカウント管理 | 実装済み | [認証・全体アカウント管理](implementation/auth.md) | [管理API](auth/accounts.md) |
| 家計簿 | 一部実装済み | [家計簿・参加者・招待](implementation/ledger-management.md) | [家計簿API](features/ledgers.md)、[DB](../db/features/ledgers.md) |
| 人物 | 一部実装済み | [人物・科目・支払方法・共通税率](implementation/masters.md) | [人物API](features/persons.md)、[人物の画面仕様](../winui/features/persons.md)、[DB](../db/features/persons.md)、[共通再送](common/retries.md) |
| 参加者・人物対応 | 一部実装済み | [家計簿・参加者・招待](implementation/ledger-management.md) | [参加者API](features/members.md)、[参加者管理](../winui/features/members.md)、[DB](../db/features/members.md) |
| 招待・参加受諾 | 一部実装済み | [家計簿・参加者・招待](implementation/ledger-management.md) | [招待API](features/invitations.md)、[WinUIの招待管理](../winui/features/invitations.md)、[Webの参加確認](../web/features/ledger-invitations.md)、[DB](../db/features/invitations.md) |
| 科目 | 一部実装済み | [人物・科目・支払方法・共通税率](implementation/masters.md) | [科目API](features/categories.md)、[DB](../db/features/categories.md)、[管理画面](../winui/features/categories.md) |
| 支払方法 | CRUD・所有者別順序・評価額属性を実装。残高・評価額記録との整合を同一トランザクションで検証 | [人物・科目・支払方法・共通税率](implementation/masters.md) | [支払方法API](features/payment-methods.md)、[DB](../db/features/payment-methods.md)、[管理画面](../winui/features/payment-methods.md)、[共通再送](common/retries.md) |
| 共通税区分・税率履歴 | 全履歴GET実装済み | [人物・科目・支払方法・共通税率](implementation/masters.md) | [共通税区分・税率履歴API](features/tax-rates.md)、[DB](../db/features/tax-rates.md)、[同期CLI](../../deployment/api-operations.md#税率履歴の全履歴同期cli)、[Clientキャッシュ](../../architecture/winui.md#共通税率履歴キャッシュ) |
| レシート | 月指定全件・全期間100件単位で一覧を取得。詳細・書込は一部実装済み | [レシート・振替・履歴候補](implementation/transactions.md) | [レシートAPI](features/receipts.md)、[DB](../db/features/receipts.md)、[画面](../winui/features/receipts.md) |
| レシート履歴候補・自動補完 | 一部実装済み | [レシート・振替・履歴候補](implementation/transactions.md) | [履歴API](features/receipt-history.md)、[候補画面](../winui/features/receipt-history.md) |
| 振替 | 一覧・詳細・書込の5操作を実装。Windowsの応答受信・展開上限を適用 | [レシート・振替・履歴候補](implementation/transactions.md) | [振替API](features/transfers.md)、[DB](../db/features/transfers.md) |
| 振替履歴 | 候補・自動補完の2 GETとWindowsの共通受信を実装済み | [レシート・振替・履歴候補](implementation/transactions.md) | [振替履歴API](features/transfer-history.md) |
| 残高 | 月・日付・全期間GET、変更行の一括PATCH、再送を実装 | [残高・推算残高・支払メモ](implementation/balances.md) | [残高API](features/balances.md)、[残高DB](../db/features/balances.md)、[残高画面](../winui/features/balances.md) |
| 推算残高 | 日付指定の一括GETを実装 | [残高・推算残高・支払メモ](implementation/balances.md) | [推算残高API](features/balance-estimates.md)、[残高DB](../db/features/balances.md)、[残高画面](../winui/features/balances.md) |
| 支払メモ | 全件GET・変更分一括PATCH・現在一覧の再送応答を実装 | [残高・推算残高・支払メモ](implementation/balances.md) | [支払メモAPI](features/payment-memos.md)、[支払メモDB](../db/features/payment-memos.md)、[支払メモ画面](../winui/features/payment-memos.md) |
| 集計・分析 | 年次収支集計を実装。科目別・残高集計と内訳は未実装 | [後続の設計事項](#集計分析の未決定事項) | [収支集計API](features/cash-flow.md)、[業務仕様](../business/features/analytics.md)、[画面](../winui/features/analytics.md#画面切替dec-285) |
| ポイント | 未実装 | ポイント設定・取引。採用範囲・API詳細は後続設計 | [ロードマップ](../../INDEX.md#ロードマップ) |

**更新ルール**：API契約または実装の変更で状態／未対応差分が変わるとき、同じPRで該当する分割台帳と、状態等が変わる場合は本表の該当行だけを更新する。実装済みの判定はコードと必要なテストを確認し、未確認事項を完了扱いしない。検証件数・実行ログはテスト台帳で管理し、重複転記しない。


### 業務APIの横断照合（A-14）

- A-13までの機能別正本14件のメソッド・パスを、業務Endpointのルート登録と照合した。51操作で過不足なし。これは登録経路の照合で、全経路・全入力についての仕様適合宣言ではない。
- 認証受付・所属確認と書込トランザクションを[HTTP台帳](implementation/http.md)、再送・版照合・列挙値の受付を[共通契約台帳](implementation/contracts.md)で確認。科目の収支区分とレシート周期で未対応だった定義名の大小文字を修正した。家計簿とマスタの削除・期間変更に対する残高・支払メモの参照制限は[機能台帳](implementation/balances.md)、並び替えと行属性のEF更新条件は[DB台帳](../db/implementation/business.md#更新版順序版の生成と照合)を参照する。
- [構成上の境界](../../architecture/api.md#apiの責務と依存)：認証・業務・Domainは別の責務。家計簿配下のサービスは依然として複数機能のpartialで、ファイル分割を機能別サービスへの移行完了とは扱わない。この照合のためにサービス・トランザクションを作り直してはいない。

### 共通の実装差分

| 台帳 | 対象 |
| --- | --- |
| [HTTP境界・通信](implementation/http.md) | 認証認可・圧縮・Content-Type・回数制限・通知ヘッダー・通信上限・リソース消費 |
| [JSON・業務契約・再送](implementation/contracts.md) | UUID・日時・数値・JSON・Problem Details・検証順・カーソル・排他・原子性・再送・Client検証 |

### 集計・分析の未決定事項

- 科目別・残高集計の取得単位・要求／応答・権限、各集計の詳細条件と、業務仕様で未確定の金額範囲・丸め・0件の表現は後続設計。[1人分の期間参考額](../business/features/analytics.md#1人分の期間参考額)の按分・最終丸めは業務仕様に従う。[1人分の個別グループ参考額](../business/features/receipts.md#合算丸め境界)の円表示額もDomainのみ実装。内訳の取得対象・画面表示・0件時の扱いは別に設計する。
- [収支集計の区分・税端数・期間合計と0件／範囲](../business/features/analytics.md#収支集計の収入支出差引)は[年次収支集計API](features/cash-flow.md)に接続済み。[通常の科目別金額](../business/features/analytics.md#通常の科目別金額)と[全科目の計](../business/features/analytics.md#科目別表の全科目の計)もDomainのみ実装。対象科目の選定、取得と表示は後続。
- [月末の実残高・推算・評価額の選択、前年比の共通比較月と前年12月基準](../business/features/analytics.md#残高集計の参照値)、[月別・前年比合計の欠測・0件・金額範囲](../business/features/analytics.md#残高表の合計と金額範囲)は確定。対象支払方法の詳細範囲、取得・一括集約方法、未終了月の月次表示、応答での欠測理由・USD換算は後続設計。
- 内訳対象セルの範囲、内訳API・条件の受渡し・取得単位、画面への復帰時の選択／スクロールは後続設計。旧版の観察は[比較資料](../../migration/feature-comparison.md)・[旧計算契約](../../legacy/calculation-contract.md#4-人別分類集計)を参照し、そのまま新版の確定契約とは扱わない。

### 共通契約の文書整理で維持する未確定事項

- 紛失・復元等の緊急復旧中は、ログイン可能な家計簿管理者が一時的に0人でもよい（既存の確定方針）。全体のアカウント停止と家計簿管理者保護の関係、緊急時の家計簿管理者復旧の具体的な方法は別途確定する。既存の全失効コマンドに家計簿参照を追加しない。通常の参加者の降格・除外は[参加者API](features/members.md)、家計簿自体の削除は[家計簿API](features/ledgers.md)に従う。
- 認証アカウント作成用 `auth_account_creation_requests` との統合は未決定であり、今回の業務再送契約の対象外。共通化による認証から家計簿への依存は作らない。
- 再送記録の有限保持への変更は未決定。記録が増える場合は保証期間・期限後の要求の扱いと併せて再評価する。現在の無期限保持は維持する。
