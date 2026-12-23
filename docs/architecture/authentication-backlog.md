# Authentication 改善バックログ

AstraとReviewerの確認・提案を統合した作業順のメモ。対象は `Monetail.Authentication` とその標準画面・独立ホスト。
仕様を決定する文書ではない。[認証API](../specs/api/README.md#auth-api)・[Web仕様](../specs/web/README.md)・[API構成](api.md)を正本、実装との残差は[認証API](../specs/api/implementation/auth.md)・[Web画面](../specs/web/screen-inventory.md)・[認証DB](../specs/db/implementation/auth.md)の各台帳を正本とする。

## P3：検証待ち

- **OAuth障害の残る検証。** 保存障害と並行処理の組み合わせ、失効情報が永続化できなかった場合の復旧・再起動、実配備の経路は未検証。永続化できなかった失効を保証しない現在の契約は維持する。[認証API台帳](../specs/api/implementation/auth.md#認証全体アカウント管理の実装台帳)。
- **対応ブラウザー・認証器。** Ubuntu 24.04のGoogle Chrome・Windows Server 2025のMicrosoft Edgeで標準認証フロー、幅320 CSS pxの管理画面、標準キー操作とフォーカス、ブラウザーの配色設定を模擬変更したときの標準認証3画面の色の切替を回帰確認する。Windowsの家庭用PCやWindows Hello、Safari（macOS・iPhone/iPad）、AndroidのChrome、物理認証器、実際のキャッシュ復帰・OSの実テーマ操作・高コントラスト・拡大・実IME等は引き続き検証する。合成DOMとChromium仮想認証器の成功を実機の保証にしない。[対応環境](../specs/web/README.md#対応ブラウザーdec-532)・[検証台帳](../specs/web/screen-inventory.md#ブラウザー検証)。
- **配備時の点検。** HTTPS終端・固定Origin・信頼済みのプロキシ・直接HTTP公開範囲、Data ProtectionキーとOAuth秘密鍵、DB・バックアップのアクセス権、ログへの秘密情報非出力、復元後の失効を実配備条件で確認。配布スモークは隔離したLinux上の初回ディレクトリとOAuth生成物の所有者・権限、設定と検証用バックアップの権限を確認する。隔離した停止バックアップの復元先では全失効CLIを実行し、未登録管理者への招待再発行と復元元の非変更を確認する。実ホストのACL・バックアップ保存先・実利用者の失効は別途確認する。配備や追加暗号化は本リストの承認範囲外。[運用契約](../deployment/api-operations.md)・[認証共通契約](../specs/api/auth/security.md)。

## 次に仕様判断が必要

- **要求JSONを標準受信にさらに寄せる。** [#452](https://github.com/k-o-a-b-c/monetail/pull/452)でUTF-8の判定と資格情報の読み取りを標準機能に寄せた。残る `AuthJson` を `ReadFromJsonAsync` 等に委ねる案は、検証開始後の失敗を「操作を最初からやり直す」に揃え、本文不正とチャレンジ消費の順序・細かいHTTP分類を選び直すもの。未承認。サイズ上限、認証・CSRF、単回消費、Identityの署名検証、未知・重複の要求項目を拒否する契約は維持し、Kestrelと実配備（中継も含む）の実際の受信上限を確認する。標準受信で境界を保てない場合は現行の限定的な処理を残す。
- **期限と復帰の使い勝手。** 暦週一律ではなく、ログイン312時間後を超える最初の現地午前2時に固定する現行を維持する。入力途中に切れても同じ本人の手動復帰で入力を保護することを先に重視する。失効時は操作を終えて一覧からやり直す案もあるが、未送信のメモなどの再入力が必要になり、送信済みで結果不明の書込の安全な再試行は別に残す必要がある。滑動更新・無操作失効・固定時刻の変更、入力復元の撤去は再ログイン頻度・上限・即時失効・WebとWindowsの挙動が変わるため別判断。[固定期限](../specs/api/auth/sessions.md#固定期限と失効)。
- **アカウントの自己復旧・退会と管理権限。** Webからの全体ロール変更・停止・削除や自己復旧は、本人確認・誤操作対策・残る管理者・復旧/データ保持を先に決める。一般公開時の追加濫用対策やData Protectionキーの追加の保存時保護は、まず対象運用と既存権限を確認する。[運用契約](../deployment/api-operations.md)・[管理API](../specs/api/auth/accounts.md)。

## 現状維持・実需や測定を待つ

- **利用者の選択を維持。** 管理Webを残し、CLIは初期設定と緊急復旧に限定。招待制を既定に、設定による自己登録も残す。複数パスキー・初期自動命名・手動改名を維持する。追加の管理メモ・管理UIを機械的に削らず、全面SSR化もしない。即時失効・チャレンジと招待の単回消費・重要操作の本人再確認・原子性は削らない。
- **Cookie・Bearer・OAuth。** WebのCookie、Windowsの必要時OAuth、入口の既存選択を維持。Cookie専用401はASP.NET Coreと同様に運用し、独自チャレンジも利用できないBearer広告も追加しない（RFC 9110の厳密な401チャレンジ要件を満たすとは扱わない）。認証入口の分離・外部OIDC・OAuth廃止・Identityの状態だけでのセッションやチャレンジ置換は、対応クライアントや失効等の要件が変わるまで保留。[認証共通契約](../specs/api/auth/security.md)。
- **ライブラリの境界。** 独立ホストサンプル・起動時検証・任意の標準画面/OAuthで当面十分。固定パス変更、既存の認証との共存、複数サーバー・別DB、別NuGet/リポジトリは導入先が決まってから。全面書換え・再分割・共通プロジェクトは保守の実益が見えてから。[独立ホスト](../../samples/Authentication.Browser/README.md)。
- **性能。** SQLiteロックを変更する前に実負荷で測る。改名/削除の単一鍵取得・CLI少数照会の削減は、現時点では既存標準ストアと責務を崩すだけの実益なし。[認証API台帳](../specs/api/implementation/auth.md)。

## 以前の簡素化案：削れる実装と失う機能

以下は[旧main `78472023`](https://github.com/k-o-a-b-c/monetail/commit/78472023)のゼロベース検討で出た選択肢。見積は当時の構成を前提とし、現在の削減量ではない。各案は未承認で、実装候補として確定していない。

- **自己登録をなくす。** 招待制だけにすれば、当時約120行の自己登録実装に加え、専用チャレンジ・IP別回数枠・画面分岐を削る余地がある。一方、管理者を介さず登録できる公開モードを失うため、両方式を維持する。
- **現地の午前2時をやめる。** UTCの固定時間だけなら `SessionLifetime` の地域・DST補正と、画面からのタイムゾーン送信・サーバー側補完、地域を保持するログインチャレンジの一部が不要になる。当時の固定13日案は約40行相当の見積。入力中に期限が切れにくいことを優先し、現行を維持する。重要操作で毎回パスキーを求める案も、直近5分の再確認を再利用する処理を省ける代わりに、連続した管理操作の負担が増えるため勧めない。
- **機種の自動命名をなくす。** 初期名を共通表示あるいは利用者入力にすれば、機種対応表とNOTICEの保守を省ける。手動改名はそれと独立して残せるが、複数鍵を初期名から見分けにくくなる。公開AAGUIDを使う[#451](https://github.com/k-o-a-b-c/monetail/pull/451)まで実施済みで、命名機能は残す。
- **フォームや管理画面を削る。** サーバー描画フォーム・標準Antiforgery・Problem Detailsへ寄せれば画面状態や独自HTTP処理を減らせる可能性がある。ただしWebAuthnに必要なクライアントJS、1回だけ表示する招待URL、同じ画面での再ログインと入力回復は別に必要。管理Web廃止は当時約700行規模の対象があっても純減ではなく、普段のアカウント作成・招待のCLI代替が必要で、非技術利用者の負担が増える。管理メモをなくせば保存・編集を減らせるが、招待先の識別を失う。初回作成の再送記録だけを削る案も、応答を失ったときの同一要求の再試行保証を失うため勧めない。
- **Identity標準のセッションへ寄せる。** `SignInManager` のCookieや `MapIdentityApi` だけでは、パスキー中心の既存経路・セッション単位の即時失効・Cookie/Bearerの共通照合・チャレンジの単回消費の代わりにならない。 `SecurityStampValidator` の定期照合（Identity既定30分）、自前 `ITicketStore` の保存口だけでこれらが成立するわけではなく、既存機能を維持する限り置換しない。
- **OAuth入口・失効を分ける。** 入口を分けるなら対象ルートとWindows Client、CookieとBearerの使い分けを先に確定する。OpenIddictへ失効責務を寄せる場合も、認可・トークンと各端末セッションの対応、ログアウト・認証停止・再利用時に失効する範囲と原子性、並行更新・応答喪失を再設計する。Web専用化ならOAuth関連を当時約320行・OpenIddictの4表削れる試算だが、Windowsログインが必要なので保留。外部OIDCも自前の認証処理を減らせる一方、外部IdPの可用性・運用・データ移行・障害時復旧への依存が増えるため、実需があるまで選ばない。

業務APIの500/503、業務書込み時のセッション再照合、Windowsの書込み再試行、家計簿招待と登録招待のトークン共通化はこのバックログの対象外。

## 完了済み

- **標準認証Web画面の応答JSON。** 重複キーと文字コード・Unicodeの受信、および独自成功JSONのContent-Typeの扱いを[ブラウザー標準に揃えた（DEC-545〜547）](../specs/api/common/validation.md#clientの応答検証)。同じJSを使う家計簿招待は対象外。[Web画面台帳](../specs/web/screen-inventory.md#認証アカウント管理)を参照。

- **OAuthの障害回帰。** 隔離SQLiteの保存先障害・書込競合、ループバックHTTPSの更新応答切断からの再認可を[テスト台帳](../../tests/README.md#oauth標準設定工程2-f)に記録した。
- **DB台帳の証跡整合。** [#447](https://github.com/k-o-a-b-c/monetail/pull/447)・[#454](https://github.com/k-o-a-b-c/monetail/pull/454)により、[認証DB実装台帳](../specs/db/implementation/auth.md)にEF Core 11.0.1と、新規SQLiteの構造109項目・初期データの照合範囲を記録済み。セッション・登録コードの表／列／索引、およびOpenIddictの表／列／索引を含む。標準契約全体・実運用DBを照合したとは扱わない。
- [#458](https://github.com/k-o-a-b-c/monetail/pull/458)：管理一覧の再試行、本人・権限変更時の復帰と429の案内。再ログイン完了後や完了応答を失った場合も、書込を自動再送せず本人確認・一覧の取得へ復帰する。
- [#457](https://github.com/k-o-a-b-c/monetail/pull/457)：登録・復旧の本人確認、同画面のログアウト、入力制限、400・429案内、本人確認失敗からの比較元保持。
- [#456](https://github.com/k-o-a-b-c/monetail/pull/456)：全体アカウント管理の一覧・発行結果検証、対象確認、期限・作成済み行、成功後遷移、欄別エラーと標準ダイアログ。
- [#455](https://github.com/k-o-a-b-c/monetail/pull/455)：パスキー管理の登録数・上限、最後の鍵の削除不可理由、改名の欄別エラー、一覧値の検証。

- [#453](https://github.com/k-o-a-b-c/monetail/pull/453)：認証画面の履歴復帰で古い操作を停止し、新規招待の結果不明中だけ標準の離脱確認を使う。実ブラウザーのキャッシュ復帰は上記の検証待ち。
- [#444](https://github.com/k-o-a-b-c/monetail/pull/444)：緊急復旧の専用導線・保存名、Webの固定OriginとCLIの分離。パスキー5経路の既知DB障害を共通扱いに。
- [#445](https://github.com/k-o-a-b-c/monetail/pull/445)：独立ホストの前提・起動時の識別子/Claim検証、Cookie設定整理。
- [#446](https://github.com/k-o-a-b-c/monetail/pull/446)：1行複数文、招待取消結果の名前、管理画面の送信と成功後表示を整理。
- [#447](https://github.com/k-o-a-b-c/monetail/pull/447)：Identity EF／EF Coreと間接依存の警告に対応。
- [#448](https://github.com/k-o-a-b-c/monetail/pull/448)・[#449](https://github.com/k-o-a-b-c/monetail/pull/449)：JSONの固定確保、認証照会・余分な保存、埋込UIの再読込を削減。
- [#450](https://github.com/k-o-a-b-c/monetail/pull/450)：一覧は標準Identity、件数・存在は標準EFストアと同一Context。明白な保存破損は500、一時障害は503、理由を公開しない標準検証拒否は400。最適化・障害分類は分かる境界に限定し、保存済み鍵データの独自解析・二重検証はしない。
- [#451](https://github.com/k-o-a-b-c/monetail/pull/451)：初期名推定は標準Identityの公開AAGUIDを用い、独自CBOR解析を廃止。
- [#452](https://github.com/k-o-a-b-c/monetail/pull/452)：Cookie専用HTTPの401/403・JSON受信の標準化、管理一覧403で表示中の招待URLを破棄。
