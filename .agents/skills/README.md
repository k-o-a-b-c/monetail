# Codex repository-local Skills

This directory contains Microsoft WinUI guidance, monetail architecture rules, and coding-agent behavior guidelines.

- **WinUI 3 (7 skills):** Copied with their supporting reference files from [Microsoft winappCli](https://github.com/microsoft/winappCli/tree/a44d29cc46b302e8d45c2651065a2bbf50576f17/plugins/winui/agent-plugin/skills) at commit `a44d29cc46b302e8d45c2651065a2bbf50576f17`. The [microsoft/win-dev-skills](https://github.com/microsoft/win-dev-skills) marketplace links to the WinUI plugin maintained in that upstream repository.
- **Windows LOB XAML (1 skill):** Taken from the [Microsoft Learn Windows LOB XAML skill](https://learn.microsoft.com/en-us/windows/apps/get-started/line-of-business/windows-lob-xaml-skill) published example (consulted on 2026-11-15).
- **monetail WinUI architecture (1 skill):** Project-specific rules for screen ownership, incremental MainWindow separation, and dependency/state review. [SKILL.md](monetail-winui-architecture/SKILL.md) is maintained locally and is not part of the Microsoft upstream copy.
- **monetail API / DB (3 skills):** [API contract design](monetail-api-design/SKILL.md), [API internal architecture](monetail-api-architecture/SKILL.md), [DB physical design](monetail-db-design/SKILL.md). Apply the relevant skills under AGENTS.md; combine them when a change crosses those boundaries.
- **Karpathy guidelines (1 skill):** Unmodified [community SKILL.md](https://github.com/multica-ai/andrej-karpathy-skills/blob/main/skills/karpathy-guidelines/SKILL.md) (MIT), inspired by Karpathy's observations, not an official Karpathy release. Applies to coding tasks across the project.

Skills are discovered from `.agents/skills/<name>/SKILL.md`. WinUI skills apply to relevant Windows UI tasks; `karpathy-guidelines` applies to design, implementation, and review across the project. They supplement, not supersede, `AGENTS.md`, [WinUI specifications](../../docs/specs/winui/README.md), and canonical specifications.

To update the WinUI skills, compare against a newer upstream commit and copy the complete skill directories (including references). Review changes before merging. For the LOB skill, compare against the Microsoft Learn example.
