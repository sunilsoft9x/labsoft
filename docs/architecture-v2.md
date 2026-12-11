# LabSoft: Laboratory Inventory & Issue Management System

Technical Specification & Architecture Manual, v2 (`labsoft.chitkara.edu.in`)

**Document status:** Version 2.0 (revised), 9 December 2026. Supersedes v1 "Technical Specification & Architecture Manual". Read together with the v2 AI Coding Agent Implementation Guide, which is the build contract for this specification. Where the two documents disagree, this document wins and the guide must be corrected.

# 0. Review of v1 and Summary of Changes

The v1 architecture and the v1 implementation guide were written separately and drifted apart. Several defects would have produced wrong stock balances or security holes in production. This section records what was found and how v2 resolves it, so reviewers can trace every design change back to a reason.

## 0.1 Cross-document inconsistencies

| Area | v1 Architecture | v1 Implementation Guide | v2 Decision |
| --- | --- | --- | --- |
| Lab register | LAB-IOT-01 ... LAB-PHY-10 (IoT, VLSI, Robotics, Edge AI, PCB, RF, Power Electronics, Mechatronics, Chemistry, Optics) | LAB-ECE-01 ... LAB-CIV-02 (includes Civil, CNC, Networking labs) | Labs are runtime data. The architecture list is the current set and seeds a new install; labs are added, archived or merged from the admin screen at any time (Section 1) |
| Primary keys and naming | SERIAL integers, PascalCase | UUID v4, snake_case | UUID v7 (`uuidv7()`, native in PostgreSQL 18), snake_case everywhere |
| Role names | Admin; no Student role in Users | SuperAdmin; Student in user enum but students in separate table | SuperAdmin, LabIncharge, LabInstructor, LabAttendant for staff; Student is an identity type, not a staff role |
| Issue statuses | PendingApproval, Active, PartiallyReturned, Closed, Overdue, Damaged | PendingApproval, Issued, PartiallyReturned, Returned, Overdue, DamagedReported, WriteOffApproved, Rejected | One state machine (Section 5.2). Overdue becomes a derived flag, not a stored status |
| Token lifetime | 15-min access JWT + 7-day HttpOnly refresh cookie | Single 12-hour JWT, stored by the SPA | Web: HttpOnly session cookie. Mobile: 15-min access token + rotating refresh token |
| Damage handling | TotalQty decremented immediately | Two-phase: report, then Incharge write-off | Two-phase (incident record, then approval) |
| Units of measure | CHECK: pcs, grams, ml, meters | Free text (Units, Meters) | Lookup with fixed set and a decimal-allowed flag per unit |
| Purchase orders | One component per PO, approver mandatory | PO header with items, but no line table; stock added before approval | PO header + lines; Requested, Approved, Received states; stock moves only on goods receipt |
| Mail transport | Google Workspace SMTP relay (IP-authorised) | smtp.gmail.com with app password | Workspace SMTP relay (no stored mailbox password) |
| Lab defaults | Hourly as NUMERIC(4,2), extension limit | Hourly as INT, no extension limit | Minutes as INT, plus max extension and lab operating hours |

## 0.2 Defects that would cause wrong stock or data loss

| # | Finding | Impact | v2 Resolution |
| --- | --- | --- | --- |
| D1 | Consumable return writes off the whole remainder as consumed, yet a partial return leaves the line open. A second return repeats the write-off. | TotalQty decremented twice; stock drifts negative over a semester | A consumable line settles in exactly one return event. `qty_consumed` is stored, and the line closes |
| D2 | One component per transaction. A student taking 6 items creates 6 unrelated issues, 6 emails, 6 due dates. | Counter slowness, noisy mail, no basket receipt | Issue header plus issue lines (Section 4) |
| D3 | Non-consumables described as "tracked individually by asset code", but stored as a quantity on one row. | Cannot tell which oscilloscope is damaged or lost; receipts cannot list serial numbers | `asset_units` table for serialised items; bulk quantity remains for cheap durables (e.g. jumper kits) |
| D4 | PO stock is added on creation even though `is_approved` defaults to false. No line table exists to persist the items. | Unapproved stock enters the ledger; PO contents are lost | PO lines persisted; stock moves only at goods receipt (GRN) after approval |
| D5 | Days-basis loans are created as Issued and stock decremented immediately, bypassing Incharge approval. | Approval rule in the RBAC matrix is not enforced | Days loans start as PendingApproval with no stock movement; handover happens after approval |
| D6 | Audit log has one `BalanceAfter` column. The v1 ledger example mixes available and total balances in the same column. | Ledger cannot be reconciled from history | Ledger records previous and new values for both total and available |
| D7 | Unit cost is not stored on components, yet reports show "Total Asset Value (INR)". | Valuation report cannot be produced | Moving weighted-average unit cost maintained at goods receipt; acquisition cost on asset units |
| D8 | `lab_settings.lab_id` is UNIQUE but nullable, so PostgreSQL allows many "global default" rows. | Ambiguous defaults | `UNIQUE NULLS NOT DISTINCT (lab_id)` |
| D9 | Backup script is described as encrypted but is not; it keeps backups on the same host only, and restores are never tested. | A disk failure loses the database and every backup | Encrypted dumps, off-host copy, monthly restore drill (Section 7.5) |

## 0.3 Security findings

| # | Finding | v2 Resolution |
| --- | --- | --- |
| S1 | Lab scope comes from the request body (`cmd.LabId`). A staff member of Lab 1 can pass Lab 2's id with a Lab 2 component, and the check passes. Returns and incident reports do not check lab scope at all. | Server loads the target resource, reads its `lab_id`, and authorises against the caller's lab assignments. Client-supplied lab ids are never trusted. PostgreSQL row-level security is added as a second layer. |
| S2 | Permission check uses `string.Contains("\"perm\": true")` on serialised JSON. A different whitespace or key order silently denies, and crafted keys could match. | Permissions are a typed enum set resolved from the database per request (short cache), not parsed from a JWT string. |
| S3 | Permissions and lab assignment are embedded in a 12-hour JWT, so a revoked or reassigned staff member keeps access for up to 12 hours. | Server-side session (web) and 15-minute access tokens (mobile); permission changes take effect within one minute. |
| S4 | Student roll-number lookup endpoint has no `[Authorize]` attribute in the code sample. | All lookups require an authenticated staff session; rate limited; lookups logged. |
| S5 | Google token validation checks `hd` but not `email_verified`; mobile client IDs are not accepted as audiences, so mobile login would fail. | Validate `iss`, `aud` (web, Android and iOS client IDs), `exp`, `hd`, and `email_verified`; bind on `sub`, not only on email. |
| S6 | Nginx forwards whatever `CF-Connecting-IP` the client sends. On the LAN path anyone can forge their audit IP. | Separate listeners: the tunnel listener trusts `CF-Connecting-IP` only from the `cloudflared` container; the LAN listener uses `$remote_addr` and strips the header. |
| S7 | Hangfire dashboard is routed through Nginx to the internet. | Dashboard reachable only from the LAN, behind SuperAdmin authorisation; the tunnel listener returns 404 for it. |
| S8 | `.env.example` contains realistic passwords and a human-readable JWT secret that will be copied into production. | Placeholder values only; secrets generated with `openssl rand`; Docker secrets files, not plain env. |
| S9 | Split-horizon DNS points LAN users at Nginx on HTTPS, but no certificate strategy exists. Cloudflare Origin CA certificates are not trusted by browsers. | Publicly trusted certificate from Let's Encrypt using the DNS-01 challenge (Section 7.3). |
| S10 | Audit table is called immutable but nothing prevents UPDATE or DELETE. | Database role without UPDATE/DELETE grants, a blocking trigger, and a SHA-256 hash chain across ledger rows. |

## 0.4 Operational and platform findings

- **.NET 8 reached end of support on 10 November 2026.** A system starting development now must target .NET 10 LTS (supported to November 2028). PostgreSQL moves to 18; PostgreSQL 16 remains supported, but 18 gives native `uuidv7()` and faster I/O at no cost to a new build.
- **Concurrency model:** v1 combines `REPEATABLE READ` with `SELECT ... FOR UPDATE`. In PostgreSQL, a concurrent update under repeatable read raises a serialisation failure (SQLSTATE 40001) rather than waiting, so peak-hour checkouts would fail with errors. v2 uses `READ COMMITTED` with row locks taken in a fixed order, and retries on deadlock.
- **Reminder jobs** in v1 never mark issues overdue, never write `notification_logs`, resend the daily notice twice a day, and send a low-stock email for every low item on every run. v2 uses a transactional outbox with de-duplication keys.
- **Time zone:** v1 emails show UTC times to students, and Hangfire cron runs in UTC by default, so "09:00 IST" fires at 14:30 IST. v2 stores UTC and renders and schedules in Asia/Kolkata.
- **Outage claim:** v1 says the LAN route keeps counters running during internet outages, but Google sign-in and email both need the internet. v2 states what actually continues: existing sessions, all counter operations, and queued mail.
- **Schema ownership:** v1 has both `init.sql` (run only on an empty volume) and EF Core entities. v2 makes EF Core migrations the single source of schema, with SQL for triggers and RLS embedded in migrations.
- **Licensing:** v1 depends on QuestPDF, whose free Community licence depends on the user's eligibility, and the university holds no licence for it. v2 uses only open-source components with permissive or library-friendly licences (Section 7.8) and needs no paid service beyond what the university already runs.
- **Scope:** v1 promises NAAC/NBA/NIRF depreciation reporting, offline mobile operation and Bluetooth printing in the first build. v2 moves these to later phases so the counter workflow ships first.

# 1. Executive Summary & System Scope

LabSoft is the laboratory inventory and issue management system for Chitkara University. It tracks consumable and returnable stock across all of its laboratories (ten at present), records every hand-over to a student at the lab counter, reconciles partial consumption of materials, and keeps a tamper-evident ledger of every stock movement. It is served at `labsoft.chitkara.edu.in` from an on-premise server, reachable on the campus LAN directly and from outside through a Cloudflare Tunnel.

### Design goals, in priority order

1. **Correct stock.** The ledger must always reconcile: for every item, total minus available equals the quantity currently out with students plus the quantity in open incidents.
2. **Fast counter.** A two-item checkout should take under 10 seconds end to end with a barcode scanner, including the student lookup.
3. **Strict lab isolation.** Staff can act only within labs they are assigned to, enforced in the API and again in the database.
4. **Accountability.** Every stock change records who, when, from which device or IP, and why.
5. **Simple operation.** One server, Docker Compose, encrypted off-host backups, and a runbook the university IT team can follow.

### Expected load (sizing assumptions)

About ten labs (the number will change), about 40 staff users, up to 8,000 students in the directory, and a peak of roughly 300 issue or return events per hour at class changeovers. This is small for PostgreSQL on a single host; no clustering or message broker is needed. These numbers should be checked with lab staff before sizing hardware.

### Core capabilities

- **Organisation hierarchy:** University > Departments > Labs > Almirahs > Shelves > Boxes. One university runs one LabSoft instance; it can have any number of departments, and each department any number of labs. Departments and labs are added, renamed, archived or re-parented at runtime.
- **Multi-lab operation:** one database, rows scoped by `lab_id`, with department-level oversight and university-wide administration.
- **Three stock models:** consumables (fractional, partly returned), bulk returnables (counted, returned whole), and serialised assets (each unit tracked by asset tag and serial number).
- **Two loan tracks:** Hourly desk sessions issued directly at the counter, and Days-basis project loans that need Lab Incharge approval before hand-over.
- **Basket checkout:** one issue with several lines, one receipt, one due time.
- **Procurement:** purchase requests, approval, and goods receipt that updates stock and unit cost.
- **Incidents:** damaged or lost items are reported, then approved for write-off or resolved.
- **Notifications:** issue and return receipts, pre-due and overdue reminders, low-stock alerts, all sent through a de-duplicated outbox.
- **Labels and scanning:** QR and Code-128 labels for items, boxes, shelves and almirahs; web and mobile scanning.

### Current laboratories (initial data, changeable at runtime)

| Lab code | Laboratory | Typical inventory | Units |
| --- | --- | --- | --- |
| LAB-IOT-01 | Internet of Things & Embedded Systems | Microcontrollers, sensors, jumper wires | pcs, m |
| LAB-VLSI-02 | VLSI Design & Microelectronics | FPGA boards, IC chips, static bags | pcs, pack |
| LAB-ROB-03 | Robotics & Automation | Motors, chassis parts, fasteners | pcs, m |
| LAB-AI-04 | Edge AI & High-Performance Computing | GPU boards, neural compute sticks | pcs |
| LAB-PCB-05 | PCB Fabrication & Rapid Prototyping | Copper clad, ferric chloride, flux | pcs, ml, g |
| LAB-COMM-06 | Communication Systems & RF | Spectrum analysers, SDRs, patch leads | pcs, m |
| LAB-PE-07 | Power Electronics & Drives | Power resistors, inductors, thyristors | pcs |
| LAB-MECH-08 | Advanced Mechatronics | Pneumatic actuators, solenoid valves | pcs |
| LAB-CHEM-09 | Engineering Chemistry & Nanomaterials | Reagents, solvents, acids | ml, g |
| LAB-PHY-10 | Applied Optics & Physics Instrumentation | Optical benches, laser diodes, lenses | pcs |

Every lab belongs to exactly one department. The department column above becomes a `departments` record (for example Electronics & Communication, Computer Science, Mechanical, Applied Sciences), seeded from the current list and editable at runtime.

This is the current list, not a fixed one. A SuperAdmin can add a lab at any time, and can retire one. A lab is never hard-deleted, because its ledger, issues and reports must stay intact: retiring a lab requires that it has no open issues or unresolved incidents, then its remaining stock is either transferred to another lab (inter-lab transfer, recorded in the ledger) or written off, and the lab is archived. Archived labs disappear from counter screens but remain in historical reports. Two labs can also be merged by transferring all stock and locations into one and archiving the other.

### Out of scope for the first release

- Chemical safety data (MSDS), hazardous-material compliance, and expiry tracking for reagents. These matter for LAB-CHEM-09 and should be scoped as a follow-on module; v2 reserves `batch_no` and `expiry_date` columns so the data can be captured from day one.
- Fines and payment collection for damaged items. LabSoft records liability; finance handles money.
- Depreciation accounting and accreditation (NAAC/NBA/NIRF) dashboards: Phase 4.

# 2. Authentication & Identity Architecture

```
[ Browser (staff/student) ]     [ Counter PC + USB scanner ]     [ Mobile app (staff) ]
          |                                 |                                |
   Google Identity Services          staff session already open        Google Sign-In (native)
   (ID token, hd=chitkara.edu.in)    scan student ID / type roll no     ID token -> backend
          |                                 |                                |
          v                                 v                                v
   POST /api/auth/google  ------>  [ LabSoft API (.NET 10) ]  <------  POST /api/auth/mobile/google
   sets HttpOnly session cookie     validates token, loads user,       returns 15-min access token
                                    resolves roles per request         + rotating refresh token
                                              |
                               [ PostgreSQL 18 ] [ Outbox -> SMTP relay ]
```

## 2.1 Google sign-in

All staff and students sign in with their Google Workspace account. The browser obtains an ID token from Google Identity Services and posts it to the API. The API validates it with Google's published keys and checks:

- `iss` is `accounts.google.com` or `https://accounts.google.com`; `aud` is one of the configured web, Android or iOS client IDs; `exp` is in the future.
- `hd` equals `chitkara.edu.in` and `email_verified` is true. The `hd` hint sent to Google is only a UI hint and is never trusted on its own.
- The Google `sub` is bound to the LabSoft identity on first login and checked on every later login, so a re-used email address cannot inherit an old account.
- The person must already exist in the staff directory or the student directory. Unknown accounts get HTTP 403 with a message to contact the lab.

## 2.2 Sessions

| Client | Mechanism | Lifetime | Notes |
| --- | --- | --- | --- |
| Web (staff, students) | ASP.NET Core cookie authentication; `HttpOnly`, `Secure`, `SameSite=Lax`, server-side session ticket store in PostgreSQL | 8 h sliding, 12 h absolute; counter PCs may be registered for 12 h sliding | No token is ever visible to JavaScript. Anti-forgery token required on state-changing requests. |
| Mobile (staff only) | JWT access token (15 min) + opaque refresh token (30 days, rotated on every use, stored hashed) | Re-use of an old refresh token revokes the whole token family | Stored in `expo-secure-store`. |

Roles and permissions are read from the database on each request through a 60-second in-memory cache, so revoking a staff member or changing their lab takes effect within a minute without waiting for tokens to expire.

## 2.3 Counter mode (student identified by staff)

At the counter, the student does not sign in. A signed-in staff member scans the student ID card barcode or types the 10-digit roll number. The API looks the student up, shows name, photo (if available from the registry), programme and any active holds, and binds the issue to that student. The issue records `identification_method` (`IdCardScan` or `RollNoTyped`), so audits can see where identity was only typed. The student receives an email receipt immediately; the receipt carries a short verification code (an HMAC of the issue id) that staff can check if a student disputes a transaction.

Student ID cards carry a barcode, so scanning the card is the default way to identify a student. Typing the roll number remains as a fallback for damaged or forgotten cards and is flagged as `RollNoTyped` in the record. Before build, scan a few sample cards to confirm the symbology (usually Code-128 or Code-39) and that the encoded value is the roll number; the scanner and the `/api/scan` parser are configured to match.

## 2.4 What works during an internet outage

| Function | LAN during outage | Reason |
| --- | --- | --- |
| Existing staff sessions, all counter operations | Works | API and database are on campus |
| New Google sign-in | Fails | Google must be reachable |
| Email receipts and reminders | Delayed, then sent | Queued in the outbox and retried |
| External access via tunnel | Fails | Depends on Cloudflare reachability |

To keep counters running through outages, counter PCs should be signed in at the start of the day; the 12-hour registered-counter session covers a full lab day.

## 2.5 Client IP for audit

Nginx exposes two listeners. The tunnel listener (reachable only by the `cloudflared` container) takes the client IP from `CF-Connecting-IP`. The LAN listener uses the TCP peer address and removes any `CF-Connecting-IP` or `X-Forwarded-For` header the client sent. The API trusts forwarded headers only from the Nginx container address (`KnownProxies`).

# 3. Role-Based Access Control & Permission Matrix

Scope follows the hierarchy. SuperAdmin acts university-wide. A Department Head acts across every lab in their department. Lab staff hold one or more lab assignments; each assignment has a role and optionally a set of permission grants or denials set by the Lab Incharge for that lab.

## 3.1 Roles

1. **SuperAdmin:** university-wide configuration, department creation, staff provisioning, all reports, global settings defaults.
1a. **Admin (decided 2026-12-11):** a university-wide flag (`staff_users.is_admin`) that a SuperAdmin switches on or off. An Admin may import staff and run a full student registry sync from the web (Section 3.2a) and has no other SuperAdmin power: no department, lab or staff screens unless they also hold a department or lab role.
2. **DepartmentHead (HOD or a nominated department coordinator):** creates and archives labs in the department, appoints Lab Incharges, sees all department labs and their reports and costs, receives overdue escalations, approves transfers between labs of the department, and can act as a fallback approver (Days loans, write-offs, POs) when an Incharge is absent. A department can have more than one DepartmentHead user.
3. **LabIncharge (faculty head of a lab):** approves Days-basis loans, purchase requests and write-offs; sets lab defaults, thresholds and permission overrides; sees costs.
4. **LabInstructor:** issues and receives items, requests Days loans for students, raises purchase requests, reports incidents; does not see costs unless granted.
5. **LabAttendant:** counter operations (issue, return, consumption measurement), incident reporting, shelf audits.
6. **Student (identity type):** reads own loans, due times, history and receipts; edits own phone number and notification preferences only.

## 3.2 Permission matrix (defaults)

| Permission key | SuperAdmin | Dept Head | Incharge | Instructor | Attendant |
| --- | --- | --- | --- | --- | --- |
| `departments.manage` (create, archive departments) | Yes | No | No | No | No |
| `labs.manage` (create, archive, re-parent labs; courses, mappings) | Yes | Own dept | No | No | No |
| `staff.manage` (provision users, assign labs) | Yes | Own dept: assign Incharges | Own lab: assign Instructor/Attendant | No | No |
| `transfer.approve` (inter-lab transfer) | Yes | Within dept | Both labs' Incharges | No | No |
| `settings.edit` (loan defaults, hours) | Yes | Dept labs | Own lab | No | No |
| `permissions.override` | Yes | Dept labs | Own lab | No | No |
| `items.edit` (create items, thresholds, locations) | Yes | View | Yes | Grantable | Grantable |
| `issue.hourly` (issue directly) | Yes | View | Yes | Yes | Yes |
| `issue.days.request` | Yes | View | Yes | Yes | No |
| `issue.days.approve` | Yes | Fallback | Yes | No | No |
| `return.process` (incl. consumption entry) | Yes | View | Yes | Yes | Yes |
| `incident.report` | Yes | View | Yes | Yes | Yes |
| `incident.approve` (write-off) | Yes | Fallback | Yes | No | No |
| `po.request` | Yes | View | Yes | Yes | No |
| `po.approve` | Yes | Fallback | Yes | No | No |
| `po.receive` (goods receipt) | Yes | View | Yes | Yes | Grantable |
| `audit.stocktake` (shelf audits) | Yes | View | Yes | Yes | Yes |
| `cost.view` | Yes | Yes | Yes | Grantable | No |
| `reports.export` | Yes | Yes | Yes | Grantable | No |
| `holds.manage` (place or clear student holds) | Yes | Yes | Yes | Yes | No |

"View" means the Department Head can see that activity in every lab of the department but does not perform it. "Fallback" means they can approve when no Incharge of that lab is available; the approval records that it was a fallback.

**Incharge absence and fallback (decided 2026-12-09):**

- Absence is stored on the Incharge's lab role: `staff_lab_roles.absent_until timestamptz NULL` (added by a migration in T-10). An Incharge is *available* for a lab when the role is `LabIncharge`, the user is active, and `absent_until` is null or in the past. Absence expires on its own; nobody has to clear it.
- Who can set or clear it: the Incharge for themselves, a Department Head of the lab's department, or a SuperAdmin, via `PUT /api/labs/{labId}/staff/{userId}/absence` with `{ "until": "<UTC instant>" | null }` (`until` must be in the future and at most 60 days ahead). Every change is written to `admin_audit_log`.
- A Department Head's Fallback permission is *effective* for a lab only when that lab has no available Incharge at the moment of the action. The permission check (T-10) evaluates this at action time; the approving row records `is_fallback = true`.
- `/api/me` (T-09) does not decide fallback. It returns, per lab, each permission key with a mode: `"full"`, `"view"` or `"fallback"`, taken from the role defaults and overrides. In T-09 only the role defaults of this matrix are needed (overrides arrive in T-10). The UI shows fallback actions only when the lab's `inchargeAvailable` flag (also returned per lab, computed from `absent_until`; until the column exists, treat every assigned Incharge as available) is false.

**Courses, mappings and lab moves (decided 2026-12-09):**

- A course belongs to one department (`courses.department_id`). A Department Head creates, edits and deactivates courses of their own department; a SuperAdmin can do so for any department.
- A mapping belongs to the **lab**, not the course. Shared labs are normal (for example an ECE course using a CSE lab), so a lab may be mapped to any active course of any department. Mappings of a lab are created and removed by a Department Head of the **lab's** department or a SuperAdmin; the course's department is not asked. At most one mapping per lab is `is_primary`.
- Moving a lab to another department is **SuperAdmin only** (it crosses two departments). The lab's course mappings, items, locations and staff assignments stay as they are; past issues and ledger rows keep their stored `department_id`. The move and the old/new department are written to `admin_audit_log`. A Department Head may only create labs in, and archive labs of, their own department.

**Lab archive and shelf write-off (decided 2026-12-09):**

- T-11 archives only an **empty** lab: no open issues, no `Reported` incidents, every item with `total_qty = 0`, and no asset unit in stock. Otherwise the API returns 409 with the reason (`open_issues`, `open_incidents` or `stock_remaining`). Emptying a lab (transfer or shelf write-off) and merging labs are T-25.
- Shelf write-off (T-25) disposes stock that is on the shelf, not with a student: ledger action `WriteOff` with `delta_total = -q` **and** `delta_available = -q`, so `0 <= available <= total` holds; `ref_type = 'ShelfWriteOff'` and a mandatory reason. It needs `incident.approve` on that lab (Incharge, SuperAdmin, or Department Head as fallback) and is recorded in `admin_audit_log`. For a serialised item the write-off names the asset units, each becomes `WrittenOff`, and `q` equals the number of units. This is separate from the incident write-off in Section 5.3, which applies only to stock that is out with a student.

"Grantable" means off by default and can be enabled by the Lab Incharge for a specific person in that lab. An Incharge cannot grant a permission they do not hold, and cannot grant `issue.days.approve`, `incident.approve` or `po.approve` to anyone below Incharge: approvals keep a separation of duties between the person who records an event and the person who approves it. The same person can never both report and approve the same incident.

## 3.2a Registry CSV import from the web (decided 2026-12-11)

| Import | SuperAdmin | Admin | Lab Incharge | Others |
| --- | --- | --- | --- | --- |
| Staff CSV | Yes | Yes | No | No |
| Student CSV, full sync (deactivates students missing from the file) | Yes | Yes | No | No |
| Student CSV, add and update only | Yes | Yes | Yes (Incharge of any active lab) | No |

- Students are university-wide and not tied to a lab, so a Lab Incharge's upload adds new students and updates existing ones but never deactivates anyone.
- Every web import is previewed first and nothing is written by the preview. A full sync keeps the CLI's mass-deactivation guard (more than 10% of active students, or more than 200) and needs an explicit "Allow mass deactivation"; the apply call quotes the preview's deactivation count and is refused (409 `registry_changed`) if the database moved on.
- The staff import only adds: it creates staff users, updates names and adds lab roles (`lab_code`, `role`). It never deactivates staff, changes or removes an existing role, or grants SuperAdmin or Admin. An importer cannot change their own roles. Every change is written to `admin_audit_log`.

## 3.3 Override storage

Overrides are stored as rows, not free JSON, so they can be validated, indexed and audited:

```
staff_department_roles(user_id, department_id, role)          -- role: 'DepartmentHead'
staff_lab_roles(user_id, lab_id, role)                         -- one row per assignment
staff_permission_overrides(user_id, lab_id, permission, effect)  -- effect: 'grant' | 'deny'
```

Effective permissions = role defaults + grants − denials, computed server-side. Every change to roles or overrides is written to `admin_audit_log`.

**Per-student issue limits (decided 2026-12-10, replaces the earlier `lab_limits` table):**

- A limit is set per item, not per unit: nullable column `items.max_qty_per_student numeric(12,3)` (CHECK `> 0`). NULL means no limit. Units like grams and pieces cannot be summed across different items, so there is no lab-wide or unit-wide cap. It is edited through the item API by anyone with `items.edit` and shows in the item's history like any other item change.
- The cap covers what the student holds of that item in that lab at once: the sum of `StockMath.Out(line)` over the student's issue lines for that item that are not `Closed` (Hourly and Days loans alike). Quantity reported in an incident is **not** counted: `Out` already subtracts `qty_incident`, the student no longer has that stock, and the incident process (holds, write-off approval) deals with it. Closed lines are never read, plus the total quantity of that item in the new basket (lines for the same item are summed first). If outstanding + basket > limit, the whole issue is refused with 409 `limit_exceeded`, naming the item, the limit and the quantity already out. Nothing is written.
- There is no per-issue override: staff who need more raise the item's limit (audited) or wait for a return.
- Concurrency: the check runs after the basket's items are locked `FOR UPDATE` in id order, so two issues to the same student for the same item serialise on that row lock and the second one sees the first one's committed lines.
- The same check runs when a Days loan is handed over (T-22), using the approved quantities.

## 3.4 Student portal

- Read-only views of active loans, due times (shown in IST with a countdown), overdue notices, holds, receipts and consumption history.
- Writable: phone number (validated E.164) and notification preferences. Students cannot create, return or modify any transaction; every mutating endpoint returns 403 for student identities.

# 4. Data Architecture (PostgreSQL 18)

Conventions: snake_case names, UUID v7 primary keys generated by the database (`DEFAULT uuidv7()`), `timestamptz` stored in UTC, quantities as `numeric(12,3)`, money as `numeric(14,2)` in INR. Enumerations are `text` with CHECK constraints (easier to evolve through migrations than PostgreSQL enum types). Every lab-scoped table carries `lab_id`.

## 4.1 Entity overview

```
departments ─┬─< labs
              ├─< courses
              └─< staff_department_roles >── staff_users
labs ─┬─< lab_settings (one per lab + one global row)
      ├─< lab_course_mappings >── courses
      ├─< staff_lab_roles >── staff_users ──< staff_permission_overrides
      ├─< storage_locations (almirah / shelf / box)
      ├─< items ─┬─< asset_units (serialised non-consumables)
      │          └─< stock_ledger (append-only, hash-chained)
      ├─< purchase_orders ──< purchase_order_lines >── items
      └─< issues ──< issue_lines >── items / asset_units
                      └─< incidents (damaged / lost, two-phase)
students ──< issues        students ──< student_holds
notification_outbox        admin_audit_log        auth_sessions / refresh_tokens
```

## 4.2 Key tables (abridged; full DDL in the Implementation Guide)

| Table | Purpose | Important columns and constraints |
| --- | --- | --- |
| `items` | Catalogue entry per lab | `lab_id`, `sku` (unique per lab), `name`, `kind` (Consumable \| Returnable), `tracking` (Bulk \| Serialised), `unit_code`, `total_qty`, `available_qty`, `min_threshold`, `avg_unit_cost`, `location_id`, `batch_no`, `expiry_date`. CHECK `0 <= available_qty <= total_qty`. Serialised items must use unit `pcs`. |
| `asset_units` | One row per physical serialised asset | `item_id`, `asset_tag` (unique), `serial_no`, `status` (Available \| Issued \| UnderRepair \| WrittenOff), `acquired_on`, `acquisition_cost` |
| `issues` | One counter transaction (basket) | `lab_id`, `student_id`, `course_id`, `issue_type` (Hourly \| Days), `status`, `requested_by`, `approved_by`, `issued_by`, `identification_method`, `issued_at`, `due_at`, `closed_at`, `project_guide_email`, `idempotency_key` (unique) |
| `issue_lines` | One item (or one asset unit) in an issue | `qty_issued`, `qty_returned`, `qty_consumed`, `qty_incident`, `line_status`. CHECK `qty_returned + qty_consumed + qty_incident <= qty_issued`; closed lines must sum exactly to `qty_issued` |
| `incidents` | Damaged or lost report | `issue_line_id`, `type` (Damaged \| Lost), `qty`, `notes`, `reported_by`, `status` (Reported \| WrittenOff \| Recovered \| Rejected), `decided_by` (must differ from `reported_by`) |
| `stock_ledger` | Immutable record of every stock change | `seq` (bigint identity), `lab_id`, `item_id`, `asset_unit_id`, `action`, `delta_total`, `delta_available`, `total_after`, `available_after`, `ref_type`, `ref_id`, `actor_id`, `client_ip`, `created_at`, `prev_hash`, `row_hash` |
| `purchase_orders` / `purchase_order_lines` | Procurement | PO `status` (Draft \| Requested \| Approved \| PartiallyReceived \| Received \| Cancelled); lines with `qty_ordered`, `qty_received`, `unit_cost` |
| `student_holds` | Counter holds | `student_id`, `lab_id` (null = all labs), `reason` (Overdue \| Damage \| Manual), `source_issue_id`, `placed_at`, `cleared_at`, `cleared_by` |
| `notification_outbox` | Reliable, de-duplicated mail | `dedupe_key` (unique), `template`, `to`, `cc`, `payload` (jsonb), `status`, `attempts`, `next_attempt_at`, `sent_at`, `last_error` |
| `departments` | Parent of labs | `code` (unique), `name`, `hod_email`, `status` (Active \| Archived). Archiving requires every lab in it to be archived or moved to another department first |
| `labs` | A physical lab | `department_id` (required), `code`, `short_code`, `name`, `location`, `status`. Re-parenting a lab to another department keeps all its history; reports attribute past activity to the department the lab belonged to at the time (stored on each issue and ledger row as `department_id`) |
| `lab_settings` | Loan defaults | `lab_id` with `UNIQUE NULLS NOT DISTINCT`, `hourly_default_min` (120), `hourly_max_extension_min` (60), `days_default` (7), `days_max` (180), `open_time`, `close_time`, `working_days` |

## 4.3 Storage locations and labels

Storage is a three-level hierarchy per lab: almirah, shelf, box. Each level has its own printable code, for example `IOT01-ALM01`, `IOT01-ALM01-SHF02`, `IOT01-ALM01-SHF02-BOX04`. QR codes carry a short typed reference, not JSON, so they stay small and scan reliably on worn labels:

```
LS1:I:<sku>        item label            e.g. LS1:I:IOT01-ESP32-WROOM
LS1:A:<asset_tag>  serialised asset      e.g. LS1:A:DSO-TEK-0007
LS1:L:<loc_code>   almirah/shelf/box     e.g. LS1:L:IOT01-ALM01-SHF02-BOX04
```

`GET /api/labs/{labId}/scan/{code}` resolves these labels within a lab the caller can read; callers without access receive 404. Item SKU and location-code lookups are scoped to that lab and return 404 when no match exists. Asset tags are resolved only when the asset belongs to that lab. A bare 10-digit roll number (including an ID-card barcode that encodes the roll number) resolves to a student after lab access is established. Results are typed as Student, Item, AssetUnit or Location. Labels are 50 x 25 mm thermal or A4 multi-up sheets with QR, Code-128 and human-readable text, produced as PDF.

## 4.4 Ledger integrity

- The application database role has INSERT and SELECT on `stock_ledger` and `admin_audit_log`, but no UPDATE or DELETE. A trigger also raises an exception on UPDATE or DELETE, covering mistakes made with an owner role.
- Each row stores `row_hash = SHA-256(prev_hash || canonical row content)`, where `prev_hash` is the hash of the previous ledger row for the same item. Because the item row is locked during every stock change, each item's chain is written in strict order without a global lock. A nightly job recomputes the chain and alerts the SuperAdmin if any row was altered. This gives tamper evidence without external infrastructure; the daily head hash can also be emailed to the Incharge as an out-of-band anchor.
- The nightly job also checks the conservation invariant in Section 5.4 for every item.

## 4.5 Defense in depth for lab isolation

The API enforces lab scope on every request. As a second layer, lab-scoped tables have PostgreSQL row-level security policies keyed on a session setting `app.lab_ids`, which the API sets at the start of each transaction from the caller's assignments: the labs they are assigned to, plus every lab of any department where they are DepartmentHead (SuperAdmin sets a bypass flag). A bug in one query filter therefore cannot leak another lab's data.

## 4.6 Personal data

Student records hold name, roll number, email, phone, programme and batch. This is personal data under India's Digital Personal Data Protection Act, 2023. LabSoft collects only what the lab workflow needs, shows a notice on first student login, keeps closed transaction data for the period the university's records policy sets (proposed: 5 years, to cover accreditation cycles), and anonymises students who have left after that period. Exports containing student data are limited to roles with `reports.export` and are logged.

# 5. Stock Reconciliation & Concurrency Model

## 5.1 Quantities

For each item: `total_qty` is what the lab owns; `available_qty` is what is on the shelf. Everything else is "out": on open issue lines or in unresolved incidents.

## 5.2 Issue lifecycle

```
Hourly:  (counter) ──> Issued ──> PartiallyReturned ──> Closed
Days:    Requested ──> Approved ──> Issued ──> PartiallyReturned ──> Closed
             └──> Rejected / Cancelled (no stock movement)
Overdue = status in (Issued, PartiallyReturned) AND due_at < now()   -- derived, never stored
```

Stock moves only at hand-over (Issued) and at return, consumption or write-off. A Days request reserves nothing in v2; if labs report contention for scarce equipment, a reservation table can be added later without changing the ledger.

## 5.3 Formulas

| Event | available_qty | total_qty | Line effect |
| --- | --- | --- | --- |
| Goods receipt of q (PO) | + q | + q | Item avg cost recomputed: (old_total x old_avg + q x unit_cost) / (old_total + q) |
| Issue q | − q | unchanged | `qty_issued = q` |
| Return r to shelf (returnable) | + r | unchanged | `qty_returned += r` (whole units; serialised by unit) |
| Settle consumable: r returned, rest consumed | + r | − (out − r) | `qty_returned += r`, `qty_consumed = out − r`; line closes |
| Report incident of d (damaged or lost) | unchanged | unchanged | `qty_incident += d`; incident Reported |
| Approve write-off of d | unchanged | − d | Incident WrittenOff; asset unit WrittenOff |
| Incident recovered (item found or repaired) | + d | unchanged | Incident Recovered; counts as returned |
| Manual adjustment after stocktake (Incharge) | ± a | ± a | Reason mandatory; ledger action `StocktakeAdjustment` |
| Transfer t to another lab (Incharge of both, or SuperAdmin) | − t here, + t there | − t here, + t there | Two ledger rows (`TransferOut`, `TransferIn`) sharing one transfer id; only shelf stock can move |

Here `out = qty_issued − qty_returned − qty_consumed − qty_incident` for the line. A line closes when `out = 0`; the issue closes when all its lines are closed.

## 5.4 Conservation invariant

```
for every item i:
  total_qty(i) − available_qty(i)
    = Σ out(line)        over open issue_lines of i
    + Σ qty(incident)    over incidents of i with status = 'Reported'
```

The invariant is checked by unit and property-based tests during development and by the nightly integrity job in production. A violation is a severity-1 bug.

## 5.5 Worked examples

| Item and start | Event | Result |
| --- | --- | --- |
| Solder flux, total 500 g, avail 500 g | Issue 100 g; student returns 50 g | Avail 450 g, total 450 g, consumed 50 g, line closed. Ledger: Issue (avail −100), Return (avail +50), Consume (total −50). |
| 10k resistors, 200 pcs | Issue 5; student returns 1 unbent | Avail 196, total 196, consumed 4. |
| Multimeter (serialised), 30 units | Issue unit DMM-0012; returned intact | Avail 30, total 30, unit status Available. |
| Oscilloscope DSO-TEK-0007 | Issued; returned with broken probe port | Incident Reported: avail 17, total 18 unchanged; unit UnderRepair. Incharge approves write-off: total 17. If repaired instead: Recovered, avail 18. |

## 5.6 Concurrency

- Every stock-changing command runs in one `READ COMMITTED` transaction. It locks the affected `items` rows with `SELECT ... FOR UPDATE` in ascending `id` order (and the asset-unit rows for serialised lines), validates, writes the issue or return rows, the ledger rows and any outbox rows, and commits.
- Ordered locking prevents deadlocks between two baskets that share items. If PostgreSQL still reports deadlock (40P01) or serialisation failure (40001), the command is retried up to 3 times with jitter.
- Clients send an `Idempotency-Key` header on every mutating request. A repeated key returns the original result instead of issuing twice, which protects against double taps and mobile retries on weak Wi-Fi.
- Database CHECK constraints (`available_qty >= 0`, `available_qty <= total_qty`, line sums) are the last line of defense: a logic error fails the transaction instead of corrupting stock.

# 6. Background Jobs & Notifications

Hangfire (PostgreSQL storage) runs scheduled jobs inside the API container. All schedules use the `Asia/Kolkata` time zone. Business transactions never send mail directly: they insert a row into `notification_outbox` in the same database transaction, and a dispatcher job sends it. Mail is therefore never lost on rollback and never sent for a rolled-back transaction.

## 6.1 Jobs

| Job | Schedule (IST) | What it does | De-dup key |
| --- | --- | --- | --- |
| Outbox dispatcher | Every minute | Sends pending mail through the SMTP relay over one connection per batch; exponential backoff up to 24 h; marks Failed after 8 attempts and alerts SuperAdmin | n/a |
| Hourly pre-due | Every 5 min | Hourly issues due in the next 15 minutes | `predue:{issue_id}` |
| Hourly overdue | Every 5 min | Hourly issues past due: email student and lab attendants; place counter hold | `overdue:{issue_id}` |
| Days advance notice | Daily 09:00 | Days issues due within 24 h | `days-advance:{issue_id}` |
| Days overdue | Daily 09:00 | One notice per overdue day; CC project guide; CC Incharge from day 3; CC HOD from day 7 | `days-overdue:{issue_id}:{date}` |
| Low-stock digest | Daily 16:00 | One email per lab listing items that crossed below threshold since the last digest, with 30-day burn rate and a link to raise a PO | `lowstock:{lab_id}:{date}` |
| Integrity check | Daily 02:00 | Ledger hash chain and conservation invariant | n/a |
| Registry sync | Daily 03:00 | Imports student directory changes (CSV drop or registry API) | n/a |

Overdue thresholds respect lab working hours: an hourly issue due after closing time becomes due at closing time, and Days loans falling on a non-working day roll to the next working day.

**Due-date rules (decided 2026-12-09; these are what `DueCalculator` implements):**

1. All calendar arithmetic is done in lab local time (Asia/Kolkata, no daylight saving) and the result is stored in UTC. Settings come from the lab's `lab_settings` row, falling back to the global row (`lab_id IS NULL`). `open_time < close_time` is enforced by the schema, so no lab is open across midnight. Public holidays are not modelled in v1 (only `working_days`).
2. **Counter must be open for any hand-over.** An Hourly issue, or the hand-over of an approved Days issue, is allowed only when the local date is in `working_days` and `open_time <= local time < close_time`. Otherwise the calculator returns a `LabClosed` result and the API answers 409 `lab_closed`. (Approving a Days request is allowed at any time; only the hand-over is gated.)
3. **Hourly:** `due = min(issued_at + minutes, close_time on the same local date)`, where `minutes` defaults to `hourly_default_min`. Because issuing requires `local time < close_time`, `due_at > issued_at` always holds, and an Hourly loan never crosses midnight or lands before opening.
4. **Hourly extension:** `new due = min(current due + requested minutes, close_time on the same local date)`; total extension per issue is capped at `hourly_max_extension_min`. An extension that would add nothing (already at closing time) is rejected with 409 `extension_not_possible`.
5. **Days:** take the local date of hand-over plus `days` calendar days (`days_default` unless given, `1 <= days <= days_max`); if that date is not a working day, move forward to the next working day; the due time is `close_time` on that date. Since `days >= 1`, `due_at > issued_at` always holds.
6. **Days extension** (approved by Incharge): same rule applied from the current due date, and the total loan length from hand-over may not exceed `days_max` calendar days before rolling.
7. Changing lab settings never changes the `due_at` of issues already handed over.

## 6.2 Email transport

- Google Workspace SMTP relay (`smtp-relay.gmail.com:587`, STARTTLS), authorised by the server's static public IP. No mailbox password is stored.
- Sender `labsoft-noreply@chitkara.edu.in`; SPF and DKIM handled by Workspace.
- Templates are rendered with times in IST, include the issue reference and verification code, and never include cost data in student-facing mail.

## 6.3 Recipients

| Event | To | CC |
| --- | --- | --- |
| Issue receipt | Student | none (staff see it in the app) |
| Return / settlement receipt | Student | none |
| Hourly pre-due | Student | none |
| Hourly overdue | Student | On-duty attendants of the lab |
| Days advance notice | Student | Project guide (if recorded) |
| Days overdue | Student | Project guide; Incharge from day 3; Department Head(s) and `departments.hod_email` from day 7 |
| Days request decision | Requesting staff, student | none |
| Incident reported | Lab Incharge | Department Head (for write-offs above a value set per department) |
| Low-stock digest | Lab Incharge | SuperAdmin (optional per lab) |

# 7. Network, Deployment & Operations

```
        Internet users                                Campus LAN users (10.0.0.0/8)
              |                                                   |
   Cloudflare edge (labsoft.chitkara.edu.in)            campus DNS: labsoft.chitkara.edu.in
   + Cloudflare Access (free tier, required)            -> 10.20.4.50
              |  outbound-only tunnel                             |
        [ cloudflared ] ──> nginx :8081 (tunnel listener)   nginx :443 (LAN listener, LE cert)
                                      \                    /
                                       [ api :8080 (.NET 10) ] ──> [ postgres :5432 ]
                                       [ web (static SPA, served by nginx) ]
```

## 7.1 Routing

- **External:** public DNS for `labsoft.chitkara.edu.in` is a proxied CNAME to the tunnel. `cloudflared` connects outbound and forwards to Nginx on an internal-only port. No inbound firewall ports are opened.
- **Campus:** internal DNS resolves the same name to the server's LAN address. Nginx serves HTTPS on 443 with a publicly trusted certificate, so the same URL, cookies and OAuth origins work on both paths.
- **Decision (2026-12-10):** LabSoft is not used on the local network. Everyone, on campus or off, reaches it through the internet via the Cloudflare Tunnel, and the default stack publishes no host port. The campus LAN listener above remains available as an opt-in add-on (`compose.lan.yaml`), disabled by default. Consequences to settle in T-34/T-37: every staff user goes through Cloudflare Access (free plan: 50 seats), and the mobile app reaches the API through the tunnel rather than the LAN.

## 7.2 Cloudflare configuration

Cloudflare is used on the **free plan**, and Cloudflare Access is **required** for all external staff access. Nothing in the design needs a paid Cloudflare feature.

- **Access application** on `labsoft.chitkara.edu.in`, identity provider Google Workspace (`chitkara.edu.in`). Policy **Allow**: emails in a "LabSoft staff" Access group (maintained by the SuperAdmin; it should mirror active staff in LabSoft). Session duration 8 hours.
- **Bypass policies** (they do not consume Access seats) for the student-facing paths only: `/student*`, `/api/students/me*`, `/api/auth/google`, `/api/antiforgery`, `/assets/*`, `/index.html` and the login page. Students therefore reach their read-only portal from anywhere using only their Google login in LabSoft, while every staff page and staff API is behind Access.
- **Seat limit:** the Zero Trust free plan covers up to 50 users. Only staff who sign in through Access from outside campus use a seat; campus LAN use goes direct and uses none. Keep the staff Access group to people who actually need remote access. If remote staff ever exceed 50, the options are to narrow the group or move to a paid plan; the design does not depend on either.
- **Origin check:** on the tunnel listener the API validates the `Cf-Access-Jwt-Assertion` header (signature against the team's public keys, audience tag of the application) for every non-bypassed path, so a request that somehow reaches the tunnel without passing Access is rejected. LAN requests do not pass through Cloudflare and rely on the application's own sign-in and authorisation.
- `/hangfire` is never served through the tunnel. Admin pages are behind both Access and the application's SuperAdmin check.
- **Free-plan security settings:** Always Use HTTPS, minimum TLS 1.2, the free managed WAF ruleset, Bot Fight Mode, and the single free rate-limiting rule applied to `/api/auth/*`. The application's own rate limiter covers the other endpoints.
- **Mobile app:** the staff app connects to the LAN address on campus Wi-Fi, which is where counter and shelf work happens. Remote use of the mobile app is out of scope for v2; staff away from campus use the web app through Access.
- **Decision (2026-12-10, tunnel-only access):** the staff app uses `https://<host>/m/api/*`, a path with its own Access **Bypass** policy. Nginx's tunnel listener maps it to `/api/*` and marks it `X-LabSoft-Client: mobile` (dropping cookies); the API then accepts only LabSoft mobile Bearer tokens there (Section 2.2), plus the mobile sign-in and refresh endpoints. App users therefore need no Access seat and see no second login. The bypass list is `ops/cloudflare/access-bypass.json` (adds `/login`, `/index.html`, `/api/me`, `/api/auth/logout` and `/health/live` to the student paths above); the API is built from the same file. In tunnel-only mode the API also refuses any request that did not come through Nginx's tunnel listener, except container health probes.

## 7.3 Certificates

Let's Encrypt certificate for `labsoft.chitkara.edu.in` issued with the DNS-01 challenge, using a Cloudflare API token scoped to DNS edit on that zone. Renewal runs from a small `certbot` (or `lego`) container on a timer and reloads Nginx. DNS-01 works even though the server has no inbound port 80 from the internet. **Assumption:** the `chitkara.edu.in` zone (or a delegated subzone) is managed in Cloudflare, which a Cloudflare Tunnel public hostname also requires.

## 7.4 Host and containers

- One Linux VM: 4 vCPU, 16 GB RAM, 200 GB SSD is ample for the sizing in Section 1.
- Docker Compose services: `postgres:18`, `api` (.NET 10, non-root, read-only root filesystem), `nginx` (serves the built SPA and proxies the API), `cloudflared` (pinned version), `certbot`. All images pinned by version, never `latest`.
- Health checks on every service; `depends_on` with `condition: service_healthy`; restart policy `unless-stopped`; memory limits set.
- Secrets via Docker secrets files (`/run/secrets/*`), created on the host with `openssl rand`, readable only by root and the service.
- Only Nginx publishes a host port (443 on the LAN interface). PostgreSQL is on an internal network with no published port; admin access is through `docker exec` or an SSH tunnel.

## 7.5 Backup and recovery

| Item | Plan |
| --- | --- |
| Nightly logical backup | `pg_dump -Fc` at 01:00, encrypted with `age` to a recovery public key; the private key is held offline by IT |
| Backup destinations | One or more, chosen in `ops/backup.conf`: **Google Drive** (a Shared Drive in the university's Google Workspace), **OneDrive** (a OneDrive for Business folder or SharePoint document library in Microsoft 365), a campus **NAS**, or a second campus server. All are handled by rclone (MIT), which supports each natively. At least one off-campus destination (Google Drive or OneDrive) is recommended. Uses storage the university already has; nothing extra to buy |
| Encryption before upload | Every dump is encrypted with `age` on the server before it leaves, so Google or Microsoft only ever hold ciphertext. The private key is kept offline by IT (printed or on a sealed USB key) |
| Account ownership | Google Drive: a Shared Drive owned by the university, accessed through a Workspace service account, so backups do not depend on one person's account. OneDrive: a dedicated Microsoft 365 service account or SharePoint library with app registration. Credentials stored as Docker secrets |
| Retention | 14 daily, 8 weekly, 12 monthly |
| Point-in-time recovery (Phase 4) | WAL archiving with pgBackRest to the NAS (cloud drives are not suited to frequent small WAL files); target RPO 15 min |
| Status | The backup script reports success or failure per destination to the API; the SuperAdmin dashboard shows the last good backup for each destination, and a missed backup triggers an alert email |
| Restore drill | Monthly: restore the latest dump into a scratch container, run the integrity job, record the result |
| Targets | RPO 24 h (15 min after Phase 4), RTO 4 h |

## 7.6 Observability

- Structured JSON logs (Serilog) with request id, user id, lab id; no personal data beyond ids in logs.
- `/health/live` and `/health/ready` (database and outbox lag); external uptime check through the public URL.
- Alerts to SuperAdmin email on: outbox failures, integrity check failure, backup failure, certificate expiry under 14 days, disk over 80%.

## 7.7 Mobile companion app

A React Native (Expo) app for staff, used on Android phones and handheld scanners. An iOS build is optional. It is a convenience client over the same API, not a separate system.

- **Phase 3 scope:** scan-to-issue, scan-to-return (including consumable weight entry), shelf audit, and item lookup. Label printing uses the system share sheet to send the PDF to a printer; direct Bluetooth thermal printing is deferred because it needs printer-specific native modules.
- **Connectivity:** mutations require a connection. Catalogue and location manifests are cached for read-only lookup. Shelf-audit counts can be recorded offline and submitted later because they are reviewed before any stock adjustment. Offline issue or return is not supported: two devices issuing the last unit offline cannot be reconciled safely.
- **Auth:** Google sign-in through `expo-auth-session` (MIT licence) with Android and iOS client IDs, exchanged at `POST /api/auth/mobile/google`; tokens in `expo-secure-store`. Students cannot sign in to the mobile app.
- **Distribution:** Android first, built locally and installed on lab devices (or published as an internal app through the university's Google Workspace managed Play, if IT uses it). iOS needs an Apple Developer account, which costs money, so it is optional; the web app works on iPhones in the meantime.

## 7.8 Open-source components and cost

LabSoft is built only from open-source software and free tiers of services the university already uses. No component needs a purchased licence. Copyleft components (LGPL, AGPL) are used unmodified as libraries or separate tools, which their licences allow without opening LabSoft's own code.

| Component | Use | Licence / cost |
| --- | --- | --- |
| .NET 10, ASP.NET Core, EF Core | Backend runtime and framework | MIT |
| Npgsql + EF Core provider | PostgreSQL driver | PostgreSQL licence |
| PostgreSQL 18 | Database | PostgreSQL licence |
| Hangfire + Hangfire.PostgreSql | Scheduled jobs | LGPL-3.0 (free, used as a library) |
| MailKit | SMTP | MIT |
| ClosedXML | XLSX export | MIT |
| PDFsharp / MigraDoc 6 | PDF reports and label sheets (replaces QuestPDF) | MIT |
| ZXing.Net | QR and Code-128 encoding; modules drawn as vectors in PDFsharp, so no imaging library is needed | Apache-2.0 |
| Serilog, FluentValidation | Logging, validation | Apache-2.0 |
| React, Vite, Tailwind CSS, TanStack Query | Web frontend | MIT |
| Expo, React Native, expo-auth-session | Mobile app | MIT |
| Nginx, certbot, Let's Encrypt | Proxy and certificates | BSD-2 / Apache-2.0 / free |
| cloudflared + Cloudflare Tunnel | External access | Apache-2.0 client; free Cloudflare plan |
| age, rclone, pgBackRest | Backup encryption; copy to Google Drive, OneDrive or NAS; PITR | BSD-3 / MIT / MIT |
| Cloudflare Access (Zero Trust) | Required gate for external staff access | Free plan, up to 50 users |
| Google Drive / OneDrive | Off-campus backup destinations | Existing university Workspace / Microsoft 365 storage |
| xUnit, Testcontainers, FsCheck, Playwright, k6 | Testing and load tests | Apache-2.0 / MIT / BSD-3 / Apache-2.0 / AGPL-3.0 (tool only) |
| Google Workspace (sign-in, SMTP relay) | Identity and mail | Already licensed by the university |

Hardware needed: one VM or server on campus (Section 7.4). Backup storage uses the university's existing Google Drive, OneDrive or NAS. Optional costs only if the university later wants them: an Apple Developer account for an iOS app, and paid off-campus storage.

# 8. Reporting & Audit Exports

All reports are filterable by department, lab, course, date range, academic session (Odd/Even semester) and item category, and export to XLSX (ClosedXML, MIT) and PDF (PDFsharp/MigraDoc, MIT). Cost columns appear only for users with `cost.view`.

| Report | Content | Phase |
| --- | --- | --- |
| Stock register | Per item: total, available, out, threshold, status flag, average unit cost, stock value (total x avg cost) | 2 |
| Item ledger | Every ledger row for an item with before/after for total and available, actor, IP, reference | 1 |
| Defaulters and holds | Overdue issues by track, elapsed time, holds, escalation state | 2 |
| Consumption | Consumed quantity and cost by lab, course, item and period; burn rate | 2 |
| Incidents and write-offs | Reported, approved, recovered, value written off, by lab and period | 2 |
| Procurement | POs by status, vendor, lead time, received vs ordered | 2 |
| Utilisation | Issue frequency and time-out per serialised asset; idle assets | 3 |
| Accreditation pack | Multi-year expenditure, asset register with acquisition cost and straight-line depreciation (method set by finance), utilisation by course | 4 |

Large exports run as background jobs and are delivered as a download link in the app, so a five-year report does not hold an HTTP request open.

# 9. Open Decisions

| # | Question | Proposed default | Owner |
| --- | --- | --- | --- |
| Q1 | ID card barcode symbology and encoded value (cards do carry barcodes) | Check with five sample cards | Lab staff |
| Q2 | Source and format of the student registry feed | Nightly CSV export from ERP | University IT |
| Q3 | Is `chitkara.edu.in` managed in Cloudflare (needed for tunnel and DNS-01)? | Yes, or delegate `labsoft` subzone | University IT |
| Q4 | Retention period for transaction records | 5 years | Registrar |
| Q5 | Escalation chain for Days overdue (day 3 Incharge, day 7 Department Head) | As stated | Lab Incharges |
| Q6 | Which backup destinations to enable (Google Drive, OneDrive, NAS) and who owns the service accounts | Google Drive Shared Drive + NAS | University IT |
| Q7 | Who is in the Cloudflare Access staff group (must stay within 50 users on the free plan) | Incharges, Dept Heads, Instructors needing remote access | SuperAdmin |
| Q8 | Current list of departments and which labs belong to each | From the department column in Section 1 | Dean / Registrar |
