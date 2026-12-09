# Open questions

From the specification, section 9. Agents add new questions at the bottom; Sunil answers them.

1. ID card barcode symbology and the exact value encoded (cards do carry barcodes). Check with five sample cards.
2. Source and format of the student registry feed (proposed: nightly CSV from ERP). T-12 provides a snapshot importer with `roll_no,email,full_name,program,batch,semester`; confirm the ERP header mapping and how the CSV is delivered/scheduled.
3. Is `chitkara.edu.in` managed in Cloudflare, or will a `labsoft` subzone be delegated? (Needed for the tunnel and the DNS-01 certificate.)
4. Retention period for transaction records (proposed: 5 years).
5. Escalation chain for Days overdue (proposed: day 3 Incharge, day 7 Department Head).
6. Which backup destinations to enable (Google Drive, OneDrive, NAS) and who owns the service accounts.
7. Who is in the Cloudflare Access staff group (free plan: up to 50 users).
8. Current list of departments and which labs belong to each. (Does not block the build: the production `labs.csv` carries it. A provisional mapping is in `ops/seed/labs.sample.csv`.)
9. Due-date calculation: when an Hourly loan's nominal due time crosses midnight or falls before opening, which working day and time apply? Are handovers outside working hours allowed, and what happens if closing time is at or before handover (the issue constraint requires `due_at > issued_at`)? When a Days loan rolls to the next working day, what time should it use, and how should a nominal due time outside opening hours be handled? **Answered 2026-12-09: see Spec 6.1 "Due-date rules"; Sunil may revise.**
10. How is an Incharge marked absent, who can mark or clear that absence, and how long does it last? Guide 4.3 permits Department Head fallback approval when all Incharges are marked absent, but the schema has no absence state. How should `/api/me` represent currently effective fallback and view-only permissions until that state can be determined? **Answered 2026-12-09: see Spec 3.2 "Incharge absence and fallback"; Sunil may revise.**
11. Can a lab be mapped to a course belonging to another department? If so, which Department Heads may create or remove that mapping? When a lab moves to another department, should its existing course mappings be retained, removed, or handled in another way? **Answered 2026-12-09: see Spec 3.2 "Courses, mappings and lab moves"; Sunil may revise.**
12. When archiving a lab with shelf stock, how should a write-off be authorized and recorded? Spec 1 requires remaining stock to be transferred or written off, but Spec 5.3 defines write-off only for an incident (reducing total while leaving available unchanged). Applying that formula to shelf stock can violate `available_qty <= total_qty`. Should archival shelf write-offs have different ledger deltas and approval rules, and how should serialised units be handled? **Answered 2026-12-09: see Spec 3.2 "Lab archive and shelf write-off"; Sunil may revise.**
13. Which notification-preference keys should LabSoft support, and what are their defaults? **Answered 2026-12-10: `predue` and `receipts` are boolean and default to true; overdue notices are always sent and cannot be disabled.**
14. The REST API guide lists `courseId` as an item-list filter, but items have no course relationship in the schema. Should items be linked to courses, or should the filter be removed?
15. Item QR codes contain only a SKU (`LS1:I:<sku>`), while SKUs are unique only within a lab. Should item scan codes include a lab identifier, or must SKUs be globally unique?
