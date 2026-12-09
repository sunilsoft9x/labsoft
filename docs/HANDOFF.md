# Handoff log

Agents append an entry here when they cannot finish a task (see AGENTS.md). Newest at the bottom. When an entry is resolved, add "Resolved: <date>, <how>" under it.

## T-05: Seed inputs need decisions
- Date / tool: 2026-12-09 / Copilot
- What I tried: Read AGENTS.md, T-05 in TASKS.md, Guide 3.3, Spec sections 1 and 5.4, and OPEN_QUESTIONS.md; pulled the latest main and created `task/T-05`.
- Exact error or failing test output: None; implementation is blocked by unanswered seed-data requirements. OPEN_QUESTIONS.md question 8 asks which departments the labs belong to, while the specification gives only example department names. Guide 3.3 also requires the first production SuperAdmin email but does not define where the command obtains it.
- Files touched (branch name): `docs/HANDOFF.md` (`task/T-05`)
- What I think is wrong: The CSV grouping is a requested deliverable and is needed for both seed setup and meaningful tests, so assigning labs to departments would invent business data. A decision is also needed for the source of the initial production SuperAdmin email. Please provide the department mapping and email input contract; no implementation or tests were changed.
- Resolved: 2026-12-09, Claude. Decisions added to Guide 3.3 ("Seed inputs"): provisional sample mapping in `ops/seed/labs.sample.csv` (real mapping is operator data, Open Question 8 no longer blocks), SuperAdmin email via `--superadmin-email` or `Seed:SuperAdminEmail`, CSV validation rules. Continue T-05 on this branch.
