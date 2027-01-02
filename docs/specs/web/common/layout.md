# Webの共通レイアウト

## レスポンシブレイアウト（DEC-534）

PCとスマートフォンで同じ画面を用い、標準CSSで表示領域に追従する。

| 画面・要素 | 配置 |
| --- | --- |
| ログイン・登録・招待受領 | 読みやすい最大幅を設け、横方向の中央に配置する |
| 全体アカウント管理 | 利用可能な表示幅を活用する |
| ダイアログ | 内容に応じた幅・高さとし、表示領域に収める |
| 狭い表示領域 | 自然な折り返し・縦並びで主要操作を維持する |
| 幅の広い一覧表 | 一覧領域内で横スクロールし、ページ全体の横スクロールを避ける |

固定座標や多数の画面幅別指定を避け、通常の文書フロー・Flexbox・Gridなど必要な標準機能を用いる。具体的な幅・余白は実装時に読みやすさと操作性を確認して調整する。

## テーマ・文字サイズ（DEC-533）

- ライト・ダークテーマはOS・ブラウザーの設定に追従し、文字サイズ・拡大率はブラウザーの設定に従う。独自のテーマ・文字サイズ設定やテーマ管理処理を設けない。
- HTMLのcolor-schemeメタ情報とルートのCSS `color-scheme: light dark` を用い、標準のシステムカラー・ブラウザー既定のコントロール表示を優先する。独自色が必要な場合も両テーマで判読できるようにする。
- ブラウザーの既定文字サイズ・拡大を妨げない。文字サイズは相対単位、行の高さは文字サイズに追従する指定を優先する。

## アクセシビリティ（DEC-535）

- [WCAG 2.2](https://www.w3.org/TR/WCAG22/)のレベルAAを設計・検証基準とする。
- 標準HTMLの意味とブラウザー標準のキーボード操作を使用する。操作に対応する要素・ラベルを用い、自然なフォーカス順を維持する。独自ショートカットキーを設けない。
- フォーカス表示は原則ブラウザー標準とし、必要な場合も判別可能な表示を維持する。
- 状態・エラーは色だけに依存せず文字等でも識別できるようにする。標準HTMLの意味を優先し、不足する状態や動的な通知は適切なARIA属性・ライブリージョンで伝える。
- 確認は[対応ブラウザー](../README.md#対応ブラウザーdec-532)で行い、キーボード・タッチ・スクリーンリーダー、文字拡大・狭い画面、両テーマ・高コントラストを含む該当基準を検証する。未検証の適合を主張しない。

## ダイアログ（DEC-536）

- 入力・確認のモーダルダイアログは標準HTMLの `dialog` を用いる。背景の操作禁止、フォーカスの移動・復帰、Escによる閉鎖は標準動作を優先する。背景クリックでは閉じない。
- 通常の入力・確認中および通常のエラー後は閉鎖を許可し、通信処理中は閉鎖ボタン・Escによる閉鎖を禁止する。結果不明時等は各機能の離脱保護仕様に従う。閉鎖保護を迂回させない。ブラウザー・OS標準のパスキー操作UIの取消は妨げない。
- 独自のモーダルコンポーネント、フォーカストラップ、通常のEsc処理は作らない。ブラウザー・OSのパスキー操作UIはその標準動作に委ねる。

設計・レビューは[Web設計Skill](../../../../.agents/skills/monetail-web-design/SKILL.md)と[Modern Web Guidanceのdark-mode](https://github.com/GoogleChrome/modern-web-guidance/blob/v1.0.4/skills/modern-web-guidance/guides/visual-design/dark-mode.md)・[typography](https://github.com/GoogleChrome/modern-web-guidance/blob/v1.0.4/skills/modern-web-guidance/guides/visual-design/typography.md)・[responsive-design](https://github.com/GoogleChrome/modern-web-guidance/blob/v1.0.4/skills/modern-web-guidance/guides/css/responsive-design.md)・[css-layout](https://github.com/GoogleChrome/modern-web-guidance/blob/v1.0.4/skills/modern-web-guidance/guides/css/css-layout.md)・[accessibility](https://github.com/GoogleChrome/modern-web-guidance/blob/v1.0.4/skills/modern-web-guidance/guides/accessibility/accessibility.md)・[dialog](https://github.com/GoogleChrome/modern-web-guidance/blob/v1.0.4/skills/modern-web-guidance/guides/ui-components/dialog.md)を参照する。

## 日時表示（DEC-544）

表示対象となるログイン期限・パスキー登録日時・招待期限は、ブラウザーの現地時刻・地域設定に従って標準の [`Intl.DateTimeFormat`](https://developer.mozilla.org/en-US/docs/Web/JavaScript/Reference/Global_Objects/Intl/DateTimeFormat) 等で表示する。日時の未設定値は「—」。不正応答を未設定値として扱わない。独自の書式・タイムゾーン設定・カウントダウンは設けず、API・DBのUTC日時契約とサーバー側の期限判定を維持する。

## ページ離脱・キャッシュ復帰（DEC-544）

ブラウザー標準の戻る・進む・再読み込み・閉鎖を許容する。キャッシュからの復帰は標準の [`pageshow`](https://developer.mozilla.org/en-US/docs/Web/API/Window/pageshow_event) の `persisted` を用いて検出し、現在の認証状態を確認して各機能の初期状態から開始する。古い一覧・ダイアログ・認証済み操作を復元せず、入力・招待情報・再送情報は各機能の保持・破棄契約に従う。破棄済みの状態を復元せず、旧応答を新しい状態へ反映しない。登録のキャッシュ復帰は[登録画面の復旧契約](../features/registration.md#エラー復旧)を優先する。独自の履歴管理・キャッシュ制御は追加せず、既存のセキュリティヘッダーを維持する。

ブラウザーの離脱確認は[全体アカウント管理の新規招待結果不明時](../features/admin-accounts.md#画面遷移)と、[レシート新規登録の未保存入力・結果不明時](../features/receipt-entry.md#登録失敗時の復帰)に適用する。
