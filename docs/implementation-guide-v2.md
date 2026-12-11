# LabSoft: Autonomous Agent Execution Specification

AI Coding Agent Implementation Guide, v2 (Claude Code, Antigravity, Cursor)

Executable engineering brief for AI coding agents (Claude Code, Antigravity, Cursor) to build and deploy LabSoft for Chitkara University (`labsoft.chitkara.edu.in`). **Version 2.0, 9 December 2026.** It implements the v2 Technical Specification & Architecture Manual; when this guide and the specification disagree, the specification wins.

# 0. What Changed from the v1 Guide

| v1 | v2 | Why |
| --- | --- | --- |
| .NET 8, EF Core 8 | .NET 10 LTS, EF Core 10 | .NET 8 support ended 10 Nov 2026 |
| PostgreSQL 16, `init.sql` + EF entities | PostgreSQL 18; EF Core migrations are the only schema source; dev seed is a separate idempotent command | Two schema sources drift; `init.sql` runs only on an empty volume |
| One component per issue | Issue header + issue lines (basket) | Real counter usage; one receipt |
| Consumable partial return could write off twice | Consumable line settles once; `qty_consumed` stored | Defect D1 |
| Lab id taken from request body | Lab resolved from the loaded resource; RLS as second layer | Security finding S1 |
| Permissions as JSON string in a 12 h JWT | Typed permission set from DB per request; cookie session for web; 15-min tokens for mobile | S2, S3 |
| `REPEATABLE READ` + `FOR UPDATE` | `READ COMMITTED` + ordered `FOR UPDATE` + retry | Avoid 40001 failures at peak |
| Mail sent inline inside jobs, no dedupe | Transactional outbox with unique dedupe keys | No lost mail; no duplicate enqueueing; delivery is at-least-once (see 4.9) |
| Days loans issued immediately | Requested, then Approved, then handed over | Enforce Incharge approval |
| PO adds stock on creation, items not persisted | PO lines; stock moves on goods receipt | Defect D4 |
| Nginx on port 80, no TLS; `/hangfire` public | Two listeners, LE certificate via DNS-01, Hangfire LAN-only | S6, S7, S9 |
| QuestPDF for PDFs | PDFsharp/MigraDoc (MIT) and ZXing.Net (Apache-2.0) | University holds no QuestPDF licence; open-source only |
| Department stored as text on labs | `departments` table: University > Departments > Labs; DepartmentHead role | Universities have many departments, each with many labs |
| No Cloudflare Access; backups to local disk only | Cloudflare Access required (free plan); encrypted backups to Google Drive, OneDrive and/or NAS via rclone | Free-tier security; off-site copies on storage the university already has |
| Fixed list of 10 labs in seed | Labs are runtime data: add, archive, merge, inter-lab transfer | Labs change over time |
| Single "build everything" pass | Four phases, each gated by automated tests including Testcontainers integration and concurrency tests | Agents need checkpoints to stay correct |

# 1. Agent Execution Instructions & Project Overview

## 1.1 Agent directive

You are the lead engineer for LabSoft. Build the system in the phases of Section 8, in order. Do not start a phase until every verification step of the previous phase passes. Keep the code small and boring: prefer the framework's built-in features over custom infrastructure.

## 1.2 Operating rules for the agent

1. Read `docs/architecture-v2.md` (export of the specification) before each phase. If you find a conflict or a gap, stop and write it to `docs/OPEN_QUESTIONS.md`; do not invent business rules.
2. Write the tests listed for a phase before or together with the code. Stock and authorisation logic must have tests that run against a real PostgreSQL 18 (Testcontainers). Do not use the EF Core in-memory provider for these: it ignores row locks, CHECK constraints and RLS.
3. Never weaken a database constraint, skip a test, or catch-and-ignore an exception to make a test pass.
4. Never commit secrets. `.env.example` and `secrets/*.example` hold placeholders only.
5. Use only open-source dependencies with permissive (MIT, Apache-2.0, BSD) or library-friendly (LGPL) licences, and no paid services. Do not add any package that needs a commercial licence, a licence key, or a revenue-based community licence (for example QuestPDF, IronPDF, Syncfusion, Aspose, NBomber). Record each dependency and its licence in `docs/THIRD_PARTY.md`.
6. Pin every dependency version (central package management for .NET, lockfiles for npm). Use the newest stable versions compatible with .NET 10 and Node 22 LTS at the time of the build, and record them.
7. Keep a `CLAUDE.md` / `AGENTS.md` at the repo root with build, test and run commands and the invariants in Section 1.4, so later sessions start with the same context.
8. Commit at the end of each green milestone with a message that names the milestone.

## 1.3 Technology stack

| Layer | Choice | Notes |
| --- | --- | --- |
| Backend | ASP.NET Core on .NET 10 LTS, minimal APIs or controllers, EF Core 10 + Npgsql | Clean layering: Domain, Application, Infrastructure, WebApi |
| Jobs | Hangfire 1.8 with Hangfire.PostgreSql | Schedules in `Asia/Kolkata` |
| Mail | MailKit via Google Workspace SMTP relay | IP-authorised, no password |
| Documents | ClosedXML (XLSX), PDFsharp/MigraDoc 6 (PDF), ZXing.Net (QR and Code-128 encoding) | All MIT or Apache-2.0; no QuestPDF |
| Validation and logging | FluentValidation, Serilog (JSON), built-in rate limiter, ProblemDetails |  |
| Database | PostgreSQL 18 | `uuidv7()`, `UNIQUE NULLS NOT DISTINCT`, RLS |
| Frontend | React 19, TypeScript, Vite, Tailwind CSS 4, TanStack Query 5, React Router, React Hook Form + Zod | Cookie session; no tokens in JS |
| Mobile (Phase 3) | Expo (React Native, TypeScript), current stable SDK, `expo-camera`, `expo-secure-store`, `expo-auth-session` | Staff only; Android first, local builds (no paid EAS plan needed) |
| Edge | Nginx (current stable), cloudflared (pinned), certbot with Cloudflare DNS plugin |  |
| Testing | xUnit, Testcontainers for .NET, FsCheck (property tests), Playwright (E2E), Vitest, k6 (load) |  |

## 1.4 Domain invariants (must hold after every committed transaction)

1. `0 <= available_qty <= total_qty` for every item.
2. Conservation: `total_qty − available_qty = Σ out(open lines) + Σ qty(incidents in Reported)` for every item.
3. Every change to `total_qty` or `available_qty` writes exactly one `stock_ledger` row in the same transaction, with before and after values for both.
4. A consumable line is settled in exactly one return event: `qty_consumed = out − qty_returned_now`, and the line closes.
5. Returnable bulk lines return whole numbers only; serialised lines have quantity 1 and reference one `asset_unit`.
6. Hourly issues are Issued at the counter. Days issues pass Requested, then Approved (by a different person with `issue.days.approve`), then Issued. No stock moves before Issued.
7. The lab of any record being changed is read from the database, never from the request body; the caller must hold the needed permission in that lab.
8. Incident write-off approval is by someone other than the reporter.
9. Student identities cannot call any mutating endpoint except `PATCH /api/students/me`.
10. All quantities are `numeric(12,3)` in SQL, `decimal` in C#, and strings with up to 3 decimals in JSON (see 5.3).

# 2. Monorepo Structure

```
labsoft/
├── CLAUDE.md / AGENTS.md            build, test, run commands; invariants
├── docs/ architecture-v2.md, OPEN_QUESTIONS.md, runbook.md
├── compose.yaml                     production stack
├── compose.dev.yaml                 local overrides (published ports, mailpit)
├── .env.example                     non-secret settings
├── secrets/*.example                placeholders for Docker secrets
├── nginx/ Dockerfile, nginx.conf, conf.d/lan.conf, conf.d/tunnel.conf
├── ops/ backup.sh, restore-drill.sh, certbot/, cloudflared/config.yml
├── backend/
│   ├── Directory.Packages.props     pinned NuGet versions
│   ├── LabSoft.sln
│   ├── src/
│   │   ├── LabSoft.Domain/          entities, enums, StockMath, state machine, errors
│   │   ├── LabSoft.Application/     commands/queries, validators, IClock, ICurrentUser, permissions
│   │   ├── LabSoft.Infrastructure/  DbContext, configurations, migrations, outbox, jobs, mail, labels, reports
│   │   └── LabSoft.WebApi/          endpoints, auth, authorization, middleware, Program.cs
│   └── tests/
│       ├── LabSoft.Domain.Tests/        StockMath, state machine, property tests
│       ├── LabSoft.Integration.Tests/   Testcontainers: issue/return, concurrency, RLS, RBAC, outbox
│       └── LabSoft.Api.Tests/           WebApplicationFactory: endpoint authz matrix
├── frontend/   Vite React app (src/api, src/features/{desk,items,storage,approvals,po,reports,student,admin})
├── mobile/     Expo app (Phase 3)
└── e2e/        Playwright tests
```

# 3. Database Schema (PostgreSQL 18)

EF Core migrations own the schema. The SQL below is the reference the entity configurations must produce; triggers, RLS policies and grants are added with `migrationBuilder.Sql(...)` in the migration that creates the table. Run `dotnet run --project backend/src/LabSoft.WebApi -- migrate` with `ConnectionStrings__Db` configured for the dedicated `labsoft_owner` role; the API connects as `labsoft_app`, which has no DDL rights.

Before configuring the runtime connection, operations must run `ALTER ROLE labsoft_app PASSWORD '...'` using a secret-provided value; never store the password in a migration.

## 3.1 Reference DDL

```
-- ===== Organisation: University > Departments > Labs =====
CREATE TABLE departments (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  code text NOT NULL UNIQUE,                 -- e.g. ECE, CSE, ME, AS
  name text NOT NULL,
  hod_email text CHECK (hod_email LIKE '%@chitkara.edu.in'),
  writeoff_escalation_value numeric(14,2),   -- write-offs above this CC the Department Head
  status text NOT NULL DEFAULT 'Active' CHECK (status IN ('Active','Archived')),
  archived_at timestamptz, archived_by uuid,
  created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE labs (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  department_id uuid NOT NULL REFERENCES departments(id),
  code text NOT NULL UNIQUE,                 -- e.g. LAB-IOT-01
  short_code text NOT NULL UNIQUE,           -- e.g. IOT01 (used in labels)
  name text NOT NULL, description text, location text NOT NULL,
  status text NOT NULL DEFAULT 'Active' CHECK (status IN ('Active','Archived')),
  archived_at timestamptz, archived_by uuid, merged_into_lab_id uuid REFERENCES labs(id),
  created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now()
);   -- labs are never deleted: history must stay reportable
CREATE TABLE lab_settings (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  lab_id uuid REFERENCES labs(id) ON DELETE CASCADE,          -- NULL = global default
  hourly_default_min int NOT NULL DEFAULT 120 CHECK (hourly_default_min BETWEEN 15 AND 720),
  hourly_max_extension_min int NOT NULL DEFAULT 60 CHECK (hourly_max_extension_min BETWEEN 0 AND 480),
  days_default int NOT NULL DEFAULT 7 CHECK (days_default BETWEEN 1 AND 180),
  days_max int NOT NULL DEFAULT 60 CHECK (days_max BETWEEN 1 AND 180),
  open_time time NOT NULL DEFAULT '09:00', close_time time NOT NULL DEFAULT '17:00',
  working_days int[] NOT NULL DEFAULT '{1,2,3,4,5,6}',          -- ISO weekday numbers
  updated_by uuid, updated_at timestamptz NOT NULL DEFAULT now(),
  CONSTRAINT uq_lab_settings UNIQUE NULLS NOT DISTINCT (lab_id),
  CHECK (days_default <= days_max), CHECK (open_time < close_time)
);
CREATE TABLE courses (
  id uuid PRIMARY KEY DEFAULT uuidv7(), course_code text NOT NULL UNIQUE,
  course_name text NOT NULL, vertical text NOT NULL,
  department_id uuid NOT NULL REFERENCES departments(id),
  is_active boolean NOT NULL DEFAULT true
);
CREATE TABLE lab_course_mappings (
  lab_id uuid NOT NULL REFERENCES labs(id) ON DELETE CASCADE,
  course_id uuid NOT NULL REFERENCES courses(id) ON DELETE CASCADE,
  is_primary boolean NOT NULL DEFAULT false,
  PRIMARY KEY (lab_id, course_id)
);

-- ===== People =====
CREATE TABLE staff_users (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  email text NOT NULL UNIQUE CHECK (email LIKE '%@chitkara.edu.in'),
  google_sub text UNIQUE, full_name text NOT NULL,
  is_super_admin boolean NOT NULL DEFAULT false,
  is_admin boolean NOT NULL DEFAULT false,         -- Spec 3.1 item 1a: registry imports only
  is_active boolean NOT NULL DEFAULT true,
  created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE staff_department_roles (
  user_id uuid NOT NULL REFERENCES staff_users(id) ON DELETE CASCADE,
  department_id uuid NOT NULL REFERENCES departments(id) ON DELETE CASCADE,
  role text NOT NULL CHECK (role IN ('DepartmentHead')),
  PRIMARY KEY (user_id, department_id)
);
CREATE TABLE staff_lab_roles (
  user_id uuid NOT NULL REFERENCES staff_users(id) ON DELETE CASCADE,
  lab_id uuid NOT NULL REFERENCES labs(id) ON DELETE CASCADE,
  role text NOT NULL CHECK (role IN ('LabIncharge','LabInstructor','LabAttendant')),
  absent_until timestamptz,
  PRIMARY KEY (user_id, lab_id)
);
CREATE TABLE staff_permission_overrides (
  user_id uuid NOT NULL, lab_id uuid NOT NULL,
  permission text NOT NULL, effect text NOT NULL CHECK (effect IN ('grant','deny')),
  set_by uuid NOT NULL REFERENCES staff_users(id), set_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (user_id, lab_id, permission),
  FOREIGN KEY (user_id, lab_id) REFERENCES staff_lab_roles(user_id, lab_id) ON DELETE CASCADE
);
CREATE TABLE students (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  roll_no text NOT NULL UNIQUE CHECK (roll_no ~ '^[0-9]{10}$'),
  email text NOT NULL UNIQUE CHECK (email LIKE '%@chitkara.edu.in'),
  google_sub text UNIQUE, full_name text NOT NULL,
  program text NOT NULL, batch text NOT NULL, semester int CHECK (semester BETWEEN 1 AND 12),
  phone text CHECK (phone ~ '^\+[1-9][0-9]{7,14}$'),
  notify_prefs jsonb NOT NULL DEFAULT '{}',
  is_active boolean NOT NULL DEFAULT true,
  registry_synced_at timestamptz, created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE student_holds (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  student_id uuid NOT NULL REFERENCES students(id),
  lab_id uuid REFERENCES labs(id),                               -- NULL = all labs
  reason text NOT NULL CHECK (reason IN ('Overdue','Damage','Manual')),
  source_issue_id uuid, notes text,
  placed_by uuid, placed_at timestamptz NOT NULL DEFAULT now(),
  cleared_by uuid, cleared_at timestamptz
);
CREATE INDEX ix_holds_active ON student_holds(student_id) WHERE cleared_at IS NULL;

-- ===== Inventory =====
CREATE TABLE units (code text PRIMARY KEY, label text NOT NULL, allows_fraction boolean NOT NULL);
-- seed: ('pcs','pieces',false),('pack','packs',false),('g','grams',true),('ml','millilitres',true),('m','metres',true)

CREATE TABLE storage_locations (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  lab_id uuid NOT NULL REFERENCES labs(id),
  level text NOT NULL CHECK (level IN ('Almirah','Shelf','Box')),
  parent_id uuid REFERENCES storage_locations(id),
  code text NOT NULL UNIQUE,                 -- IOT01-ALM01 / IOT01-ALM01-SHF02 / IOT01-ALM01-SHF02-BOX04
  description text, is_active boolean NOT NULL DEFAULT true,
  CHECK ((level = 'Almirah') = (parent_id IS NULL))
);
CREATE TABLE items (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  lab_id uuid NOT NULL REFERENCES labs(id),
  sku text NOT NULL, name text NOT NULL, description text, category text NOT NULL,
  kind text NOT NULL CHECK (kind IN ('Consumable','Returnable')),
  tracking text NOT NULL CHECK (tracking IN ('Bulk','Serialised')),
  unit_code text NOT NULL REFERENCES units(code),
  location_id uuid REFERENCES storage_locations(id),
  total_qty numeric(12,3) NOT NULL DEFAULT 0,
  available_qty numeric(12,3) NOT NULL DEFAULT 0,
  min_threshold numeric(12,3) NOT NULL DEFAULT 0 CHECK (min_threshold >= 0),
  max_qty_per_student numeric(12,3) CHECK (max_qty_per_student > 0),  -- NULL = no limit (Spec 3.3)
  avg_unit_cost numeric(14,4) NOT NULL DEFAULT 0 CHECK (avg_unit_cost >= 0),
  batch_no text, expiry_date date,
  below_threshold_since timestamptz,          -- set/cleared when crossing; drives digest
  is_active boolean NOT NULL DEFAULT true,
  created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
  CONSTRAINT uq_item_sku UNIQUE (lab_id, sku),
  CONSTRAINT ck_qty CHECK (available_qty >= 0 AND available_qty <= total_qty),
  CONSTRAINT ck_serialised CHECK (tracking = 'Bulk' OR (kind = 'Returnable' AND unit_code = 'pcs'))
);
CREATE TABLE asset_units (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  item_id uuid NOT NULL REFERENCES items(id),
  lab_id uuid NOT NULL REFERENCES labs(id),
  asset_tag text NOT NULL UNIQUE, serial_no text,
  status text NOT NULL DEFAULT 'Available' CHECK (status IN ('Available','Issued','UnderRepair','WrittenOff')),
  acquired_on date, acquisition_cost numeric(14,2), notes text
);
```

```
-- ===== Procurement =====
CREATE TABLE purchase_orders (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  lab_id uuid NOT NULL REFERENCES labs(id),
  po_number text NOT NULL UNIQUE, vendor_name text NOT NULL,
  status text NOT NULL CHECK (status IN ('Draft','Requested','Approved','PartiallyReceived','Received','Cancelled')),
  requested_by uuid NOT NULL REFERENCES staff_users(id),
  approved_by uuid REFERENCES staff_users(id), approved_at timestamptz,
  invoice_number text, invoice_date date, notes text,
  created_at timestamptz NOT NULL DEFAULT now(),
  CHECK (approved_by IS NULL OR approved_by <> requested_by)
);
CREATE TABLE purchase_order_lines (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  po_id uuid NOT NULL REFERENCES purchase_orders(id) ON DELETE CASCADE,
  item_id uuid NOT NULL REFERENCES items(id),
  qty_ordered numeric(12,3) NOT NULL CHECK (qty_ordered > 0),
  qty_received numeric(12,3) NOT NULL DEFAULT 0 CHECK (qty_received >= 0 AND qty_received <= qty_ordered),
  unit_cost numeric(14,4) NOT NULL CHECK (unit_cost >= 0)
);

-- ===== Issues =====
CREATE TABLE issues (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  ref_no bigint GENERATED ALWAYS AS IDENTITY UNIQUE,          -- human reference ISS-000123
  lab_id uuid NOT NULL REFERENCES labs(id),
  department_id uuid NOT NULL REFERENCES departments(id),   -- lab's department at issue time (history survives re-parenting)
  student_id uuid NOT NULL REFERENCES students(id),
  course_id uuid REFERENCES courses(id),
  issue_type text NOT NULL CHECK (issue_type IN ('Hourly','Days')),
  status text NOT NULL CHECK (status IN ('Requested','Approved','Rejected','Cancelled','Issued','PartiallyReturned','Closed')),
  identification_method text CHECK (identification_method IN ('IdCardScan','RollNoTyped')),
  requested_by uuid REFERENCES staff_users(id), approved_by uuid REFERENCES staff_users(id),
  is_fallback boolean NOT NULL DEFAULT false,
  issued_by uuid REFERENCES staff_users(id),
  requested_at timestamptz, approved_at timestamptz, issued_at timestamptz,
  due_at timestamptz, closed_at timestamptz,
  duration_days int, request_editor_ids uuid[] NOT NULL DEFAULT '{}',
  purpose text, project_guide_email text, decision_notes text,
  idempotency_key text UNIQUE,
  created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
  CHECK (issue_type = 'Days' OR status NOT IN ('Requested','Approved','Rejected')),
  CHECK (approved_by IS NULL OR approved_by <> requested_by),
  CHECK (status NOT IN ('Issued','PartiallyReturned','Closed') OR (issued_at IS NOT NULL AND due_at > issued_at))
);
CREATE INDEX ix_issues_open ON issues(lab_id, due_at) WHERE status IN ('Issued','PartiallyReturned');
CREATE INDEX ix_issues_student ON issues(student_id, status);
CREATE TABLE issue_request_lines (           -- Days requests before hand-over (Guide 4.5); never stock
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  issue_id uuid NOT NULL REFERENCES issues(id) ON DELETE CASCADE,
  lab_id uuid NOT NULL REFERENCES labs(id),
  item_id uuid NOT NULL REFERENCES items(id),
  qty_requested numeric(12,3) NOT NULL CHECK (qty_requested > 0),
  CONSTRAINT uq_request_item UNIQUE (issue_id, item_id)
);
CREATE TABLE issue_lines (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  issue_id uuid NOT NULL REFERENCES issues(id) ON DELETE CASCADE,
  lab_id uuid NOT NULL REFERENCES labs(id),
  item_id uuid NOT NULL REFERENCES items(id),
  asset_unit_id uuid REFERENCES asset_units(id),
  qty_issued numeric(12,3) NOT NULL CHECK (qty_issued > 0),
  qty_returned numeric(12,3) NOT NULL DEFAULT 0 CHECK (qty_returned >= 0),
  qty_consumed numeric(12,3) NOT NULL DEFAULT 0 CHECK (qty_consumed >= 0),
  qty_incident numeric(12,3) NOT NULL DEFAULT 0 CHECK (qty_incident >= 0),
  line_status text NOT NULL DEFAULT 'Open' CHECK (line_status IN ('Open','Closed')),
  CHECK (qty_returned + qty_consumed + qty_incident <= qty_issued),
  CHECK (line_status = 'Open' OR qty_returned + qty_consumed + qty_incident = qty_issued),
  CHECK (asset_unit_id IS NULL OR qty_issued = 1)
);
CREATE UNIQUE INDEX ux_asset_open_line ON issue_lines(asset_unit_id) WHERE line_status = 'Open' AND asset_unit_id IS NOT NULL;
CREATE TABLE incidents (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  lab_id uuid NOT NULL REFERENCES labs(id),
  issue_line_id uuid NOT NULL REFERENCES issue_lines(id),
  type text NOT NULL CHECK (type IN ('Damaged','Lost')),
  qty numeric(12,3) NOT NULL CHECK (qty > 0),
  notes text NOT NULL,
  status text NOT NULL DEFAULT 'Reported' CHECK (status IN ('Reported','WrittenOff','Recovered','Rejected')),
  reported_by uuid NOT NULL REFERENCES staff_users(id), reported_at timestamptz NOT NULL DEFAULT now(),
  decided_by uuid REFERENCES staff_users(id), decided_at timestamptz, decision_notes text,
  CHECK (decided_by IS NULL OR decided_by <> reported_by)
);

-- ===== Ledger and audit =====
CREATE TABLE lab_transfers (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  from_lab_id uuid NOT NULL REFERENCES labs(id), to_lab_id uuid NOT NULL REFERENCES labs(id),
  from_item_id uuid NOT NULL REFERENCES items(id), to_item_id uuid NOT NULL REFERENCES items(id),
  asset_unit_id uuid REFERENCES asset_units(id),
  qty numeric(12,3) NOT NULL CHECK (qty > 0), reason text NOT NULL,
  performed_by uuid NOT NULL REFERENCES staff_users(id), performed_at timestamptz NOT NULL DEFAULT now(),
  CHECK (from_lab_id <> to_lab_id)
);
CREATE TABLE stock_ledger (
  seq bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  lab_id uuid NOT NULL, department_id uuid NOT NULL, item_id uuid NOT NULL REFERENCES items(id), asset_unit_id uuid,
  action text NOT NULL CHECK (action IN ('GoodsReceipt','Issue','Return','Consume','IncidentReported',
         'WriteOff','IncidentRecovered','StocktakeAdjustment','OpeningBalance','TransferOut','TransferIn')),
  delta_total numeric(12,3) NOT NULL, delta_available numeric(12,3) NOT NULL,
  total_after numeric(12,3) NOT NULL, available_after numeric(12,3) NOT NULL,
  ref_type text NOT NULL, ref_id uuid NOT NULL,
  actor_id uuid, client_ip inet, notes text,
  created_at timestamptz NOT NULL DEFAULT now(),
  prev_hash bytea NOT NULL, row_hash bytea NOT NULL
);
CREATE INDEX ix_ledger_item ON stock_ledger(item_id, seq DESC);
CREATE TABLE admin_audit_log (
  seq bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  actor_id uuid, action text NOT NULL, entity text NOT NULL, entity_id uuid,
  before jsonb, after jsonb, client_ip inet, created_at timestamptz NOT NULL DEFAULT now()
);
CREATE OR REPLACE FUNCTION forbid_mutation() RETURNS trigger LANGUAGE plpgsql AS
$$ BEGIN RAISE EXCEPTION '% is append-only', TG_TABLE_NAME; END $$;
CREATE TRIGGER trg_ledger_ro BEFORE UPDATE OR DELETE ON stock_ledger FOR EACH ROW EXECUTE FUNCTION forbid_mutation();
CREATE TRIGGER trg_admin_audit_ro BEFORE UPDATE OR DELETE ON admin_audit_log FOR EACH ROW EXECUTE FUNCTION forbid_mutation();

-- ===== Outbox and sessions =====
CREATE TABLE notification_outbox (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  dedupe_key text NOT NULL UNIQUE,
  template text NOT NULL, to_addr text NOT NULL, cc_addrs text[] NOT NULL DEFAULT '{}',
  payload jsonb NOT NULL,
  status text NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending','Sent','Failed')),
  attempts int NOT NULL DEFAULT 0, next_attempt_at timestamptz NOT NULL DEFAULT now(),
  sent_at timestamptz, last_error text, created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_outbox_due ON notification_outbox(next_attempt_at) WHERE status = 'Pending';
CREATE TABLE refresh_tokens (
  id uuid PRIMARY KEY DEFAULT uuidv7(), user_id uuid NOT NULL REFERENCES staff_users(id),
  family_id uuid NOT NULL, token_hash bytea NOT NULL UNIQUE,
  expires_at timestamptz NOT NULL, used_at timestamptz, revoked_at timestamptz,
  device_label text, created_at timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE idempotency_records (
  key text PRIMARY KEY, user_id uuid NOT NULL, request_hash bytea NOT NULL,
  response_status int NOT NULL, response_body jsonb NOT NULL, created_at timestamptz NOT NULL DEFAULT now()
);
-- Server-side cookie sessions (T-09; ticket is Data Protection encrypted)
CREATE TABLE auth_sessions (
  session_key text PRIMARY KEY, ticket bytea NOT NULL, expires_at timestamptz NOT NULL
);
```

## 3.2 Grants and row-level security

```
-- labsoft_app: DML on business tables, INSERT/SELECT only on ledger and audit
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO labsoft_app;
REVOKE UPDATE, DELETE ON stock_ledger, admin_audit_log FROM labsoft_app;

-- RLS on every lab-scoped table (items, asset_units, storage_locations, issues, issue_lines,
-- incidents, purchase_orders, stock_ledger, student_holds). Example for items:
ALTER TABLE items ENABLE ROW LEVEL SECURITY;
ALTER TABLE items FORCE ROW LEVEL SECURITY;
CREATE POLICY lab_scope ON items
  USING (current_setting('app.bypass_rls', true) = 'on'
         OR lab_id = ANY (string_to_array(current_setting('app.lab_ids', true), ',')::uuid[]))
  WITH CHECK (current_setting('app.bypass_rls', true) = 'on'
         OR lab_id = ANY (string_to_array(current_setting('app.lab_ids', true), ',')::uuid[]));
```

`app.lab_ids` contains the labs the caller is assigned to plus every active lab of each department where the caller is DepartmentHead.

The API sets these with `SELECT set_config('app.lab_ids', @ids, true)` at the start of each request transaction (transaction-local, so pooled connections never leak a previous caller's scope). Background jobs and SuperAdmin set `app.bypass_rls`. Student requests also set `app.student_id` from the active session; the `student_holds` policy permits that student to read only their own rows, while its write check continues to require staff lab scope or bypass. Student endpoints still filter by `student_id` from the session.

## 3.3 Seed data

Labs are ordinary data, not part of the schema or code. Nothing in the code may refer to a specific lab code. The seed only gives a new install its current labs; after that, labs are managed from `/admin`.

A `labsoft seed --env dev` command (not a migration) inserts: departments derived from the current lab list, the current labs linked to their departments, one DepartmentHead for the ECE department, the global `lab_settings` row, units, two courses per lab, one Incharge, one Instructor and one Attendant for LAB-IOT-01, three students, storage locations ALM01/SHF01-02/BOX01-02 for IOT01, and these items with opening balances written through the ledger (`OpeningBalance`):

Run the command after applying migrations. Development always reads the repository sample CSV; production reads the path supplied with `--labs`:

```sh
dotnet run --project backend/src/LabSoft.WebApi -- seed --env dev
dotnet run --project backend/src/LabSoft.WebApi -- seed --env prod --labs labs.csv --superadmin-email admin@chitkara.edu.in
```

| SKU | Item | Kind / tracking | Unit | Opening |
| --- | --- | --- | --- | --- |
| IOT01-DSO-TBS1102 | Tektronix 100 MHz DSO | Returnable / Serialised | pcs | 20 units DSO-TEK-0001..0020 |
| IOT01-ESP32-WROOM | ESP32 dev board | Returnable / Bulk | pcs | 50 |
| IOT01-SOLDER-6040 | Solder wire 0.8 mm | Consumable / Bulk | m | 500.000 |
| IOT01-RES-10K | Resistor 10k 1/4 W | Consumable / Bulk | pcs | 1000 |

Production uses the same command with `--env prod --labs labs.csv`, which seeds only the departments and labs listed in the CSV (`department_code, department_name, lab_code, lab_short_code, lab_name, location`), settings, units and the first SuperAdmin email, and refuses to run if those tables already contain data.

Seed inputs (decided 2026-12-09, see HANDOFF T-05):

- **Department mapping is data, not a requirement on the code.** Prod reads it only from the `labs.csv` the operator supplies. The repository ships `ops/seed/labs.sample.csv` with a *provisional* mapping, used by the dev seed and tests: `ECE` Electronics & Communication (LAB-IOT-01, LAB-VLSI-02, LAB-COMM-06, LAB-PE-07, LAB-PCB-05), `CSE` Computer Science (LAB-AI-04), `ME` Mechanical (LAB-ROB-03, LAB-MECH-08), `AS` Applied Sciences (LAB-CHEM-09, LAB-PHY-10). Locations are placeholders (`TBD`). The real mapping (Open Question 8) replaces this file before the production seed; no code changes.
- **First SuperAdmin email:** `--superadmin-email <addr>`, falling back to configuration key `Seed:SuperAdminEmail` (env `Seed__SuperAdminEmail`). Required for `--env prod`; the command exits non-zero if it is missing, is not a valid address, or is not in the allowed Google domain (`chitkara.edu.in`, configured as `Authentication:GoogleHostedDomain` and shared with sign-in). It inserts one `users` row with `IsSuperAdmin = true`, `GoogleSub = null` (bound at first sign-in, Guide 4.2), active. Dev seed uses `admin@chitkara.edu.in` unless the option is given.
- `--labs` is required for `--env prod` and ignored for `--env dev` (dev always uses the sample file). CSV parsing: header row required, UTF-8, trimmed values, all six columns required, `lab_code` unique, `department_code` maps to exactly one `department_name`; any violation exits non-zero before writing anything (single transaction).

# 4. Backend Implementation Blueprint (.NET 10)

## 4.1 Program.cs essentials

```
var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddKeyPerFile("/run/secrets", optional: true);   // Docker secrets

builder.Services.AddDbContext<AppDbContext>(o => o
    .UseNpgsql(builder.Configuration.GetConnectionString("Db"))
    .UseSnakeCaseNamingConvention());
builder.Services.AddScoped<ICurrentUser, CurrentUser>();
builder.Services.AddScoped<IPermissionService, PermissionService>();   // DB + 60 s IMemoryCache
builder.Services.AddScoped<StockService>();
builder.Services.AddSingleton<IClock, SystemClock>();

builder.Services.Configure<ForwardedHeadersOptions>(o => {
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownProxies.Clear(); o.KnownNetworks.Clear();
    o.KnownProxies.Add(IPAddress.Parse(builder.Configuration["Proxy:NginxIp"]!)); // static IP on compose network
});

builder.Services.AddAuthentication(o => o.DefaultScheme = "smart")
    .AddPolicyScheme("smart", null, o => o.ForwardDefaultSelector = ctx =>
        ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer ") ? "mobile" : "web")
    .AddCookie("web", o => {
        o.Cookie.Name = "__Host-labsoft"; o.Cookie.HttpOnly = true;
        o.Cookie.SecurePolicy = CookieSecurePolicy.Always; o.Cookie.SameSite = SameSiteMode.Lax;
        o.ExpireTimeSpan = TimeSpan.FromHours(8); o.SlidingExpiration = true;
        o.SessionStore = /* PostgresTicketStore */ null!;
        o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
    })
    .AddJwtBearer("mobile", o => { /* issuer, audience, signing key from secrets; ClockSkew = 30 s */ });

builder.Services.AddAuthorization();      // policies come from [RequiresPermission] + LabScope checks
builder.Services.AddAntiforgery(o => o.HeaderName = "X-CSRF-TOKEN");
builder.Services.AddRateLimiter(o => {
    o.AddFixedWindowLimiter("auth", l => { l.PermitLimit = 10; l.Window = TimeSpan.FromMinutes(1); });
    o.AddFixedWindowLimiter("lookup", l => { l.PermitLimit = 120; l.Window = TimeSpan.FromMinutes(1); });
});
builder.Services.AddHangfire(c => c.UsePostgreSqlStorage(o =>
    o.UseNpgsqlConnection(builder.Configuration.GetConnectionString("Db"))));
builder.Services.AddHangfireServer();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks().AddNpgSql(builder.Configuration.GetConnectionString("Db")!);

var app = builder.Build();
app.UseForwardedHeaders();
app.UseExceptionHandler(); app.UseStatusCodePages();
app.UseAuthentication(); app.UseAuthorization(); app.UseAntiforgery(); app.UseRateLimiter();
app.UseMiddleware<CloudflareAccessMiddleware>(); // tunnel requests: verify Cf-Access-Jwt-Assertion on non-bypassed paths
app.UseMiddleware<DbScopeMiddleware>();        // sets app.lab_ids / app.bypass_rls per transaction
app.UseMiddleware<IdempotencyMiddleware>();    // Idempotency-Key on POST/PUT/PATCH

app.MapHangfireDashboard("/hangfire", new DashboardOptions {
    Authorization = new[] { new SuperAdminLanOnlyFilter() }   // SuperAdmin AND private source IP
});
var ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
RecurringJob.AddOrUpdate<OutboxDispatcher>("outbox", j => j.RunAsync(), "* * * * *");
RecurringJob.AddOrUpdate<ReminderJobs>("hourly-reminders", j => j.HourlyAsync(), "*/5 * * * *",
    new RecurringJobOptions { TimeZone = ist });
RecurringJob.AddOrUpdate<ReminderJobs>("days-reminders", j => j.DaysAsync(), "0 9 * * *",
    new RecurringJobOptions { TimeZone = ist });
RecurringJob.AddOrUpdate<LowStockDigestJob>("lowstock", j => j.RunAsync(), "0 16 * * *",
    new RecurringJobOptions { TimeZone = ist });
RecurringJob.AddOrUpdate<IntegrityJob>("integrity", j => j.RunAsync(), "0 2 * * *",
    new RecurringJobOptions { TimeZone = ist });
app.MapHealthChecks("/health/ready"); app.MapGet("/health/live", () => Results.Ok());
app.MapLabSoftEndpoints();
app.Run();
```

### Cloudflare Access check

Nginx's tunnel listener adds `X-LabSoft-Via: tunnel` (the LAN listener strips it). For tunnel requests on any path not in the bypass list, `CloudflareAccessMiddleware` requires the `Cf-Access-Jwt-Assertion` header and validates it as an RS256 JWT: keys from `https://<team>.cloudflareaccess.com/cdn-cgi/access/certs` (cached, refreshed on unknown `kid`), `iss` equal to the team domain, `aud` containing the Access application's AUD tag, and `exp` in the future. The email in the Access token must match the LabSoft session user. Failure returns 403. The bypass list in code must match the bypass policy in Cloudflare, and a test checks both from one shared config file.

## 4.2 Google sign-in endpoint

```
app.MapPost("/api/auth/google", async (GoogleLoginRequest req, AppDbContext db,
        IOptions<GoogleOptions> g, HttpContext http) =>
{
    GoogleJsonWebSignature.Payload p;
    try {
        p = await GoogleJsonWebSignature.ValidateAsync(req.IdToken,
            new GoogleJsonWebSignature.ValidationSettings {
                Audience = g.Value.ClientIds,                 // web + android + ios
                HostedDomain = "chitkara.edu.in",             // library rejects other hd values
                IssuedAtClockTolerance = TimeSpan.FromSeconds(30)
            });
    } catch (InvalidJwtException) { return Results.Unauthorized(); }

    if (!p.EmailVerified) return Results.Unauthorized();

    var email = p.Email.ToLowerInvariant();
    var staff = await db.StaffUsers.SingleOrDefaultAsync(u => u.Email == email && u.IsActive);
    var student = staff is null
        ? await db.Students.SingleOrDefaultAsync(s => s.Email == email && s.IsActive) : null;
    if (staff is null && student is null)
        return Results.Problem(statusCode: 403, title: "Not registered in LabSoft. Contact your lab.");

    // Bind Google subject on first login; refuse if it changes later.
    string? boundSub = staff?.GoogleSub ?? student?.GoogleSub;
    if (boundSub is not null && boundSub != p.Subject)
        return Results.Problem(statusCode: 403, title: "Account binding mismatch.");
    if (staff is not null) staff.GoogleSub ??= p.Subject; else student!.GoogleSub ??= p.Subject;
    await db.SaveChangesAsync();

    var claims = new List<Claim> {
        new("sub", (staff?.Id ?? student!.Id).ToString()),
        new("kind", staff is not null ? "staff" : "student"),
        new("email", email)
    };   // roles and permissions are NOT put in the cookie; they are resolved per request
    await http.SignInAsync("web", new ClaimsPrincipal(new ClaimsIdentity(claims, "web")));
    return Results.Ok(await BuildMeDto(db, staff, student));
}).RequireRateLimiting("auth").DisableAntiforgery();
```

`POST /api/auth/mobile/google` performs the same validation for staff only and returns `{ accessToken (15 min), refreshToken }`. `POST /api/auth/mobile/refresh` rotates: it marks the presented token used and issues a new one in the same family; presenting an already-used token revokes the family.

The mobile JWT uses the `labsoft-api` issuer and `labsoft-mobile` audience, and is signed with the base64-encoded key from `Authentication:MobileJwtSigningKey` or `/run/secrets/jwt_signing_key` (`Authentication:MobileJwtSigningKeyFile` overrides the file path). Generate at least 32 random key bytes; refresh tokens are opaque random values stored only as SHA-256 hashes.

## 4.3 Authorisation: permissions resolved per request, lab from the resource

```
public enum Perm { DepartmentsManage, TransferApprove, LabsManage, StaffManage, SettingsEdit, PermissionsOverride, ItemsEdit,
    IssueHourly, IssueDaysRequest, IssueDaysApprove, ReturnProcess, IncidentReport, IncidentApprove,
    PoRequest, PoApprove, PoReceive, AuditStocktake, CostView, ReportsExport, HoldsManage }

public interface IPermissionService {
    // Effective = role defaults + grants - denials. Cached 60 s per (user, lab).
    // A DepartmentHead gets the DepartmentHead column of the matrix for every lab in their department.
    Task<bool> HasAsync(Guid userId, Guid labId, Perm perm, CancellationToken ct = default);
    Task<PermissionDecision> DecideAsync(Guid userId, Guid labId, Perm perm, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> LabsAsync(Guid userId, CancellationToken ct = default);
}

public sealed class LabGuard(ICurrentUser me, IPermissionService perms)
{
    // Call AFTER loading the resource. The lab id always comes from the database row.
    public async Task<bool> RequireAsync(Guid resourceLabId, Perm perm)
    {
        if (me.IsStudent) throw new ForbiddenException();
        var decision = await perms.DecideAsync(me.UserId, resourceLabId, perm);
        if (!decision.Allowed) throw new ForbiddenException();
        return decision.IsFallback; // The caller records this on the approval.
    }
}
```

`DecideAsync` checks current Incharge availability on each fallback action; this availability is not cached with the 60-second role/override snapshot. `RequireAsync` returns whether the action used Department Head fallback so an approval can persist `issues.is_fallback`. An Incharge is available only while active and with `absent_until` null or in the past.

`PUT /api/labs/{labId}/staff/{userId}/absence` is available to the assigned Incharge for themselves, a Department Head of that lab's department, or a SuperAdmin. Its nullable UTC `until` value must be in the future and no more than 60 days ahead; every actual change writes an `admin_audit_log` row in the same transaction.

Every handler follows the same shape: load the target row(s), call `LabGuard.RequireAsync(row.LabId, Perm.X)`, then act. For create operations where the lab is the parent (for example creating an issue), the lab id in the route is checked against the caller's assignments, and every referenced item and student is loaded and verified to belong to that lab. An Api.Tests suite enumerates every endpoint against every role and a foreign-lab user and asserts the expected 2xx/403 (Section 8).

## 4.4 Stock service: issue, return, settle, incident, write-off

All stock mutations go through one `StockService`. It owns locking, the ledger and outbox writes. Pure arithmetic lives in `Domain/StockMath.cs` so it can be property-tested without a database.

```
public sealed class StockService(AppDbContext db, LabGuard guard, ICurrentUser me, IClock clock,
                                 Outbox outbox, LedgerWriter ledger)
{
    // ---------- Issue (Hourly, or hand-over of an Approved Days request) ----------
    public Task<IssueResult> IssueAsync(Guid labId, CreateIssueCommand cmd) => InTx(async () =>
    {
        await guard.RequireAsync(labId, cmd.Type == IssueType.Hourly ? Perm.IssueHourly : Perm.IssueDaysRequest);

        var student = await db.Students.SingleOrDefaultAsync(s => s.Id == cmd.StudentId && s.IsActive)
                      ?? throw new DomainException("Student not found or inactive.");
        if (await db.StudentHolds.AnyAsync(h => h.StudentId == student.Id && h.ClearedAt == null
                                              && (h.LabId == null || h.LabId == labId)))
            throw new DomainException("Student has an active hold. Clear it before issuing.");

        // Lock items in a fixed order to avoid deadlocks between baskets.
        var itemIds = cmd.Lines.Select(l => l.ItemId).Distinct().OrderBy(x => x).ToArray();
        var items = await db.Items
            .FromSql($"SELECT * FROM items WHERE id = ANY({itemIds}) ORDER BY id FOR UPDATE")
            .ToDictionaryAsync(i => i.Id);
        if (items.Count != itemIds.Length || items.Values.Any(i => i.LabId != labId || !i.IsActive))
            throw new DomainException("One or more items are not in this lab.");

        var settings = await LabSettings.ResolveAsync(db, labId);
        var now = clock.UtcNow;
        var issue = new Issue {
            LabId = labId, StudentId = student.Id, CourseId = cmd.CourseId, IssueType = cmd.Type,
            Status = IssueStatus.Issued, IssuedBy = me.UserId, IssuedAt = now,
            DueAt = DueCalculator.Compute(cmd.Type, now, cmd.DurationMinutes, cmd.DurationDays, settings),
            IdentificationMethod = cmd.IdentificationMethod, Purpose = cmd.Purpose,
            ProjectGuideEmail = cmd.ProjectGuideEmail, IdempotencyKey = me.IdempotencyKey
        };
        db.Issues.Add(issue);

        // Per-student limits (Spec 3.3): runs after the item locks, so concurrent issues serialise.
        await IssueLimits.EnforceAsync(db, labId, student.Id, items.Values,
            cmd.Lines.GroupBy(l => l.ItemId).ToDictionary(g => g.Key, g => g.Sum(l => l.Qty)));
            // outstanding = sum of StockMath.Out over the student's non-Closed lines for the item;
            // outstanding + basket > items.max_qty_per_student -> 409 limit_exceeded. NULL limit = no cap.

        foreach (var l in cmd.Lines)
        {
            var item = items[l.ItemId];
            StockMath.ValidateQuantity(item, l.Qty);              // > 0, whole number unless unit allows fraction
            AssetUnit? unit = null;
            if (item.Tracking == Tracking.Serialised)
            {
                unit = await db.AssetUnits
                    .FromSql($"SELECT * FROM asset_units WHERE id = {l.AssetUnitId} FOR UPDATE").SingleAsync();
                if (unit.ItemId != item.Id || unit.Status != AssetStatus.Available)
                    throw new DomainException($"Asset {unit.AssetTag} is not available.");
                unit.Status = AssetStatus.Issued;
            }
            if (item.AvailableQty < l.Qty)
                throw new DomainException($"Only {item.AvailableQty} {item.UnitCode} of {item.Name} available.");

            var line = new IssueLine { Issue = issue, LabId = labId, ItemId = item.Id,
                                       AssetUnitId = unit?.Id, QtyIssued = l.Qty };
            db.IssueLines.Add(line);
            ledger.Apply(item, unit, LedgerAction.Issue, dTotal: 0, dAvail: -l.Qty, "issue_line", line.Id);
            LowStock.Track(item, now);
        }
        outbox.Enqueue($"issue-receipt:{issue.Id}", "IssueReceipt", student.Email, issue.Id);
        await db.SaveChangesAsync();
        return IssueResult.From(issue);
    });

    // ---------- Return / settle one line ----------
    public Task<LineResult> ReturnAsync(Guid lineId, ReturnCommand cmd) => InTx(async () =>
    {
        var line = await db.IssueLines.Include(x => x.Issue).SingleOrDefaultAsync(x => x.Id == lineId)
                   ?? throw new NotFoundException();
        await guard.RequireAsync(line.LabId, Perm.ReturnProcess);     // lab from the DB row
        if (line.LineStatus == LineStatus.Closed) throw new DomainException("Line already settled.");

        var item = await db.Items.FromSql($"SELECT * FROM items WHERE id = {line.ItemId} FOR UPDATE").SingleAsync();
        var outQty = StockMath.Out(line);

        if (item.Kind == ItemKind.Consumable)
        {
            // Single settlement: whatever is not returned now is consumed. Line closes.
            var s = StockMath.SettleConsumable(outQty, cmd.QtyReturned);   // validates 0 <= r <= out
            line.QtyReturned += s.Returned; line.QtyConsumed += s.Consumed;
            if (s.Returned > 0) ledger.Apply(item, null, LedgerAction.Return, 0, +s.Returned, "issue_line", line.Id);
            if (s.Consumed > 0) ledger.Apply(item, null, LedgerAction.Consume, -s.Consumed, 0, "issue_line", line.Id);
        }
        else
        {
            StockMath.ValidateWholeReturn(outQty, cmd.QtyReturned);        // integer, 0 < r <= out
            line.QtyReturned += cmd.QtyReturned;
            if (line.AssetUnitId is Guid uid) (await db.AssetUnits.FindAsync(uid))!.Status = AssetStatus.Available;
            ledger.Apply(item, null, LedgerAction.Return, 0, +cmd.QtyReturned, "issue_line", line.Id);
        }
        if (StockMath.Out(line) == 0) line.LineStatus = LineStatus.Closed;
        IssueStatusUpdater.Recompute(line.Issue, clock.UtcNow);            // PartiallyReturned / Closed; clears overdue hold
        LowStock.Track(item, clock.UtcNow);
        if (line.Issue.Status == IssueStatus.Closed)
        {
            var email = await db.Students.Where(s => s.Id == line.Issue.StudentId).Select(s => s.Email).SingleAsync();
            outbox.Enqueue($"return-receipt:{line.IssueId}", "ReturnReceipt", email, line.IssueId);
        }
        await db.SaveChangesAsync();
        return LineResult.From(line, item);
    });

    // ---------- Incident: report (phase 1) ----------
    public Task<Guid> ReportIncidentAsync(Guid lineId, ReportIncidentCommand cmd) => InTx(async () =>
    {
        var line = await db.IssueLines.SingleOrDefaultAsync(x => x.Id == lineId) ?? throw new NotFoundException();
        await guard.RequireAsync(line.LabId, Perm.IncidentReport);
        var item = await db.Items.FromSql($"SELECT * FROM items WHERE id = {line.ItemId} FOR UPDATE").SingleAsync();
        if (cmd.Qty <= 0 || cmd.Qty > StockMath.Out(line)) throw new DomainException("Invalid incident quantity.");
        line.QtyIncident += cmd.Qty;
        var inc = new Incident { LabId = line.LabId, IssueLineId = line.Id, Type = cmd.Type, Qty = cmd.Qty,
                                 Notes = cmd.Notes, ReportedBy = me.UserId };
        db.Incidents.Add(inc);
        if (line.AssetUnitId is Guid uid) (await db.AssetUnits.FindAsync(uid))!.Status = AssetStatus.UnderRepair;
        ledger.Apply(item, null, LedgerAction.IncidentReported, 0, 0, "incident", inc.Id);   // zero-delta marker
        if (StockMath.Out(line) == 0) line.LineStatus = LineStatus.Closed;
        foreach (var to in await Recipients.InchargeEmailsAsync(db, line.LabId))
            outbox.Enqueue($"incident:{inc.Id}:{to}", "IncidentReported", to, inc.Id);
        await db.SaveChangesAsync();
        return inc.Id;
    });

    // ---------- Incident: decide (phase 2) ----------
    public Task DecideIncidentAsync(Guid incidentId, IncidentDecision decision, string? notes) => InTx(async () =>
    {
        var inc = await db.Incidents.Include(i => i.Line).SingleOrDefaultAsync(i => i.Id == incidentId)
                  ?? throw new NotFoundException();
        await guard.RequireAsync(inc.LabId, Perm.IncidentApprove);
        if (inc.Status != IncidentStatus.Reported) throw new DomainException("Incident already decided.");
        if (inc.ReportedBy == me.UserId) throw new DomainException("Reporter cannot decide their own incident.");
        var item = await db.Items.FromSql($"SELECT * FROM items WHERE id = {inc.Line.ItemId} FOR UPDATE").SingleAsync();

        switch (decision)
        {
            case IncidentDecision.WriteOff:
                ledger.Apply(item, null, LedgerAction.WriteOff, -inc.Qty, 0, "incident", inc.Id);
                if (inc.Line.AssetUnitId is Guid u1) (await db.AssetUnits.FindAsync(u1))!.Status = AssetStatus.WrittenOff;
                inc.Status = IncidentStatus.WrittenOff; break;
            case IncidentDecision.Recovered:                       // found or repaired: back on shelf
                inc.Line.QtyIncident -= inc.Qty; inc.Line.QtyReturned += inc.Qty;
                ledger.Apply(item, null, LedgerAction.IncidentRecovered, 0, +inc.Qty, "incident", inc.Id);
                if (inc.Line.AssetUnitId is Guid u2) (await db.AssetUnits.FindAsync(u2))!.Status = AssetStatus.Available;
                inc.Status = IncidentStatus.Recovered; break;
            case IncidentDecision.Reject:                          // report was wrong: item is still with student
                inc.Line.QtyIncident -= inc.Qty; inc.Line.LineStatus = LineStatus.Open;
                inc.Status = IncidentStatus.Rejected; break;
        }
        inc.DecidedBy = me.UserId; inc.DecidedAt = clock.UtcNow; inc.DecisionNotes = notes;
        await db.SaveChangesAsync();
    });

    // READ COMMITTED transaction with retry on 40001 / 40P01; sets RLS scope; one SaveChanges per attempt.
    private Task<T> InTx<T>(Func<Task<T>> body) => TxRunner.RunAsync(db, body, maxRetries: 3);
}
```

Entities get their ids in the application with `Guid.CreateVersion7()` (available since .NET 9) when constructed, so ledger and outbox rows can reference a line or incident before `SaveChanges`. The database `DEFAULT uuidv7()` is only a fallback for rows inserted by SQL.

### StockMath (pure, property-tested)

```
public static class StockMath
{
    public static decimal Out(IssueLine l) => l.QtyIssued - l.QtyReturned - l.QtyConsumed - l.QtyIncident;

    public static (decimal Returned, decimal Consumed) SettleConsumable(decimal outQty, decimal returned)
    {
        if (returned < 0 || returned > outQty)
            throw new DomainException($"Returned quantity must be between 0 and {outQty}.");
        return (returned, outQty - returned);
    }

    public static void ValidateWholeReturn(decimal outQty, decimal returned)
    {
        if (returned <= 0 || returned > outQty || decimal.Truncate(returned) != returned)
            throw new DomainException("Returnable items are returned in whole units, up to the quantity outstanding.");
    }
}
```

### LedgerWriter

`LedgerWriter.Apply(item, unit, action, dTotal, dAvail, refType, refId)` updates `item.TotalQty` and `item.AvailableQty`, throws if either would break `0 <= available <= total`, and adds a `stock_ledger` row with `total_after`, `available_after`, actor, client IP and `notes`. The hash chain is **per item**: `prev_hash` is the `row_hash` of the item's previous ledger row (read while the item row is locked, so the chain is serialised without a global lock), and `row_hash = SHA-256(prev_hash || canonical JSON of the row)`. The first row of an item uses 32 zero bytes. `LedgerHash.Compute(prevHash, row)` is the shared implementation for seed, stock mutations and verification; its fixed-order JSON omits `seq`, `prev_hash` (already prepended), and `row_hash`, writes decimals as invariant `F3` strings, Guids in lowercase `D` format, enums by name, nulls explicitly, and `created_at` as UTC with six fractional digits.

## 4.5 Days loans: request, approve, hand over

- `POST /api/labs/{labId}/issue-requests` (perm `IssueDaysRequest`): creates an issue with status Requested and lines, no stock movement, no ledger rows. Validates duration against `days_max`.
- `POST /api/issue-requests/{id}/approve` or `/reject` (perm `IssueDaysApprove`, approver must differ from requester): sets Approved or Rejected; outbox notifies requester and student.
- `POST /api/issue-requests/{id}/handover` (perm `IssueHourly`): runs the same locking and ledger path as `IssueAsync` for the approved lines; status becomes Issued and `due_at` starts at hand-over time. If stock is short at hand-over, the call fails and staff can edit the lines.

**Request lines and edits (decided 2026-12-10).**

- A request stores what is wanted in `issue_request_lines` (item and quantity), **not** in `issue_lines`. `issue_lines` exist only once stock has moved, so the conservation invariant (Spec 5.4), the per-student limit (Spec 3.3, which counts non-Closed `issue_lines`) and the open-asset unique index are untouched by requests. Requests reserve nothing, as Spec 5.2 says.
- Serialised items are requested by item and quantity only. The specific asset units are scanned at hand-over: the hand-over body is `{ lines: [{ itemId, qty, assetUnitId? }] }`, exactly as `IssueAsync` takes for an Hourly basket, and its total per item must not exceed the approved `qty_requested` (it may be less).
- Hand-over reuses `IssueAsync`'s code path (ordered item locks, limit check, asset locks, ledger, receipt) and creates the `issue_lines` then. `due_at` is computed from the hand-over time with the request's `duration_days` (Spec 6.1).
- Edits after approval, before hand-over, by anyone with `issue.days.request` in the lab: **reducing** a quantity or removing a line keeps the approval (it only asks for less). **Increasing** a quantity, adding an item or changing `duration_days` puts the request back to `Requested`, clears the approver, and it must be approved again by someone other than the requester and the editor. Every edit is written to `admin_audit_log` (`issue_request.edit`, before/after lines). Handing over less than approved needs no edit.
- Cancelling: requester, the Incharge or SuperAdmin may cancel a Requested or Approved request (`Cancelled`, no stock movement).
- T-22 exposes `PUT /api/issue-requests/{id}` with `{ durationDays, lines: [{ itemId, qty }] }` and `POST /api/issue-requests/{id}/cancel`. Editors of a request awaiting approval are recorded until the next approval so none can approve their own edits. Days extensions use `POST /api/issues/{id}/extend` with `{ days }` and require `issue.days.approve`.

## 4.6 Purchase orders

- Create and edit in Draft; submit to Requested (perm `PoRequest`); approve (perm `PoApprove`, approver differs from requester).
- `POST /api/purchase-orders/{id}/receipts` (perm `PoReceive`): body lists `{lineId, qtyReceived, unitCost, assetTags[]?}`. In one transaction: lock items in id order, update `qty_received`, recompute `avg_unit_cost` as a moving weighted average, create `asset_units` for serialised items (one per tag, count must equal quantity), write `GoodsReceipt` ledger rows, set PO status PartiallyReceived or Received.
- Receipt cost (decided 2026-12-10, answers OPEN_QUESTIONS 21): no receipt table. `purchase_order_lines.unit_cost` keeps the ordered (quoted) cost and is never overwritten. The actual cost of each receipt is recorded in the `GoodsReceipt` ledger row's `notes` (`PO <number>: received <q> at <cost> each`), which the hash chain protects, and it feeds the moving average and each serialised unit's `acquisition_cost`. A receipt-history table can be added later if purchase reports need more.

## 4.7 Lab lifecycle and inter-lab transfers

- Departments: SuperAdmin creates, renames and archives departments and appoints Department Heads. A department can be archived only when it has no active labs.
- Create: SuperAdmin or the Department Head adds a lab under a department with code, short code and location; a `lab_settings` row is not required (global defaults apply until the Incharge sets overrides).
- Transfer: in one transaction, lock both item rows in id order (the target item is created in the destination lab with the same SKU if missing), write `TransferOut` (total and available − t) and `TransferIn` (+ t) ledger rows that share the `lab_transfers.id`, and move the asset unit's `lab_id` for serialised items. Only shelf stock (available) can be transferred.
- Archive: refused with 409 while the lab has open issues, pending Days requests, unresolved incidents or open POs. Otherwise remaining stock is transferred or written off as chosen, staff assignments are ended, and `status` becomes Archived. All lab-scoped list endpoints hide archived labs unless `?includeArchived=true` is passed; reports always include them for historical periods.
- Merge: transfer all items and storage locations to the target lab, set `merged_into_lab_id`, and archive the source.
- Transfer matching and valuation (decided 2026-12-10, answers OPEN_QUESTIONS 22; Sunil may revise):
  - Matching: the destination item is the active item in the destination lab with the same SKU. It must have the same `kind`, `tracking` and `unit_code`; otherwise the transfer is refused with 409 `item_mismatch`, naming the fields that differ. Nothing is renamed or merged automatically; staff fix the SKU or item first.
  - Missing destination item: create it with the source's `sku`, `name`, `description`, `category`, `kind`, `tracking`, `unit_code`, `batch_no` and `expiry_date`, `total_qty = available_qty = 0`, `avg_unit_cost` = the source's, `min_threshold = 0`, `max_qty_per_student = NULL` (lab policy is the destination Incharge's to set) and `location_id = NULL`. In a merge the storage locations move with the lab, so a newly created item keeps the source's `location_id`.
  - Valuation: stock moves at the source's current `avg_unit_cost` (c). The source's average does not change. The destination's average becomes the moving weighted average `(dest.total × dest.avg + t × c) / (dest.total + t)`, rounded to 4 decimals as for goods receipts. Serialised units keep their own `acquisition_cost`; the item averages use the same formula.
  - Cost record: no new column. Both ledger rows carry `notes` = `Transfer <lab_transfers.id>: <t> at <c> each, <from lab short code> -> <to lab short code>`, protected by the hash chain.
  - Only shelf stock moves (`t <= available`); serialised transfers name the asset units, which must be `Available`, and `t` equals the number of units.
  - Inactive destination item (answers OPEN_QUESTIONS 24): if the destination lab has an inactive item with the same SKU and the same `kind`, `tracking` and `unit_code`, the transfer reactivates it (`is_active = true`) in the same transaction and records the reactivation in `admin_audit_log`. If it differs, the transfer is refused with 409 `item_mismatch` like an active one. `uq_item_sku` is not loosened.
  - Locations in a merge (answers OPEN_QUESTIONS 25): the merge is not refused. When a matching destination item already exists, it keeps its own `location_id`, so the merged stock is recorded at the destination item's location. The archived source item keeps its `location_id` unchanged as history; the location row now belongs to the target lab, so the reference stays valid. The merge response lists every item whose source and destination locations differed (`relocations: [{sku, fromLocationId, toLocationId, qty}]`), so staff can move the stock physically. No location model change.
- Shelf stock is written off through `POST /api/labs/{labId}/items/{itemId}/shelf-writeoffs` with `{ qty, assetUnitIds?, reason }`. Archive accepts `{ disposal: "transfer" | "writeoff", targetLabId?, reason }`; an empty lab can still be archived without a body. A merge uses `Lab merge` as the transfer reason. Because each `lab_transfers` row names at most one asset, bulk archive/merge operations create one transfer and ledger pair per serialised unit; the destination average is calculated for the whole item quantity before rounding.
- Archived labs are hidden from counter scans and lab-scoped item, asset, location and course lists unless `includeArchived=true` is specified. Issue history remains readable with `status=all` (or `includeArchived=true`). Transfer ledger notes are hidden from readers without `cost.view`.
- Historical visibility of archived labs (answers OPEN_QUESTIONS 23): T-25 proves it with data reads, not reports. After archiving, the lab is returned by `GET /api/departments/{id}/labs?includeArchived=true`, and its item ledger (`GET /api/labs/{labId}/items/{itemId}/ledger`) and issue history stay readable by SuperAdmin and the Department Head. Reports themselves are T-30's, which must include archived labs for periods in which they were active.
- Stocktake (shelf audit) (decided 2026-12-10, answers OPEN_QUESTIONS 27; Sunil may revise):
  - What is counted: shelf stock only. The count is compared with `available_qty`; stock out with students is not on the shelf and is not counted. An adjustment of `a` moves total and available together (`delta_total = delta_available = a`, Spec 5.3), so `0 <= available <= total` keeps holding.
  - Tables (one migration): `stocktakes` (`id`, `lab_id`, `location_id` NULL = whole lab, `status` Draft | Applied | Cancelled, `counted_by`, `counted_at`, `applied_by`, `applied_at`, `reason`, `notes`) and `stocktake_lines` (`stocktake_id`, `item_id`, `counted_qty`, `expected_available` = the item's `available_qty` when the draft was saved, `snapshot_sequence` = the item's latest `stock_ledger.sequence` at that moment (0 if none), `counted_asset_unit_ids uuid[]` for serialised items, `expected_asset_unit_ids uuid[]` = the item's `Available` units at that moment). One line per item per stocktake. Both tables are lab-scoped with RLS like `items`.
  - Draft (`POST /api/labs/{labId}/stocktakes`, `AuditStocktake`): body `{ locationId?, notes?, lines: [{ itemId, countedQty } | { itemId, assetUnitIds }] }`. Every item must be an active item of that lab (and of that location when `locationId` is given); otherwise 422. Bulk items send `countedQty >= 0`. Serialised items send the scanned `assetUnitIds` (phone QR scan is the normal way) and `countedQty` is set to their number; a quantity-only line for a serialised item is refused with 422 `asset_units_required`. A scanned unit that belongs to another item or lab is 422. The server fills `expected_available`, `snapshot_sequence` and `expected_asset_unit_ids` in the same transaction. Drafts are not edited: cancel (`POST /api/stocktakes/{id}/cancel`, by the staff member who counted or anyone who may apply it) and count again. Several drafts may exist; the mobile offline queue uploads each batch as one draft.
  - Review: `GET /api/stocktakes/{id}` (any staff in the lab) returns each line with `countedQty`, `expectedAvailable`, `delta = counted - expected`, the item's current `available_qty`, and `movedSinceCount = true` when the item has ledger rows after `snapshot_sequence`, so the Incharge can decide whether to recount. `GET /api/labs/{labId}/stocktakes?status=` lists them.
  - Apply (`POST /api/stocktakes/{id}/apply`, needs `ItemsEdit` and `IncidentApprove` on the lab: Incharge, SuperAdmin, or Department Head under fallback). Body `{ reason }`, reason mandatory (400 without it). Only a Draft can be applied (409 `not_draft`). In one transaction, lock the stocktake and the item rows in id order, then per line:
    - The discrepancy is fixed at count time: `a = counted_qty - expected_available`. It is added to the current stock, so issues and returns made between counting and applying are kept, not undone. If `a = 0`, nothing is written.
    - If another stocktake was applied to the same item after this line's `snapshot_sequence` (a `StocktakeAdjustment` row newer than it), the whole apply is refused with 409 `stocktake_superseded` naming the items: the count is stale and must be redone. If `available_qty + a < 0`, the whole apply is refused with 409 `negative_stock`.
    - Bulk: one `StocktakeAdjustment` ledger row per changed item with `delta_total = delta_available = a`, `ref_type = 'Stocktake'`, `ref_id = stocktakes.id`, `notes = 'Stocktake <id>: counted <c>, expected <e>, adjusted <a>. <reason>'`. Average unit cost does not change.
    - Serialised: missing = units in `expected_asset_unit_ids` that were not scanned and are still `Available` now; each becomes `WrittenOff` with its own `StocktakeAdjustment` row (−1/−1, `asset_unit_id` set). Found = scanned units that are `WrittenOff` now; each becomes `Available` with its own row (+1/+1). Units scanned while `Issued` or `UnderRepair` are not changed and are listed in the response as `warnings`. Units issued after the count are not touched because they are no longer `Available`. So a serialised item writes one ledger row per changed unit, not one per item.
    - Set `status = Applied`, `applied_by`, `applied_at`, `reason`; write one `admin_audit_log` row for the stocktake. The response lists `adjustments: [{ itemId, sku, expected, counted, applied, assetUnitIds? }]` and `warnings`.
  - Low-stock tracking follows automatically, because `LedgerWriter` sets and clears `below_threshold_since`.

## 4.8 Labels and PDFs (open source)

PDFs are produced with PDFsharp/MigraDoc 6 (MIT). PDFsharp must stay on 6.2.x: 6.5.0 and later are AGPL-3.0. Never upgrade without checking the licence. Barcodes are encoded with ZXing.Net (Apache-2.0) into a `BitMatrix`, and each dark module is drawn as a filled rectangle with `XGraphics.DrawRectangle`, so labels are vector graphics that print sharply on thermal printers and need no imaging library. Layouts: 50 x 25 mm single label (QR left, Code-128 and text right) and A4 multi-up (65 per sheet). Fonts: embed an Apache-2.0 open font (Roboto Regular and Bold) through a PDFsharp font resolver, since Docker images have no system fonts.

## 4.9 Outbox and jobs

```
public sealed class Outbox(AppDbContext db)
{
    // Called inside the business transaction. Duplicate keys are ignored (ON CONFLICT DO NOTHING).
    public void Enqueue(string dedupeKey, string template, string to, Guid refId, string[]? cc = null) =>
        db.Database.ExecuteSql($@"INSERT INTO notification_outbox (dedupe_key, template, to_addr, cc_addrs, payload)
            VALUES ({dedupeKey}, {template}, {to}, {cc ?? []}, jsonb_build_object('ref', {refId}))
            ON CONFLICT (dedupe_key) DO NOTHING");
}

public sealed class OutboxDispatcher(AppDbContext db, IMailSender mail, ITemplateRenderer tpl, IClock clock)
{
    [DisableConcurrentExecution(120)]
    public async Task RunAsync()
    {
        var batch = await db.Outbox
            .FromSql($@"SELECT * FROM notification_outbox WHERE status = 'Pending' AND next_attempt_at <= now()
                        ORDER BY next_attempt_at LIMIT 50 FOR UPDATE SKIP LOCKED").ToListAsync();
        if (batch.Count == 0) return;
        await using var session = await mail.OpenAsync();                  // one SMTP connection per batch
        foreach (var m in batch)
        {
            try { await session.SendAsync(await tpl.RenderAsync(m)); m.Status = "Sent"; m.SentAt = clock.UtcNow; }
            catch (Exception ex)
            {
                m.Attempts++; m.LastError = ex.Message[..Math.Min(ex.Message.Length, 500)];
                m.NextAttemptAt = clock.UtcNow.AddMinutes(Math.Min(Math.Pow(2, m.Attempts), 1440));
                if (m.Attempts >= 8) m.Status = "Failed";
            }
        }
        await db.SaveChangesAsync();
    }
}
```

**Delivery guarantee (decided 2026-12-10).** Delivery is **at-least-once**: mail is never silently lost, and a duplicate can occur only in the narrow window where the relay accepted a message but the `Sent` update did not commit. Losing a receipt or overdue notice is worse than a rare repeat. To keep that window small and make repeats recognisable:

- Commit each message's outcome on its own (save after each send, not once per batch), so a crash re-sends at most the one message in flight, not the whole batch.
- Every message carries a stable `Message-ID: <outbox-{id}@labsoft>` header built from the outbox row id, so a retry is the same message; most mail clients and Google Workspace collapse identical Message-IDs.
- A row stuck in a send is retried through the normal `next_attempt_at` backoff; after 8 attempts it becomes `Failed` and appears in the SuperAdmin outbox view, never deleted.
- Tests assert: one row per dedupe key, the Message-ID header is the same across retries, a failure in message 2 of a batch leaves message 1 `Sent`, and backoff/`Failed` after 8 attempts. Do not attempt exactly-once SMTP.

**T-16 configuration.** Run the `migrate` command with the owner connection to install the Hangfire schema and grant its runtime privileges. Set `ConnectionStrings__Db` to the runtime connection, `Smtp__Host`, `Smtp__Port` (default 587), and `Smtp__From`. STARTTLS is required by default; `Smtp__UseStartTls=false` is for local Mailpit only. The scheduler logs a warning and does not start when `Smtp__Host` is absent. Supply a base64 HMAC key through `Receipt__HmacKey` or `Receipt__HmacKeyFile` (default `/run/secrets/receipt_hmac_key`); generate it with the secret command in section 6. The code is the first 8 bytes of HMAC-SHA256 over the lowercase, hyphenated issue UUID encoded as UTF-8, displayed in uppercase hexadecimal. Failed messages remain in the outbox and enqueue an alert for each active SuperAdmin; failures of an alert are logged without recursively creating more alerts.

Note: `ExecuteSql` in `Enqueue` runs immediately on the open transaction, so it participates in the same commit or rollback as the business change. `ReminderJobs.HourlyAsync` selects open Hourly issues due within 15 minutes and enqueues `predue:{id}`; for past-due issues it enqueues `overdue:{id}` and inserts an Overdue hold if none exists. `DaysAsync` enqueues `days-advance:{id}` and `days-overdue:{id}:{yyyy-MM-dd}` with CC rules from the specification. Templates render times with `TimeZoneInfo.ConvertTimeFromUtc(t, ist)` and never include cost fields.

## 4.10 REST API

Routes addressed only by a resource id (for example `/api/issue-lines/{id}`, `/api/issue-requests/{id}`) resolve the lab from the row under RLS, so a resource in a lab the caller cannot read returns **404**, the same as a missing id; this avoids confirming that the id exists. Lab-scoped routes (`/api/labs/{labId}/...`) return 403 for staff without access to that lab, except scan, ledger and assets, which return 404.

| Method | Route | Permission (lab from resource) | Body / query | Response |
| --- | --- | --- | --- | --- |
| POST | /api/auth/google | Anonymous, rate-limited | { idToken } | 200 Me |
| POST | /api/auth/logout | Any |  | 204 |
| POST | /api/auth/mobile/google | Active staff Google ID token; students refused | { idToken } | 200 tokens |
| POST | /api/auth/mobile/refresh | Valid refresh token; reuse revokes its family | { refreshToken } | 200 tokens |
| GET | /api/me | Any |  | Me (labs, effective permissions) |
| GET | /api/labs/{labId}/scan/{code} | Staff who can read the lab (otherwise 404) | LS1 code or roll no | Student \| Item \| AssetUnit \| Location |
| GET | /api/students/lookup?roll= | Staff, rate-limited |  | Student summary + holds + open issues |
| GET / PATCH | /api/students/me | Student | { phone, notifyPrefs } | Profile |
| GET | /api/students/me/issues | Student | ?status= | Own issues |
| GET | /api/labs/{labId}/items | Any staff in lab | ?search=&locationId= | Items (cost only with CostView) |
| POST / PUT | /api/labs/{labId}/items[/{id}] | ItemsEdit | Item | 201 / 200 |
| GET | /api/labs/{labId}/items/{itemId}/ledger | Staff who can read the lab (otherwise 404); 403 for students | ?limit= | Append-only stock ledger entries |
| GET | /api/labs/{labId}/items/{itemId}/assets | Staff who can read the lab (otherwise 404); 403 for students |  | Serialised asset units (cost only with CostView) |
| GET | /api/units | Staff (403 for students) |  | Configured units of measurement |
| GET / POST | /api/labs/{labId}/locations | read: staff; write: ItemsEdit | Location | Tree |
| GET | /api/locations/{code}/manifest | Staff |  | Children + items + expected qty |
| GET | /api/labs/{labId}/issues | Any staff in lab | ?status=&studentId=&itemId=&assetUnitId=&limit= | Lab issues ordered by due time (overdue first, default limit 100, max 500) |
| POST | /api/labs/{labId}/issues | IssueHourly | CreateIssueCommand + Idempotency-Key | 201 Issue |
| POST | /api/labs/{labId}/issue-requests | IssueDaysRequest | Lines, days, guide email | 201 |
| POST | /api/issue-requests/{id}/approve \| reject | IssueDaysApprove |  | 204 |
| POST | /api/issue-requests/{id}/handover | IssueHourly | { lines } | 200 |
| PUT | /api/issue-requests/{id} | IssueDaysRequest | { durationDays, lines } | 204 |
| POST | /api/issue-requests/{id}/cancel | Requester, Incharge or SuperAdmin |  | 204 |
| POST | /api/issue-lines/{id}/return | ReturnProcess | { qtyReturned } | 200 LineResult |
| POST | /api/issues/{id}/extend | IssueHourly (Hourly) / IssueDaysApprove (Days) | { minutes \| days } | 200 (within max extension; T-22 implements Days) |
| POST | /api/issue-lines/{id}/incidents | IncidentReport | { type, qty, notes } | 201 |
| POST | /api/incidents/{id}/decision | IncidentApprove | { decision, notes } | 200 |
| POST / GET | /api/labs/{labId}/purchase-orders | PoRequest / any staff | PO with lines | 201 / list |
| POST | /api/purchase-orders/{id}/submit \| approve \| receipts | PoRequest / PoApprove / PoReceive |  | 200 |
| POST / GET | /api/labs/{labId}/stocktakes | AuditStocktake / any staff | { locationId?, notes?, lines } (Guide 4.7 "Stocktake") | 201 (draft) / list |
| GET | /api/stocktakes/{id} | Any staff in lab |  | Lines with expected, counted, delta, movedSinceCount |
| POST | /api/stocktakes/{id}/apply | ItemsEdit + IncidentApprove | { reason } | 200 adjustments + warnings |
| POST | /api/stocktakes/{id}/cancel | Counter or applier |  | 204 |
| POST | /api/labels | ItemsEdit | { itemIds \| assetIds \| locationIds, format } | 200 PDF |
| POST | /api/reports/{type}/exports | ReportsExport | filters, format | 202 job id |
| GET | /api/exports/{jobId} | Owner |  | Status / file |
| GET / POST / PUT | /api/departments[/{id}] | DepartmentsManage (read: staff) | Department | List / 201 / 200 |
| POST | /api/departments/{id}/archive | DepartmentsManage |  | 200 (409 while it has active labs) |
| PUT | /api/departments/{id}/heads/{userId} | DepartmentsManage |  | 200 |
| POST / PUT | /api/departments/{deptId}/labs[/{labId}] | LabsManage (SuperAdmin or Dept Head of that department) | Lab | 201 / 200 |
| GET | /api/departments/{departmentId}/labs[/{labId}] | Staff with access to lab | ?includeArchived=true | List / Lab |
| GET / POST / PUT | /api/departments/{departmentId}/courses[/{courseId}] | Read: staff; write: SuperAdmin or course department Head | Course | List / 201 / 200 |
| POST | /api/departments/{departmentId}/courses/{courseId}/deactivate | SuperAdmin or course department Head |  | 200 |
| GET / PUT / DELETE | /api/labs/{labId}/courses[/{courseId}] | Read: lab staff; write: SuperAdmin or lab department Head | { isPrimary } for PUT | List / 200 / 204 |
| POST | /api/labs/{labId}/move-to/{deptId} | SuperAdmin |  | 200 (history keeps the old department_id) |
| POST | /api/admin/backup-status | Backup host token | { destination, ok, sizeBytes, error? } | 204 |
| POST | /api/labs/{labId}/archive | LabsManage | { disposal: transfer \| writeoff, targetLabId? } | 200 (409 if open issues or incidents) |
| POST | /api/labs/{labId}/merge-into/{targetLabId} | LabsManage |  | 200 (transfers stock and locations, archives source) |

| POST | /api/transfers | Incharge of both labs or SuperAdmin | { fromItemId, toLabId, qty \| assetUnitId, reason } | 201 |
| PUT | /api/labs/{labId}/settings | SettingsEdit | Settings | 200 |
| GET | /api/labs/{labId}/settings | Staff with access to lab |  | Lab settings, or global defaults |
| PUT | /api/labs/{labId}/staff/{userId} | StaffManage | { role, overrides } | 200 |

#### Student self-profile (`/api/students/me`)

`GET` returns `notifyPrefs` with `predue` and `receipts` booleans; missing preferences default to `true`. `PATCH` may update either key (or both), and each value must be boolean. Unknown keys and non-boolean values return 400. Omitted keys keep their current effective value. Overdue notices are always sent and cannot be disabled.

#### Student registry CSV

Run `dotnet run --project backend/src/LabSoft.WebApi -- students import --csv <path>` to import a complete registry snapshot. The CSV header must contain exactly `roll_no,email,full_name,program,batch,semester` (columns may be reordered); semester may be blank. The importer validates the entire file before applying it in one serializable transaction, upserts by roll number, activates imported students, and deactivates active students absent from the snapshot. It preserves student-managed phone/notification preferences and Google account bindings. By default, it refuses to deactivate more than 10% of active students or more than 200 students, whichever limit is lower. The operator must explicitly pass `--allow-mass-deactivation` to override this guard.

#### Web CSV import (`/imports`)

The same importer backs the web page (Spec 3.2a). The CSV travels as text in a JSON body (`{ csv, mode, fileName, allowMassDeactivation, expectedDeactivated }`), so CSRF and `Idempotency-Key` apply as usual; files are limited to 8 MB.

- `GET /api/admin/imports/access` returns `canImportStaff`, `canImportStudents` and the allowed `studentModes` (`FullSync`, `AddUpdateOnly`).
- `POST /api/admin/students/import/preview` and `POST /api/admin/staff/import/preview` validate the whole file and return counts and sample rows without writing. A bad file returns 400 `invalid_csv` with `problems` (first 100) and `totalProblems`.
- `POST /api/admin/students/import` applies in the request transaction under an advisory lock. A full sync must send `expectedDeactivated` from the preview (400 `preview_required` otherwise; 409 `registry_changed` if it differs) and returns 409 `mass_deactivation_needs_approval` when over the guard without `allowMassDeactivation`.
- `POST /api/admin/staff/import` takes `email,full_name` and optional `lab_code,role` columns, one row per lab role, and only adds (Spec 3.2a).

Errors use RFC 9457 ProblemDetails. Domain rule violations return 409 or 422 with a message suitable for the counter screen. All mutating requests from the web client carry the `X-CSRF-TOKEN` header and an `Idempotency-Key`.

In T-11, lab archive is limited to empty labs as specified in Spec 3.2; stock disposal and transfers are implemented in T-25. Conflict titles include `open_issues`, `open_incidents`, `stock_remaining` and `open_purchase_orders`.

## 4.11 Reports: filters, periods and valuation (decided 2026-12-10, answers OPEN_QUESTIONS 28 to 30; Sunil may revise)

- Academic session (Q28): one university-wide calendar, not per department. Academic year `YYYY-YY` starts on 1 July. **Odd** = 1 July to 31 December of the first year; **Even** = 1 January to 30 June of the next year (so "Odd 2026-27" = 2026-07-01 to 2026-12-31, "Even 2026-27" = 2027-01-01 to 2027-06-30). Boundaries are IST calendar dates; a range is `[start 00:00 IST, end+1 00:00 IST)`. The filter is `session=Odd|Even&academicYear=2026-27` and simply becomes a date range; if `from`/`to` are also given, the report uses the intersection (empty intersection gives an empty report, not an error). Put the rule in one helper (`AcademicSession.Range(year, term)`) so a different registrar calendar is a one-line change. `students.semester` is unrelated and is not used.
- Course filter (Q29): course comes only from `issues.course_id`. It applies to reports built from issues: **Defaulters and holds**, **Consumption** (ledger `Consume` rows joined through `issue_lines` to `issues`) and **Incidents and write-offs** (incident, issue line, issue). Stock register, Item ledger and Procurement have no course link; a `courseId` filter on them is refused with 400 `filter_not_supported` (the UI hides the control). No course is ever inferred for stock or purchases.
- Lab scope: reports read all labs the caller can see, **including archived labs** (no `includeArchived` needed). Period reports (ledger, consumption, incidents, procurement, defaulters) show a lab when it has rows in the period, so an archived lab shows for the periods it was active. The stock register is a snapshot, so it lists every lab that existed at the as-of time, including labs with no movements in the period, and leaves out a lab archived at or before the as-of time. Department and lab filters list archived labs too, marked "(archived)".
- Stock register as of a date (Q30): the register is a snapshot at the period end (`to`, default now). For each item, take its last ledger row with `created_at < asOf`: `total = total_after`, `available = available_after`, `out = total - available`. Items with no row before `asOf` are left out. This makes the "totals equal ledger-derived totals" check true by construction. `threshold` and `status flag` use the item's current `min_threshold` (thresholds are not historised).
- Historical cost (Q30): add `stock_ledger.avg_cost_after numeric(14,4) NULL` (one migration). `LedgerWriter.ApplyAsync` sets it to `item.AverageUnitCost` at the time it writes the row, so callers that change the average (goods receipt, transfer in, merge) must update `item.AverageUnitCost` **before** calling `ApplyAsync`; check both call sites. `LedgerHash.Compute` adds `"avg_cost_after"` to the canonical JSON **only when it is not null**, as an `F4` invariant string after `created_at`, so rows written before this change keep verifying. Valuation then reads from the ledger:
  - Stock value as of a date = `total_after x avg_cost_after` of that last row.
  - Consumption cost = `-delta_total x avg_cost_after` of each `Consume` row (consuming does not change the average, so this is the cost at the event); burn rate = consumed quantity / days in the period (answers OPEN_QUESTIONS 31). Days are whole IST calendar days from the start date to the end date inclusive, a partial day counting as a whole day, minimum 1. The start is `from` (or the session start); when neither is given, it is the IST date of that item's first ledger row, so the rate is the average per day since the item existed. The end is `to` (default now). The response includes `periodDays` per row so the figure can be checked.
  - Value written off = `-delta_total x avg_cost_after` of each `WriteOff` row (incident and shelf write-offs).
  - Rows with `avg_cost_after IS NULL` (written before this migration, i.e. test and seed data only, since the pilot has not started) fall back to the item's current average, and the report row carries `costEstimated = true` (a footnote in XLSX/PDF). No backfill: changing old rows would break their hashes.
- Cost columns (`avg_cost`, values, costs) are removed from the JSON, XLSX and PDF for callers without `cost.view`, not just blanked.
- Export jobs: `POST /api/reports/{type}/exports` stores a job row and enqueues a Hangfire job; `GET /api/exports/{jobId}` is readable only by the requester. Files are kept 7 days, then deleted by the job.
- API: `GET /api/reports/{type}` previews a report; types are `stock-register`, `item-ledger`, `defaulters`, `consumption`, `incidents` and `procurement`. Query filters are `departmentId`, `labId`, `courseId`, `itemId`, `category`, `from`, `to`, `session` and `academicYear`. Item ledger requires `itemId`. `from` and `to` are offset timestamps and use an exclusive upper bound. The export request body is `{ "format": "xlsx" | "pdf", "filters": { ... } }`; its accepted response has a location and job id. Export requires `reports.export` for every selected lab; an unfiltered request is refused rather than silently dropping labs without permission. A completed job is downloaded from that location; an expired file returns 410 until cleanup. The worker rechecks the requester's lab, export and cost permissions before rendering, and downloads recheck them again.

## 4.12 Text search (decided 2026-12-10)

Exact lookups (roll number, email, SKU within a lab, asset tag, issue reference, PO number) already use unique indexes and need nothing more. Free-text "contains" search uses PostgreSQL's built-in `pg_trgm` extension (part of the standard PostgreSQL image, trusted since PostgreSQL 13, so the owner role can create it). No Redis or separate search engine.

- Migration: `CREATE EXTENSION IF NOT EXISTS pg_trgm;` then `CREATE INDEX ix_students_full_name_trgm ON students USING gin (full_name gin_trgm_ops)`, `ix_items_name_trgm` on `items (name)` and `ix_items_sku_trgm` on `items (sku)`, both `gin_trgm_ops`.
- Matching: `ILIKE '%' || escaped(q) || '%'` (Npgsql `EF.Functions.ILike` with an escape character), where `%`, `_` and `\` in the user's text are escaped so they match literally. Trim `q`; ignore it when empty.
- Items: `GET /api/labs/{labId}/items?search=` keeps its current permissions and filters, and matches `name` or `sku` case-insensitively.
- Students: `GET /api/students/search?q=` for any staff member with at least one active lab role (or SuperAdmin). `q` must be 3 to 100 characters after trimming, else 400. If `q` is all digits it matches a roll number prefix (index `ix_students_roll_no_pattern` on `roll_no text_pattern_ops`), otherwise `full_name` case-insensitively; the two are never ORed, so each uses its own index. It returns only active students, ordered by name then roll number, at most 20, with `id`, `rollNo`, `fullName`, `program`, `batch` and `semester` only (no email or phone). The counter uses it when a student has no card. Students cannot call it (403).

# 5. Frontend Implementation Blueprint (React 19 + TypeScript)

## 5.1 Routes and role gates

| Route | Who | Purpose |
| --- | --- | --- |
| /login | Anyone | Google sign-in button (Google Identity Services) |
| /desk | Attendant, Instructor, Incharge | Counter: scan student, build basket, issue; open issues of the student with return actions |
| /desk/returns | Same | Scan item, asset or student; return or settle lines; report incident |
| /approvals | Incharge | Days requests, incident decisions, PO approvals in one queue |
| /items, /storage | Staff (edit by permission) | Catalogue, almirah > shelf > box tree, label printing |
| /purchase-orders | Instructor, Incharge | Requests, approval state, goods receipt |
| /stocktake | Staff | Shelf audit by location; Incharge applies adjustments |
| /reports | Incharge, SuperAdmin, granted users | Report filters, export jobs, downloads |
| /student | Student | Read-only loans, countdowns, holds, receipts; phone and notification preferences |
| /settings/lab | Incharge, SuperAdmin | Loan defaults, hours, limits, staff and overrides |
| /imports | SuperAdmin, Admin (staff and students); Lab Incharge (students, add/update only) | CSV upload with preview, then apply |
| /admin | SuperAdmin; Dept Head (own department) | Departments, labs, courses, mappings, staff provisioning, Department Heads, registry import status, backup status per destination |
| /department | Department Head | Dashboard across the department's labs: stock alerts, overdue loans, pending fallback approvals, reports |

Route guards use `/api/me` (labs and effective permissions) only to hide UI. The server remains the authority; every guarded action must still handle a 403 gracefully.

## 5.2 Counter screen behaviour (/desk)

1. Focus starts in one scan field. A USB scanner acts as a keyboard ending in Enter. Input is sent to `GET /api/labs/{labId}/scan/{code}`; a 10-digit number resolves as a student after the caller is confirmed to have access to that lab.
2. After a student resolves, the panel shows name, programme, photo if available, active holds (red, blocks issue), and open issues with due times.
3. Each following scan adds an item to the basket. Serialised items add the specific asset; bulk items add with quantity 1, editable. Fractional quantities are allowed only when the unit allows them.
4. Issue type defaults to Hourly with the lab default duration; Days opens the request form (purpose, guide email, days).
5. Confirm sends one `POST /api/labs/{labId}/issues` with a fresh `Idempotency-Key` (generated when the basket is opened, reused on retry). Success clears the screen and shows the reference `ISS-000123` for 5 seconds.
6. Keyboard-only operation: Enter to add, F2 change quantity, F9 confirm, Esc clear. Target: a two-item checkout in under 10 seconds.

## 5.3 Decimal handling

JavaScript numbers cannot represent all 3-decimal quantities exactly. Quantities travel as strings in JSON (the API uses a `decimal` converter that writes `"12.500"`). The UI parses and formats with a small helper based on integer thousandths (`Math.round(parseFloat(x) * 1000)`) only for display and validation, and sends the user's string back unchanged. The server is the only place that does arithmetic.

## 5.4 Settle consumable dialog

Shows issued, already returned, outstanding, and an input for the measured quantity returned now. It previews "X will go back on the shelf, Y will be recorded as consumed" and warns that settlement closes the line. For returnables the input accepts whole numbers only; for serialised items the dialog is a single "Returned intact" or "Report damage / lost" choice.

## 5.5 API client

```
// src/api/client.ts
export const api = axios.create({ baseURL: '/api', withCredentials: true });
api.interceptors.request.use(cfg => {
  if (cfg.method && cfg.method !== 'get') {
    cfg.headers['X-CSRF-TOKEN'] = getCsrfToken();          // from GET /api/antiforgery on app start
    cfg.headers['Idempotency-Key'] ??= crypto.randomUUID();
  }
  return cfg;
});
api.interceptors.response.use(r => r, err => {
  if (err.response?.status === 401) window.location.assign('/login');
  return Promise.reject(toProblem(err));                    // ProblemDetails -> message for toast
});
```

No token is stored in `localStorage`, `sessionStorage` or JavaScript memory; the session is the HttpOnly cookie.

# 6. Infrastructure & Deployment Files

## 6.1 compose.yaml (production)

```
name: labsoft
services:
  postgres:
    image: postgres:18.<patch>-bookworm      # pin exact patch at build time
    environment:
      POSTGRES_DB: labsoft
      POSTGRES_USER: labsoft_owner
      POSTGRES_PASSWORD_FILE: /run/secrets/pg_owner_password
    secrets: [pg_owner_password]
    volumes: [pgdata:/var/lib/postgresql]     # PG18 images keep data under /var/lib/postgresql/18/docker
    networks: [internal]
    healthcheck: { test: ["CMD-SHELL", "pg_isready -U labsoft_owner -d labsoft"], interval: 10s, retries: 6 }
    restart: unless-stopped
    shm_size: 256mb

  migrate:                                   # one-shot: applies EF migrations as owner, then exits
    image: registry.local/labsoft-api:${APP_VERSION}
    command: ["dotnet", "LabSoft.WebApi.dll", "migrate"]
    secrets: [db_owner_conn]
    depends_on: { postgres: { condition: service_healthy } }
    networks: [internal]
    restart: "no"

  api:
    image: registry.local/labsoft-api:${APP_VERSION}
    user: "10001:10001"
    read_only: true
    tmpfs: [/tmp]
    environment:
      ASPNETCORE_URLS: http://+:8080
      TZ: UTC
      Proxy__NginxIp: 172.30.0.10
      Smtp__Host: smtp-relay.gmail.com
      Smtp__Port: "587"
      Smtp__From: labsoft-noreply@chitkara.edu.in
      Google__ClientIds__0: ${GOOGLE_WEB_CLIENT_ID}
      Google__ClientIds__1: ${GOOGLE_ANDROID_CLIENT_ID}
      Google__ClientIds__2: ${GOOGLE_IOS_CLIENT_ID}
    secrets: [db_app_conn, jwt_signing_key, receipt_hmac_key]
    depends_on:
      postgres: { condition: service_healthy }
      migrate: { condition: service_completed_successfully }
    networks: { internal: { ipv4_address: 172.30.0.20 } }
    healthcheck: { test: ["CMD", "wget", "-qO-", "http://localhost:8080/health/ready"], interval: 15s }
    deploy: { resources: { limits: { memory: 1g } } }
    restart: unless-stopped

  nginx:
    image: registry.local/labsoft-web:${APP_VERSION}   # nginx + built SPA
    ports: ["10.20.4.50:443:443"]                      # LAN interface only
    volumes: [certs:/etc/letsencrypt:ro]
    depends_on: { api: { condition: service_healthy } }
    networks: { internal: { ipv4_address: 172.30.0.10 } }
    restart: unless-stopped

  cloudflared:
    image: cloudflare/cloudflared:<pinned-version>
    command: tunnel --no-autoupdate run
    environment: { TUNNEL_TOKEN_FILE: /run/secrets/cf_tunnel_token }
    secrets: [cf_tunnel_token]
    networks: [internal]
    restart: unless-stopped

  certbot:
    image: certbot/dns-cloudflare:<pinned-version>
    entrypoint: /bin/sh -c 'trap exit TERM; while :; do certbot renew --dns-cloudflare
      --dns-cloudflare-credentials /run/secrets/cf_dns_api --quiet; sleep 12h; done'
    secrets: [cf_dns_api]
    volumes: [certs:/etc/letsencrypt]
    restart: unless-stopped

networks:
  internal: { ipam: { config: [ { subnet: 172.30.0.0/24 } ] } }
volumes: { pgdata: {}, certs: {} }
secrets:
  pg_owner_password: { file: ./secrets/pg_owner_password }
  db_owner_conn:     { file: ./secrets/db_owner_conn }
  db_app_conn:       { file: ./secrets/db_app_conn }
  jwt_signing_key:   { file: ./secrets/jwt_signing_key }
  receipt_hmac_key:  { file: ./secrets/receipt_hmac_key }
  cf_tunnel_token:   { file: ./secrets/cf_tunnel_token }
  cf_dns_api:        { file: ./secrets/cf_dns_api.ini }
```

Notes for the agent: PostgreSQL 18 images moved the data directory, so mount the volume at `/var/lib/postgresql` as shown; `TUNNEL_TOKEN_FILE` support depends on the cloudflared version, otherwise mount a credentials file and `config.yml`. The `cloudflared` tunnel ingress must point to `http://nginx:8081`, never to the API directly. The internal network is not marked `internal: true` because cloudflared and the SMTP relay need outbound internet; PostgreSQL publishes no port.

## 6.2 Nginx: two listeners

```
# conf.d/lan.conf: campus users, TLS, client IP = TCP peer
server {
  listen 443 ssl;
  http2 on;
  server_name labsoft.chitkara.edu.in;
  ssl_certificate     /etc/letsencrypt/live/labsoft.chitkara.edu.in/fullchain.pem;
  ssl_certificate_key /etc/letsencrypt/live/labsoft.chitkara.edu.in/privkey.pem;
  ssl_protocols TLSv1.2 TLSv1.3;
  add_header Strict-Transport-Security "max-age=31536000" always;
  include snippets/common.conf;
  location /api/ {
    proxy_set_header CF-Connecting-IP "";                   # drop spoofed header
    proxy_set_header X-LabSoft-Via "";
    proxy_set_header Cf-Access-Jwt-Assertion "";
    proxy_set_header X-Forwarded-For $remote_addr;           # overwrite, do not append
    proxy_set_header X-Forwarded-Proto https;
    proxy_pass http://api:8080;
  }
  location /hangfire { proxy_set_header X-Forwarded-For $remote_addr; proxy_pass http://api:8080; }
}

# conf.d/tunnel.conf: only cloudflared reaches this port (not published on the host)
server {
  listen 8081;
  server_name labsoft.chitkara.edu.in;
  allow 172.30.0.0/24; deny all;
  include snippets/common.conf;
  location /api/ {
    proxy_set_header X-LabSoft-Via tunnel;                   # tells the API to require Cloudflare Access
    proxy_set_header X-Forwarded-For $http_cf_connecting_ip; # trusted only on this listener
    proxy_set_header X-Forwarded-Proto https;
    proxy_pass http://api:8080;
  }
  location /hangfire { return 404; }                         # never exposed via the tunnel
}

# snippets/common.conf
root /usr/share/nginx/html;
client_max_body_size 10m;
add_header X-Content-Type-Options nosniff always;
add_header Referrer-Policy same-origin always;
add_header Content-Security-Policy "default-src 'self'; script-src 'self' https://accounts.google.com/gsi/client; frame-src https://accounts.google.com/gsi/; connect-src 'self' https://accounts.google.com/gsi/; style-src 'self' 'unsafe-inline' https://accounts.google.com/gsi/style; img-src 'self' data:" always;
location / { try_files $uri /index.html; }
location /assets/ { expires 1y; add_header Cache-Control "public, immutable"; }
```

## 6.3 .env.example and secrets

```
# .env.example: non-secret values only
APP_VERSION=1.0.0
GOOGLE_WEB_CLIENT_ID=<web-client-id>.apps.googleusercontent.com
GOOGLE_ANDROID_CLIENT_ID=<android-client-id>.apps.googleusercontent.com
GOOGLE_IOS_CLIENT_ID=<ios-client-id>.apps.googleusercontent.com

# ops/make-secrets.sh: run once on the server, never commit the output
umask 077; mkdir -p secrets
openssl rand -base64 32 > secrets/pg_owner_password
openssl rand -base64 32 > secrets/pg_app_password
openssl rand -base64 48 > secrets/jwt_signing_key
openssl rand -base64 48 > secrets/receipt_hmac_key
# then write db_owner_conn / db_app_conn connection strings and paste the tunnel token and DNS API token
```

## 6.4 Backup to Google Drive, OneDrive or NAS

Backups run on the host (not in a container) from cron, so they keep working if the stack is down. rclone handles every destination; the agent writes the script and documents how IT creates each remote with `rclone config`.

```
# ops/backup.conf: enable any combination
BACKUP_REMOTES="gdrive:LabSoft-Backups onedrive:LabSoft-Backups nas:labsoft-backups"
AGE_RECIPIENT_FILE=/opt/labsoft/ops/backup_recipient.pub
LOCAL_DIR=/srv/labsoft-backups
RETENTION_DAILY=14 RETENTION_WEEKLY=8 RETENTION_MONTHLY=12

# rclone remotes (created once by IT; config file is root-only, mode 600)
#  gdrive   type=drive, scope=drive, team_drive=<Shared Drive id>,
#           service_account_file=/opt/labsoft/secrets/gdrive-sa.json   (Workspace service account
#           added as Content Manager of the Shared Drive)
#  onedrive type=onedrive, drive_type=business (OneDrive for Business) or a SharePoint
#           document library; authorised once with a dedicated Microsoft 365 account
#  nas      type=sftp or smb to the campus NAS
```

```
#!/usr/bin/env bash
# ops/backup.sh: host cron 01:00 IST
set -euo pipefail
source /opt/labsoft/ops/backup.conf
TS=$(date +%Y%m%d_%H%M%S); FILE=labsoft_$TS.dump.age; OUT=$LOCAL_DIR/$FILE
mkdir -p "$LOCAL_DIR"
docker compose -f /opt/labsoft/compose.yaml exec -T postgres \
  pg_dump -U labsoft_owner -d labsoft -Fc \
  | age -R "$AGE_RECIPIENT_FILE" > "$OUT"                     # encrypted before leaving the server
test -s "$OUT"
for R in $BACKUP_REMOTES; do
  if rclone copyto "$OUT" "$R/$FILE" --retries 5 --low-level-retries 10; then
     rclone check "$LOCAL_DIR" "$R" --include "$FILE" --one-way >/dev/null && ok=true || ok=false
  else ok=false; fi
  /opt/labsoft/ops/report-status.sh "$R" "$ok" "$(stat -c%s "$OUT")"   # POST /api/admin/backup-status
  /opt/labsoft/ops/prune-remote.sh "$R" "$RETENTION_DAILY" "$RETENTION_WEEKLY" "$RETENTION_MONTHLY"
done
/opt/labsoft/ops/prune-local.sh "$LOCAL_DIR" 3                    # keep 3 local copies
```

Notes: Google Drive allows about 750 GB of uploads per account per day, far above LabSoft's needs (a dump is expected in the tens of MB). Use a Shared Drive so the files belong to the university, not to the person who set it up. For OneDrive, prefer a SharePoint document library or a dedicated service mailbox for the same reason. The restore drill (`ops/restore-drill.sh`, monthly) downloads the latest file from one cloud destination in turn, decrypts it, restores it into a throwaway `postgres:18` container and runs `dotnet LabSoft.WebApi.dll integrity-check` against it, then emails the result to the SuperAdmin.

## 6.5 Mobile companion (Phase 3, /mobile)

- Android first. Build the APK locally with `npx expo run:android` / Gradle and install on lab devices; do not depend on paid EAS build plans. iOS is optional and needs an Apple Developer account.
- Expo app, TypeScript, Expo Router. Screens: Sign-in, Scan hub, Express issue, Return/settle, Shelf audit, Item lookup.
- Camera scanning with `expo-camera` barcode scanning (QR, Code-128, Code-39). Haptic feedback on success.
- Auth: `expo-auth-session` Google provider (MIT) to obtain an ID token, then `/api/auth/mobile/google`. Tokens in `expo-secure-store`; refresh on 401 once, then return to sign-in.
- Base URL from build config (`EXPO_PUBLIC_API_BASE`), not hard-coded. Every mutation sends an `Idempotency-Key` created when the user starts the action.
- Offline: TanStack Query persisted cache for catalogue and manifests (read-only). Shelf-audit counts queue locally and upload as a stocktake draft. Issue and return buttons are disabled when offline.
- Labels: request the PDF from `/api/labels` and open the share sheet (`expo-sharing`) for printing.

# 7. Test Strategy

| Suite | What it proves | Tooling |
| --- | --- | --- |
| Domain unit | StockMath, due-date calculation across closing time and non-working days, issue state machine | xUnit |
| Domain property | For random sequences of issue, return, settle, incident and decision commands, the conservation invariant and `0 <= available <= total` always hold | FsCheck |
| Integration (real DB) | Each StockService command writes correct rows and ledger; constraints reject bad states; ledger UPDATE/DELETE fails; RLS hides other labs even with a wrong query filter | Testcontainers PostgreSQL 18 |
| Concurrency | 50 parallel single-unit issues against available 10: exactly 10 succeed, 40 fail cleanly, final available 0, 10 ledger rows. Two baskets sharing items in opposite order: no deadlock error surfaces | Testcontainers, `Task.WhenAll` |
| Idempotency | Same Idempotency-Key twice returns the same issue id and one set of ledger rows | WebApplicationFactory |
| Authorisation matrix | Every endpoint x {SuperAdmin, Incharge, Instructor, Attendant, foreign-lab staff, Student, anonymous} returns the expected status | WebApplicationFactory, data-driven |
| Outbox | Rolled-back transaction leaves no outbox row; duplicate dedupe keys send once; SMTP failure backs off | Integration + fake SMTP (smtp4dev/Mailpit) |
| E2E | Login (test IdP stub), counter issue, consumable settle, Days request to handover, incident write-off, report export | Playwright against compose.dev |

# 8. Phased Build & Verification Checklist

Each phase ends with every verification green, a tagged commit, and an update to `CLAUDE.md`. Estimated effort assumes one developer working with an AI agent.

## Phase 0: Foundations (about 1 week)

- Execute: create the repo layout, `CLAUDE.md`, central package management, CI (build, test, lint) on every push.
- Execute: Domain entities and EF configurations for Section 3; first migration including triggers, grants and RLS; `seed --env dev`.
- Verify: `dotnet build` with warnings as errors; `dotnet test` (migration applies cleanly to a fresh PostgreSQL 18 container; `SELECT count(*) FROM labs` = 10; ledger UPDATE raises).

## Phase 1: Counter MVP (about 3 weeks)

- Execute: Google sign-in (web), cookie session, `/api/me`, PermissionService, LabGuard, DbScopeMiddleware, Idempotency middleware.
- Execute: items, locations, scan endpoint, student lookup, StockService issue/return/settle, outbox with issue and return receipts, registry CSV import.
- Execute: web `/desk`, `/desk/returns`, `/items`, `/storage`, `/student`; item ledger report.
- Verify: unit, property, integration, concurrency, idempotency and authz-matrix suites green. Scenario: solder 500.000 m, issue 10.000, settle with 6.000 returned: available 496.000, total 496.000, ledger shows Issue −10 avail, Return +6 avail, Consume −4 total. A second settle on the same line returns 409.
- Verify: a Department Head of ECE can read every ECE lab and gets 403 on a CSE lab; moving a lab to another department leaves earlier issues and ledger rows reporting under the old department.
- Verify: a Lab 1 attendant calling `POST /api/issue-lines/{lab2Line}/return` gets 403, and with the API check removed in a test build, RLS still returns 404.

## Phase 2: Governance (about 3 weeks)

- Execute: Days requests, approval, hand-over; extensions; incidents and decisions; holds; purchase orders with goods receipt and average cost; reminder jobs; low-stock digest; integrity job; labels PDF; stock register, defaulters, consumption, incidents, procurement reports with XLSX/PDF export jobs.
- Verify: Days request leaves stock unchanged until hand-over; requester cannot approve own request; reporter cannot decide own incident; write-off reduces total only; recovered incident restores available.
- Verify: with the clock fixed, an hourly issue due 14:00 IST triggers exactly one pre-due mail at 13:45 to 13:50 and exactly one overdue mail after 14:00, and places one hold; returning clears the hold. Days overdue mails once per day with the CC escalation.
- Verify: integrity job reports zero violations on seeded and randomly generated data, and detects a row altered directly by the owner role (trigger disabled in the test).

## Phase 3: Mobile and deployment (about 3 weeks)

- Execute: Expo app (Section 6.5), mobile auth endpoints with refresh rotation.
- Execute: production compose, Nginx listeners, certbot DNS-01, Cloudflare tunnel, Cloudflare Access application with staff Allow policy and student Bypass policies (free plan), CloudflareAccessMiddleware, backup script with Google Drive, OneDrive and NAS remotes, restore drill, health checks and alerts.
- Verify: from outside campus, `/desk` and `/api/labs/...` redirect to the Access login; `/student` and `/api/students/me` do not; a tunnel request to a staff API with a missing or forged `Cf-Access-Jwt-Assertion` gets 403 from the API.
- Verify: a backup run uploads one encrypted file to each enabled destination, the admin page shows a green status per destination, and a disabled or wrong remote shows red and sends an alert.
- Verify: on the server, `curl -I https://labsoft.chitkara.edu.in/health/live` from a LAN host returns 200 with a valid certificate; the same from outside via the tunnel returns 200; `/hangfire` via tunnel returns 404 (or Access challenge); a request on the LAN with a forged `CF-Connecting-IP` is logged with the real LAN IP.
- Verify: restore drill succeeds and the restored database passes the integrity check.
- Verify: refresh token reuse revokes the family; disabling a staff user blocks their next request within 60 seconds.

## Phase 4: Hardening and go-live (about 2 weeks)

- Execute: load test of the counter path (k6) at 3x the peak in the specification; p95 issue latency under 300 ms on the target VM.
- Execute: security review (OWASP ASVS level 2 checklist), dependency audit, container image scan, CSP check; fix findings.
- Execute: data migration of existing stock registers through `OpeningBalance` ledger rows; parallel run in one lab for two weeks; train staff; then roll out lab by lab.
- Execute (optional): WAL archiving with pgBackRest; utilisation and accreditation reports.
- Verify: sign-off by each Lab Incharge that the opening balances match a physical stocktake.

# 9. Acceptance Scenario (end to end)

1. Sign in as the LAB-IOT-01 attendant with a `@chitkara.edu.in` Google account.
2. Scan the ID card of student 2110990001 (typed roll number as fallback); confirm no holds.
3. Scan `LS1:I:IOT01-SOLDER-6040` (10.000 m) and `LS1:A:DSO-TEK-0007`; issue Hourly. Student receives one receipt listing both lines, IST due time and verification code.
4. Return the oscilloscope intact; settle solder with 6.000 m returned. Ledger shows four rows; solder total and available both 496.000; issue Closed; return receipt sent once.
5. Instructor raises a Days request for an ESP32 board; Incharge approves; attendant hands over. Stock changes only at hand-over.
6. Report the ESP32 as damaged; Incharge writes it off; total falls by 1, available unchanged.
7. Export the stock register for the semester as XLSX and PDF; values match the ledger.
8. Archive a lab that still has an open issue and confirm the API refuses (409); close the issue, transfer its shelf stock to another lab, archive it, and confirm the ledger shows matching TransferOut and TransferIn rows and the lab still appears in last month's report.
9. Create a new department, appoint a Department Head, and have that Department Head create a lab inside it;
10. Create a new lab via the admin screen, map a course, create an almirah, shelf and box, print labels, and resolve each label through `/api/scan`.
11. Run the integrity job: zero violations.
