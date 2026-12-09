# Handoff log

Agents append an entry here when they cannot finish a task (see AGENTS.md). Newest at the bottom. When an entry is resolved, add "Resolved: <date>, <how>" under it.

## T-05: Seed inputs need decisions
- Date / tool: 2026-12-09 / Copilot
- What I tried: Read AGENTS.md, T-05 in TASKS.md, Guide 3.3, Spec sections 1 and 5.4, and OPEN_QUESTIONS.md; pulled the latest main and created `task/T-05`.
- Exact error or failing test output: None; implementation is blocked by unanswered seed-data requirements. OPEN_QUESTIONS.md question 8 asks which departments the labs belong to, while the specification gives only example department names. Guide 3.3 also requires the first production SuperAdmin email but does not define where the command obtains it.
- Files touched (branch name): `docs/HANDOFF.md` (`task/T-05`)
- What I think is wrong: The CSV grouping is a requested deliverable and is needed for both seed setup and meaningful tests, so assigning labs to departments would invent business data. A decision is also needed for the source of the initial production SuperAdmin email. Please provide the department mapping and email input contract; no implementation or tests were changed.
- Resolved: 2026-12-09, Claude. Decisions added to Guide 3.3 ("Seed inputs"): provisional sample mapping in `ops/seed/labs.sample.csv` (real mapping is operator data, Open Question 8 no longer blocks), SuperAdmin email via `--superadmin-email` or `Seed:SuperAdminEmail`, CSV validation rules. Continue T-05 on this branch.

## T-06: Due-date rules need decisions
- Date / tool: 2026-12-09 / Copilot
- What I tried: Pulled latest main, created `task/T-06`, and read T-06, Spec sections 5.2-5.5 and 6.1, and Guide section 4.4 and the issue and lab settings schema. Searched the specification and guide for additional due-date and working-hours rules.
- Exact error or failing test output: None; implementation is blocked by unspecified business rules. Spec 6.1 caps an Hourly loan due after closing and rolls a Days loan due on a non-working day forward, but does not define Hourly loans crossing midnight or due before opening, whether handover outside working hours is permitted, or the time used for a rolled Days loan. A handover at or after closing also conflicts with Guide 3.1's `due_at > issued_at` constraint if capped to that day's closing time.
- Files touched (branch name): `docs/OPEN_QUESTIONS.md`, `docs/HANDOFF.md` (`task/T-06`).
- What I think is wrong: The required calculator cannot honour opening hours and produce unambiguous valid due dates for these cases without a business decision. Open question 9 records the decisions needed; no implementation or tests were changed.
- Resolved: 2026-12-09, Claude. Rules written into Spec 6.1 "Due-date rules" (counter must be open for hand-over; Hourly capped at same-day close; Days = date + N, roll to next working day, due at close_time; extensions; settings fallback). Continue T-06 on this branch; unit tests should cover each numbered rule.

## T-09: Effective fallback permissions need an absence model
- Date / tool: 2026-12-09 / Copilot
- What I tried: Pulled latest main, created `task/T-09`, and read T-09, Guide 4.1-4.3 and the staff-role schema, Spec 2.1-2.2 and 3.2-3.3, the existing request middleware, and open questions. Searched the docs and backend for an Incharge absence model and `/api/me` response contract.
- Exact error or failing test output: None; implementation is blocked by an unspecified authorization decision. T-09 requires `/api/me` to return effective permissions; Spec 3.2 makes Department Head approvals conditional on Incharge availability, and Guide 4.3 requires checking whether all Incharges are marked absent. The specified and implemented staff-role schemas have no absence state or rules for marking it. The docs also do not define how `/api/me` represents conditional fallback and view-only permissions.
- Files touched (branch name): `docs/OPEN_QUESTIONS.md`, `docs/HANDOFF.md` (`task/T-09`).
- What I think is wrong: Computing effective fallback approvals without knowing how absence is recorded would invent an authorization rule; returning ordinary approval permissions or silently omitting them could misrepresent access. Open question 10 records the decision needed. No implementation or tests were changed.
- Resolved: 2026-12-09, Claude. Spec 3.2 "Incharge absence and fallback": absence is `staff_lab_roles.absent_until` (migration in T-10); fallback is evaluated at action time by T-10; `/api/me` returns per-lab permission modes full/view/fallback plus `inchargeAvailable` (true for any assigned Incharge until the column exists). Continue T-09 on this branch.
