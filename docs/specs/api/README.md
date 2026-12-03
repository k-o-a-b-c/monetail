# API契約の機能別整理・実装台帳

**対象：サーバーAPI。** 機能別にAPI契約の参照先・文書移行状況・実装状況・確定仕様との未対応差分を管理する。

**本書はAPIの実装状況・文書移行の台帳であり、外部契約の正本ではない。** API仕様は第3節の参照先、WinUIの実装状況は[画面台帳](../../screen-inventory.md)、開発の優先順位は[ロードマップ](../../07-roadmap.md)、検証・CIは[テスト台帳](../../../tests/README.md)で管理する。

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
    ...                        # 機能の移行時だけ追加
```

共通契約は[HTTP境界・認可](common/http.md)、[入力・検証](common/validation.md)、[エラー](common/errors.md)、[ページング](common/pagination.md)、[更新版・原子性](common/concurrency.md)、[再送](common/retries.md)を正本とする。物理保存は[共通再送DB](../db/features/operations.md)、認証固有契約は下記の正本に従う。旧共通API文書は案内のみを残す。存在しないファイルへのリンクは作らない。機能の契約が短ければ1ファイルとし、メソッド単位・DTO単位・実装クラス単位で機械的に分割しない。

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

[認証DB](../db/README.md#認証db)、[Windows Client](../../auth-windows-oauth.md)、[Web画面](../../ledger-onboarding.md)、[運用CLIと配備](../../42-api-foundation.md)をそれぞれ正本とする。認証は業務から独立し、[フリーテキストの正規化](common/validation.md#正規化と文字数)など参照を明示した契約だけを共用する。

## 3. 機能別の実装状況・契約参照先

**実装時の参照順**：第2節の共通・認証正本と対象機能の正本 → 下表の対象機能の実装台帳 → 共通差分の必要箇所 → 対応するDB・画面正本・テスト。DEC-438〜487の横断変更は[HTTP境界・通信](implementation/http.md)・[JSON・業務契約・再送](implementation/contracts.md)を参照する。決定経緯は[決定履歴](../../13-glossary-decisions.md)にあり、実装・検証済みとは扱わない。DB初期化・Migrationの運用境界は[DB初期化](../../42-api-foundation.md#db初期化登録復旧コマンド)に従う。

**判定基準（APIのみ）**：実装済み＝対象範囲の確定API契約に対応するコードがある。一部実装済み＝実装済みのAPIがあり、確定契約への未対応部分が残る。未実装＝対象APIがない。未決定の仕様を実装済みと数えず、文書移行・WinUI接続・運用環境での検証とは区別する。状態は現行コード・関連テストと確定契約を照合して判断する。

| API機能 | API実装状況 | 実装台帳・検証事項 | 契約の参照先 | 文書移行 |
| --- | --- | --- | --- | --- |
| 認証・セッション・パスキー・OAuth | 一部実装済み | [認証・全体アカウント管理](implementation/auth.md) | [認証API](#auth-api) | 移行済み |
| 全体アカウント管理 | 一部実装済み | [認証・全体アカウント管理](implementation/auth.md) | [管理API](auth/accounts.md) | 移行済み |
| 家計簿 | 一部実装済み | [家計簿・参加者・招待](implementation/ledger-management.md) | [家計簿API](features/ledgers.md)、[DB](../db/features/ledgers.md) | 移行済み |
| 人物 | 一部実装済み | [人物・科目・支払方法・共通税率](implementation/masters.md) | [人物API](features/persons.md)、[人物の画面仕様](../../ledger-persons.md)、[DB](../db/features/persons.md)、[共通再送](common/retries.md) | 移行済み |
| 参加者・人物対応 | 一部実装済み | [家計簿・参加者・招待](implementation/ledger-management.md) | [参加者API](features/members.md)、[参加者管理](../../ledger-participants.md)、[DB](../db/features/members.md) | 移行済み |
| 招待・参加受諾 | 一部実装済み | [家計簿・参加者・招待](implementation/ledger-management.md) | [招待API](features/invitations.md)、[招待画面](../../ledger-invitations.md)、[DB](../db/features/invitations.md) | 移行済み |
| 科目 | 一部実装済み | [人物・科目・支払方法・共通税率](implementation/masters.md) | [科目API](features/categories.md)、[DB](../db/features/categories.md)、[管理画面](../winui/features/category/README.md) | 移行済み |
| 支払方法 | 一部実装済み | [人物・科目・支払方法・共通税率](implementation/masters.md) | [支払方法API](features/payment-methods.md)、[DB](../db/features/payment-methods.md)、[管理画面](../winui/features/payment-method/README.md)、[共通再送](common/retries.md) | 移行済み |
| 共通税区分・税率履歴 | 一部実装済み | [人物・科目・支払方法・共通税率](implementation/masters.md) | [共通税区分・税率履歴API](features/tax-rates.md)、[DB](../db/features/tax-rates.md)、[同期CLI](../../ledger-core-schema.md#税率履歴の全履歴同期clid4-cli実装済み)、[Clientキャッシュ](../../ledger-receipt-ui.md#全家計簿共通の税率履歴キャッシュ方針確定d4-aで実装) | 移行済み |
| レシート | 一部実装済み | [レシート・振替・履歴候補](implementation/transactions.md) | [レシートAPI](features/receipts.md)、[DB](../db/features/receipts.md)、[画面](../../ledger-receipt-ui.md) | 移行済み |
| レシート履歴候補・自動補完 | 一部実装済み | [レシート・振替・履歴候補](implementation/transactions.md) | [履歴API](features/receipt-history.md)、[候補画面](../../ledger-receipt-suggestions.md) | 移行済み |
| 振替 | 一部実装済み | [レシート・振替・履歴候補](implementation/transactions.md) | [振替API](features/transfers.md)、[DB](../db/features/transfers.md) | 移行済み |
| 振替履歴 | 一部実装済み | [レシート・振替・履歴候補](implementation/transactions.md) | [振替履歴API](features/transfer-history.md) | 移行済み |
| 残高 | 未実装 | [残高・推算残高・支払メモ](implementation/balances.md) | [残高API](features/balances.md)、[残高DB](../db/features/balances.md)、[残高画面](../../ledger-balance-ui.md) | 移行済み |
| 推算残高 | 未実装 | [残高・推算残高・支払メモ](implementation/balances.md) | [推算残高API](features/balance-estimates.md)、[残高DB](../db/features/balances.md)、[残高画面](../../ledger-balance-ui.md) | 移行済み |
| 支払メモ | 未実装 | [残高・推算残高・支払メモ](implementation/balances.md) | [支払メモAPI](features/payment-memos.md)、[支払メモDB](../db/features/payment-memos.md)、[支払メモ画面](../../ledger-payment-memo-ui.md) | 移行済み |
| 集計・分析 | 未実装 | 科目別・収支・残高の集計と内訳。API詳細は後続設計 | [共通UI](../../../UI_DESIGN.md)、[新旧比較台帳](../../legacy-new-final-parity-matrix.md) | 契約未整理 |
| ポイント | 未実装 | ポイント設定・取引。採用範囲・API詳細は後続設計 | [家計簿DB・モデル](../../ledger-core-schema.md) | 契約未整理 |

**更新ルール**：API契約または実装の変更で状態／未対応差分が変わるとき、同じPRで該当する分割台帳と、状態等が変わる場合は本表の該当行だけを更新する。実装変更がなく文書だけ移行した場合は文書移行列だけを更新する。実装済みの判定はコードと必要なテストを確認し、未確認事項を完了扱いしない。検証件数・実行ログはテスト台帳で管理し、重複転記しない。


### 共通の実装差分

| 台帳 | 対象 |
| --- | --- |
| [HTTP境界・通信](implementation/http.md) | 認証認可・圧縮・Content-Type・回数制限・通知ヘッダー・通信上限・リソース消費 |
| [JSON・業務契約・再送](implementation/contracts.md) | UUID・日時・数値・JSON・Problem Details・検証順・カーソル・排他・原子性・再送・Client検証 |

### 旧見出しの参照先

<a id="auth-implementation"></a>
- [認証・全体アカウント管理の実装台帳](implementation/auth.md#auth-implementation)
<a id="認証全体アカウント管理の実装台帳"></a>
- [認証・全体アカウント管理の実装台帳](implementation/auth.md#認証全体アカウント管理の実装台帳)
<a id="認証仕様の外部標準との照合"></a>
- [認証仕様の外部標準との照合](implementation/auth.md#認証仕様の外部標準との照合)
<a id="参加者apiの未対応差分"></a>
- [参加者APIの未対応差分](implementation/ledger-management.md#参加者apiの未対応差分)
<a id="招待参加受諾apiの未対応差分"></a>
- [招待・参加受諾APIの未対応差分](implementation/ledger-management.md#招待参加受諾apiの未対応差分)
<a id="家計簿apiの未対応差分"></a>
- [家計簿APIの未対応差分](implementation/ledger-management.md#家計簿apiの未対応差分)
<a id="マスタapiの配列順と表示順値の責務"></a>
- [マスタAPIの配列順と表示順値の責務](implementation/masters.md#マスタapiの配列順と表示順値の責務)
<a id="振替api振替履歴apiの未対応差分"></a>
- [振替API・振替履歴APIの未対応差分](implementation/transactions.md#振替api振替履歴apiの未対応差分)
<a id="残高推算残高の実装工程と検証"></a>
- [残高・推算残高の実装工程と検証](implementation/balances.md#残高推算残高の実装工程と検証)
<a id="支払メモの実装工程と検証"></a>
- [支払メモの実装工程と検証](implementation/balances.md#支払メモの実装工程と検証)

## 4. 共通契約の整理結果

共通契約の6正本は[第2節](#2-配置と共通契約)に一覧化している。機能固有の条件・応答・例外は各機能別API、認証固有契約とDB・画面の責務は各正本に従う。

## 5. 既存の重複と整理先

| 既存文書 | API契約として移行する項目 |
| --- | --- |
| [旧参加者API](../../ledger-person-api-contract.md) | 参加者3操作は[正本](features/members.md)へ移行済み。旧文書は参照案内 |
| [人物の画面仕様](../../ledger-persons.md) | APIの名前・期間・削除制限・権限は[正本](features/persons.md)を参照し、本書は画面・後続業務の判断を維持 |
| [管理画面の共通エラー処理](../winui/common/management-errors.md) | 画面の競合・権限喪失・再送時の動作。API契約は[人物API](features/persons.md)・[参加者API](features/members.md)・[家計簿API](features/ledgers.md)を参照 |
| [家計簿DB・モデル](../../ledger-core-schema.md) | 科目APIは[正本](features/categories.md)、支払方法APIは[正本](features/payment-methods.md)へ移行済み。税率履歴APIも[正本](features/tax-rates.md)へ移行済み。物理DBは[DB仕様](../db/README.md#業務db)へ移行済み。管理画面・同期CLI・キャッシュは既存文書を参照 |
| [家計簿招待](../../ledger-invitations.md) | 招待5操作は[正本](features/invitations.md)へ移行済み。画面は既存文書、招待テーブルは[DB正本](../db/features/invitations.md)を参照 |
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

**家計簿API**（8操作）、**人物API・科目API・支払方法API**（GET/POST/PATCH/DELETE・順序PUT）、**共通税区分・税率履歴API**（全件GET）は移行済み。**参加者API**（3操作）、**招待・参加受諾API**（5操作）、**レシートAPI**（5操作）、**レシート履歴API**（2操作）、**振替API**（5操作）、**振替履歴API**（2操作）、**残高API**（GETの2モード・PATCH）、**推算残高API**（一括GET）、**支払メモAPI**（GET・一括PATCH）も移行済み。共通業務API契約は第4節の6正本へ移行済み。認証固有契約は[認証APIの6正本](#auth-api)へ移行済み。物理DBは[認証DB](../db/README.md#認証db)を参照する。


### 共通契約の文書整理で維持する未確定事項

- 紛失・復元等の緊急復旧中は、ログイン可能な家計簿管理者が一時的に0人でもよい（既存の確定方針）。全体のアカウント停止と家計簿管理者保護の関係、緊急時の家計簿管理者復旧の具体的な方法は別途確定する。既存の全失効コマンドに家計簿参照を追加しない。通常の参加者の降格・除外は[参加者API](features/members.md)、家計簿自体の削除は[家計簿API](features/ledgers.md)に従う。
- 認証アカウント作成用 `auth_account_creation_requests` との統合は未決定であり、今回の業務再送契約の対象外。共通化による認証から家計簿への依存は作らない。
- 再送記録の有限保持への変更は未決定。記録が増える場合は保証期間・期限後の要求の扱いと併せて再評価する。現在の無期限保持は維持する。
