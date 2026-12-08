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
- 未保存入力・処理中・処理結果不明等で閉鎖の保護が必要な場合は、各機能の確定した離脱保護仕様を優先する。閉じるボタンとEscで保護を迂回させない。
- 独自のモーダルコンポーネント、フォーカストラップ、通常のEsc処理は作らない。ブラウザー・OSのパスキー操作UIはその標準動作に委ねる。

設計・レビューは[Web設計Skill](../../../../.agents/skills/monetail-web-design/SKILL.md)と[Modern Web Guidanceのdark-mode](https://github.com/GoogleChrome/modern-web-guidance/blob/v1.0.4/skills/modern-web-guidance/guides/visual-design/dark-mode.md)・[typography](https://github.com/GoogleChrome/modern-web-guidance/blob/v1.0.4/skills/modern-web-guidance/guides/visual-design/typography.md)・[responsive-design](https://github.com/GoogleChrome/modern-web-guidance/blob/v1.0.4/skills/modern-web-guidance/guides/css/responsive-design.md)・[css-layout](https://github.com/GoogleChrome/modern-web-guidance/blob/v1.0.4/skills/modern-web-guidance/guides/css/css-layout.md)・[accessibility](https://github.com/GoogleChrome/modern-web-guidance/blob/v1.0.4/skills/modern-web-guidance/guides/accessibility/accessibility.md)・[dialog](https://github.com/GoogleChrome/modern-web-guidance/blob/v1.0.4/skills/modern-web-guidance/guides/ui-components/dialog.md)を参照する。
