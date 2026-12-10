# Prompts for Copilot and Antigravity

Copy each prompt exactly. Start a **new chat** for every task. Steps follow the schedule in `docs/AGENT_PLAYBOOK.md`: finish and merge a step before starting the next one; when a step has two tasks, run them at the same time in the two tools.

- **Copilot in VS Code:** Copilot Chat, mode **Agent**, paste the Copilot prompt.
- **Copilot on GitHub:** instead of pasting, open the issue with the same number (T-07 = issue #7) and assign it to Copilot. The issue already holds the prompt.
- **Antigravity:** new conversation in **Planning** mode, paste the Antigravity prompt, review the plan, approve.

## Follow-up prompts (either tool)

**CI failed on the pull request:**
```
The CI checks on this pull request failed. Read the failing job's log, fix the cause in code (do not skip or weaken tests), push to the same branch, and tell me what was wrong.
```
**Review comments to address:**
```
Address every review comment on this pull request. For each one, either change the code or reply with the reason it should stay. Re-run ./scripts/test.sh before pushing.
```
**Agent is drifting or touching other tasks:**
```
Stop. Only task T-xx is in scope. Revert changes outside its scope, re-read AGENTS.md and the T-xx entry in TASKS.md, and continue.
```
**Self-check before merging (good for Risk: High tasks):**
```
Review your own diff for task T-xx against AGENTS.md. List anything that changes items.total_qty or available_qty outside LedgerWriter, any lab id taken from a request body, any weakened test or constraint, and any new package with a non-open-source licence. Fix what you find.
```
**Hand over to Claude:** post in the Claude project thread: `T-xx is stuck, see docs/HANDOFF.md on branch task/T-xx`.

## Step 1: T-01 (Antigravity)

**Antigravity: T-01 Repository skeleton**
```
Read AGENTS.md first and follow it strictly. We are doing task T-01 (Repository skeleton) from TASKS.md, and nothing else.
1. Before writing code, produce an implementation plan: the files you will create or change, the doc sections you rely on (docs/architecture-v2.md, docs/implementation-guide-v2.md), and the tests that prove each "Done when" check. Wait for my approval.
2. After approval: pull the latest main, create the branch task/T-01, implement, and write the tests.
3. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check. Use only open-source packages allowed by AGENTS.md.
4. When every "Done when" check passes: tick T-01 in TASKS.md, add a line to docs/PROGRESS.md (date, T-01, Antigravity, summary), commit, push and open a pull request titled "T-01: Repository skeleton" that says "Closes #1".
5. If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 2: T-02 (Antigravity)

**Antigravity: T-02 Dev environment and CI**
```
Read AGENTS.md first and follow it strictly. We are doing task T-02 (Dev environment and CI) from TASKS.md, and nothing else.
1. Before writing code, produce an implementation plan: the files you will create or change, the doc sections you rely on (docs/architecture-v2.md, docs/implementation-guide-v2.md), and the tests that prove each "Done when" check. Wait for my approval.
2. After approval: pull the latest main, create the branch task/T-02, implement, and write the tests.
3. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check. Use only open-source packages allowed by AGENTS.md.
4. When every "Done when" check passes: tick T-02 in TASKS.md, add a line to docs/PROGRESS.md (date, T-02, Antigravity, summary), commit, push and open a pull request titled "T-02: Dev environment and CI" that says "Closes #2".
5. If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 3: T-03 (Copilot)

**Copilot: T-03 Domain model and EF configuration**
```
Read AGENTS.md first and follow it strictly. Then do task T-03 (Domain model and EF configuration) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-03.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-03 in TASKS.md, add a line to docs/PROGRESS.md (date, T-03, Copilot, summary), commit, push and open a pull request titled "T-03: Domain model and EF configuration" that says "Closes #3".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 4: T-04 (Copilot)

**Copilot: T-04 Migration extras: triggers, grants, RLS**
```
Read AGENTS.md first and follow it strictly. Then do task T-04 (Migration extras: triggers, grants, RLS) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-04.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-04 in TASKS.md, add a line to docs/PROGRESS.md (date, T-04, Copilot, summary), commit, push and open a pull request titled "T-04: Migration extras: triggers, grants, RLS" that says "Closes #4".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 5: T-05 (Copilot)

**Copilot: T-05 Seed command**
```
Read AGENTS.md first and follow it strictly. Then do task T-05 (Seed command) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-05.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-05 in TASKS.md, add a line to docs/PROGRESS.md (date, T-05, Copilot, summary), commit, push and open a pull request titled "T-05: Seed command" that says "Closes #5".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 6: T-06 (Copilot)

**Copilot: T-06 StockMath and due-date calculator (pure domain)**
```
Read AGENTS.md first and follow it strictly. Then do task T-06 (StockMath and due-date calculator (pure domain)) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-06.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-06 in TASKS.md, add a line to docs/PROGRESS.md (date, T-06, Copilot, summary), commit, push and open a pull request titled "T-06: StockMath and due-date calculator (pure domain)" that says "Closes #6".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 7: T-07 (Copilot)

**Copilot: T-07 LedgerWriter with per-item hash chain**
```
Read AGENTS.md first and follow it strictly. Then do task T-07 (LedgerWriter with per-item hash chain) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-07.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-07 in TASKS.md, add a line to docs/PROGRESS.md (date, T-07, Copilot, summary), commit, push and open a pull request titled "T-07: LedgerWriter with per-item hash chain" that says "Closes #7".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 8: T-08 (Copilot)

**Copilot: T-08 Transaction runner, RLS scope and idempotency middleware**
```
Read AGENTS.md first and follow it strictly. Then do task T-08 (Transaction runner, RLS scope and idempotency middleware) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-08.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-08 in TASKS.md, add a line to docs/PROGRESS.md (date, T-08, Copilot, summary), commit, push and open a pull request titled "T-08: Transaction runner, RLS scope and idempotency middleware" that says "Closes #8".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 9: T-09 (Copilot)

**Copilot: T-09 Google sign-in, cookie session, /api/me**
```
Read AGENTS.md first and follow it strictly. Then do task T-09 (Google sign-in, cookie session, /api/me) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-09.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-09 in TASKS.md, add a line to docs/PROGRESS.md (date, T-09, Copilot, summary), commit, push and open a pull request titled "T-09: Google sign-in, cookie session, /api/me" that says "Closes #9".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 10: T-10 (Copilot) + T-18 (Antigravity)

**Copilot: T-10 Permission service and LabGuard**
```
Read AGENTS.md first and follow it strictly. Then do task T-10 (Permission service and LabGuard) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-10.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-10 in TASKS.md, add a line to docs/PROGRESS.md (date, T-10, Copilot, summary), commit, push and open a pull request titled "T-10: Permission service and LabGuard" that says "Closes #10".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

**Antigravity: T-18 Web app shell, login, API client**
```
Read AGENTS.md first and follow it strictly. We are doing task T-18 (Web app shell, login, API client) from TASKS.md, and nothing else.
1. Before writing code, produce an implementation plan: the files you will create or change, the doc sections you rely on (docs/architecture-v2.md, docs/implementation-guide-v2.md), and the tests that prove each "Done when" check. Wait for my approval.
2. After approval: pull the latest main, create the branch task/T-18, implement, and write the tests.
3. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check. Use only open-source packages allowed by AGENTS.md.
4. When every "Done when" check passes: tick T-18 in TASKS.md, add a line to docs/PROGRESS.md (date, T-18, Antigravity, summary), commit, push and open a pull request titled "T-18: Web app shell, login, API client" that says "Closes #18".
5. If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
6. This is a UI task: start the dev stack, open the screen in your browser, walk through the "Done when" flow, and attach screenshots to your walkthrough.
```

## Step 11: T-11 (Copilot)

**Copilot: T-11 Departments, labs, courses, settings APIs**
```
Read AGENTS.md first and follow it strictly. Then do task T-11 (Departments, labs, courses, settings APIs) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-11.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-11 in TASKS.md, add a line to docs/PROGRESS.md (date, T-11, Copilot, summary), commit, push and open a pull request titled "T-11: Departments, labs, courses, settings APIs" that says "Closes #11".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 12: T-12 (Copilot)

**Copilot: T-12 Students: registry import, lookup, self profile**
```
Read AGENTS.md first and follow it strictly. Then do task T-12 (Students: registry import, lookup, self profile) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-12.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-12 in TASKS.md, add a line to docs/PROGRESS.md (date, T-12, Copilot, summary), commit, push and open a pull request titled "T-12: Students: registry import, lookup, self profile" that says "Closes #12".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 13: T-13 (Copilot)

**Copilot: T-13 Items, storage locations, scan endpoint**
```
Read AGENTS.md first and follow it strictly. Then do task T-13 (Items, storage locations, scan endpoint) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-13.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-13 in TASKS.md, add a line to docs/PROGRESS.md (date, T-13, Copilot, summary), commit, push and open a pull request titled "T-13: Items, storage locations, scan endpoint" that says "Closes #13".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 14: T-14 (Copilot) + T-21 (Antigravity)

**Copilot: T-14 StockService: issue (Hourly basket)**
```
Read AGENTS.md first and follow it strictly. Then do task T-14 (StockService: issue (Hourly basket)) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-14.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-14 in TASKS.md, add a line to docs/PROGRESS.md (date, T-14, Copilot, summary), commit, push and open a pull request titled "T-14: StockService: issue (Hourly basket)" that says "Closes #14".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

**Antigravity: T-21 Items, storage and student portal screens**
```
Read AGENTS.md first and follow it strictly. We are doing task T-21 (Items, storage and student portal screens) from TASKS.md, and nothing else.
1. Before writing code, produce an implementation plan: the files you will create or change, the doc sections you rely on (docs/architecture-v2.md, docs/implementation-guide-v2.md), and the tests that prove each "Done when" check. Wait for my approval.
2. After approval: pull the latest main, create the branch task/T-21, implement, and write the tests.
3. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check. Use only open-source packages allowed by AGENTS.md.
4. When every "Done when" check passes: tick T-21 in TASKS.md, add a line to docs/PROGRESS.md (date, T-21, Antigravity, summary), commit, push and open a pull request titled "T-21: Items, storage and student portal screens" that says "Closes #21".
5. If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
6. This is a UI task: start the dev stack, open the screen in your browser, walk through the "Done when" flow, and attach screenshots to your walkthrough.
```

## Step 15: T-15 (Copilot) + T-19 (Antigravity)

**Copilot: T-15 StockService: return and consumable settlement**
```
Read AGENTS.md first and follow it strictly. Then do task T-15 (StockService: return and consumable settlement) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-15.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-15 in TASKS.md, add a line to docs/PROGRESS.md (date, T-15, Copilot, summary), commit, push and open a pull request titled "T-15: StockService: return and consumable settlement" that says "Closes #15".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

**Antigravity: T-19 Counter desk screen (/desk)**
```
Read AGENTS.md first and follow it strictly. We are doing task T-19 (Counter desk screen (/desk)) from TASKS.md, and nothing else.
1. Before writing code, produce an implementation plan: the files you will create or change, the doc sections you rely on (docs/architecture-v2.md, docs/implementation-guide-v2.md), and the tests that prove each "Done when" check. Wait for my approval.
2. After approval: pull the latest main, create the branch task/T-19, implement, and write the tests.
3. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check. Use only open-source packages allowed by AGENTS.md.
4. When every "Done when" check passes: tick T-19 in TASKS.md, add a line to docs/PROGRESS.md (date, T-19, Antigravity, summary), commit, push and open a pull request titled "T-19: Counter desk screen (/desk)" that says "Closes #19".
5. If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
6. This is a UI task: start the dev stack, open the screen in your browser, walk through the "Done when" flow, and attach screenshots to your walkthrough.
```

## Step 16: T-16 (Copilot) + T-20 (Antigravity)

**Copilot: T-16 Outbox, mail sender, receipts**
```
Read AGENTS.md first and follow it strictly. Then do task T-16 (Outbox, mail sender, receipts) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-16.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-16 in TASKS.md, add a line to docs/PROGRESS.md (date, T-16, Copilot, summary), commit, push and open a pull request titled "T-16: Outbox, mail sender, receipts" that says "Closes #16".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

**Antigravity: T-20 Returns screen and settle dialog (/desk/returns)**
```
Read AGENTS.md first and follow it strictly. We are doing task T-20 (Returns screen and settle dialog (/desk/returns)) from TASKS.md, and nothing else.
1. Before writing code, produce an implementation plan: the files you will create or change, the doc sections you rely on (docs/architecture-v2.md, docs/implementation-guide-v2.md), and the tests that prove each "Done when" check. Wait for my approval.
2. After approval: pull the latest main, create the branch task/T-20, implement, and write the tests.
3. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check. Use only open-source packages allowed by AGENTS.md.
4. When every "Done when" check passes: tick T-20 in TASKS.md, add a line to docs/PROGRESS.md (date, T-20, Antigravity, summary), commit, push and open a pull request titled "T-20: Returns screen and settle dialog (/desk/returns)" that says "Closes #20".
5. If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
6. This is a UI task: start the dev stack, open the screen in your browser, walk through the "Done when" flow, and attach screenshots to your walkthrough.
```

## Step 17: T-17 (Copilot)

**Copilot: T-17 Authorisation matrix test suite**
```
Read AGENTS.md first and follow it strictly. Then do task T-17 (Authorisation matrix test suite) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-17.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-17 in TASKS.md, add a line to docs/PROGRESS.md (date, T-17, Copilot, summary), commit, push and open a pull request titled "T-17: Authorisation matrix test suite" that says "Closes #17".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 18: T-22 (Copilot) + T-29 (Antigravity)

**Copilot: T-22 Days loans: request, approve, handover, extend**
```
Read AGENTS.md first and follow it strictly. Then do task T-22 (Days loans: request, approve, handover, extend) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-22.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-22 in TASKS.md, add a line to docs/PROGRESS.md (date, T-22, Copilot, summary), commit, push and open a pull request titled "T-22: Days loans: request, approve, handover, extend" that says "Closes #22".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

**Antigravity: T-29 Labels PDF**
```
Read AGENTS.md first and follow it strictly. We are doing task T-29 (Labels PDF) from TASKS.md, and nothing else.
1. Before writing code, produce an implementation plan: the files you will create or change, the doc sections you rely on (docs/architecture-v2.md, docs/implementation-guide-v2.md), and the tests that prove each "Done when" check. Wait for my approval.
2. After approval: pull the latest main, create the branch task/T-29, implement, and write the tests.
3. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check. Use only open-source packages allowed by AGENTS.md.
4. When every "Done when" check passes: tick T-29 in TASKS.md, add a line to docs/PROGRESS.md (date, T-29, Antigravity, summary), commit, push and open a pull request titled "T-29: Labels PDF" that says "Closes #29".
5. If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 19: T-23 (Copilot)

**Copilot: T-23 Incidents and write-offs**
```
Read AGENTS.md first and follow it strictly. Then do task T-23 (Incidents and write-offs) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-23.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-23 in TASKS.md, add a line to docs/PROGRESS.md (date, T-23, Copilot, summary), commit, push and open a pull request titled "T-23: Incidents and write-offs" that says "Closes #23".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 20: T-24 (Copilot)

**Copilot: T-24 Purchase orders and goods receipt**
```
Read AGENTS.md first and follow it strictly. Then do task T-24 (Purchase orders and goods receipt) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-24.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-24 in TASKS.md, add a line to docs/PROGRESS.md (date, T-24, Copilot, summary), commit, push and open a pull request titled "T-24: Purchase orders and goods receipt" that says "Closes #24".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 21: T-25 (Copilot)

**Copilot: T-25 Inter-lab transfers, lab archive and merge**
```
Read AGENTS.md first and follow it strictly. Then do task T-25 (Inter-lab transfers, lab archive and merge) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-25.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-25 in TASKS.md, add a line to docs/PROGRESS.md (date, T-25, Copilot, summary), commit, push and open a pull request titled "T-25: Inter-lab transfers, lab archive and merge" that says "Closes #25".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 22: T-26 (Copilot)

**Copilot: T-26 Holds and reminder jobs**
```
Read AGENTS.md first and follow it strictly. Then do task T-26 (Holds and reminder jobs) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-26.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-26 in TASKS.md, add a line to docs/PROGRESS.md (date, T-26, Copilot, summary), commit, push and open a pull request titled "T-26: Holds and reminder jobs" that says "Closes #26".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 23: T-27 (Copilot)

**Copilot: T-27 Low-stock digest and integrity job**
```
Read AGENTS.md first and follow it strictly. Then do task T-27 (Low-stock digest and integrity job) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-27.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-27 in TASKS.md, add a line to docs/PROGRESS.md (date, T-27, Copilot, summary), commit, push and open a pull request titled "T-27: Low-stock digest and integrity job" that says "Closes #27".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 24: T-28 (Copilot)

**Copilot: T-28 Stocktake (shelf audit)**
```
Read AGENTS.md first and follow it strictly. Then do task T-28 (Stocktake (shelf audit)) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-28.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-28 in TASKS.md, add a line to docs/PROGRESS.md (date, T-28, Copilot, summary), commit, push and open a pull request titled "T-28: Stocktake (shelf audit)" that says "Closes #28".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 25: T-30 (Copilot)

**Copilot: T-30 Reports and export jobs**
```
Read AGENTS.md first and follow it strictly. Then do task T-30 (Reports and export jobs) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-30.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-30 in TASKS.md, add a line to docs/PROGRESS.md (date, T-30, Copilot, summary), commit, push and open a pull request titled "T-30: Reports and export jobs" that says "Closes #30".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 25a: T-30a (Copilot)

**Copilot: T-30a Fast text search**
```
Read AGENTS.md first and follow it strictly. Then do task T-30a (Fast text search) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-30a.
2. Read Guide 4.12 in docs/implementation-guide-v2.md and the existing item list and student endpoints.
3. Implement the task and write the tests listed under "Done when". Use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-30a in TASKS.md, add a line to docs/PROGRESS.md (date, T-30a, Copilot, summary), commit, push and open a pull request titled "T-30a: Fast text search".
For a small gap the docs do not answer, choose the option that loses no data, record it in docs/PROGRESS.md and carry on. Stop and write docs/HANDOFF.md only if a check still fails after two attempts.
```

## Step 26: T-36 (Copilot) + T-31 (Antigravity)

**Copilot: T-36 Mobile auth endpoints**
```
Read AGENTS.md first and follow it strictly. Then do task T-36 (Mobile auth endpoints) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-36.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-36 in TASKS.md, add a line to docs/PROGRESS.md (date, T-36, Copilot, summary), commit, push and open a pull request titled "T-36: Mobile auth endpoints" that says "Closes #36".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

**Antigravity: T-31 Governance screens**
```
Read AGENTS.md first and follow it strictly. We are doing task T-31 (Governance screens) from TASKS.md, and nothing else.
1. Before writing code, produce an implementation plan: the files you will create or change, the doc sections you rely on (docs/architecture-v2.md, docs/implementation-guide-v2.md), and the tests that prove each "Done when" check. Wait for my approval.
2. After approval: pull the latest main, create the branch task/T-31, implement, and write the tests.
3. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check. Use only open-source packages allowed by AGENTS.md.
4. When every "Done when" check passes: tick T-31 in TASKS.md, add a line to docs/PROGRESS.md (date, T-31, Antigravity, summary), commit, push and open a pull request titled "T-31: Governance screens" that says "Closes #31".
5. If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
6. This is a UI task: start the dev stack, open the screen in your browser, walk through the "Done when" flow, and attach screenshots to your walkthrough.
```

## Step 27: T-35 (Copilot) + T-32 (Antigravity)

**Copilot: T-35 Backups to Google Drive, OneDrive, NAS**
```
Read AGENTS.md first and follow it strictly. Then do task T-35 (Backups to Google Drive, OneDrive, NAS) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-35.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-35 in TASKS.md, add a line to docs/PROGRESS.md (date, T-35, Copilot, summary), commit, push and open a pull request titled "T-35: Backups to Google Drive, OneDrive, NAS" that says "Closes #35".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

**Antigravity: T-32 Production containers and compose**
```
Read AGENTS.md first and follow it strictly. We are doing task T-32 (Production containers and compose) from TASKS.md, and nothing else.
1. Before writing code, produce an implementation plan: the files you will create or change, the doc sections you rely on (docs/architecture-v2.md, docs/implementation-guide-v2.md), and the tests that prove each "Done when" check. Wait for my approval.
2. After approval: pull the latest main, create the branch task/T-32, implement, and write the tests.
3. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check. Use only open-source packages allowed by AGENTS.md.
4. When every "Done when" check passes: tick T-32 in TASKS.md, add a line to docs/PROGRESS.md (date, T-32, Antigravity, summary), commit, push and open a pull request titled "T-32: Production containers and compose" that says "Closes #32".
5. If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 28: T-33 (Antigravity)

**Antigravity: T-33 Nginx listeners and certificates**
```
Read AGENTS.md first and follow it strictly. We are doing task T-33 (Nginx listeners and certificates) from TASKS.md, and nothing else.
1. Before writing code, produce an implementation plan: the files you will create or change, the doc sections you rely on (docs/architecture-v2.md, docs/implementation-guide-v2.md), and the tests that prove each "Done when" check. Wait for my approval.
2. After approval: pull the latest main, create the branch task/T-33, implement, and write the tests.
3. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check. Use only open-source packages allowed by AGENTS.md.
4. When every "Done when" check passes: tick T-33 in TASKS.md, add a line to docs/PROGRESS.md (date, T-33, Antigravity, summary), commit, push and open a pull request titled "T-33: Nginx listeners and certificates" that says "Closes #33".
5. If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 29: T-34 (Antigravity)

**Antigravity: T-34 Cloudflare Tunnel and Access (free plan)**
```
Read AGENTS.md first and follow it strictly. We are doing task T-34 (Cloudflare Tunnel and Access (free plan)) from TASKS.md, and nothing else.
1. Before writing code, produce an implementation plan: the files you will create or change, the doc sections you rely on (docs/architecture-v2.md, docs/implementation-guide-v2.md), and the tests that prove each "Done when" check. Wait for my approval.
2. After approval: pull the latest main, create the branch task/T-34, implement, and write the tests.
3. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check. Use only open-source packages allowed by AGENTS.md.
4. When every "Done when" check passes: tick T-34 in TASKS.md, add a line to docs/PROGRESS.md (date, T-34, Antigravity, summary), commit, push and open a pull request titled "T-34: Cloudflare Tunnel and Access (free plan)" that says "Closes #34".
5. If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 30: T-37 (Antigravity)

**Antigravity: T-37 Android staff app**
```
Read AGENTS.md first and follow it strictly. We are doing task T-37 (Android staff app) from TASKS.md, and nothing else.
1. Before writing code, produce an implementation plan: the files you will create or change, the doc sections you rely on (docs/architecture-v2.md, docs/implementation-guide-v2.md), and the tests that prove each "Done when" check. Wait for my approval.
2. After approval: pull the latest main, create the branch task/T-37, implement, and write the tests.
3. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check. Use only open-source packages allowed by AGENTS.md.
4. When every "Done when" check passes: tick T-37 in TASKS.md, add a line to docs/PROGRESS.md (date, T-37, Antigravity, summary), commit, push and open a pull request titled "T-37: Android staff app" that says "Closes #37".
5. If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
6. This is a UI task: start the dev stack, open the screen in your browser, walk through the "Done when" flow, and attach screenshots to your walkthrough.
```

## Step 31: T-38 (Copilot)

**Copilot: T-38 Load test**
```
Read AGENTS.md first and follow it strictly. Then do task T-38 (Load test) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-38.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-38 in TASKS.md, add a line to docs/PROGRESS.md (date, T-38, Copilot, summary), commit, push and open a pull request titled "T-38: Load test" that says "Closes #38".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 32: T-39 (Copilot)

**Copilot: T-39 Security review**
```
Read AGENTS.md first and follow it strictly. Then do task T-39 (Security review) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-39.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-39 in TASKS.md, add a line to docs/PROGRESS.md (date, T-39, Copilot, summary), commit, push and open a pull request titled "T-39: Security review" that says "Closes #39".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```

## Step 33: T-40 (Copilot)

**Copilot: T-40 Data migration and pilot**
```
Read AGENTS.md first and follow it strictly. Then do task T-40 (Data migration and pilot) from TASKS.md, and nothing else.
1. Pull the latest main and create the branch task/T-40.
2. Read the sections of docs/architecture-v2.md and docs/implementation-guide-v2.md that the task cites.
3. Implement the task and write the tests listed under "Done when". Stock and permission tests must use Testcontainers with PostgreSQL 18, never the in-memory provider.
4. Run ./scripts/test.sh and the builds. Fix failures without weakening any test, constraint or permission check.
5. When every "Done when" check passes: tick T-40 in TASKS.md, add a line to docs/PROGRESS.md (date, T-40, Copilot, summary), commit, push and open a pull request titled "T-40: Data migration and pilot" that says "Closes #40".
If a check still fails after two attempts, or you need a decision the docs do not answer, stop: write an entry in docs/HANDOFF.md (what you tried, exact error, files touched), commit it on the branch, push, and tell me.
```
