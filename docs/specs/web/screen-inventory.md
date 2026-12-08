# Web画面台帳

確定契約は[Web仕様](README.md)、API自体の実装状況は[API実装台帳](../api/README.md)を参照する。実行結果は対象PR・CIで管理する。

## 画面一覧

| 画面・機能 | 仕様 | 現行の主なHTML・JS | 関連テスト（tests/Monetail.Api.Tests） |
| --- | --- | --- | --- |
| 招待登録・自己登録・登録完了 | [登録](onboarding.md#登録ログインの3画面dec-050113) | Enrollment | registration-ui.test.js、PasskeyEnrollmentTests |
| ログイン・認証済み表示・ログアウト | [ログイン](onboarding.md#登録ログインの3画面dec-050113) | Login、PasskeyClient | registration-ui.test.js、PasskeyLoginTests、DesktopOAuthTests |
| パスキー管理・本人再確認 | [パスキー管理](onboarding.md#パスキー管理画面)、[復帰](common/errors.md#cookie専用apiの403からの復帰) | Login、PasskeyClient | passkey-management-ui.cases.js、PasskeyManagementTests、PasskeyRenameTests、PasskeyReauthenticationTests |
| 全体アカウント管理 | [全体アカウント管理](onboarding.md#全体アカウント管理画面dec-115) | AdminAccounts | admin-accounts-ui.cases.js、WebAdminAccountTests、AdminAccountCreationTests |
| 家計簿招待の受領・参加確認 | [参加確認](ledger-invitations.md#家計簿の参加確認結果) | LedgerInvitation | ledger-invitation-ui.cases.js、LedgerInvitationPageTests |

認証画面のソースは [Monetail.Authentication/Pages](../../../src/Monetail.Authentication/Pages/)、家計簿招待は [Monetail.Api/Pages](../../../src/Monetail.Api/Pages/) に置く。上表は実装の存在を示すもので、確定仕様への全面適合を示さない。

## 認証・アカウント管理

[Cookie専用APIの403からの復帰](common/errors.md#cookie専用apiの403からの復帰)を工程2-Aで接続した。本人情報の読取りで失効、別アカウント、権限不足、本人確認期限、通信障害を区別し、再確認操作から書込を自動送信しない。工程2-Bで本文不要の送信と204・HTTP状態による処理を整合した。工程2-Dで作成のヘッダー送信、結果不明時の送信内容と要求IDの保持・離脱確認、422時の再試行停止を接続した。

- [本人情報の応答検証](../api/auth/sessions.md#本人情報)：`PasskeyClient.js` の `readCurrentAccount()` はHTTP成功範囲と一部の項目の型・値を検証するが、成功状態が200であること、`authUserId` のUUIDとしての妥当性、必須の `expiresAtUtc` の存在・型・日時形式を検証していない。`verifiedAtUtc` も日時の解析可否だけを検証している。[Clientの応答検証](../api/common/validation.md#clientの応答検証)との整合を確認し、本人情報の異常応答では[403からの復帰](common/errors.md#cookie専用apiの403からの復帰)に従って操作を止める。正常応答・401・503・通信障害・想定外状態・不正な成功応答を関連Nodeテストで確認する。API契約は変更しない。

## 家計簿招待・参加確認

- DEC-355で利用者確認済み（2026-11-26）：[招待画面](ledger-invitations.md#家計簿の参加確認結果)に従い、結果不明時でも招待が利用不能と確定したらトークンのみ削除し、本人・家計簿の確認用IDを保持する。現行 `LedgerInvitation.js` はトークンを必須として復元し、acceptの失効エラーでも保持する。DEC-356で利用者確認済み（2026-11-27）：利用不能の確定後に同一アカウントで実行した家計簿個別GETが200なら参加成功、404なら参加失敗として確認を終了し、一時保存をすべて削除する。トークン保持中の404では確認を継続する。トークンなしの結果不明記録の復元、accept再送の抑止、利用不能確定前後の404の区別、確定後の200・404での全削除と画面表示、401・503・通信障害時の保持、確認終了前の別リンク・別アカウントによる上書き防止、確認終了後の新しい招待の受付を関連ページ／Nodeテストで確認する。この受領画面の確認処理に伴う追加のDB・API変更は行わない。

## 共通レイアウト

- [テーマ・文字サイズ（DEC-533）](common/layout.md#テーマ文字サイズdec-533)：4つのHTMLのいずれにも `color-scheme` の宣言がない。AdminAccounts.htmlは文字・背景・ボタン等に固定色、Enrollment.htmlは欄別エラーに固定色を使用している。ライト・ダーク両テーマへの対応、ブラウザーによる文字サイズ・拡大の追従と表示の確認が必要。独自設定画面は追加しない。

- [レスポンシブレイアウト（DEC-534）](common/layout.md#レスポンシブレイアウトdec-534)：現行4画面は共通してviewportを指定し、ログイン・登録・招待受領に最大幅と中央配置、管理画面に幅の広い一覧・折り返し可能な操作行・一覧内横スクロールを持つ。狭い画面や拡大時の配置はブラウザー検証で確認し、必要な差分だけ修正する。

- [アクセシビリティ（DEC-535）](common/layout.md#アクセシビリティdec-535)：現行4画面は標準HTMLの見出し・操作要素・状態通知を使用し、登録・管理の入力欄にはラベルがある。管理画面は独自フォーカス色を指定している。実装時にWCAG 2.2 AAの基準との差分を確認して修正する。

- [ダイアログ（DEC-536）](common/layout.md#ダイアログdec-536)：パスキー名変更と全体アカウント管理は標準 `dialog` の `showModal()` を使用している。一方、パスキー削除確認と新規アカウント作成結果不明時の閉鎖確認は `window.confirm()` を使用している。標準HTMLダイアログへの整合に際して、既存の確認内容・取消時の保持・明示操作・閉鎖保護を維持する。既存Nodeテストは取消・Escの保護を検証している。

## 共通入力・エラー表示

- [入力と送信（DEC-537）](common/input.md)・[エラー表示](common/errors.md#入力通信認証エラーの表示dec-537)：登録・パスキー名変更・全体アカウント管理では標準formとsubmitイベントを使用している。登録にはrequiredと欄別エラーがあるが、パスキー名変更・招待先メモの検証はJavaScriptとダイアログ内の共通メッセージに依存する。欄別エラーへの整合、標準制約検証の適用可否、Enter・IME・重複送信防止・入力保持の確認が必要。正規化後の入力検証・結果不明時の再送契約を変更しない。

## ブラウザー検証

[対応ブラウザー（DEC-532）](README.md#対応ブラウザーdec-532)での実機操作・認証器・表示の検証は未実施。共通仕様に対する実ブラウザーの確認項目は、テーマ・文字サイズ、狭い画面と拡大時のダイアログや長い文字列の欠け・ページ全体の横スクロール、動的な操作・通知・フォーカス順と復帰・コントラスト・スクリーンリーダー等のWCAG 2.2 AA、背景クリック・Esc・閉鎖保護、Enter・IME・重複送信防止・入力保持とする。合成DOM・WebAuthnのNodeテストとは区別する。

## 未決定事項・対象外

- 招待制で招待リンクなしに `/auth/enroll` を開いた場合の案内は登録画面の詳細整理で確定する。自己登録 `/auth/register` の直接アクセスを403とする既存API契約とは区別する。
- 登録・ログイン・パスキー管理・全体アカウント管理・家計簿招待の機能別仕様の6章構成への整理と現行実装・テストとの照合は後続。
- 将来の家計簿作成・記録ホーム・Web業務入力画面の詳細設計は後続。既存の確定方針は[登録・ログイン](onboarding.md)と[参加確認](ledger-invitations.md)を参照する。
