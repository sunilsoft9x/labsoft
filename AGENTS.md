# LabSoft: instructions for AI coding agents

These rules apply to every agent working in this repository: GitHub Copilot (agent mode or coding agent), Google Antigravity, Claude Code, or any other. Read this file at the start of every session.

## What we are building

LabSoft is the laboratory inventory and issue management system for Chitkara University (`labsoft.chitkara.edu.in`). Hierarchy: University > Departments > Labs > Almirahs > Shelves > Boxes.

- Specification (source of truth): `docs/architecture-v2.md`
- Build guide with schema, code sketches and infrastructure: `docs/implementation-guide-v2.md`
- Work list: `TASKS.md`. Do tasks in order, one task per session unless told otherwise.

If the specification and the guide disagree, the specification wins. If something is missing or ambiguous, do NOT invent a business rule: add it to `docs/OPEN_QUESTIONS.md` and continue with the parts that are clear.

## How to work a task

1. Open `TASKS.md`, find the task id you were given (or the first unchecked task whose dependencies are all checked).
2. Read the sections of the docs that the task cites.
3. Implement it on a branch named `task/<id>-<short-name>`.
4. Write or update the tests the task lists. Run them, plus the full fast suite (`./scripts/test.sh`).
5. Only when every "Done when" check passes: tick the box in `TASKS.md`, add one line to `docs/PROGRESS.md` (date, task id, agent/tool name, summary), commit, and open a pull request.

## When you are stuck: hand off, do not hack

If after two honest attempts a check still fails, or a task needs a decision you cannot make, STOP. Do not weaken tests or constraints. Instead append an entry to `docs/HANDOFF.md`:

```
## <task id>: <one-line problem>
- Date / tool:
- What I tried:
- Exact error or failing test output:
- Files touched (branch name):
- What I think is wrong:
```

Commit that file on your branch and push. A different agent (Claude) will pick it up from there.

## Non-negotiable rules

- Never skip, delete, or loosen a test, a database constraint, or an authorisation check to make something pass.
- Stock and authorisation logic is tested against a real PostgreSQL 18 using Testcontainers. Never use the EF Core in-memory provider for these tests.
- The lab of any record being changed is always read from the database, never from the request body.
- Every change to `items.total_qty` or `items.available_qty` writes exactly one `stock_ledger` row in the same transaction. Only `LedgerWriter` may change those two columns.
- Open source only: MIT, Apache-2.0, BSD, PostgreSQL licence, or LGPL used as a library. Never add a package that needs a commercial licence, licence key, or revenue-based "community" licence (for example QuestPDF, IronPDF, Aspose, Syncfusion, NBomber). Record every dependency in `docs/THIRD_PARTY.md`.
- No paid services. Cloudflare is used on the free plan only.
- Never commit secrets. Use `.env.example` and `secrets/*.example` with placeholders.
- Pin every dependency version (central package management for .NET, lockfiles for npm).
- Code must not refer to a specific lab or department code. Labs and departments are data.
- Times are stored in UTC and shown and scheduled in Asia/Kolkata.

## Commands (fill in as tasks create them)

```
./scripts/dev-up.sh          # start postgres + mailpit for development
./scripts/test.sh            # fast suite: unit + integration (needs Docker)
dotnet build backend/LabSoft.sln -warnaserror
npm --prefix frontend run build
npm --prefix frontend run test
./ops/make-secrets.sh        # production: create ./secrets once on the server (never commit)
docker compose up -d --build --wait   # production stack (compose.yaml, Guide 6.1)
./scripts/compose-smoke.sh   # production stack smoke test (throwaway secrets and volumes)
cd mobile && npm ci && npm run typecheck && npm test   # Android staff app (T-37)
```

## Stack (see guide section 1.3)

.NET 10 LTS, ASP.NET Core, EF Core 10 + Npgsql, Hangfire (PostgreSQL storage), MailKit, ClosedXML, PDFsharp/MigraDoc 6, ZXing.Net, Serilog, FluentValidation; PostgreSQL 18; React 19 + TypeScript + Vite + Tailwind 4 + TanStack Query; Expo for the Android staff app; Nginx, cloudflared, certbot; xUnit, Testcontainers, FsCheck, Playwright, Vitest, k6.
