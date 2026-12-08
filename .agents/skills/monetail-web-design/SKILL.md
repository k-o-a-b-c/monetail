---
name: monetail-web-design
description: MonetailのWeb画面仕様整理・設計・実装・レビュー。Modern Web GuidanceとWeb標準を用いて、確定契約、安全性、アクセシビリティ、保守性を両立する。
---

# monetail Web設計・仕様整理・レビュー

## 適用範囲と優先順位

- [AGENTS.md](../../../AGENTS.md)・[karpathy-guidelines](../karpathy-guidelines/SKILL.md)・[Modern Web Guidance](../modern-web-guidance/SKILL.md)を併用する。認証・API契約の確認には[API設計Skill](../monetail-api-design/SKILL.md)も適用する。対象正本は[文書の入口](../../../docs/INDEX.md)から選ぶ。
- 確定した業務・API・DB・画面・認証契約を維持する。外部指針は契約の無断変更、未承認の制限追加、ライブラリ追加、将来機能の先行実装の根拠にしない。標準の必須要件との矛盾や脆弱性は根拠・影響・解決案を示して相談する。
- Web固有の操作をWinUIに機械的に合わせない。認証ライブラリの汎用画面とMonetail固有の家計簿画面の責務を維持する。業務規則、HTTP契約、DB、画面操作、実装差分の正本を分ける。

## Modern Web Guidanceの利用

- Web画面の仕様・設計・実装・レビューの該当論点について着手時に上流Skillの検索・取得手順を適用する。対象を一つのWeb機能に絞った英語の一般語で検索し、関連するガイドと必要な共通ガイドだけを取得する。既に同じ版・条件で確認した根拠は再利用する。
- CLIは開発時のみ使用する。Node.js 22以上を前提とし、上流Skillに従って必要な実行権限を取得する。すべてのCLIコマンドに `--telemetry=false` を付ける。検索語に製品固有の識別子、秘密情報、利用者データを含めない。製品依存、ビルド、CIの必須依存には追加しない。
- CLIを利用できない場合は[公式ガイド一覧](https://developer.chrome.com/docs/modern-web-guidance)または[上流のガイド](https://github.com/GoogleChrome/modern-web-guidance/tree/v1.0.4/skills/modern-web-guidance/guides)から該当資料を参照する。取得できない資料・未実行の検証を明記し、取得できたと扱わない。
- 広範な旧式パターンの調査を依頼された場合のみ上流のlegacy-scan手順を適用し、誤検出と既存の必要なフォールバックを区別する。検出結果だけで修正しない。
- ブラウザー互換性は[対応ブラウザーの正本](../../../docs/specs/web/README.md#対応ブラウザーdec-532)に従い、Baselineと対象ブラウザーの実際の対応状況を確認する。Modern Web Guidanceの互換性・フォールバックの推奨は対象環境に照らして適用し、確定方針の変更や追加依存を無断で決定しない。

## 公式資料

必要な論点に対応する節を確認し、規格の必須要件、推奨、Monetailの確定契約を区別する。

- [HTML Living Standard](https://html.spec.whatwg.org/)：要素の意味、フォーム、ダイアログ、フォーカス、ブラウザー既定動作。
- [WCAG 2.2](https://www.w3.org/TR/WCAG22/)：アクセシビリティの確認基準。[共通レイアウトのアクセシビリティ](../../../docs/specs/web/common/layout.md#アクセシビリティdec-535)に従い、対象要件と検証根拠を明示する。
- [MDN Baseline](https://developer.mozilla.org/en-US/docs/Glossary/Baseline/Compatibility)：ブラウザー互換性。
- WebAuthn・OAuth・ASP.NET Core・OWASP ASVSの参照先と採用方針は[API設計Skill](../monetail-api-design/SKILL.md#2-外部資料の採用方針)に従う。

## 設計・レビューの確認観点

- 表示・操作：標準HTML、CSS、DOM APIを優先し、ネイティブのフォーム・ボタン・リンク・dialogの意味と既定動作を尊重する。不要な独自コントロール、フレームワーク、抽象化を増やさない。
- アクセシビリティ：ラベルと関連付け、キーボード操作、フォーカス・復帰、エラー通知、拡大・狭い表示幅、色だけに依存しない識別を確認する。
- 状態・通信：初期表示、処理中の重複操作、空・失敗・取消、入力保持、認証復帰、別アカウント、権限喪失、結果不明・再送、ページ遷移を正本と照合する。通信結果や画面表示をサーバー認可の代替にしない。
- 安全性：Cookie・CSRF・Origin、URL・Web Storage・ログへの秘密情報漏洩、安全なDOM更新、リダイレクト先を確認する。個別の認証・招待・再送契約はAPI・画面の正本に従う。
- 検証：仕様・HTML/CSS/JS・関連API・既存テストを照合し、差分と未決定事項を分離する。合成DOM・WebAuthnテストと実ブラウザー・認証器検証を区別する。関連する[テスト・CI](../../../tests/README.md)に従う。仕様整理だけなら製品コードを変更しない。
