# 旧Windows版DBの引継ぎ

<a id="旧db引継ぎ今後の実装未決定事項"></a>

[← 文書の入口](../INDEX.md)

## 新規利用と既存DBの境界

新規利用・登録・ログイン後の遷移は[Webでの登録](../specs/web/onboarding.md)・[WinUIの家計簿画面](../specs/winui/features/ledger-onboarding.md)、新規DBの作成・既存API用DBの検証・Migrationの運用境界は[DB初期化](../deployment/api-operations.md#db初期化登録復旧コマンド)を参照する。本書は旧Windows版DBからの一度きりのデータ引継ぎだけを扱う。

既存Windows版DBの引継ぎは、新構成確定後に一度きりのSQLを手動適用して行う（DEC-047）。APIは移行後の新構成を扱い、新旧DBを切り替える設定・互換モデル・専用の移行画面やAPIは追加しない。以下は移行手順の骨子であり、移行SQL自体は新スキーマ確定後に作成する。

1. サービスを停止し、既存DBをバックアップして作業コピーを用意する。
2. 作業コピーへ、アカウント登録に必要な新構造を準備するSQLを適用する。旧DBを`initialize-db`で変換しない。具体的な移行SQLの前提は新スキーマ確定後に別途整理する。
3. 管理者・利用者のアカウントを通常の登録処理で作り、生成されたアカウントIDを確認する。認証情報・パスキーを手動で作らない。
4. アカウントID・対象家計簿ID・旧人物コード等をSQLに明示して、参加者・人物対応・既存の業務データを新構造へ移す。人物名による自動照合や、人物名のアカウント名へのコピーはしない。所有者を判定できない支払方法に対し推測で人物を割り当てない。
5. 件数・金額・型・外部キー・関連付けを合成データで事前検証し、実際の作業コピーでも照合してから切り替える。失敗したコピーに推測でSQLを重ねず、バックアップからやり直せる手順にする。

保存済み`receipt.total`（NULLを含む）・過去の更新者・業務値は再計算・補正しない。**旧`total`のNULL許容と新版`total_amount`のNOT NULL・Int32制約は現状そのまま両立しない**。旧DB実値の事前確認と移行時の保持方式の判断を要する。空グループ・日時秒未満・旧税率コード等も[移行前監査](data-calculation-audit.md#3-新たに見つかった移行時の重要差異と事前検査)を参照する。移行SQLは登録されたアカウントのIDを対応先として使い、アカウントのID自体を書き換えない。構造準備とデータ移行を分け、既存DBへのSQL適用を通常の初期化コマンドに混ぜない。旧グループ税率・課税対象フラグは新明細の実税率に対応付け、同一レシート内の同じ科目のグループを統合する必要がある。具体的な変換・保全方法は実データ調査後に確認する。

SQL移行を済ませるまではWindows版DBを新APIへ接続しない。移行先の構造は[DB仕様](../specs/db/README.md)、アカウント登録・認証は[認証API](../specs/api/README.md#auth-api)に従う。移行SQLの作成・実データの移行・受入確認は別工程で行う。

## 関連文書（旧見出しからの案内）

<a id="次の実装と確認"></a>

- 実装状況・未対応差分：[API実装台帳](../specs/api/README.md)、[DB実装台帳](../specs/db/README.md)、[画面台帳](../specs/winui/screen-inventory.md)。
- 実装・実機の検証状況：[テスト台帳](../../tests/README.md)、[ロードマップ](../INDEX.md#ロードマップ)。

<a id="後続で確定すること"></a>

- 参加履歴の要否などの残る確認事項：[家計簿・参加者の実装台帳](../specs/api/implementation/ledger-management.md#未決定の追加要件)。入力者・更新者の保存は[DB仕様](../specs/db/common.md#取引残高支払メモの監査列)、名前変更時の履歴表示は[新規利用の方針](../history/onboarding-design.md#新規利用の方針dec-037046)を参照する。マスタの初期値・利用者向け操作は[文書INDEX](../INDEX.md)の機能別正本に従う。

<a id="科目税db基盤の後続"></a>

- 科目・税率・レシートの確定契約：[科目API](../specs/api/features/categories.md)、[税率履歴API](../specs/api/features/tax-rates.md)、[レシートAPI](../specs/api/features/receipts.md)、[レシートDB](../specs/db/features/receipts.md)、[レシート画面](../specs/winui/features/receipts.md)。税率同期によって保存済みレシートを自動変更しない条件は[税率履歴同期CLI](../deployment/api-operations.md#税率履歴の全履歴同期cli)に従う。
