# Progress log

| Date | Task | Tool | Summary |
| --- | --- | --- | --- |
| 2026-12-09 | T-01 | Antigravity | Created monorepo skeleton, .NET 10 solution with CPM, Vite React 19 frontend, placeholder directories, and THIRD_PARTY.md |
| 2026-12-09 | T-02 | Antigravity | Added compose.dev.yaml (PostgreSQL 18.7 and Mailpit v1.34.1), scripts/dev-up.sh, and GitHub Actions CI workflow |
| 2026-12-09 | T-03 | Copilot | Added domain entities/enums, PostgreSQL EF configuration and initial migration for all Guide 3.1 tables; verified the schema on PostgreSQL 18 Testcontainers |
| 2026-12-09 | T-04 | Copilot | Added append-only triggers, runtime role grants, lab-scoped RLS, the migrate command, and PostgreSQL 18 integration coverage |
| 2026-12-09 | T-04 | Copilot | Addressed PR review: default/future grants, reversible RLS cleanup, secret-provisioned app password guidance, and scoped item insert coverage |
| 2026-12-09 | T-05 | Copilot | Added idempotent dev and guarded production seed commands, transactional CSV import, opening-balance ledger entries, and PostgreSQL 18 integration coverage |
| 2026-12-09 | T-05 | Copilot | Added reproducible canonical ledger hashes with microsecond timestamps and verified stored per-item chains |
| 2026-12-09 | T-06 | Copilot | Added pure stock arithmetic, working-hours due dates and extensions, issue lifecycle, and FsCheck conservation tests |
| 2026-12-09 | T-07 | Copilot | Added shared LedgerWriter with StockMath bounds checks and per-item hash chains; verified PostgreSQL 18 success and rollback paths |
| 2026-12-09 | T-07 | Copilot | Fixed same-transaction hash chaining from tracked Added rows, documented caller row-lock ownership, and verified three mutations before one save |
| 2026-12-09 | T-08 | Copilot | Added READ COMMITTED transaction retries, transaction-local lab/Department Head RLS scope and idempotent response replay; verified PostgreSQL 18 integration and full fast suite |
| 2026-12-09 | T-08 | Copilot | Fixed archived Department Head scope, request-body rewind on retry, rollback/non-cache behavior for non-2xx responses, and health-path middleware bypass; verified the full fast suite |
| 2026-12-09 | T-09 | Copilot + Claude | Google ID token validation (aud list, hd, email_verified, sub binding), PostgreSQL-backed cookie sessions, antiforgery, auth rate limit, /api/me with per-lab permission modes; Claude fixed the handed-off 404s (connection string read before Build) and made the session store resolve its connection lazily |
| 2026-12-09 | T-10 | Copilot | Added permission defaults/overrides with 60 s cache, LabGuard, Incharge absence auditing and action-time fallback approval recording; verified PostgreSQL 18 tests and the full fast suite |
| 2026-12-09 | T-18 | Antigravity | Added React 19 router/shell, fetch API client (cookies, CSRF, Idempotency-Key), thousandths decimal helper, role-aware /api/me navigation, guarded DevIdentityProvider, and verified browser login against dev backend |
| 2026-12-09 | T-11 | Copilot | Added department, lab, course, mapping and settings APIs with audited moves, empty-lab archival and PostgreSQL 18 authorization and history tests; full fast suite passed |
| 2026-12-10 | T-12 | Copilot | Added transactional student registry CSV import, rate-limited staff lookup, student self-profile editing and own-hold RLS; PostgreSQL 18 tests and full fast suite passed |
| 2026-12-10 | T-12 | Copilot | Addressed PR review: guarded mass deactivation with explicit override and constrained notification preferences to `predue`/`receipts` defaults |
| 2026-12-10 | T-13 | Copilot | Added item and storage-location APIs, cost-aware typed scan resolution with lab isolation, OpenAPI docs, and PostgreSQL 18 API coverage; full fast suite passed |
| 2026-12-10 | T-13 | Copilot | Addressed PR review: scoped scan resolution to readable labs, tested per-lab duplicate SKUs and cross-lab asset rejection, and aligned the spec and guide |
| 2026-12-10 | T-14 | Copilot | Added hourly basket issuing, audited per-student item limits, PostgreSQL concurrency and API tests; full fast suite passed |
| 2026-12-10 | T-15 | Copilot + Claude | Added line return and single consumable settlement with issue/item/line locks, overdue-hold clearing, return receipts, and PostgreSQL concurrency and API tests; Claude fixed the idempotent-replay assertion (jsonb compares as JSON) |
| 2026-12-10 | T-21 | Antigravity | Added /items catalogue with ledger/assets drawer (preserving unseen fields like maxQtyPerStudent on edit), /storage tree, /student portal with IST countdowns, student RLS isolation for issues, Vitest 5.1.2 upgrade, and Playwright + PostgreSQL 18 tests |
| 2026-12-10 | T-16 | Copilot | Added transactional at-least-once outbox, SMTP receipts and Hangfire scheduling; verified PostgreSQL 18, Mailpit, retries and the full fast suite |
| 2026-12-10 | T-17 | Copilot | Added a route-registration authorization matrix guard and PostgreSQL 18 API coverage for staff, department, foreign-lab, student and anonymous principals |
| 2026-12-10 | T-19 | Antigravity | Added /desk counter checkout screen (single scan bar, student hold/open-issue panel, optional mapped course picker, basket with unit fraction validation and Idempotency-Key reuse, F2/F9/Esc shortcuts, 409 error alerts), enforced lab course mapping in StockService.IssueAsync, and verified Vitest, PostgreSQL 18 integration, and Playwright E2E tests |
| 2026-12-10 | T-17 | Copilot + Claude | Executable matrix: every route x 8 principals + anonymous; resource-id routes deny other labs with 404 (Guide 4.10); CI green |
| 2026-12-10 | T-20 | Antigravity | Added /desk/returns screen and return/settle dialog (consumable settlement preview matching server result, whole-unit returnable validation, serialised intact return with disabled T-23 incident choice), GET /api/labs/{labId}/issues endpoint (overdue-first, capped at 500), Guide 4.10 and T-17 authorization matrix entries, PostgreSQL 18, Vitest, and Playwright E2E tests |
| 2026-12-10 | T-22 | Copilot | Added Days requests, audited edits and approvals, shared stock handover and bounded extensions; PostgreSQL 18 tests and full fast suite passed |
| 2026-12-10 | T-29 | Antigravity | Added PDFsharp 6.2.4 (MIT) + ZXing.Net 0.16.11 vector QR and Code-128 label PDF renderer with embedded Apache-2.0 Roboto font, 50x25 mm thermal and A4 65-up layouts, POST /api/labels endpoint (ItemsEdit + RLS + CSRF, idempotency skipped), PDFsharp <6.3 licence guard, 15-label sample PDFs under docs/samples/labels/, and PdfPig/ZXing/PostgreSQL 18 tests |
| 2026-12-10 | T-23 | Copilot | Added incident reporting and write-off/recovered/reject decisions with ledger, conservation, self-approval protection and threshold-based Department Head CC; PostgreSQL 18 and API authorization tests plus full fast suite passed |
| 2026-12-10 | T-24 | Copilot | Added Draft/Requested/Approved purchase orders and transactional partial goods receipts with weighted-average costing, serialized asset creation, ledger entries, and PostgreSQL 18/authorization coverage; full fast suite passed |
