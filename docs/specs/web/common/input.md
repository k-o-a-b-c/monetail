# Webの共通入力

## 入力と送信（DEC-537）

- 標準HTMLのフォーム・入力欄・ラベル・送信ボタンを使用する。必須・形式等の検証には、確定済みの入力契約と整合する範囲でHTMLの制約検証機能を優先する。正規化後に検証する等の契約は維持し、HTML属性による別の制限を加えない。
- Enterによる送信はブラウザーの標準フォーム操作に従う。IMEの変換確定を独自の送信操作として扱わない。登録・保存等の明示操作だけを送信につなげ、既存の操作制限・本人再確認・再送契約を維持する。
- 送信処理中は二重操作・重複送信を防止する。エラー表示と入力保持は[共通エラー](errors.md#入力通信認証エラーの表示dec-537)に従う。
- 独自の入力検証フレームワークは導入しない。画面の検証をAPI側の入力検証・認証・認可の代わりにしない。標準フォームの使用によって既存APIのHTTPメソッド・JSON・CSRF等の契約を変更せず、入力や秘密情報をURLへ送出しない。

設計・レビューは[Web設計Skill](../../../../.agents/skills/monetail-web-design/SKILL.md)・[Modern Web Guidanceのforms](https://github.com/GoogleChrome/modern-web-guidance/blob/v1.0.4/skills/modern-web-guidance/guides/forms/forms.md)を参照する。
