# Authentication 改善バックログ

AstraとReviewerの確認・提案を統合した作業順のメモ。対象は `Monetail.Authentication` とその標準画面・独立ホスト。
仕様を決定する文書ではない。[認証API](../specs/api/README.md#auth-api)・[Web仕様](../specs/web/README.md)・[API構成](api.md)を正本、実装との残差は[認証API](../specs/api/implementation/auth.md)・[Web画面](../specs/web/screen-inventory.md)・[認証DB](../specs/db/implementation/auth.md)の各台帳を正本とする。

## P1：PR実装済み・レビュー待ち

- **認証画面の履歴復帰と離脱確認。** [DEC-544](../specs/web/common/layout.md#ページ離脱キャッシュ復帰dec-544)に従い、標準 `pagehide`・`pageshow.persisted` で古い操作を停止し、現在の本人を確認する。登録の送信前は入力・メモリの招待情報を保持、送信後の結果不明は登録を再開しない。結果不明の新規招待だけ標準 `beforeunload` を使い、実際に離脱したら要求ID・入力・URLは復元しない。API・DB・招待自体の有効性を変えない。この項目の実装は本変更の対象とし、レビュー・CI・マージは別に確認する。

## P2：確定仕様に対して未対応

- **パスキー管理。** 登録数の表示、20件で追加だけ停止、一覧項目の応答検証、改名の欄別エラー。上限の正本はサーバー側。最終鍵の保護やサーバーの競合判定を重複実装しない。[パスキー画面](../specs/web/features/passkeys.md)・[台帳](../specs/web/screen-inventory.md#パスキー管理本人再確認)。
- **全体アカウント管理。** 一覧・成功応答の残る厳密な検証、対象ID・発行結果の期限・作成済み行の表示、取消・メモ保存後の遷移。成功・一覧再取得失敗・書込結果不明を分ける。ダイアログ内の閉鎖確認は標準HTML `dialog` に揃え、結果不明のまま閉じる際の保護を維持する。ブラウザー標準の離脱確認とは別。[管理画面](../specs/web/features/admin-accounts.md)。
- **登録画面。** 初回のログイン済み判定、ログアウト後に同画面で登録へ戻る導線、処理中の入力制限、欄別エラー・429/Retry-After案内、登録開始400を招待不能と決めつけずに案内・再試行を分けること。招待・自己登録・緊急復旧で共用し、招待リンクの秘密はタブの外に保存しない。[登録画面](../specs/web/features/registration.md)。

## P3：検証待ち

- **OAuthの失敗時。** 保存障害の隔離試験を再現可能な回帰に移し、SQLite書込競合、更新成功応答の実通信切断、関連トークンの失効、再起動後を確認する。既知のKestrel途中切断テストの断続失敗は原因を調べる。標準OpenIddictの動作や再送禁止を、独自のトークン実装で置き換えない。[認証API台帳](../specs/api/implementation/auth.md#認証全体アカウント管理の実装台帳)。
- **対応ブラウザー・認証器。** Edge、Safari（macOS・iPhone/iPad）、AndroidのChrome、仮想とは別の物理認証器。履歴復帰、標準ダイアログ・フォーカス、テーマ・拡大・狭幅・IME、キーボード等を実際の操作で確認する。合成DOMとChromium仮想認証器の成功を実機の保証にしない。[対応環境](../specs/web/README.md#対応ブラウザーdec-532)・[検証台帳](../specs/web/screen-inventory.md#ブラウザー検証)。
- **配備時の点検。** HTTPS終端・固定Origin・信頼済みのプロキシ・直接HTTP公開範囲、Data ProtectionキーとOAuth秘密鍵、DB・バックアップのアクセス権、ログへの秘密情報非出力、復元後の失効を実配備条件で確認。配備や追加暗号化は本リストの承認範囲外。[運用契約](../deployment/api-operations.md)・[認証共通契約](../specs/api/auth/security.md)。
- **DB台帳の証跡整合。** 台帳に残る採用版11.0.0表記、セッション・登録コードの物理索引、OAuth全生成スキーマは、[#447](https://github.com/k-o-a-b-c/monetail/pull/447)の11.0.1更新、[現行のテスト方針](../../tests/README.md#検証する範囲)・該当CIを先に照合する。実行済みと未検証を区別し、台帳の記載だけで未実装と断定しない。

## 次に仕様判断が必要

- **Webの重複応答キー。** 現契約は重複を拒否するが、標準 `Response.json()` の後では検出できない。未知の応答項目は受け入れ、必須項目・型・範囲は別途検証する。信頼境界を見直してWeb契約を標準パーサーに合わせるか、重複拒否が必要な範囲だけ別の共通手段を使うかを先に決める。各画面へ独自パーサーを追加しない。要求JSONの厳格化とは別。[APIの応答検証](../specs/api/common/validation.md#clientの応答検証)。
- **期限と復帰の使い勝手。** 暦週一律ではなく、ログイン312時間後を超える最初の現地午前2時に固定する現行を維持する。入力途中に切れても同じ本人の手動復帰で入力を保護することを先に重視する。滑動更新・無操作失効・固定時刻の変更、入力復元の撤去は再ログイン頻度・上限・即時失効・WebとWindowsの挙動が変わるため別判断。[固定期限](../specs/api/auth/sessions.md#固定期限と失効)。
- **アカウントの自己復旧・退会と管理権限。** Webからの全体ロール変更・停止・削除や自己復旧は、本人確認・誤操作対策・残る管理者・復旧/データ保持を先に決める。一般公開時の追加濫用対策やData Protectionキーの追加の保存時保護は、まず対象運用と既存権限を確認する。[運用契約](../deployment/api-operations.md)・[管理API](../specs/api/auth/accounts.md)。

## 現状維持・実需や測定を待つ

- **利用者の選択を維持。** 管理Webを残し、CLIは初期設定と緊急復旧に限定。招待制を既定に、設定による自己登録も残す。複数パスキー・初期自動命名・手動改名を維持する。追加の管理メモ・管理UIを機械的に削らず、全面SSR化もしない。即時失効・チャレンジと招待の単回消費・重要操作の本人再確認・原子性は削らない。
- **Cookie・Bearer・OAuth。** WebのCookie、Windowsの必要時OAuth、入口の既存選択を維持。Cookie専用401はASP.NET Coreと同様に運用し、独自チャレンジも利用できないBearer広告も追加しない（RFC 9110の厳密な401チャレンジ要件を満たすとは扱わない）。認証入口の分離・外部OIDC・OAuth廃止・Identityの状態だけでのセッションやチャレンジ置換は、対応クライアントや失効等の要件が変わるまで保留。[認証共通契約](../specs/api/auth/security.md)。
- **ライブラリの境界。** 独立ホストサンプル・起動時検証・任意の標準画面/OAuthで当面十分。固定パス変更、既存の認証との共存、複数サーバー・別DB、別NuGet/リポジトリは導入先が決まってから。全面書換え・再分割・共通プロジェクトは保守の実益が見えてから。[独立ホスト](../../samples/Authentication.Browser/README.md)。
- **性能。** SQLiteロックを変更する前に実負荷で測る。改名/削除の単一鍵取得・CLI少数照会の削減は、現時点では既存標準ストアと責務を崩すだけの実益なし。[認証API台帳](../specs/api/implementation/auth.md)。

業務APIの500/503、業務書込み時のセッション再照合、Windowsの書込み再試行、家計簿招待と登録招待のトークン共通化はこのバックログの対象外。

## 完了済み

- [#444](https://github.com/k-o-a-b-c/monetail/pull/444)：緊急復旧の専用導線・保存名、Webの固定OriginとCLIの分離。パスキー5経路の既知DB障害を共通扱いに。
- [#445](https://github.com/k-o-a-b-c/monetail/pull/445)：独立ホストの前提・起動時の識別子/Claim検証、Cookie設定整理。
- [#446](https://github.com/k-o-a-b-c/monetail/pull/446)：1行複数文、招待取消結果の名前、管理画面の送信と成功後表示を整理。
- [#447](https://github.com/k-o-a-b-c/monetail/pull/447)：Identity EF／EF Coreと間接依存の警告に対応。
- [#448](https://github.com/k-o-a-b-c/monetail/pull/448)・[#449](https://github.com/k-o-a-b-c/monetail/pull/449)：JSONの固定確保、認証照会・余分な保存、埋込UIの再読込を削減。
- [#450](https://github.com/k-o-a-b-c/monetail/pull/450)：一覧は標準Identity、件数・存在は標準EFストアと同一Context。明白な保存破損は500、一時障害は503、理由を公開しない標準検証拒否は400。
- [#451](https://github.com/k-o-a-b-c/monetail/pull/451)：初期名推定は標準Identityの公開AAGUIDを用い、独自CBOR解析を廃止。
- [#452](https://github.com/k-o-a-b-c/monetail/pull/452)：Cookie専用HTTPの401/403・JSON受信の標準化、管理一覧403で表示中の招待URLを破棄。
