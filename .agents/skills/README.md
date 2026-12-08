# Codex repository-local Skills

This directory contains Microsoft WinUI guidance, monetail architecture rules, and coding-agent behavior guidelines.

- **WinUI 3 (7 skills):** Copied with their supporting reference files from [Microsoft winappCli](https://github.com/microsoft/winappCli/tree/a44d29cc46b302e8d45c2651065a2bbf50576f17/plugins/winui/agent-plugin/skills) at commit `a44d29cc46b302e8d45c2651065a2bbf50576f17`. The [microsoft/win-dev-skills](https://github.com/microsoft/win-dev-skills) marketplace links to the WinUI plugin maintained in that upstream repository.
- **Windows LOB XAML (1 skill):** Taken from the [Microsoft Learn Windows LOB XAML skill](https://learn.microsoft.com/en-us/windows/apps/get-started/line-of-business/windows-lob-xaml-skill) published example (consulted on 2026-11-15).
- **monetail WinUI architecture (1 skill):** Project-specific rules for screen ownership, incremental MainWindow separation, and dependency/state review. [SKILL.md](monetail-winui-architecture/SKILL.md) is maintained locally and is not part of the Microsoft upstream copy.
- **monetail API / DB (3 skills):** [API contract design](monetail-api-design/SKILL.md), [API internal architecture](monetail-api-architecture/SKILL.md), [DB physical design](monetail-db-design/SKILL.md). Apply the relevant skills under AGENTS.md; combine them when a change crosses those boundaries.
- **Modern Web Guidance (1 skill):** Unmodified [SKILL.md](https://github.com/GoogleChrome/modern-web-guidance/blob/583b65a74d801452949eee62242c1e432b804b1e/skills/modern-web-guidance/SKILL.md) from [v1.0.4](https://github.com/GoogleChrome/modern-web-guidance/releases/tag/v1.0.4), with the upstream [Apache 2.0 license](modern-web-guidance/LICENSE.md). The CLI retrieves the guides; do not copy the guide catalog into this repository. The upstream guides use CC BY 4.0. See the [upstream licensing and attribution](https://github.com/GoogleChrome/modern-web-guidance/blob/583b65a74d801452949eee62242c1e432b804b1e/README.md).
- **monetail Web design (1 skill):** [SKILL.md](monetail-web-design/SKILL.md) defines project-specific Web design and review rules, including how to use Modern Web Guidance in ChatGPT and Codex.
- **Karpathy guidelines (1 skill):** Unmodified [community SKILL.md](https://github.com/multica-ai/andrej-karpathy-skills/blob/main/skills/karpathy-guidelines/SKILL.md) (MIT), inspired by Karpathy's observations, not an official Karpathy release. Applies to coding tasks across the project.

Skills are discovered from `.agents/skills/<name>/SKILL.md`. WinUI skills apply to relevant Windows UI tasks; `karpathy-guidelines` applies to design, implementation, and review across the project. They supplement, not supersede, `AGENTS.md`, [WinUI specifications](../../docs/specs/winui/README.md), and canonical specifications.

To update the WinUI skills, compare against a newer upstream commit and copy the complete skill directories (including references). Review changes before merging. For the LOB skill, compare against the Microsoft Learn example.

## Webの適用範囲

Web画面の仕様整理・設計・実装・レビューは [monetail-web-design](monetail-web-design/SKILL.md) と [modern-web-guidance](modern-web-guidance/SKILL.md) を併用する。認証・API契約が関係する場合はAPI設計Skillも適用する。上流Skillは原文のまま管理し、更新時は上流の版・コミット・ライセンス・変更内容を確認する。Monetail固有の運用はWeb設計Skillに記載する。

## WinUIの適用範囲

Microsoft由来のSkillと補足資料は原文を維持する。monetailの適用・優先順位は [AGENTS.md](../../AGENTS.md) と [monetail-winui-architecture](monetail-winui-architecture/SKILL.md) に従う。

| 作業 | 適用するSkill |
| --- | --- |
| 画面構成、MVVM、画面寿命、構造レビュー | [monetail-winui-architecture](monetail-winui-architecture/SKILL.md) |
| XAML・コントロール・画面デザイン | [winui-design](winui-design/SKILL.md) |
| 業務画面の設計・実装・レビュー | [windows-lob-xaml](windows-lob-xaml/SKILL.md) |
| WinUIコードレビュー | [winui-code-review](winui-code-review/SKILL.md) |
| 新規環境・ビルド失敗・クラッシュ | [winui-dev-workflow](winui-dev-workflow/SKILL.md)、前提不足時は [winui-setup](winui-setup/SKILL.md) |
| winappによるUI自動操作・E2E | [winui-ui-testing](winui-ui-testing/SKILL.md) |
| 配布・署名・AOT | [winui-packaging](winui-packaging/SKILL.md) |
| WPFからの移行（該当時のみ） | [winui-wpf-migration](winui-wpf-migration/SKILL.md) |

- 該当Skillは必ず参照する。複数に該当するときは併用する。API・DBだけの変更ではWinUI Skillを読み込まない。
- 補足資料は対象の論点に対応する節だけを読む。既に確認した同一版・同じ使用条件の公式資料やAPIの根拠は再利用する。根拠がない、新規・変更・疑義のある場合は確認する。
- コードレビューの対象は原則変更差分とその影響範囲。各Skillの該当観点は維持し、共通処理・依存・状態・セキュリティへの波及がある場合や全体監査では範囲を広げる。
- 既存の画面契約・検証基準・必須CIを省略しない。実施できない確認は明記する。一般的なSkillの手順でmonetailの採用技術・パッケージ・確定仕様を無断変更しない。
