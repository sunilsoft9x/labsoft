# LabSoft

This repository starts with the agent kit. Give agents one task at a time: "Read AGENTS.md, then do task T-01 from TASKS.md."

- `AGENTS.md`: rules for every agent. `CLAUDE.md`, `GEMINI.md`, `.github/copilot-instructions.md` and `.agent/rules/labsoft.md` just point to it, so Copilot, Antigravity and Claude all pick it up.
- `TASKS.md`: 40 ordered tasks with acceptance checks.
- `docs/PROMPTS.md`: copy-paste prompts for every task, in order.
- `docs/AGENT_PLAYBOOK.md`: how to run Copilot and Antigravity on these tasks, with the schedule.
- `docs/`: the v2 specification and build guide as Markdown, plus the progress, handoff and open-questions logs.
