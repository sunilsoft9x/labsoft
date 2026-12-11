# LabSoft build tasks

How to use this list:

- Give an agent one task at a time. A good prompt is: **"Read AGENTS.md, then do task T-07 from TASKS.md."** Everything the agent needs is in the repo.
- **Tool** is a suggestion. *Antigravity* suits tasks that touch many files or need a browser check (scaffolding, UI). *Copilot* (agent mode in VS Code, or assigning a GitHub issue to the Copilot coding agent) suits focused backend tasks with clear tests. Either can do any task.
- **Risk: High** marks tasks where a subtle mistake corrupts stock or leaks data between labs. Review those pull requests line by line, or ask Claude to review them.
- An agent that gets stuck writes to `docs/HANDOFF.md` and stops (see AGENTS.md). Claude takes over from there.
- Tick a box only when every "Done when" check passes.

References like "Spec 5.3" point to `docs/architecture-v2.md`; "Guide 4.4" points to `docs/implementation-guide-v2.md`.

---

## Phase 0: Foundations

- [x] **T-01 Repository skeleton** · Tool: Antigravity · Depends: none
  Create the layout in Guide 2: `backend/` solution with Domain, Application, Infrastructure, WebApi projects and three test projects; `frontend/` (Vite React TS); `mobile/` (empty placeholder); `nginx/`, `ops/`, `scripts/`, `e2e/`. Add `Directory.Packages.props` (central package management, .NET 10), `.editorconfig`, `.gitignore`, `docs/THIRD_PARTY.md`.
  Done when: `dotnet build backend/LabSoft.sln -warnaserror` and `npm --prefix frontend run build` both succeed; empty test projects run.

- [x] **T-02 Dev environment and CI** · Tool: Antigravity · Depends: T-01
  `compose.dev.yaml` with `postgres:18` and Mailpit; `scripts/dev-up.sh`, `scripts/test.sh`. GitHub Actions workflow: build backend with warnings as errors, run all .NET tests (Docker available on the runner for Testcontainers), build and test frontend.
  Done when: CI is green on a pull request; `./scripts/dev-up.sh` starts Postgres and Mailpit locally.

- [x] **T-03 Domain model and EF configuration** · Tool: Copilot · Depends: T-01 · Risk: High
  Entities, enums and EF Core configurations for every table in Guide 3.1 (departments, labs, lab_settings, courses, mappings, staff and role tables, students, holds, units, storage_locations, items, asset_units, purchase orders, issues, issue_lines, incidents, lab_transfers, stock_ledger, admin_audit_log, notification_outbox, refresh_tokens, idempotency_records). Snake-case naming, `numeric(12,3)` quantities, text + CHECK enums, ids from `Guid.CreateVersion7()`.
  Done when: the generated migration's SQL matches Guide 3.1 table by table (columns, types, CHECKs, unique indexes, `UNIQUE NULLS NOT DISTINCT` on lab_settings).

- [x] **T-04 Migration extras: triggers, grants, RLS** · Tool: Copilot · Depends: T-03 · Risk: High
  In migrations via `migrationBuilder.Sql`: `forbid_mutation` triggers on `stock_ledger` and `admin_audit_log`; roles `labsoft_owner` (migrations) and `labsoft_app` (runtime) with grants from Guide 3.2; RLS policies on every lab-scoped table using `app.lab_ids` and `app.bypass_rls`. A `migrate` command in the WebApi entry point.
  Done when: integration test on a fresh PostgreSQL 18 container proves: UPDATE or DELETE on `stock_ledger` raises as `labsoft_app` and as owner; with `app.lab_ids` set to lab A, a query for lab B items returns zero rows.

- [x] **T-05 Seed command** · Tool: Copilot · Depends: T-04
  `seed --env dev` and `seed --env prod --labs labs.csv` per Guide 3.3. Opening balances go through the ledger (`OpeningBalance`). Prod mode refuses if data exists. Include a sample `labs.csv` built from Spec section 1 grouped into departments.
  Done when: running dev seed twice gives the same data (idempotent); ledger rows exist for every opening balance; conservation check (Spec 5.4) passes on seeded data.

## Phase 1: Counter MVP

- [x] **T-06 StockMath and due-date calculator (pure domain)** · Tool: Copilot · Depends: T-03 · Risk: High
  `StockMath` (Guide 4.4), `DueCalculator` honouring lab open/close time and working days (Spec 6.1), issue state machine (Spec 5.2).
  Done when: unit tests cover every formula row in Spec 5.3 and the worked examples in Spec 5.5; FsCheck property test runs random command sequences and the conservation invariant and `0 <= available <= total` always hold.

- [x] **T-07 LedgerWriter with per-item hash chain** · Tool: Copilot · Depends: T-04, T-06 · Risk: High
  As in Guide 4.4 "LedgerWriter". Only this class changes item quantities.
  Done when: integration tests show each call writes one ledger row with correct before/after values and a valid hash chain; a negative-available attempt throws and rolls back.

- [x] **T-08 Transaction runner, RLS scope and idempotency middleware** · Tool: Copilot · Depends: T-04 · Risk: High
  `TxRunner` (READ COMMITTED, retry on 40001/40P01 up to 3 times), `DbScopeMiddleware` (sets `app.lab_ids` transaction-locally from assignments incl. Department Head departments), `IdempotencyMiddleware`.
  Done when: tests show a repeated Idempotency-Key returns the same response and writes nothing new; pooled connections never carry a previous request's lab scope.

- [x] **T-09 Google sign-in, cookie session, /api/me** · Tool: Copilot · Depends: T-03
  Guide 4.1 and 4.2: Google ID token validation (aud list, hd, email_verified, sub binding), cookie auth with PostgreSQL ticket store, antiforgery, rate limiting, `/api/me` returning labs and effective permissions.
  Done when: API tests with a test token issuer cover: wrong hd, unverified email, unknown user (403), sub mismatch (403), success sets an HttpOnly Secure cookie; no token is returned in the body.

- [x] **T-10 Permission service and LabGuard** · Tool: Copilot · Depends: T-09 · Risk: High
  Role defaults from the matrix in Spec 3.2 (including Department Head "View" and "Fallback"), overrides (grant/deny), 60 s cache, `LabGuard.RequireAsync`. Incharge absence per Spec 3.2 "Incharge absence and fallback": migration adding `staff_lab_roles.absent_until`, the absence endpoint, and action-time fallback evaluation.
  Done when: a data-driven test asserts every cell of the Spec 3.2 matrix; revoking a role takes effect within 60 s. A Department Head can approve a Days loan only while the lab has no available Incharge, and the approval has `is_fallback = true`.

- [x] **T-11 Departments, labs, courses, settings APIs** · Tool: Copilot · Depends: T-10
  CRUD and archive for departments and labs, move lab to another department, courses and mappings, lab settings (Guide 4.7, 4.10).
  Done when: archiving a department with active labs returns 409; a Department Head can create a lab only in their own department; moving a lab keeps old issues and ledger rows under the old `department_id`.

- [x] **T-12 Students: registry import, lookup, self profile** · Tool: Copilot · Depends: T-10
  CSV import job (upsert by roll number, deactivate missing), `GET /api/students/lookup`, `GET/PATCH /api/students/me`, holds read model.
  Done when: tests cover import add/update/deactivate; lookup requires staff and is rate-limited; students can change only phone and notification preferences.

- [x] **T-13 Items, storage locations, scan endpoint** · Tool: Copilot · Depends: T-10
  Items CRUD (cost hidden without `cost.view`), almirah/shelf/box tree, `GET /api/labs/{labId}/scan/{code}` resolving lab-scoped `LS1:I:`, `LS1:A:`, `LS1:L:` codes and roll numbers / ID-card values (Spec 4.3).
  Done when: each code type resolves to the right typed result; an item from another lab is not found.

- [x] **T-14 StockService: issue (Hourly basket)** · Tool: Copilot · Depends: T-07, T-08, T-10, T-12, T-13 · Risk: High
  `IssueAsync` from Guide 4.4: holds check, ordered row locks, serialised units, limits, due date, ledger, outbox receipt.
  Done when: integration tests pass for single and multi-line baskets; **concurrency test** (Guide 7): 50 parallel single-unit issues against available 10 gives exactly 10 successes and 10 ledger rows; two baskets locking shared items in opposite order never surface a deadlock.

- [x] **T-15 StockService: return and consumable settlement** · Tool: Copilot · Depends: T-14 · Risk: High
  `ReturnAsync` from Guide 4.4.
  Done when: solder scenario (500 m, issue 10, settle with 6 returned) gives available 496, total 496 and the three expected ledger rows; a second settlement on the same line returns 409; returnables reject fractions; serialised unit returns to Available.

- [x] **T-16 Outbox, mail sender, receipts** · Tool: Copilot · Depends: T-14
  Outbox table use, `OutboxDispatcher` (SKIP LOCKED, one SMTP connection per batch, backoff), MailKit sender for the Workspace SMTP relay, issue and return receipt templates in IST with the HMAC verification code.
  Done when: rolled-back transactions leave no outbox row; duplicate dedupe keys send once (Mailpit check); SMTP failure backs off and marks Failed after 8 attempts.

- [x] **T-17 Authorisation matrix test suite** · Tool: Copilot · Depends: T-11 to T-16 · Risk: High
  `LabSoft.Api.Tests`: every endpoint against SuperAdmin, Department Head (own / other department), Incharge, Instructor, Attendant, foreign-lab staff, Student, anonymous.
  Done when: the suite covers every route registered in the app (test fails if a new route has no entry) and all pass.

- [x] **T-18 Web app shell, login, API client** · Tool: Antigravity · Depends: T-09
  React 19 app with router, layout, Google Identity Services button, API client per Guide 5.5 (cookies, CSRF header, Idempotency-Key), decimal helper (Guide 5.3), role-aware navigation from `/api/me`.
  Done when: login works against the dev backend in the browser; no token appears in localStorage or sessionStorage.

- [x] **T-19 Counter desk screen (/desk)** · Tool: Antigravity · Depends: T-14, T-18
  Behaviour in Guide 5.2: single scan field, student panel with holds, basket, Hourly issue, keyboard shortcuts.
  Done when: Playwright test completes a two-item checkout with keyboard only; a student with a hold cannot be issued to.

- [x] **T-20 Returns screen and settle dialog (/desk/returns)** · Tool: Antigravity · Depends: T-15, T-18
  Guide 5.4.
  Done when: Playwright test settles a consumable and returns a serialised asset; preview text matches the server result.

- [x] **T-21 Items, storage and student portal screens** · Tool: Antigravity · Depends: T-13, T-18
  `/items`, `/storage` tree, `/student` read-only portal with IST countdowns and phone editor, item ledger view.
  Done when: Playwright tests for each page pass; student account sees no staff navigation and gets 403 on any staff API.

## Phase 2: Governance

- [x] **T-22 Days loans: request, approve, handover, extend** · Tool: Copilot · Depends: T-14 · Risk: High
  Guide 4.5. Department Head fallback approval recorded as fallback.
  Done when: no stock moves before handover; requester cannot approve own request; extension limited by lab settings.

- [x] **T-23 Incidents and write-offs** · Tool: Copilot · Depends: T-15 · Risk: High
  Report and decide (write-off, recovered, reject) per Guide 4.4; Department Head CC above the department's value threshold.
  Done when: tests for all three decisions keep the conservation invariant; reporter cannot decide own incident.

- [x] **T-24 Purchase orders and goods receipt** · Tool: Copilot · Depends: T-07 · Risk: High
  Guide 4.6: Draft, Requested, Approved, receipts with moving average cost, asset units for serialised items.
  Done when: unapproved PO cannot be received; partial receipts work; average cost matches a hand-computed example.

- [x] **T-25 Inter-lab transfers, lab archive and merge** · Tool: Copilot · Depends: T-11, T-07 · Risk: High
  Guide 4.7 and Spec 3.2 "Lab archive and shelf write-off" (shelf write-off, emptying a lab before archive).
  Done when: archive refuses with open issues; a shelf write-off keeps 0 <= available <= total and marks serialised units WrittenOff; transfer writes matching TransferOut/TransferIn rows; an archived lab is still listed with `includeArchived=true` and its ledger and issue history stay readable (Guide 4.7).

- [x] **T-26 Holds and reminder jobs** · Tool: Copilot · Depends: T-16, T-22
  Hourly pre-due/overdue, Days advance/overdue with escalation (project guide, Incharge day 3, Department Head day 7), automatic holds and clearing, schedules in Asia/Kolkata.
  Done when: fixed-clock tests show exactly one pre-due and one overdue mail per hourly issue, one Days overdue mail per day, holds placed and cleared correctly.

- [x] **T-27 Low-stock digest and integrity job** · Tool: Copilot · Depends: T-16, T-07
  Daily per-lab digest of threshold crossings; nightly hash-chain and conservation check with alert.
  Done when: crossing below threshold appears in one digest only; a tampered ledger row (trigger disabled in test) is detected.

- [x] **T-28 Stocktake (shelf audit)** · Tool: Copilot · Depends: T-13, T-07
  Draft counts by location, Incharge review, apply as `StocktakeAdjustment` ledger rows with reason.
  Guide 4.7 "Stocktake (shelf audit)" and the stocktake routes in Guide 4.10.
  Done when: applying a stocktake reconciles counts and writes one ledger row per changed bulk item (one per changed asset unit for serialised items); an issue or return made between count and apply is kept; a second stocktake on the same item after the count is refused with 409 `stocktake_superseded`.

- [x] **T-29 Labels PDF** · Tool: Copilot · Depends: T-13
  Guide 4.8: PDFsharp/MigraDoc + ZXing.Net, vector QR and Code-128, 50x25 mm and A4 multi-up, embedded open font.
  Done when: generated PDF scans correctly with a phone for 5 sample labels of each type.

- [x] **T-30 Reports and export jobs** · Tool: Copilot · Depends: T-22 to T-25
  Spec 8 reports for phases 1 and 2, filters by department, lab, course, period and semester; XLSX (ClosedXML) and PDF; background export jobs.
  Guide 4.11 (sessions, course filter, as-of snapshot, `avg_cost_after`).
  Done when: stock register totals equal ledger-derived totals on seeded data; cost columns hidden without `cost.view`; archived labs appear in reports for periods when they were active; a consumption cost uses the average at the time of consumption, not today's.

- [x] **T-30a Fast text search** · Tool: Copilot · Depends: T-30
  Guide 4.12. Enable `pg_trgm`; trigram GIN indexes on `students.full_name`, `items.name` and `items.sku`; item list search becomes case-insensitive; new `GET /api/students/search?q=` for staff.
  Done when: item search matches regardless of case and treats `%` and `_` literally; student search returns at most 20 active students and needs 3+ characters; with `SET enable_seqscan = off` in a PostgreSQL 18 test, `EXPLAIN` for both searches shows the trigram index; the new route is in both authorization matrix tests.

- [x] **T-31 Governance screens** · Tool: Antigravity · Depends: T-22 to T-30, T-30a, T-18
  `/approvals`, `/purchase-orders`, `/stocktake`, `/reports`, `/settings/lab`, `/admin` (departments, labs, staff, backup status), `/department` dashboard.
  Done when: Playwright tests cover one happy path per screen.

- [x] **T-31a Web CSV import for students and staff** · Tool: Claude · Depends: T-12, T-31
  Spec 3.1 (Admin), 3.2a; Guide "Web CSV import". New `staff_users.is_admin` flag set by a SuperAdmin; `/imports` page with preview then apply; the CLI and web share `StudentRegistryImporter`.
  Done when: staff import is SuperAdmin/Admin only and only adds; student full sync is SuperAdmin/Admin with the mass-deactivation guard and a stale-preview check; a Lab Incharge's student import never deactivates; every row problem is reported at once; the new routes are in both authorization matrix tests.

## Phase 3: Deployment and mobile

- [x] **T-32 Production containers and compose** · Tool: Antigravity · Depends: Phase 2
  Dockerfiles (non-root, read-only API), `compose.yaml` per Guide 6.1 with pinned versions, secrets files, health checks, `ops/make-secrets.sh`.
  Done when: `docker compose up` on a clean VM reaches healthy state; `/health/ready` is 200.

- [x] **T-33 Nginx listeners and certificates** · Tool: Antigravity · Depends: T-32 · Risk: High
  Guide 6.2: LAN listener (TLS, strips CF headers), tunnel listener (8081, trusts CF-Connecting-IP, sets X-LabSoft-Via), CSP and security headers, certbot DNS-01 container.
  Done when: forged `CF-Connecting-IP` on LAN is ignored in audit logs; `/hangfire` via tunnel listener returns 404; certificate valid from a LAN browser.
  Note (2026-12-10): access is tunnel-only by decision; the LAN listener and certbot are an opt-in add-on (`compose.lan.yaml`), off by default. The LAN-browser certificate check applies only when the add-on is enabled (docs/runbook.md).

- [ ] **T-34 Cloudflare Tunnel and Access (free plan)** · Tool: Antigravity (plus manual Cloudflare dashboard steps) · Depends: T-33 · Risk: High
  `cloudflared` config, Access application with staff Allow policy and student Bypass policies (Spec 7.2), `CloudflareAccessMiddleware` validating `Cf-Access-Jwt-Assertion` (Guide 4.1), shared bypass-path config with a test. Write the dashboard steps into `docs/runbook.md`.
  Done when: from outside campus, staff pages ask for Cloudflare login and student pages do not; a tunnel request with a missing or forged Access token gets 403 from the API.

- [x] **T-35 Backups to Google Drive, OneDrive, NAS** · Tool: Copilot · Depends: T-32
  Guide 6.4: `backup.conf`, `backup.sh` with age encryption and rclone to each enabled remote, retention, status reporting to `/api/admin/backup-status`, monthly `restore-drill.sh`. Document `rclone config` steps for each remote in `docs/runbook.md`.
  Done when: one run uploads an encrypted file to each configured remote; the restore drill restores the latest file into a scratch container and the integrity check passes.

- [x] **T-36 Mobile auth endpoints** · Tool: Copilot · Depends: T-09
  `/api/auth/mobile/google` and `/refresh` with 15-min access tokens and rotating refresh tokens (Spec 2.2).
  Done when: refresh rotation works; reusing an old refresh token revokes the family; students are refused.

- [x] **T-37 Android staff app** · Tool: Antigravity · Depends: T-36, T-14, T-15
  Guide 6.5: Expo app, `expo-auth-session` Google login, scan hub, express issue, return/settle, shelf audit (offline queue for counts only), item lookup, label PDF share. Local Android build, no paid EAS.
  Done when: on a real Android phone on campus Wi-Fi, a two-item issue and a consumable settlement succeed; issue buttons are disabled offline.
  Checked 2026-12-11 by Sunil on a real Android phone over the internet (quick tunnel): two-item issue, consumable settlement (solder 496/496), issue disabled offline, stay signed in and sign out. Phone-test fixes in PR #82.
  Note (2026-12-10): app built in `mobile/` (PR for T-37); build and Google client steps in `mobile/README.md`. Access is over the internet via `https://<host>/m` (Sunil: no campus LAN use), so test on any network.

## Phase 4: Hardening and go-live

- [ ] **T-38 Load test** · Tool: Copilot · Depends: Phase 3
  k6 script for the counter path at 3x the peak in Spec 1.
  Done when: p95 issue latency under 300 ms on the target VM, no errors.

- [ ] **T-39 Security review** · Tool: Copilot, then Claude review · Depends: Phase 3 · Risk: High
  OWASP ASVS level 2 checklist, dependency audit (`dotnet list package --vulnerable`, `npm audit`), container image scan (Trivy, open source), CSP check, licence check against `docs/THIRD_PARTY.md`.
  Done when: findings fixed or recorded with a reason; no dependency with a non-open-source licence.

- [ ] **T-40 Data migration and pilot** · Tool: Manual + Copilot · Depends: T-39
  Import existing stock registers as `OpeningBalance` rows (CSV importer), pilot in one lab for two weeks, staff training notes in `docs/runbook.md`.
  Done when: the pilot lab's Incharge signs off that opening balances match a physical stocktake.
