---
name: monetail-api-design
description: "Design, organize, implement, and review monetail server API contracts. Apply HTTP/JSON standards, Microsoft API design guidance, OAuth/WebAuthn standards, OWASP security checks, and monetail's approved contracts without introducing unapproved behavior or unnecessary abstractions."
---

# monetail API設計・仕様整理・レビュー

## 1. 適用範囲と判断順序

- サーバーAPIの外部契約・標準規格・セキュリティを扱う。設計、仕様整理、実装・リファクタリング、レビュー、Codex向け指示に適用し、認証・全体アカウント管理・業務APIを含む。内部設計・構造レビューは[monetail-api-architecture](../monetail-api-architecture/SKILL.md)を併用する。
- [AGENTS.md](../../../AGENTS.md)の仕様承認ルールと[karpathy-guidelines](../karpathy-guidelines/SKILL.md)の4原則に従う。最初に[文書INDEX](../../../docs/INDEX.md)から対象の正本を選び、[API仕様の記載ルール](../../../docs/specs/api/README.md#1-api仕様書の記載範囲)と対象に適用される共通契約を確認する。
- 採用したプロトコルの規範要件は適用範囲内で遵守する。確定済み契約との矛盾やセキュリティ上の問題を発見した場合は、根拠・影響・修正案を示して利用者に確認する。既存仕様を無断で変更せず、既存仕様を理由に標準違反や脆弱性を正当化しない。
- 外部の推奨設計は比較・判断の材料とし、monetailの確定契約を優先する。認証固有の標準プロトコルや認証境界へ業務APIの共通契約を機械的に適用しない。
- 独自のAPI契約を決める前に、適用する標準規格・公式資料・採用版の既定動作を確認し、標準で十分なものと個別に決める必要のあるものを区別する。標準のまま利用、標準機能の設定、独自実装の順に比較し、必要性と保守負担から選ぶ。既存の独自契約も同じ観点で見直し、変更による影響と合理的な理由を示して承認を得る。意味のない形式統一や過剰な厳密化は避ける。

## 2. 外部資料の採用方針

必要な論点に対応する公式資料の節だけを参照する。引用・指摘には資料の版またはRFC番号、該当節・要件ID、適用理由を示す。規範要件と推奨事項を区別し、参照できなかった資料や未検証事項は明示する。参照資料の更新だけで既存契約を変更しない。

### プロトコル標準（該当範囲で準拠）

| 資料 | 確認事項 |
| --- | --- |
| [RFC 9110: HTTP Semantics](https://www.rfc-editor.org/rfc/rfc9110.html) | HTTPメソッドの意味、安全性・冪等性、ステータスコード、ヘッダー、コンテンツネゴシエーション |
| [RFC 8259: JSON](https://www.rfc-editor.org/rfc/rfc8259.html) | JSONの構文・型・文字列・数値・相互運用性。未知・重複キー、null・省略、精度などの具体的な受付契約はmonetail正本に従う |
| [RFC 9457: Problem Details](https://www.rfc-editor.org/rfc/rfc9457.html) | 認証・業務APIの独自エラー。OAuth固有の標準応答・HTTP境界の本文なし拒否は個別契約に従う |
| [RFC 5789: PATCH](https://www.rfc-editor.org/rfc/rfc5789.html) | 部分更新の意味と原子性。具体的なパッチ形式は個別契約に従う |
| [RFC 9700: OAuth 2.0 Security BCP](https://www.rfc-editor.org/rfc/rfc9700.html) | OAuthの認可コード、PKCE、リダイレクト、トークン漏洩・再利用防止 |
| [RFC 8252: OAuth 2.0 for Native Apps](https://www.rfc-editor.org/rfc/rfc8252.html) | Windowsの外部ブラウザー、公開クライアント、ループバック復帰、PKCE |
| [W3C WebAuthn Level 3](https://www.w3.org/TR/2026/REC-webauthn-3-20260825/) | パスキー登録・認証、challenge・Origin・RP ID・署名検証。採用ライブラリで対応する範囲を確認する |

必要に応じてこれらが参照する関連標準（OAuth 2.0、PKCE、Bearer等）も確認する。WebAuthnの新しい任意機能や未採用の認証方式を自動的に追加しない。

### 設計・実装の指針

- [Microsoft Web API設計ベストプラクティス](https://learn.microsoft.com/ja-jp/azure/architecture/best-practices/api-design)：リソース、URI、HTTP操作、応答、検索・ページング等の基本指針。
- [Microsoft REST API Guidelines](https://github.com/microsoft/api-guidelines)：命名、競合、長時間処理等の関連する設計判断の参考。Azure・Microsoft Graph固有の規約を要求しない。
- [ASP.NET Core 11公式資料](https://learn.microsoft.com/ja-jp/aspnet/core/?view=aspnetcore-11.0)：実装時のフレームワークの動作・認証認可・JSON・検証・エラー処理を確認する。実際のパッケージ版と本番・テストの設定も確認する。

### セキュリティレビュー基準

- [OWASP API Security Top 10（2023）](https://owasp.org/API-Security/editions/2023/en/0x11-t10/)：全APIのリスク点検に用いる。該当しないリスクは適用外と判断する。
- [OWASP ASVS](https://owasp.org/www-project-application-security-verification-standard/)：Level 2を目安に対象機能に該当する要件を選び、版・要件IDと検証根拠を明示する。全面準拠や認証取得を要求せず、未検証の要件を適合済みとしない。

### 現時点で導入を必須としないもの

- ETag/If-Match：既存のrevisionによる排他を置き換えない。HTTP条件付き要求を新設する場合はRFC 9110に従う。
- [OpenAPI](https://spec.openapis.org/oas/latest.html)：実装が揃ってから導入を再検討する。当面はMarkdownを仕様の正本とし、手書き仕様の二重管理を行わない。導入時はASP.NET Core標準のコードからの自動生成を優先する。
- 外部ガイドラインへの形式的な統一のみを目的としたURL・JSONキー・エラーコード・版・再送契約の変更は行わない。

## 3. 仕様整理と実装の手順

1. 対象機能と適用する共通契約を選ぶ。共通契約6文書は[API仕様の入口](../../../docs/specs/api/README.md#2-配置と共通契約)から参照し、認証系は認証固有の正本も読む。
2. 正本・現行コード・関連テストを照合し、確定契約、実装差分、未決定、外部基準との不整合を分ける。旧版の対応機能は必要な範囲で比較する。
3. 確定した外部契約のみを機能別正本に記載する。共通契約は参照し、DB・画面・CLI・実装構造・履歴を重複記載しない。必要な差分は実装台帳で管理し、未決定事項は承認を得てから反映する。
4. 実装する場合は[内部設計Skill](../monetail-api-architecture/SKILL.md)に従い、外部契約を維持する構造を選ぶ。
5. 検証可能な完了条件を定め、対象範囲の仕様・実装・テスト・参照リンクを照合する。実装を変更した場合は[テスト台帳](../../../tests/README.md)に従って検証し、未実施の確認を成功扱いしない。仕様整理だけの場合はコードを変更しない。

## 4. レビューチェックリスト

対象に適用される項目を確認する。

- 標準機能：独自の仕様・実装が必要か、標準の既定動作や設定で代替できないか、維持・変更の理由と影響を確認する。
- HTTP：完全なパス、操作とメソッドの意味、成功・失敗コード、本文の有無、メディア型、キャッシュ、認証方式、必要なヘッダー。HTTPの冪等性と要求IDによる再送保証を区別する。
- JSON・入力：要求・応答の全項目、必須・任意、null・省略、型・精度・範囲、未知・重複キー、正規化、検証順、エラー箇所。例と表の一致。
- 認証・認可：未認証・失効・停止、全体ロールと家計簿ロール、本人対応・対象所有者、他家計簿・他アカウント・項目単位の越権、権限昇格、応答の情報漏洩。UI上の制限をサーバー認可の代替としない。
- セキュリティ境界：Cookie/Bearerの分離、CSRF・Origin、HTTPS・Host、認証コード・トークン・パスキーの秘密保護、ログ、入力・外部通信の安全性、回数制限・資源消費・濫用防止、公開経路の棚卸し。
- データ整合性：更新版、競合応答、原子的な保存・ロールバック、並行更新、成功済み再送・異内容再送、応答喪失、読取整合性、無変更時の扱い。個別契約の例外を維持する。
- 一覧・検索・計算：対象範囲、並び順と同値時の順序、条件・境界値、ページ単位、カーソルの条件結合・改ざん防止、計算精度と丸め、0件・null・障害時の区別。
- 文書・テスト：共通契約との整合、未承認仕様や実装経緯の混入、重複・参照切れ、異常系・認可・境界・競合・再送の検証根拠。未実装や未検証を明示する。

指摘は対象文書・箇所、根拠となる標準または正本、問題と影響、修正案、承認の要否を示す。外部標準の必須要件違反、セキュリティリスク、確定契約との不整合、任意の改善提案を区別し、依頼外の変更を行わない。
