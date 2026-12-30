# Purchase Orders, Review Workflow and Yearly Numbering

Source of truth for every agent and developer working on this update. Commit it to
`Sales-Portal-Backend/docs/plans/purchase-orders-and-review-workflow.md` and add a one-line pointer
in `Sales-Portal-Frontend/AGENTS.md`.

- **Written:** 13 Dec 2026, against backend `d0fbf65` (merge of PR #43) and frontend `93da80f` (merge of PR #56).
- **Status:** business rules confirmed by the owner on 14, 15 and 16 Dec 2026 (section 2.3). Currency, VAT and payment terms were answered on 20 Dec (O1, O2 closed). Still open: only the PO form code, which the owner will send. The PO design follows the owner's sample local PO, analysed in 4.0. Progress (28 Dec): branch 1 (yearly numbering) is done and live; branch 2 (`feat/live-details`) has open pull requests (BE #47, FE #61) awaiting the owner's test and merge (log, 9.4).
- **Branches:** one major feature at a time. Read section 9.1 before creating any branch.
- **Deadline:** tasks `P0-*` marked **[A]** must be in production **before 1 Jan 2027**. Without them the
  first 2027 documents continue the 2026 sequence instead of restarting at `0001`.
- Path prefixes: `BE:` = backend repo root, `FE:` = frontend repo root. In section 8, short paths are
  relative to the backend projects (`core/` = `sales_portal.core/`) or to `FE:src/`. A file that does not
  exist today is to be created.

Contents: 1 Architecture · 2 Decisions · 3 Roles · 4 Data and API · 5 Screens ·
6 PDF · 7 Integrations · 8 Tasks · 9 Git, agents and handoff log

---

## 1. Executive summary and current architecture

Four pillars: (A) Purchase Orders, local and foreign, EN and AR; (B) yearly numbering, with a separate sequence for offers and for POs, and every version of a document keeping its number; (C) a `Reviewer` role with a review gate and print lock; (D) a role-aware home screen,
shared PDF chrome and full platform integration.

**Phased feedback.** After version 1 of the PO module is built and issued, the business team will review the live
output and may ask for refinements based on real purchasing work. Keep PO form sections, the required-documents
catalog and the PDF blocks modular: one component per section, catalog data in tables and not in code, and no
logic shared between blocks except the formatters.

### 1.1 Backend (ASP.NET Core 8, EF Core, PostgreSQL)

| Area | Files |
| --- | --- |
| Enums | `BE:sales_portal.domain/Enums/` (`UserRole` = Admin 0, Sales 1, Accountant 2; `OfferStatus` = Draft, Issued, Accepted, Rejected; `OfferType` = Loc, Int; `DocumentLanguage` = En, Ar) |
| Offer model | `BE:sales_portal.domain/Models/Offer.cs`, `OfferLine.cs`; `BE:sales_portal.infrastructure/Config/OfferConfiguration.cs` |
| Numbering | `BE:sales_portal.core/Calculations/ReferenceRules.cs`; `BE:sales_portal.core/Services/OfferService.cs` (`GetNextSequenceAsync`, `CreateAsync`) |
| Offer logic | `OfferService.cs`, `OfferCalculator.cs`, `OfferDocumentBuilder.cs`, `OfferOrdering.cs` (all in `BE:sales_portal.core/Services/`); `BE:sales_portal.api/Controllers/OffersController.cs` |
| Auth | `BE:sales_portal.api/Authorization/Policies.cs`, `ActiveUserTokenValidator.cs`; `BE:sales_portal.core/Services/UserService.cs` |
| Notifications | `BE:sales_portal.core/Notifications/NotificationTypes.cs`, `NotificationAudience.cs`; `BE:sales_portal.api/Notifications/NotificationPublisher.cs` |
| Live updates | `BE:sales_portal.core/Live/ChangeTopics.cs`; `BE:sales_portal.api/Live/`; `BE:sales_portal.api/Controllers/EventsController.cs`; migration `20261125130000_AddPortalChangeNotifications.cs` |
| Audit | `BE:sales_portal.core/Audit/AuditActions.cs`; `BE:sales_portal.api/Audit/`; `BE:sales_portal.api/Controllers/AuditLogsController.cs` |
| Jobs | `BE:sales_portal.api/Jobs/`, `BE:sales_portal.core/Jobs/`, `BE:sales_portal.infrastructure/Jobs/`; types `import.commit`, `audit.export` |
| Startup, seed | `BE:sales_portal.api/Program.cs`; `BE:sales_portal.infrastructure/Contexts/AppDbContext.cs`, `DbInitializer.cs` |
| Tests | `BE:sales_portal.tests/` (xUnit, **EF InMemory**; real Postgres only when `SALES_PORTAL_TEST_DB_CONNECTION_STRING` is set, see `ChatStorePostgresTests.cs`) |

### 1.2 Frontend (React 19, Vite, TypeScript, Tailwind v4, Vitest)

| Area | Files |
| --- | --- |
| Conventions | `FE:AGENTS.md` (about 250 lines per file, one component per file, logical CSS, `pnpm`) |
| Shell | `FE:src/app/router.tsx`, `navigation.ts`, `RequirePermission.tsx`, `layout/Sidebar.tsx` |
| Permissions | `FE:src/features/account/permissions.ts`, `hooks/usePermissions.ts` |
| Offers | `FE:src/features/offers/` (`api.ts`, `draft.ts`, `draftStorage.ts`, `builderInit.ts`, `stepValidation.ts`, `document.ts`, `components/builder/BuilderWorkspace.tsx`, `pages/`) |
| PDF | `FE:src/pdf/` (`OfferDocument.tsx`, `paginate.ts`, `PrintProvider.tsx`, `sections/`, `templates/`, `format.ts`, `arabicDigits.ts`, `document.css`, `print.css`); `FE:src/lib/tafqeet/` |
| Live, data | `FE:src/lib/live/topics.ts`; `FE:src/lib/hooks/useAsyncData.ts` (no TanStack Query) |
| Cross-cutting | `FE:src/features/notifications/`, `audit/`, `jobs/`, `users/`, `chat/`; `FE:src/i18n/en.json`, `ar.json` (key parity is tested) |

### 1.3 Findings that change the design

1. **Printing is entirely client-side.** `OfferDetailsPage.tsx` builds the document from the offer plus
   **live** customer, company, bank and package data (`useOfferDetails.ts`), so corrections already show on
   reprint. The owner wants this kept. But product code, name and category are **copied** onto each line
   (`OfferLine.cs`), the stored `SnapshotJson` returned by `/document` copies everything, and the letterhead
   is hardcoded in `pdf/sections/DocumentHeader.tsx` and `DocumentFooter.tsx`, ignoring company settings.
2. **The builder can print an unsaved draft** (`BuilderWorkspace.tsx`, Print/Export). This bypasses any gate
   added only to the details page.
3. **`PrintProvider` keeps the last printed document** mounted in `#print-root`, so a later Ctrl+P prints it.
4. **Editing in the UI always creates a new version** (`/offers/new?from=id` calls `POST /offers` with
   `parentOfferId`). `PUT /api/offers/{id}` exists but the frontend does not call it.
5. **The year in a reference follows `IssueDate`**, so a revision dated in a new year changes its year
   segment today. With a yearly counter that would collide with the new year's numbers.
6. **Live unlock is almost free:** review state lives on the offer row, the existing `offers` SSE topic
   already refreshes `useOfferDetails`.
7. **Deleting a user deletes the offers they created or edited** (`UserService.DeleteAsync`), including what
   would now be approved documents.
8. **Migrations run at startup only when `Database__AutoMigrate=true`** (`BE:docs/DEPLOYMENT.md`); a push to
   `master` deploys the backend.

---

## 2. Architectural decisions

### 2.1 Locked (from the spec)

- Reference formats: offers `Loc/0401-2026/YL/AA`, `Int/…`; POs `PO-Loc/0001-2026/YL/AA`, `PO-Int/…`.
  **Every version of a document keeps the identical reference and serial** (16 Dec: no `REV` marker, no new number
  after issue); versions are told apart by their version number in the portal.
  Regex: `^(?<type>Loc|Int|PO-Loc|PO-Int)/(?<sequence>\d+)(?:-(?<year>\d{4}))?/YL/(?<initials>[A-Za-z0-9]+)$`.
- **Offers and POs have separate yearly counters** (15 Dec, replaces the shared counter): `document_sequences` is
  keyed by `(document_kind, year)`, each restarts at `0001` every calendar year, and a PO number never affects the
  next offer number or the reverse.
- A deleted document's number is used again (lowest free number first), **within the same document kind and year**.
- A new version keeps its parent's number and year and never consumes a number.
- `Reviewer = 3`; existing role values unchanged.
- Nobody except an Admin can print an unapproved document, unless an Admin has released it.
- **Nothing is locked for Admin** (2.4).
- Corrections to names and details show everywhere at once, including old documents (4.4).
- One major feature per branch, merged and tested before the next starts (9.1).
- **Review and approval apply to Sales offers and to Purchase Orders, including every revised PO version.** No
  document is printed or issued until approved (Admin override and release in 2.4).
- PO lines come from a new purchasing materials catalog, separate from the sales products. The HS code belongs to
  the material and to each PO line. The **ACID number is a manual header field on each Foreign PO**: shipment
  specific, never stored on a material, omitted on Local POs, optional, 19 digits when filled.
- Required supplier documents come from a database catalog, not a fixed list (4.2).
- **The PO design follows the owner's sample local PO** (4.0, 6.2) and the offer design.
- An `Issued` PO can be revised (Sales and Admin). The issued version is never overwritten.
- PO header and footer are identical to the offer's.

### 2.2 Design

| Topic | Design |
| --- | --- |
| Sequence year | Store `sequence_year` on each document, fixed at creation. The reference is built from it, not from the date. |
| Cross-year date edit | Version 1: the date must stay in `sequence_year` (400 with a clear message). An Admin may override: the draft takes a number in the new year and the old one is freed. Versions 2+: a later-year date is allowed and number and year are kept. |
| Review state | A separate `review_status` column: `NotSubmitted`, `PendingReview`, `Approved`, `ChangesRequested`, `Exempt`. There is no separate "Rejected" state. `OfferStatus` is unchanged. |
| Existing offers | Backfill `Issued`, `Accepted`, `Rejected` offers as `Exempt` (printable, shown as "issued before review"). Existing drafts stay `NotSubmitted`. |
| Issue gate | `Draft → Issued` requires `Approved`. For Sales the builder's last button becomes **Submit for review**. |
| Invalidation | Any content save returns `PendingReview` or `Approved` to `NotSubmitted`. `ChangesRequested` stays visible until resubmitted. A new version starts `NotSubmitted`. |
| Stale approval | `content_revision` increments on each save; approve and request-changes must send the value they reviewed, otherwise 409. |
| Superseded versions | Every approved version stays printable by every role. Only the latest version can be submitted for review. |
| Print | Approved, exempt or Admin-released documents for every role; Admin may print anything. Other unapproved documents have a watermarked on-screen preview only. |
| Live details | Names, addresses, tax numbers, bank, company, supplier and catalog details are always read from their current records. Nothing is frozen at approval (4.4). |
| Separate counters | `document_sequences` and `released_sequence_numbers` carry a `document_kind` (`offer`, `purchase_order`). Allocation, preview, release and reuse are per kind and year. |
| Deleted numbers | A trigger records the number when the last document of that kind and year using it is deleted (all versions gone), so every delete path is covered. Only numbers deleted after release R1 are reused; older gaps stay. |
| PO materials | A `purchase_materials` table (code, name, Arabic name, unit, optional `hs_code`). Existing `Material` rows stay the sales products. A PO line is linked to it (name read live) or typed as free text. |
| Suppliers | A `suppliers` master table. A PO stores `supplier_id` and reads the supplier's details live. Suppliers are deactivated, not cascade-deleted. |
| PO status | `Draft → Issued → Cancelled`. Issuing requires approval. |
| PO currency and tax | **Currency: `EGP`, `EUR` or `USD`, on both Local and Foreign POs** (default EGP; printed `LE` / `EUR` / `USD` in English, `جنيه` and so on in Arabic, from `lib/tafqeet/currencies.ts`). **VAT: Foreign POs never have VAT** (`tax_percent` is 0 and the VAT row and field do not exist). **Local POs default to 14% and the user may change it or set 0**; the VAT row is hidden at 0 (20 Dec). |
| PO quantities | Each line has a unit (`kg`, `ton`, `unit`, as `OfferUnitOfMeasure`). "Total quantity" is shown **per unit**, never summed across units. |
| Payment terms | A **`payment_terms` catalog** (4.2), picked per PO on Local and Foreign alike. Seeded with 7 terms: the five English ones from the owner (Cash Against Document, 60 Days from B/L, 90 Days from B/L, At Sight, L/C 60 Days from B/L), each with an owner-approved Arabic name for the Arabic PO, and two Arabic-only terms (تحويل بنكي خلال 30 يوم من تاريخ استلام الخامات, تحويل بنكي فور استلام الخامات) that print as written in either language. The catalog is editable and may grow. The owner confirmed (20 Dec) that a PO may also carry optional custom wording in `payment_terms_text`, which replaces the catalog term on the printout when filled (keeps the sample's free-text style possible). |
| Local vs foreign | **Local** (the sample): supplier box, PO reference box with Terms of Shipment = delivery location, items without HS column, no import fields. **Foreign:** Terms of Shipment = Incoterm + port of arrival, ACID number, country of origin, and an **HS Code column** in the items table. Required documents may be selected on either; none are selected by default. |
| ACID | **Manual header field on each Foreign PO** (`acid_number`): optional, exactly 19 digits when filled, never on `purchase_materials`, always null on Local POs. |
| HS code | Optional, 6 to 10 digits, dots allowed. Stored on `purchase_materials.hs_code` and **per PO line** (`purchase_order_lines.hs_code`), Foreign POs only. Selecting a material fills the line from the material; the user may override it on that line, and types it by hand on a free-text line. Same convention as `contact_person` (4.4): `NULL` on a linked line inherits the material's current HS code, a value overrides it. An empty string means "no HS code for this line". It prints as the **HS Code column** of the items table on Foreign POs (decided 16 Dec); Local POs have no such column. |
| Required documents | A database catalog (`required_documents`), managed under Purchasing and selected per PO from a searchable multi-select, because the list will grow long. Seeded with 9 documents (the 7 from the stakeholder list plus the two wordings in the sample PO). Referenced documents are deactivated, never hard-deleted. |
| PO revision | An `Issued` PO can be revised by Sales and Admin. The revision is a new `Draft`, `NotSubmitted` version on the same chain. **Its reference and serial are exactly those of version 1** (16 Dec); only the version number differs, shown in the portal. The issued version is untouched and stays readable and printable. Every version needs review and approval before print or issue. Offers behave the same way. |
| Chat | PO mentions deferred; `ChatMessageOffer` stays offers only. |
| Jobs | No new job types. Supplier and PO material imports use the existing `import.commit` job. Review reminders are a later phase. |

**Reused numbers.** The owner accepted that **every** deleted number is reused, including one already printed or
sent to a customer or supplier, so two parties can hold different documents with the same number over time.
The audit log keeps both.

**Effect of live details.** Editing a customer, supplier, bank account or product changes how every past
document prints, approved ones included, and does not send it back to review. Changes to a document's own
content (lines, quantities, prices, terms, dates) still do. Audit entries and notifications keep the text as
it was written.

**Limit of the print lock.** The PDF is produced by the browser from data a Sales user is allowed to read.
The server check controls the official Print button, the document endpoint and the audit trail; it cannot
stop screenshots or someone rebuilding the page from API data. A hard guarantee needs server-side PDF
rendering, which is out of scope here.

### 2.3 Decisions from the owner (14 Dec 2026, each asked and answered)

| Area | Decision |
| --- | --- |
| Revision in a later year | Keeps the original number and year |
| Moving a first-version draft to another year | Blocked, Admin may override |
| Deleted numbers | All reused, even if already sent to a customer, per document kind and year |
| "Choose the first number" | Empty system only |
| Self-approval | Admin only (flagged in audit) |
| "Reject" | Same as Request changes: one button, no `Rejected` state |
| Revoking an approval | While the document is `Draft` (Admin: any time) |
| Offers issued before this update | Stay printable (`Exempt`) |
| Editing an approved document | Always needs approval again |
| Printing unapproved | **Admin only**, or anyone after an Admin releases it (15 Dec, replaces "nobody") |
| Older approved versions | Everyone can print them |
| Printout details | **Always current** (15 Dec, replaces "as at approval") |
| Admin | **Nothing is locked** (15 Dec) |
| Deactivated bank account | An **issued** offer keeps printing it; drafts and new versions use active accounts only (28 Dec) |
| Branches | One major feature at a time, tested and merged before the next (15 Dec) |
| Reviewer name on the PDF | No, portal only |
| Who creates and edits POs | Admin and Sales |
| Suppliers and PO materials | Same permissions as the sales catalog |
| Who deletes POs | Admin and Sales, any PO, as for offers |
| Deleting a user with documents | Blocked, deactivate instead; Admin may force it |
| PO lines | From the separate PO materials list, or free text |
| PO statuses | `Draft`, `Issued`, `Cancelled` |
| Total quantity | Shown separately per unit |
| Local PO | No import fields; has delivery location |
| ACID | Optional, 19 digits when filled |
| File import | Suppliers **and** PO materials, in this update |
| PO form code | Owner will send it; blank until then |
| "Approved by" block on the PO | **Printed** (16 Dec, from the sample): label "Approved by", the fixed approver name **Yehia Lotfy** from a company setting (`purchase_approver_name`), and empty space; the stamp and signature are added on paper afterwards. Offers are unchanged |
| Arabic wording | Drafted in P6, owner approves |
| Documents selected by default on a PO | None; the catalog holds a long list and the user picks per PO |
| Letterhead (O3) | Stays fixed as today, not tied to company settings, until a settings page exists (16 Dec) |
| HS code printing (O5) | An **HS Code column** in the items table, Foreign POs only (16 Dec) |
| `REV` prefix (O4) | **Dropped**: no marker in the reference, serial unchanged across versions (16 Dec) |
| PO table "No." column | A row number 1, 2, 3 as on offers; packages are shown under the description like offers (16 Dec) |
| First PO number | The first PO created in the portal may choose its starting number (the sample is 0406/2026); later ones continue (16 Dec) |
| PO design | Follows the sample local PO and the offer design (16 Dec) |
| PO currencies (O1) | `EGP`, `EUR`, `USD` on both Local and Foreign POs (20 Dec) |
| PO VAT (O1) | Foreign: no VAT, ever. Local: 14% by default, editable, 0 allowed (20 Dec) |
| PO payment terms (O2) | A catalog on Local and Foreign: Cash Against Document, 60 Days from B/L, 90 Days from B/L, At Sight, L/C 60 Days from B/L, plus two Arabic-only bank-transfer terms; English terms get an Arabic translation, the two Arabic ones are not translated (20 Dec) |
| Numbering | **Separate yearly sequences for offers and POs** (15 Dec, replaces the shared counter); each restarts at `0001` yearly |
| Review of POs | Mandatory for every PO version, as for offers (re-affirmed 15 Dec) |
| HS code | Stored on each PO material and per PO line; auto-filled, overridable |
| ACID number | Manual per Foreign PO, never on materials |
| Required documents | Database catalog, selected per PO |
| Revising an issued PO | Allowed for Sales and Admin; the reference and serial never change (version number only); full review again |

**Still open:**

| # | Question | Blocks |
| --- | --- | --- |
| – | The **PO form code** (printed form number). The owner will send it; the field stays blank and prints nothing until then (confirmed 20 Dec) | P6-FE-02 (value only) |

This item blocks nothing: it is one setting value.

### 2.4 Admin override

An Admin can get past every workflow lock, then tidy up later.

| Lock | What Admin can do |
| --- | --- |
| Review before print or issue | Print anything; issue without approval; **release** a document so others can print it |
| Only drafts can be edited | Edit a document in any status |
| Status order | Move a status in either direction |
| Issue completeness checks | Issue after confirming the list of missing items |
| Year of a first-version draft | Move it; it takes a number in the new year |
| Self-approval, revoke after issue | Allowed |
| User with documents cannot be deleted | Force delete after confirming the count of documents removed with them |

- Every override asks for confirmation, takes an optional reason and writes an `*.admin_override` audit entry
  naming the lock.
- A released or issued-without-approval document shows **"Issued without approval"** and stays in the review
  queue until someone approves it. Editing its content ends the release.
- Not locks, so not bypassed: two documents can never share a number, a document still needs a customer or
  supplier, a save over someone else's newer change asks the Admin to reload first, and a document is saved before it is
  printed.

---

## 3. Role and permission matrix

`✓` allowed · `–` refused · `A` only approved, exempt or Admin-released documents

| Capability (policy) | Admin | Sales | Accountant | Reviewer |
| --- | :-: | :-: | :-: | :-: |
| View offers, POs, customers, suppliers, products, PO materials, banks (`[Authorize]`) | ✓ | ✓ | ✓ | ✓ |
| Create, edit, revise offers (`OffersWrite`) | ✓ | ✓ | – | – |
| Delete offers (`OffersDelete`) | ✓ | ✓ | – | – |
| Create, edit, revise POs, including revising an `Issued` PO (`PurchaseOrdersWrite`, new) | ✓ | ✓ | – | – |
| Delete POs (`PurchaseOrdersDelete`, new) | ✓ | ✓ | – | – |
| Submit or withdraw review (same policy as write) | ✓ | ✓ | – | – |
| Approve, request changes, revoke (`ReviewAct`, new) | ✓ | – | – | ✓ |
| Print or export offer and PO | ✓ | A | A | A |
| Admin override (`AdminOverride`, new; 2.4) | ✓ | – | – | – |
| Create supplier, PO material, required document, customer, product, bank (`CatalogCreate`) | ✓ | ✓ | ✓ | – |
| Edit those (`CatalogEdit`) | ✓ | – | ✓ | – |
| Delete or deactivate those (`CatalogDelete`) | ✓ | ✓ | ✓ | – |
| Data import (`Import`) | ✓ | – | ✓ | – |
| Company settings (`SettingsWrite`) | ✓ | – | – | – |
| Users, audit log, system status, admin jobs, chat storage, announcements (`ManageUsers`) | ✓ | – | – | – |
| Own jobs, own notifications, 1:1 chat | ✓ | ✓ | ✓ | ✓ |

| Screen | Admin | Sales | Accountant | Reviewer |
| --- | :-: | :-: | :-: | :-: |
| `/` home | ✓ | ✓ | ✓ | ✓ |
| `/offers`, `/offers/:id`, `/purchase-orders`, `/purchase-orders/:id`, `/suppliers`, `/materials` | ✓ | ✓ | ✓ | ✓ |
| `/purchase-documents` (required documents catalog) | ✓ | ✓ | ✓ | ✓ |
| `/offers/new`, `/purchase-orders/new` | ✓ | ✓ | – | – |
| `/reviews` (`reviews.view`) | ✓ | ✓ own | – | ✓ |
| Existing admin screens | ✓ | – | as today | – |

Frontend permission names to add: `po.write`, `po.delete`, `reviews.view`, `reviews.act`.
`canPrint` from the API is authoritative; the frontend never derives it.

---

## 4. Database, sequence and API contract

### 4.0 The sample PO (local, English): PO 0406/2026

The owner's real PO to DOW MIDEAST SYSTEMS SAE, dated 10/12/2026, one page. This is the design target.

| In the sample | Field in the plan |
| --- | --- |
| Letterhead (TECHNOCOM logo, Arabic logo) and footer (address, mobile, tel, fax, e-mail) | existing `DocumentHeader`, `DocumentFooter` |
| Title "PURCHASE ORDER" | title block |
| Left box: "DOW MIDEAST SYSTEMS SAE" | `suppliers.name` |
| "Tax registration number : 204982014" | `suppliers.tax_number` |
| "INDUSTRIAL ZONE B4 – PLOT 20" / "10TH OF RAMADAN CITY" / "EGYPT" | `suppliers.address`, `city`, `country` |
| "Tel 002022015363086 / 002022015363174" and "Fax 002022015363150" | `suppliers.phone` (several numbers), `suppliers.fax` |
| "Purchase Order No. 0406/2026 dated 10/12/2026" | `reference`, `po_date` (see the number note below) |
| "AS PER Our telephone conversation dated 09/12/2026" | `as_per_type` (telephone conversation, quotation, e-mail, other), `as_per_date`, `as_per_reference` |
| "Terms of Payment by direct transfer to your company bank account After 30 days from date of receipt of goods" | `payment_term_id` (catalog) or the optional `payment_terms_text`; the sample's wording is now covered by the Arabic-only term or custom text |
| "Dispatch Date : 13/12/2026" | `dispatch_date` |
| "Terms of Shipment : OUR STORES IN BADR CITY" | `delivery_location` (Local). Foreign: Incoterm and port of arrival |
| "TECHNOCOM TAX REGISTRATION NUMBER: 100523196" | new `company_settings.tax_registration_number` (the settings table has none today) |
| Table columns No. / DESCRIPTION / Quantity (KGS) / Unit Price (LE / KG) / TOTAL PRICE (LE) | row number (as offers) / material + packaging text / `quantity` / `unit_price` / `amount`; unit and currency in the headings come from the lines' unit and `currency` |
| "VORACOR CR 761 ISO PACKED IN DRUMS EACH KG 250 ON WOODEN PALLETTES", 80 drums | packaging row: package type Drum, `packages` 80, `weight_per_package_kg` 250, plus `on_pallets` |
| "TOTAL 20,210 … 2,728,350.00", "+ 14% VAT 381,969.00", "TOTAL INCLUDING TAXES 3,110,319.00" | `subtotal` with total quantity, `tax_percent`, `tax_amount`, `total` |
| "Only Three Million One Hundred Ten Thousand Three Hundred Nineteen Egyptian Pounds ." | `formatAmountInWords` (existing) |
| "Requested shipping documents:" with 3 dash items | `purchase_order_required_documents` from the catalog |
| "Approved by Yehia Lotfy", company stamp, handwritten signature | company setting `purchase_approver_name`; stamp and signature are added on paper |

The arithmetic checks out: 80 × 250 = 20,000 kg and 1 × 210 = 210 kg; 20,000 × 135.00 = 2,700,000.00 and
210 × 135.00 = 28,350.00; the lines add to 2,728,350.00; 14% of that is 381,969.00; the total is 3,110,319.00;
total quantity is 20,210. The portal must reproduce these figures exactly (acceptance test in P2-BE-03).

Not on the sample but needed for Foreign POs: Incoterm, port of arrival, ACID number, country of origin and the
HS Code column. Neither the sample nor the spec shows a contact person on the PO, so `contact_person` stays optional.

**Number note.** The sample's number is `0406/2026`, with no `PO-Loc` and no `YL/initials`. The portal prints
`PO-Loc/0406-2026/YL/AA` (locked format). Because POs were numbered on paper through at least 0406 this year, the
first PO created in the portal may choose its starting number (the `floor` rule in 4.1); later POs continue from it.

### 4.1 Sequence

Offers and purchase orders each have their own counter per year.

```sql
-- Created by AddDocumentSequences. SQL below is PostgreSQL 16 syntax, checked on a throwaway database.
CREATE TABLE document_sequences (
  document_kind text NOT NULL CHECK (document_kind IN ('offer','purchase_order')),
  year          int  NOT NULL,
  last_value    int  NOT NULL CHECK (last_value >= 0),
  PRIMARY KEY (document_kind, year)
);
CREATE TABLE released_sequence_numbers (
  document_kind text NOT NULL CHECK (document_kind IN ('offer','purchase_order')),
  year          int  NOT NULL,
  number        int  NOT NULL CHECK (number > 0),
  PRIMARY KEY (document_kind, year, number)
);

ALTER TABLE offers ADD COLUMN sequence_year int NOT NULL DEFAULT 0;  -- 0 = use issue_date's year
UPDATE offers SET sequence_year = EXTRACT(YEAR FROM issue_date)::int;

-- Seed offers only (no purchase orders exist yet). Safe to run again (for example after a rollback and redeploy).
INSERT INTO document_sequences (document_kind, year, last_value)
SELECT 'offer', EXTRACT(YEAR FROM issue_date)::int,
       MAX(GREATEST(serial_number,
           COALESCE((substring(reference from '^(?:[Ll]oc|[Ii]nt)/([0-9]{1,9})(?:-[0-9]{4})?/'))::int,
                    (substring(reference from '^([0-9]{1,9})/'))::int, 0)))
FROM offers GROUP BY 2
ON CONFLICT (document_kind, year) DO UPDATE
  SET last_value = GREATEST(document_sequences.last_value, EXCLUDED.last_value);

-- Allocate (inside the same transaction as the document insert). @kind is 'offer' or 'purchase_order'.
-- Take the lowest freed number of that kind and year, otherwise advance that kind's counter.
WITH freed AS (
  DELETE FROM released_sequence_numbers WHERE (document_kind, year, number) = (
    SELECT document_kind, year, number FROM released_sequence_numbers
    WHERE document_kind = @kind AND year = @year
    ORDER BY number LIMIT 1 FOR UPDATE SKIP LOCKED)
  RETURNING number
), next AS (
  INSERT INTO document_sequences (document_kind, year, last_value)
  SELECT @kind, @year, 1 WHERE NOT EXISTS (SELECT 1 FROM freed)
  ON CONFLICT (document_kind, year) DO UPDATE SET last_value = document_sequences.last_value + 1
  RETURNING last_value
)
SELECT number FROM freed UNION ALL SELECT last_value FROM next;

-- Release on delete. One function, two row triggers, so user, customer and product cascades are covered too.
-- An offer delete only looks at offers and releases into 'offer'; a PO delete only looks at purchase_orders
-- and releases into 'purchase_order'. The number is released only when no row of that table still has the
-- same (sequence_year, serial_number), that is, when the whole chain is gone. Revisions keep serial_number
-- and sequence_year, so a chain with several versions (all with the same reference) is released once,
-- when its last row is deleted.
CREATE FUNCTION release_document_number() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_TABLE_NAME = 'offers' THEN
    IF OLD.reference ~ ('^(Loc|Int)/0*' || OLD.serial_number || '-' || OLD.sequence_year || '/')
       AND NOT EXISTS (SELECT 1 FROM offers
                       WHERE sequence_year = OLD.sequence_year AND serial_number = OLD.serial_number) THEN
      INSERT INTO released_sequence_numbers (document_kind, year, number)
      VALUES ('offer', OLD.sequence_year, OLD.serial_number) ON CONFLICT DO NOTHING;
    END IF;
  ELSIF TG_TABLE_NAME = 'purchase_orders' THEN
    IF OLD.reference ~ ('^(PO-Loc|PO-Int)/0*' || OLD.serial_number || '-' || OLD.sequence_year || '/')
       AND NOT EXISTS (SELECT 1 FROM purchase_orders
                       WHERE sequence_year = OLD.sequence_year AND serial_number = OLD.serial_number) THEN
      INSERT INTO released_sequence_numbers (document_kind, year, number)
      VALUES ('purchase_order', OLD.sequence_year, OLD.serial_number) ON CONFLICT DO NOTHING;
    END IF;
  END IF;
  RETURN NULL;
END $$;
CREATE TRIGGER trg_release_number AFTER DELETE ON offers
  FOR EACH ROW EXECUTE FUNCTION release_document_number();

-- Created later, by AddPurchaseOrders, once the table exists:
CREATE TRIGGER trg_release_number AFTER DELETE ON purchase_orders
  FOR EACH ROW EXECUTE FUNCTION release_document_number();
```

Checked on PostgreSQL 16 with sample rows: the seed parsed legacy references into the `offer` counter; deleting
one version of a PO chain freed nothing; deleting the whole PO chain freed only `(purchase_order, 2026, 1)`; deleting an offer
chain freed only an `offer` number and never a PO number; 10 offer and 10 PO allocations run in parallel returned
distinct numbers within each kind, and a freed number was handed out once. A freed number is always at or below
that kind's `last_value`, so a concurrent allocation that skips a locked freed row falls through to the counter
and cannot repeat it.

Rules:
- `enum DocumentKind { Offer, PurchaseOrder }` in `domain/Enums/DocumentKind.cs`, stored as the strings above.
  `IDocumentSequenceStore { Task<int> AllocateAsync(DocumentKind kind, int year, int? floor); Task<int> PeekAsync(DocumentKind kind, int year); }`.
  Postgres implementation in infrastructure; an in-memory fake for the EF InMemory tests that keeps one counter
  and one freed list per `(kind, year)`.
- Order in `CreateAsync`: idempotency lookup → begin transaction → allocate (skip when there is a parent)
  → build reference → calculate and validate → insert → commit. POs use the same order with kind `PurchaseOrder`.
- Preview returns the lowest freed number of that kind and year, else `last_value + 1`, else `1`.
- Because freed numbers are reused, numbers are not strictly in date order. New versions never claim one.
- `floor` applies only on a fresh install (no document of that kind and no counter row for it).
- References: every version of a document stores the identical reference; `version` tells them apart.
  A revision never allocates a number.

### 4.2 Entities

`ReviewStatus` and `PurchaseOrderStatus` are stored as strings.

**Added to `offers` (and present on `purchase_orders`):** `review_status`, `content_revision int default 1`,
`submitted_for_review_at`, `submitted_by_user_id`, `submitted_by_name`, `reviewed_by_user_id`,
`reviewed_by_name`, `reviewed_at`, `review_notes varchar(1000)`, `released_at`, `released_by_user_id`,
`release_reason varchar(500)`.
User FKs are `ON DELETE SET NULL`; show the user's current name, using the stored name only if the user is gone. Index `(review_status, submitted_for_review_at)`.

**`document_reviews`** (history): `id`, `document_type` (`offer`|`purchase_order`), `document_id`, `root_id`,
`version`, `action` (`submitted`, `withdrawn`, `approved`, `changes_requested`, `revoked`,
`invalidated`), `actor_user_id`, `actor_name`, `note`, `content_revision`, `created_at`.
Index `(document_type, root_id, created_at)`. Removed with its document chain.

**`suppliers`:** `id`, `supplier_code` (unique), `name`, `name_ar`, `address`, `address_ar`, `city`, `city_ar`,
`country`, `contact_person`, `email`, `phone` (one or several numbers, free text), `fax`, `tax_number`,
`is_active`, timestamps.

**Added to `company_settings`:** `tax_registration_number varchar(30)` and `purchase_approver_name varchar(120)`,
both seeded by `AddPurchaseOrders` (`100523196` and `Yehia Lotfy`, from the sample; the owner confirms). Both
are read live. There is no settings page yet, so they change through the existing `PUT /api/settings`
(`SettingsWrite`) until one exists.

**`purchase_materials`:** `id`, `item_code` (unique), `name`, `name_ar`, `description`, `default_uom`,
`hs_code varchar(12) null` (6 to 10 digits, dots allowed), `is_active`, timestamps. No link to the sales `materials` table.

**`purchase_orders`:** `id`, `reference varchar(100)`, `po_type` (`Loc`|`Int`), `serial_number`,
`sequence_year`, `version`, `root_purchase_order_id`, `parent_purchase_order_id`, `supplier_id`
(FK restrict), `contact_person` (optional override, empty = the supplier's), `created_by_user_id`, `updated_by_user_id`, `po_date`, `document_language`,
`currency varchar(3)` (`EGP`|`EUR`|`USD`), `payment_term_id` (FK restrict, nullable), `payment_terms_text varchar(300)` (optional custom wording), `tax_percent` (Foreign always 0), `incoterm`, `dispatch_date`, `port_of_arrival`,
`delivery_location`, `acid_number varchar(19)` (manual, Foreign only), `country_of_origin`,
`as_per_type varchar(30)`, `as_per_date`, `as_per_reference varchar(200)`, `notes`, `form_code`, `subtotal`, `tax_percent`, `tax_amount`, `total`, `status`, `idempotency_key`,
review columns, `xmin` concurrency token.
Indexes: unique `(root_purchase_order_id, version)`, partial unique `idempotency_key`, `reference`,
`supplier_id`, `status`, `po_date`, `(sequence_year, serial_number)`.

**`purchase_order_lines`:** `id`, `purchase_order_id` (cascade), `sort_order`, `purchase_material_id` (nullable for free text, FK restrict),
`description varchar(500)` (free-text lines only; linked lines show the catalog name),
`hs_code varchar(12) null` (Foreign POs only; `NULL` on a linked line inherits the material's, empty string = none), `uom`, `quantity numeric(18,3)`, `unit_price numeric(18,4)`,
`amount numeric(18,2)`.

**`purchase_order_line_packaging`** (same shape as `OfferLinePackaging`): `id`, `purchase_order_line_id` (cascade),
`sort_order`, `package_type_id` (FK restrict, existing `PackageType` catalog), `packages int`,
`weight_per_package_kg numeric(18,3)`. A line also has `on_pallets boolean` (prints "ON WOODEN PALLETS").
The line description printed under the material name is built like offers: packaging summary, for example
"PACKED IN DRUMS EACH KG 250", plus the pallets text.

Quantity: when a line has packaging rows, `quantity` is calculated as in offers (kg: `Σ packages × weight_per_package_kg`;
other units as `billedQuantity`), otherwise it is typed. Money: `amount = Round2(quantity × unit_price)`, `subtotal = Σ amount`,
`tax = Round2(subtotal × tax_percent / 100)`, `total = subtotal + tax`, using `MoneyMath.cs`.

**`required_documents`** (master catalog): `id`, `code varchar(50)` unique, `name`, `name_ar`, `sort_order int`,
`is_active`, timestamps. The printed text is `name` (or `name_ar` on an Arabic PO). Seeded by the migration with
these 9 (`code`: `name` / `name_ar`); the owner expects the list to grow long, so the picker searches and the
catalog is editable:
`commercial_invoice`: Commercial Invoice / فاتورة تجارية · `packing_list`: Packing List / قائمة التعبئة ·
`weight_list`: Weight List / قائمة الأوزان · `bill_of_lading`: Bill of Lading / بوليصة الشحن ·
`certificate_of_origin`: Certificate of Origin / شهادة المنشأ · `certificate_of_analysis`: Certificate of Analysis /
شهادة التحليل · `safety_data_sheet`: Safety Data Sheet (SDS) / صحيفة بيانات السلامة ·
`invoice_stamped`: Invoice with your company live stamp & signature / فاتورة مختومة وموقعة من شركتكم ·
`technical_safety_data_sheet`: Technical & Safety data sheet / نشرة البيانات الفنية وبيانات السلامة
(the last two are the sample PO's wording). Arabic wording is a draft for owner approval.

**`payment_terms`** (master catalog): `id`, `code varchar(50)` unique, `name` (the English wording, or the Arabic wording for an Arabic-only term), `name_ar`, `sort_order int`, `is_active`, timestamps. The printed text is `name` on an English PO and `name_ar` on an Arabic PO. Seeded (`code`: `name` / `name_ar`; Arabic wording approved by the owner on 20 Dec):
`cash_against_document`: Cash Against Document / دفع مقابل المستندات · `days_60_bl`: 60 Days from B/L / 60 يوماً من تاريخ بوليصة الشحن ·
`days_90_bl`: 90 Days from B/L / 90 يوماً من تاريخ بوليصة الشحن · `at_sight`: At Sight / عند الاطلاع ·
`lc_60_bl`: L/C 60 Days from B/L / اعتماد مستندي 60 يوماً من تاريخ بوليصة الشحن ·
`bank_transfer_30_days`: تحويل بنكي خلال 30 يوم من تاريخ استلام الخامات (same text in both columns) ·
`bank_transfer_on_receipt`: تحويل بنكي فور استلام الخامات (same text in both columns). A term used on any PO is deactivated, not deleted.
The owner wrote "DAYES"; the plan uses "Days".

**`purchase_order_required_documents`** (replaces the old `required_documents text[]` column):
`purchase_order_id` (FK cascade), `required_document_id` (FK **restrict**), `sort_order`;
primary key `(purchase_order_id, required_document_id)`; index on `required_document_id`.

**Revisions:** version n (n ≥ 2) has `parent_purchase_order_id` = the version it was revised from and the same
`root_purchase_order_id`, `reference`, `serial_number` and `sequence_year` as version 1; `status = Draft`,
`review_status = NotSubmitted`, `content_revision = 1`, review and release columns empty.

### 4.3 Migrations (three, in order)

| Migration | Contents |
| --- | --- |
| `AddDocumentSequences` | 4.1: `document_sequences` and `released_sequence_numbers` keyed by `document_kind`, `sequence_year` column, offer seed, the `release_document_number()` function (handles both tables) and its trigger on `offers` |
| `AddReviewWorkflow` | review columns, `document_reviews`, `Exempt` backfill, `trg_portal_changes_notify` on `document_reviews` |
| `AddPurchaseOrders` | `suppliers`, `purchase_materials`, `required_documents` (with the 9 seed rows), `payment_terms` (with the 7 seed rows), `purchase_orders`, `purchase_order_lines`, `purchase_order_line_packaging`, `purchase_order_required_documents`, the two `company_settings` columns and their seed values, change triggers on the new tables, and the release trigger on `purchase_orders` |

All additive. Triggers reuse the existing `portal_changes_notify()` function. Set `lock_timeout` as the
existing trigger migration does. Back up the database before each release. After a code rollback the old
code ignores the new objects; re-run the seed when redeploying.

### 4.4 Live details

No copies of master data are used for display or printing.

- Offer and PO responses take product, customer and supplier names from the current records.
  `offer_lines.material_code/name/category` stay as columns but are no longer read.
- `GET /{id}/document` builds from current records instead of returning `SnapshotJson`.
- The frontend refreshes open pages on the `customers`, `materials`, `banks`, `catalog`, `suppliers` and
  `purchase_materials` topics.
- A master-data edit never changes `content_revision` or the review state.
- **Override convention.** A field that can be overridden per document stores `NULL` to inherit the live value and
  a value to override it. Used by `purchase_orders.contact_person` (supplier's contact) and
  `purchase_order_lines.hs_code` (the material's HS code). Responses return both the stored override and the
  effective value, so the form can show "inherited" or "overridden". Snapshotting the pre-filled HS code was
  rejected: a corrected material HS code would not reach existing drafts and issued POs, which contradicts the
  live-details rule.
- Required documents are read from the catalog by join; renaming one changes every PO that uses it, in both
  languages.

### 4.5 Endpoints

Errors are ProblemDetails as produced by `ExceptionHandlingMiddleware`: 400 validation, 401, 403 (add a
`ForbiddenException` mapping with a `code`), 404, 409.

**Offers (additions)** — the same six exist under `/api/purchase-orders`:

| Endpoint | Policy | Request → response |
| --- | --- | --- |
| `POST /api/offers/{id}/submit-review` | write | `{ contentRevision }` → 200 detail; 400 incomplete; 409 stale, not latest, wrong state |
| `POST /api/offers/{id}/withdraw-review` | write | `{ contentRevision }` → 200; 409 |
| `POST /api/offers/{id}/review` | `ReviewAct` | `{ decision: "Approve"\|"RequestChanges"\|"Revoke", note?, contentRevision }` → 200; 400 note missing (all but Approve); 403 self-review; 409 |
| `GET /api/offers/{id}/reviews` | any | history for the whole chain, newest first |
| `POST /api/offers/{id}/print` | any | `{ language }` → 200 `{ reviewStatus, released }`; 403 `review.required` (never for Admin) |
| `POST /api/offers/{id}/release` | `AdminOverride` | `{ reason? }` → 200; `DELETE` on the same route withdraws it |

Changed: offer detail and list DTOs gain `reviewStatus`, `contentRevision`, `sequenceYear`, `reviewedByName`,
`reviewedAt`, `reviewNotes`, `submittedByName`, `submittedForReviewAt`, `canPrint`, `canReview`
(`canPrint` and `canReview` are computed per caller and never cached). `GET /api/offers` accepts
`reviewStatus`. `PATCH /api/offers/{id}/status` to `Issued` returns 409 `review.required` unless approved or
exempt. `GET /api/offers/{id}/document` returns 403 `review.required` when the caller may not print.
Locked actions accept `override: true` with an optional `overrideReason` from an Admin (403 from anyone else).
`GET /api/offers/next-sequence?offerType=&issueDate=` previews that year for kind `offer`.

**Purchase orders**

| Endpoint | Notes |
| --- | --- |
| `GET /api/purchase-orders?search&status&reviewStatus&poType&latestOnly&sortBy&sortDir&page&pageSize` | paginated, as offers |
| `GET /{id}`, `GET /{id}/versions` | detail, chain |
| `GET /next-sequence?poType=&poDate=` (kind `purchase_order`) | `{ suggestedSequence, suggestedReference, isFirstDocument }` |
| `POST /calculate` | totals, per-unit quantities, validation errors |
| `POST /` | `Idempotency-Key`; 201; allocates a number of kind `purchase_order` |
| `POST /{id}/revise` | `Idempotency-Key`; 201; only on the latest version and only when `Issued` (409 otherwise; Admin may override, 2.4). Creates version + 1 as `Draft`, `NotSubmitted` with the **same reference and serial** as the source, no number consumed. The issued source is not changed |
| `PUT /{id}` | drafts only; resets review |
| `PATCH /{id}/status` | 409 `review.required` when issuing unapproved |
| `DELETE /{id}` | deletes the chain |

Draft request: `poType, documentLanguage, poDate, supplierId, contactPerson?, currency, paymentTermId, paymentTermsText?, incoterm, dispatchDate,
portOfArrival, deliveryLocation, acidNumber, countryOfOrigin, requiredDocumentIds[], taxPercent (Local only; the server stores 0 on a Foreign PO),
asPerType?, asPerDate?, asPerReference?, notes, parentPurchaseOrderId,
lines[{ purchaseMaterialId?, description, hsCode?, packaging[{ packageTypeId, packages, weightPerPackageKg }], onPallets, uom, quantity?, unitPrice }]`
(`quantity` is ignored when `packaging` is present). Detail responses add `companyTaxRegistrationNumber` and
`approverName` from settings.
`currency` must be `EGP`, `EUR` or `USD` (400 otherwise). On a Local PO the server ignores `acidNumber`, `countryOfOrigin`, `incoterm`, `portOfArrival` and every `hsCode`
and stores null. `hsCode` is validated (6 to 10 digits, dots allowed) when non-empty; omitted or null on a linked
line inherits the material's. `acidNumber` is validated as 19 digits when non-empty. Line responses return
`hsCode` (stored) and `effectiveHsCode`.

**Suppliers:** `GET /api/suppliers` (paged, search), `GET /lookup`, `GET /next-code` (`CodeSequence.cs`),
`GET /{id}`, `POST`, `PUT /{id}`, `DELETE /{id}` (deactivates when referenced).

**PO materials:** `GET /api/purchase-materials` (paged, search), `GET /lookup`, `GET /next-code`, `GET /{id}`,
`POST`, `PUT /{id}`, `DELETE /{id}` (deactivates when used on a PO). Request and response include `hsCode`.

**Payment terms:** `GET /api/payment-terms` (paged, search, `isActive`), `GET /lookup` (active, ordered), `GET /{id}`, `POST` (`CatalogCreate`), `PUT /{id}` (`CatalogEdit`), `DELETE /{id}` (`CatalogDelete`; deactivates when used). Same rules and 409 on a duplicate `code` as required documents.

**Required documents:** `GET /api/required-documents` (paged, search, `isActive`), `GET /lookup` (active only, ordered
by `sortOrder`), `GET /{id}`, `POST` (`CatalogCreate`), `PUT /{id}` (`CatalogEdit`), `DELETE /{id}`
(`CatalogDelete`; deactivates when referenced by any PO, otherwise removes). Fields: `code` (unique, lowercase
letters, digits, underscore), `name`, `nameAr`, `sortOrder`, `isActive`. 409 on a duplicate `code`.

**Review queue:** `GET /api/reviews/queue?type&status&search&page&pageSize` returns offers and POs in one
list (`type, id, reference, partyName, total, currency, version, reviewStatus, submittedByName,
submittedForReviewAt, contentRevision`). `ReviewAct` sees all; Sales sees only their own.
`GET /api/reviews/summary` returns `{ pending, changesRequested, approvedThisMonth }`.

---

## 5. Home screen, navigation and review queue

Move `DashboardPage.tsx` into `features/home/` and compose it from role-aware widgets.

| Role | Order of blocks on `/` |
| --- | --- |
| Sales | Quick actions (New offer, New local PO, New foreign PO) → Needs my attention (changes requested, pending) → Offer KPIs and recent → PO KPIs and recent |
| Reviewer | Pending review (oldest first) → Recently reviewed by me → Recent offers and POs |
| Admin | Quick actions → Pending review → Offer KPIs → PO KPIs → recent |
| Accountant | Offer and PO recent, approved only filter preselected |

Recent lists use an **Offers | Purchase orders** tab so the page does not double in length.

Sidebar groups (`navigation.ts`, `Sidebar.tsx`): Home · Chats · **Sales** (Offers, Customers, Products,
Banks) · **Purchasing** (Purchase orders, Suppliers, Materials, Documents) · **Review** (Queue, with pending count) · **Admin**
(Import, Users, Logs, System status) · Settings.

Review queue `/reviews`:

```
Review queue                                   [All | Offers | POs]  [Pending | Changes | Approved]  [Search]
Reference              Type   Party          Total        Submitted by   Waiting   Status
PO-Int/0402-2026/YL/AA  PO     <supplier>    USD 48,000   <name>         2 h       Pending
```

Cards below `lg`. Opening a row goes to the details page, where the Review card holds Approve and Request
changes (note required for the latter). Do not approve from the list: the document must be
seen. In Arabic the layout mirrors through logical utilities (`ms-`, `me-`, `text-start`); references stay
`dir="ltr"`.

Details pages (offer and PO) get a **Review card**: status badge, who and when, note, history timeline,
role actions. List cards and tables get the badge with reviewer and date in a tooltip; version history shows
each version's review status. An Admin sees **Release without review** and override confirmations. A locked Print button is disabled with visible text, not only a tooltip:
"Awaiting review before printing" / "في انتظار المراجعة قبل الطباعة".

**How review shows.** A reviewed document is marked by its **review state**, never by its reference or serial.
Every version of a document has the same reference; its version number (v1, v2…) and its review state tell the
versions apart in the portal. Version 2 is not reviewed just because version 1 was.

| Review state | Badge (EN / AR) |
| --- | --- |
| `NotSubmitted` | Not submitted / لم تُرسل |
| `PendingReview` | Pending / قيد المراجعة |
| `ChangesRequested` | Changes requested / مطلوب تعديلات |
| `Approved` | Approved / تمت الموافقة |
| `Exempt` | Issued before review / صدر قبل نظام المراجعة |
| Admin-released | Issued without approval / صدر دون موافقة |

The badge, reviewer name and date appear on the details page (Review card), list cards and tables, each row of
version history, and the review queue. The printed PDF carries no review mark (decided 14 Dec): a document can only
be printed once approved or released, so a printout is itself the proof. If the owner later wants a small
"Approved" line on the PDF, it is one extra block and needs no data change.

**PO revisions.** `PurchaseOrderDetailsPage` shows **Revise PO / تعديل / إصدار نسخة معدلة** on the latest `Issued`
version to Sales and Admin. It opens the builder prefilled from that version and saves a new `Draft` version with the
same reference. The version number is shown beside the reference in the PO list, details header, version history
and review queue; the printed PDF shows the reference only. Earlier issued versions stay readable and printable.
A revision appears in the review queue as soon as it is submitted, and nothing about it can be printed or issued
before approval.

The existing `components/builder/ReviewDialog.tsx` is a pre-issue confirmation, not this workflow. Rename it
`ConfirmIssueDialog.tsx` to avoid confusion.

---

## 6. Shared PDF and the PO template

### 6.1 Refactor (behaviour-preserving first)

`DocumentHeader` and `DocumentFooter` already take nothing document-specific, so they stay as they are.

1. New `pdf/shared/DocumentShell.tsx`: the `source` element, portal, header and footer parts, `paginate`,
   `localizeDigits`, font-load re-layout and `dir`/`lang` now inside `OfferDocument.tsx`. It takes body
   units as children, plus `watermark?: string`.
2. `OfferDocument.tsx` renders inside the shell. `document.test.tsx` and `print.test.tsx` pass unchanged.
3. `PrintTarget` becomes `{ kind: "offer", data } | { kind: "purchaseOrder", data }` plus `language`. `usePrintOffer` becomes `usePrintDocument`.
4. `PrintProvider` clears its target on `afterprint` and on route or user change.
5. Generalise `OfferDocumentPreview.tsx` into a preview that takes any document element.
6. The watermark is a preview-only option, added to every page after `paginate`. Printed pages never carry it.

The paginator contract stays: `data-doc-part`, `data-doc-unit`, `data-doc-keep`, `.doc-subrow`,
`.doc-total-row`.

### 6.2 PO blueprint (follows the sample PO in 4.0; same order in EN and AR; AR mirrored)

Same page frame as offers: `DocumentShell`, the existing header and footer, A4, the same fonts and table styling.

| # | Block | Content (English / Arabic) | Local | Foreign |
| - | --- | --- | :-: | :-: |
| 0 | Header (every page) | existing letterhead | ✓ | ✓ |
| 1 | Title | PURCHASE ORDER / أمر شراء | ✓ | ✓ |
| 2 | Left box: supplier | name; Tax registration number / الرقم الضريبي; address; city; country; Tel; Fax (rows without data are hidden; Arabic uses `name_ar`, `address_ar`, `city_ar`) | ✓ | ✓ |
| 3 | Right box: PO facts | rows, in this order, hidden when empty: **Purchase Order No.** {reference} **dated** {date} / أمر شراء رقم … بتاريخ …; **AS PER** {as-per text} **dated** {date}; **Terms of Payment** {payment term name in the PO language, or the custom text} / شروط الدفع; **Dispatch Date :** {date} / تاريخ الشحن; **Terms of Shipment :** {delivery location} (Local) or {Incoterm} {port of arrival} (Foreign) / شروط الشحن; **ACID No. :** and **Country of Origin :** (Foreign only); **TECHNOCOM TAX REGISTRATION NUMBER:** {company number} / الرقم الضريبي لشركة تكنوكوم | ✓ | ✓ |
| 4 | Items table | **Local:** No. · Description · Quantity ({unit}) · Unit Price ({currency} / {unit}) · Total Price ({currency}). **Foreign:** No. · Description · **HS Code** · Quantity · Unit Price · Total Price. "No." is a row number 1, 2, 3 as on offers. Description = material name, then the packaging line under it as on offers (for example "PACKED IN DRUMS EACH KG 250 ON WOODEN PALLETS"). Arabic headings: م · البيان · الكود الجمركي · الكمية · سعر الوحدة · الإجمالي | ✓ | ✓ |
| 5 | Totals | **TOTAL** (quantity per unit, amount); **+ 14% VAT** (Local only, rate from the PO, hidden at 0; never on a Foreign PO); **TOTAL INCLUDING TAXES**; then the amount in words: "Only … ." (`formatAmountInWords`) | ✓ | ✓ |
| 6 | Required documents | underlined heading **Requested shipping documents:** / المستندات المطلوبة للشحن, then a dash list of the selected catalog documents; hidden when none | ✓ | ✓ |
| 7 | Notes | ملاحظات, only when filled | ✓ | ✓ |
| 8 | Approved by | **Approved by** / تمت الموافقة بواسطة and the company-setting name; empty space below for the stamp and signature added on paper | ✓ | ✓ |
| 9 | Footer (every page) | existing letterhead footer | ✓ | ✓ |

Currency and unit headings follow the data (`LE` for EGP in English, `جنيه` in Arabic; `KGS`, `TON`, `UNITS`);
when lines mix units, the unit moves into each quantity cell and the TOTAL row lists one total per unit.
Arabic wording above is a draft for owner approval.

Reuse `formatDocumentMoney`, `formatDocumentNumber`, `formatDocumentDate` (`2026/12/13` in Arabic),
`formatDocumentUom`, `formatDocumentCurrency`. Put `data-latin` on reference, ACID, HS codes, tax numbers, phone and fax numbers, email and
Incoterm so `localizeDigits` leaves them alone. Wide item tables must split across pages with repeated
headings.

---

## 7. Cross-cutting integration

### 7.1 Notifications

Add to `NotificationTypes.cs`, `NotificationAudience.cs`, `features/notifications/types.ts`,
`formatters.ts` (`TYPE_KEYS`, `routeFor`) and both i18n files. Unlisted types are silently dropped on both
sides, so ship the backend first.

| Type (`offer.*` and `purchase_order.*`) | Recipients |
| --- | --- |
| `review_submitted` | Reviewer, Admin |
| `review_approved`, `review_changes_requested`, `review_revoked` | creator and submitter (explicit `RecipientUserIds`, actor removed by the caller) plus Admin; `meta.note` |
| `admin_override` | Reviewer, Admin |
| `purchase_order.created`, `.revised` | Admin, Sales |
| `purchase_order.status_changed`, `.deleted` | Admin, Sales, Accountant |
| `supplier.created`, `supplier.deleted`, `purchase_material.created`, `.deleted`, `required_document.created`, `.deleted` | Admin, Sales, Accountant |
| `purchase_order.revised` (existing row) is sent when a revision draft is created from an issued PO | Admin, Sales |
| existing `job.*` | add Reviewer |

`RecipientUserIds` bypasses both the role table and the actor exclusion in `NotificationAudience.Recipients`,
so build the list carefully.

### 7.2 Audit actions

| Action | Category |
| --- | --- |
| `offer.submitted_for_review`, `offer.review_withdrawn`, `offer.review_approved`, `offer.review_changes_requested`, `offer.review_revoked`, `offer.printed` | `offers` |
| `po.created`, `.updated`, `.revised`, `.status_changed`, `.deleted`, `.document_opened`, `.printed`, and the five review actions | `purchase_orders` (new; map `po` in `CategoryFor`) |
| `offer.admin_override`, `po.admin_override` (metadata: lock, reason) | `offers`, `purchase_orders` |
| `supplier.created`, `.updated`, `.deleted` | `suppliers` (new) |
| `purchase_material.created`, `.updated`, `.deleted` | `purchase_materials` (new) |
| `required_document.created`, `.updated`, `.deleted`, `payment_term.created`, `.updated`, `.deleted` | `required_documents` (new) |

Each needs `All`, `Descriptions`, `[Audit]` on the action (a test fails on unmarked mutating actions) and a
frontend label under `audit.actions` / `audit.categories`. A refused print is recorded with outcome
`failure`. Add entity types `purchase_order`, `supplier`, `purchase_material` and `required_document` to `ExistingRoutesAsync` and `RouteFor` in
`AuditLogsController.cs` and to `features/audit/entityRoute.ts`.

### 7.3 Live events

| Tables | Topic | Frontend refresh |
| --- | --- | --- |
| `offers` (existing) | `offers` | offer details, lists, queue |
| `document_reviews` | `reviews` (new) | queue, sidebar badge, review history |
| `purchase_orders`, `purchase_order_lines` | `purchase_orders` (new) | PO details, lists, queue |
| `suppliers` | `suppliers` (new) | supplier list and picker |
| `purchase_materials` | `purchase_materials` (new) | PO materials list and picker |
| `required_documents`, `purchase_order_required_documents` | `required_documents` (new) | catalog page, PO builder step, PO details |

Update `ChangeTopics.MappedTables` and `TableMap` (the fallback poller reads the same list) and
`LIVE_TOPICS` / `TAGS_BY_TOPIC` in `lib/live/topics.ts`.

### 7.4 Background jobs

No new job type and no queue change. `audit.export` filters by the generic `category`, `action` and
`entityType`, so PO and review rows flow through; verify with a test. Retention services need no change.

### 7.5 Other

Role label `users.role.Reviewer` and hint `users.roleHint.Reviewer` (used by `UserDialog`, `UsersPage`,
`RoleBadge`, `Sidebar`, chat `UserSearch`). Suppliers, PO materials and required documents use the catalog permissions. Suppliers and PO materials get import kinds `suppliers` and `purchase-materials`
(`Import` policy); required documents are entered through the catalog page. In the UI, sales items are
"Products" and purchasing items are "Materials"; in code `Material` keeps meaning a sales product.

---

## 8. Phased execution checklist

Each task names its repo, the **subagent** and **skills** to load, files, steps and the check that closes it.
`BE check` = `dotnet build` and `dotnet test "Sales Portal.slnx"`. `FE check` = `pnpm typecheck`,
`pnpm test`, `pnpm build`.

### Phase 0 — Foundations (part [A] ships before 31 Dec)

- [x] **P0-BE-01 [A]** · Backend · agent `database-architect` · skills `senior-backend`
  - Files: `domain/Models/Offer.cs`, new `domain/Enums/DocumentKind.cs`, new `domain/Models/DocumentSequence.cs`, new `domain/Interfaces/IDocumentSequenceStore.cs`, new `infrastructure/Contexts/DocumentSequenceStore.cs`, `infrastructure/Config/OfferConfiguration.cs`, `AppDbContext.cs`, migration `AddDocumentSequences` (includes `released_sequence_numbers` and the release trigger), `api/Program.cs`.
  - Steps: implement 4.1 with `document_kind` on both tables, `AllocateAsync(DocumentKind, year, floor)` and `PeekAsync(DocumentKind, year)`, and the two-table release function (the `purchase_orders` trigger comes in P2-BE-01); `SqlQuery<int>` materialised with `ToListAsync` (do not compose over `INSERT … RETURNING`); register the store.
  - Verify: BE check; a Postgres test (env var above, local database only) seeding legacy rows, running 30 parallel allocations per kind, and deleting an offer chain (directly and through a user or customer delete) to see only the `offer` number reused. The SQL in 4.1 is the reference for the test.
- [x] **P0-BE-02 [A]** · Backend · `fullstack-developer` · `senior-backend`, `clean-code`
  - Files: `core/Calculations/ReferenceRules.cs`, `core/Services/OfferService.cs`, `core/DTOs/OfferDtos/OfferNextSequenceDto.cs`, detail and list DTOs, `tests/ReferenceRulesTests.cs`, `tests/OfferWorkflowTests.cs`, `tests/TestSupport.cs`.
  - Steps: four-prefix regex (`Loc|Int|PO-Loc|PO-Int`) and a parser returning kind, type, sequence, year and initials; `Build` takes `sequenceYear` and never depends on the version; transaction order from 4.1; replace the global `MAX` scan; no allocation for new versions; cross-year rule (2.3), which an Admin can override by taking a number in the new year; `IsFirstOffer` for a fresh install only; preview shows a freed number first.
  - Verify: tests for reset at a new year, **independent offer and PO counters (an offer never moves the PO number and the reverse, in the fake store)**, a revision keeping the identical reference and consuming no number, legacy references, revision in a later year, cross-year rejection, idempotent replay consumes one number, a freed number in the fake store is used before the counter.
- [x] **P0-FE-01 [A]** · Frontend · `typescript-pro` · `react-best-practices`
  - Files: `src/lib/calculations/reference.ts` and test, `features/offers/api.ts`, `builderInit.ts`, `draft.ts`, `types.ts`, `mappers.ts`, `hooks/useBuilderCatalog.ts`, `hooks/useOfferBuilder.ts`.
  - Steps: parse the four prefixes; build from `sequenceYear`; send `issueDate` to `next-sequence` and refresh the preview when the year changes; show the cross-year error on the date field, with an override confirmation for Admin.
  - Verify: FE check; tests for a January date previewing `0001`, a revision keeping `-2026`, and a PO version 2 showing exactly the reference of version 1.
- [x] **P0-BE-03 [A]** · Backend · `deployment-engineer` · `verification`
  - Files: `docs/API.md`, `docs/DEPLOYMENT.md`.
  - Steps: document in `docs/API.md` that numbering is per `document_kind` and year, the four prefixes and that every version keeps its reference, and that offers and POs do not share numbers; back up; set `Database__AutoMigrate=true`; release backend then frontend; check the `offer` rows of `document_sequences` against the latest offer number.
  - Verify: `GET /api/offers/next-sequence?offerType=Loc&issueDate=2027-01-01` returns 1; a 2026 date returns the previous maximum + 1; `docs/API.md` describes separate offer and PO counters.
- [x] **P0-BE-04** · Backend · `security-auditor` · `senior-security`
  - Files: `domain/Enums/UserRole.cs`, `api/Authorization/Policies.cs`, `core/Notifications/NotificationAudience.cs`, `core/Exceptions/` (new `ForbiddenException`), `api/Middleware/ExceptionHandlingMiddleware.cs`, `tests/RoleAuthorizationTests.cs`, `tests/UserServiceTests.cs`, `docs/API.md`.
  - Steps: add `Reviewer = 3`; new policies from section 3; Reviewer in `job.*`.
  - Verify: BE check; every endpoint tested for all four roles.
- [x] **P0-FE-02** · Frontend · `frontend-developer` · `react-best-practices`, `a11y-audit`
  - Files: `features/account/permissions.ts` and test, `app/roles.test.tsx`, `features/users/components/RoleBadge.tsx`, `UserDialog.tsx`, `pages/UsersPage.tsx`, `i18n/en.json`, `ar.json`.
  - Steps: add role, permissions and labels.
  - Verify: FE check; a Reviewer can be created and sees no write actions.

### Phase 1 — Offer review and print gate

- [x] **P1-BE-01** · Backend · `database-architect` · `senior-backend`
  - Steps: implement the review columns and `document_reviews` from 4.2; `Exempt` backfill and trigger from 4.3; add the `reviews` topic.
  - Files: new `domain/Enums/ReviewStatus.cs`, `domain/Models/DocumentReview.cs`, `Offer.cs`, configurations, migration `AddReviewWorkflow`, `core/Live/ChangeTopics.cs`, `tests/LiveUpdateTests.cs`.
  - Verify: migration on a copy of local data marks non-drafts `Exempt`.
- [x] **P1-BE-02** · Backend · `backend-architect` then `fullstack-developer` · `senior-architect`, `senior-backend`
  - Files: new `core/Services/ReviewService.cs`, `core/IService/IReviewService.cs`, `core/DTOs/ReviewDtos/`, `OfferService.cs`, `api/Controllers/OffersController.cs`, new `ReviewsController.cs`.
  - Steps: one state machine shared by offers and POs; submit reuses the issue validation (`ValidateForIssueAsync`); invalidation, `content_revision`, xmin conflicts, print refused until approved or released (never for Admin), self-review rule, issue gate, print endpoint, queue and summary; `UserService.DeleteAsync` refuses (409) when the user has documents, unless an Admin forces it.
  - Verify: new `tests/ReviewWorkflowTests.cs` covering every transition, stale approval (409), edit after approval, each role against print.
- [x] **P1-BE-03** · Backend · `fullstack-developer` · `senior-backend`
  - Steps: add the offer review types (7.1) and review and print actions (7.2); put `[Audit]` or `[NoAudit]` on every new mutating action.
  - Files: `NotificationTypes.cs`, `NotificationAudience.cs`, `AuditActions.cs`, controllers; notification and audit tests.
  - Verify: BE check, recipients asserted per 7.1.
- [x] **P1-FE-01** · Frontend · `frontend-developer` · `frontend-design`, `impeccable`, `emil-design-eng`
  - Files: new `features/reviews/` (`api.ts`, `types.ts`, `components/ReviewCard.tsx`, `ReviewBadge.tsx`, `ReviewTimeline.tsx`, `ReviewActionDialog.tsx`), `pages/OfferDetailsPage.tsx`, `components/OfferCard.tsx`, `VersionHistory.tsx`, `lib/live/topics.ts`, i18n.
  - Steps: Review card and badges; live refresh; move the details header actions into their own component (the page is 486 lines).
  - Verify: FE check; approving in one browser unlocks Print in another without reload.
- [x] **P1-FE-02** · Frontend · `fullstack-developer` · `react-best-practices`, `webapp-testing`
  - Files: `pdf/PrintProvider.tsx`, `OfferDetailsPage.tsx`, `components/builder/BuilderWorkspace.tsx`, `ReviewDialog.tsx` (rename), `pdf/print.test.tsx`.
  - Steps: print only through the print endpoint, using current records; remove the builder print button for every role; "Submit for review" replaces "Issue" for Sales; clear the print target (6.1.4); watermarked on-screen preview for unapproved documents, no print from it.
  - Verify: tests that only an Admin can reach `window.print` for unapproved or pending documents (unreleased), and nobody for unsaved ones, including Ctrl+P after an earlier print.
- [x] **P1-FE-03** · Frontend · `frontend-developer` · `react-best-practices`
  - Steps: add the offer review types with routes and both languages; add the new audit action labels.
  - Files: `features/notifications/types.ts`, `formatters.ts`, `features/audit/` labels, i18n.
  - Verify: FE check, both languages render every new type.
- [x] **P1-BE-04** · Both · `code-reviewer`, `security-auditor` · `code-reviewer`, `senior-security`
  - Files: none planned; fixes go into the files the findings name. Log results in 9.4.
  - Steps: review Phase 1 diffs for bypasses before release.
  - Verify: findings fixed or recorded in the log.

- [x] **P1-BE-05** · Backend · `fullstack-developer` · `senior-backend`, `senior-security`
  - Files: `api/Authorization/Policies.cs`, `core/Services/ReviewService.cs`, `OfferService.cs`, `UserService.cs`, `api/Controllers/OffersController.cs`, `UsersController.cs`, `core/Audit/AuditActions.cs`, `tests/ReviewWorkflowTests.cs`.
  - Steps: implement 2.4: release endpoint, `override` flag on locked actions, audit and notification. PO services do the same in P2-BE-04.
  - Verify: each lock in 2.4 is passed by Admin and refused (403) for every other role; each override leaves an audit entry.
- [x] **P1-FE-04** · Frontend · `frontend-developer` · `react-best-practices`, `webapp-testing`
  - Files: `features/reviews/components/ReviewCard.tsx`, new `features/reviews/components/OverrideDialog.tsx`, `features/offers/pages/OfferDetailsPage.tsx`, `features/account/permissions.ts`, `features/users/pages/UsersPage.tsx`, `i18n/en.json`, `ar.json`.
  - Steps: override confirmations, release button, "Issued without approval" badge.
  - Verify: FE check; an Admin releases, Sales prints, an edit locks it again.
- [x] **P1-BE-06** · Backend · `fullstack-developer` · `senior-backend`
  - Files: `core/Services/OfferService.cs`, `OfferDocumentBuilder.cs`, `tests/OfferWorkflowTests.cs`.
  - Steps: implement 4.4 for offers.
  - Verify: renaming a customer or product changes the offer detail and `/document` response at once.
- [x] **P1-FE-05** · Frontend · `frontend-developer` · `react-best-practices`
  - Files: `features/offers/hooks/useOfferDetails.ts`, `useOffers.ts`, `draft.ts`, `document.ts`.
  - Steps: prefer current names over stored ones and subscribe to the topics in 4.4.
  - Verify: FE check; an open offer updates after a rename in another tab.

### Phase 2 — Purchase orders backend

- [ ] **P2-BE-01** · Backend · `database-architect` · `senior-backend`
  - Steps: create the entities, configurations, indexes and triggers from 4.2 and 4.3, including the seeded `required_documents` and `payment_terms` and the `purchase_orders` release trigger (the function already exists from P0-BE-01); suppliers, PO materials and required documents are restricted from cascade delete.
  - Files: new `domain/Models/Supplier.cs`, `PurchaseMaterial.cs`, `RequiredDocument.cs`, `PaymentTerm.cs`, `PurchaseOrder.cs`, `PurchaseOrderLine.cs`, `PurchaseOrderRequiredDocument.cs`, `PurchaseOrderLinePackaging.cs`, `domain/Enums/PurchaseOrderStatus.cs`, `domain/Models/CompanySettings.cs`, `infrastructure/Config/` (eight), `AppDbContext.cs`, migration `AddPurchaseOrders`.
  - Verify: migration applies and reverts on a local database; the 9 documents, the 7 payment terms and the two company settings are seeded; deleting a PO chain (all versions) releases one `purchase_order` number and no `offer` number.
- [ ] **P2-BE-02** · Backend · `fullstack-developer` · `senior-backend`, `clean-code`
  - Steps: CRUD, search, lookup, next code and deactivation as in 4.5, with the catalog policies from section 3; fields as in 4.2 (several phone numbers, fax, city, tax number).
  - Files: new `core/Services/SupplierService.cs`, `core/IService/ISupplierService.cs`, `core/DTOs/SupplierDtos/`, `api/Controllers/SuppliersController.cs`, `core/Caching/ReferenceDataCache.cs` only if lookups are cached.
  - Verify: `tests/SupplierServiceTests.cs`; referenced suppliers deactivate.
- [ ] **P2-BE-05** · Backend · `fullstack-developer` · `senior-backend` (do before P2-BE-04)
  - Files: new `core/Services/PurchaseMaterialService.cs`, `core/IService/IPurchaseMaterialService.cs`, `core/DTOs/PurchaseMaterialDtos/`, `api/Controllers/PurchaseMaterialsController.cs`.
  - Steps: CRUD, search, lookup, next code and deactivation as in 4.5, with the catalog policies; audit attributes and notifications as in 7; add nullable `hsCode` to the DTOs, `PurchaseMaterialService` and its validation (6 to 10 digits, dots allowed).
  - Verify: `tests/PurchaseMaterialServiceTests.cs`; a material used on a PO deactivates; a bad HS code is refused (400); a good one round-trips.
- [ ] **P2-BE-06** · Backend · `fullstack-developer` · `senior-backend` (after P2-BE-02 and P2-BE-05)
  - Files: `core/Services/Import/ImportKind.cs`, `ImportTemplates.cs`, `ImportRowBuilder.cs`, `core/Services/ImportService.cs`, `api/Controllers/ImportController.cs`, `tests/ImportParsingTests.cs`, `ImportValidationTests.cs`, `ImportCommitTests.cs`.
  - Steps: add kinds `suppliers` and `purchase-materials` (template includes an optional `hs_code` column, validated) with templates, validation, preview and apply; reuse the `import.commit` job; include both in the commit summary and notification.
  - Verify: BE check; each template imports, updates existing codes and reports bad rows, including a bad `hs_code`.
- [ ] **P2-BE-07** · Backend · `fullstack-developer` · `senior-backend` (do before P2-BE-04)
  - Files: new `core/Services/RequiredDocumentService.cs`, `PaymentTermService.cs`, `core/IService/IRequiredDocumentService.cs`, `IPaymentTermService.cs`, `core/DTOs/RequiredDocumentDtos/`, `PaymentTermDtos/`, `api/Controllers/RequiredDocumentsController.cs`, `PaymentTermsController.cs`, `core/Audit/AuditActions.cs`, `core/Notifications/NotificationTypes.cs`, `NotificationAudience.cs`, `core/Live/ChangeTopics.cs`, `api/Controllers/AuditLogsController.cs`.
  - Steps: endpoints in 4.5 for required documents and payment terms under the catalog policies, deactivate instead of delete when referenced, audit actions, notifications and the `required_documents` topic from section 7 (payment terms share it).
  - Verify: `tests/RequiredDocumentServiceTests.cs`, `PaymentTermServiceTests.cs`: Sales and Accountant create, Accountant and Admin edit, duplicate code gives 409, a referenced document or term deactivates, `lookup` returns active rows only, the 7 payment terms seed; `AuditUnitTests` and `LiveUpdateTests` pass.
- [ ] **P2-BE-08** · Backend · `fullstack-developer` · `senior-backend`
  - Files: `domain/Models/CompanySettings.cs`, `infrastructure/Config/` (company settings configuration), `core/DTOs/SettingsDtos/`, `core/Services/SettingsService.cs`, `tests/ReferenceDataTests.cs`.
  - Steps: expose `taxRegistrationNumber` and `purchaseApproverName` in the settings DTOs and `PUT /api/settings` (`SettingsWrite`); the migration seeds both (P2-BE-01).
  - Verify: BE check; Admin can change both, others get 403; the PO detail returns the current values.
- [ ] **P2-BE-03** · Backend · `fullstack-developer` · `senior-backend` 
  - Steps: money rules from 4.2, local/foreign rules from 2.2 (Local PO drops ACID, HS codes and import fields), ACID and HS validation, effective HS code (4.4), line quantity from packaging rows (as offers) and per-unit totals, payment term from the catalog or optional custom text, currency limited to EGP, EUR and USD, VAT 0 forced on Foreign and defaulting to 14% on Local, document data built from current records (4.4).
  - Files: new `core/Calculations/PurchaseOrderRules.cs`, `core/Services/PurchaseOrderCalculator.cs`, `PurchaseOrderDocumentBuilder.cs`.
  - Verify: tests that a Foreign PO stores 0 VAT, a bad currency is refused, the payment term prints in the PO language, and that rebuild the sample PO exactly (4.0: 20,000 + 210 kg, 2,728,350.00, 381,969.00, 3,110,319.00), rounding, per-unit quantities, ACID (19 digits) and HS rules, effective HS code (inherit, override, empty), local omitting import fields.
- [ ] **P2-BE-04** · Backend · `fullstack-developer` · `senior-backend`, `senior-architect`
  - Files: new `core/Services/PurchaseOrderService.cs` (split by concern; `OfferService.cs` at 1,252 lines is the pattern to avoid), `IPurchaseOrderService.cs`, `core/DTOs/PurchaseOrderDtos/`, `api/Controllers/PurchaseOrdersController.cs`, `ReviewService.cs`.
  - Steps: endpoints in 4.5; sequence of kind `purchase_order`; idempotency; required documents through the join table; `revise` from an `Issued` latest version creating a `Draft`, `NotSubmitted` version with the same reference as the source and no new number; review, print and issue gates apply to every version.
  - Verify: `tests/PurchaseOrderWorkflowTests.cs`; **offer and PO counters are independent** (creating a PO leaves the next offer number unchanged and the reverse); revising an `Issued` PO gives a version 2 with exactly the same reference, serial and year and consumes no number; the revision cannot be printed or issued until approved (403 and 409 `review.required`) and the issued version is unchanged and still printable; revising a non-latest or `Draft` version is refused; `UserService` refuses to delete users with POs.

### Phase 3 — Backend integrations

- [ ] **P3-BE-01** · Backend · `fullstack-developer` · `senior-backend` — notifications for POs and suppliers (7.1).
  - Files: `core/Notifications/NotificationTypes.cs`, `NotificationAudience.cs`, `core/Services/PurchaseOrderService.cs`, `SupplierService.cs`, `ReviewService.cs`.
  - Steps: add every type in 7.1 (suppliers, PO materials, required documents, POs, revisions) and publish it after the save commits.
  - Verify: `NotificationEmissionTests.cs`.
- [ ] **P3-BE-02** · Backend · `fullstack-developer` · `senior-backend` — audit actions, categories, entity routes (7.2).
  - Files: `core/Audit/AuditActions.cs`, `api/Controllers/PurchaseOrdersController.cs`, `SuppliersController.cs`, `AuditLogsController.cs`.
  - Steps: add codes, descriptions, categories and attributes; extend `ExistingRoutesAsync` and `RouteFor`.
  - Verify: `AuditUnitTests.cs`, `AuditExportJobHandlerTests.cs` with PO rows.
- [ ] **P3-BE-03** · Backend · `fullstack-developer` · `senior-backend` — `ChangeTopics.cs` for the new tables.
  - Files: `core/Live/ChangeTopics.cs`, `tests/LiveUpdateTests.cs`.
  - Steps: add the tables and topics in 7.3 to `MappedTables` and `TableMap`.
  - Verify: `LiveUpdateTests.cs`.
- [ ] **P3-BE-04** · Backend · `api-documenter` · `verification` — `docs/API.md` (roles table, new endpoints, numbering).
  - Files: `docs/API.md`.
  - Steps: update the roles table, add the new endpoints (including `/api/required-documents` and PO `revise`), the separate offer and PO numbering and that revisions keep the reference.
  - Verify: every route in the controllers appears.
- [ ] **P3-BE-05** · Backend · `architect-reviewer` · `code-reviewer`, `ponytail-review` — review Phases 2 and 3, then release the backend.
  - Files: none planned; fixes go into the files the findings name.
  - Steps: review the diffs, fix findings, back up the database, release.
  - Verify: BE check passes; production `GET /api/purchase-orders` returns 200 after release.

### Phase 4 — Frontend core and home

- [ ] **P4-FE-01** · Frontend · `ui-ux-designer` · `dashboard-design`, `ui-ux-pro-max`, `frontend-design`
  - Files: none in the repo; mock-ups go to the owner for review.
  - Steps: agree home and queue layouts (section 5) in EN and AR at phone and desktop width, using existing tokens in `src/index.css`.
  - Verify: screenshots approved by the owner before P4-FE-03.
- [ ] **P4-FE-02** · Frontend · `typescript-pro` · `react-best-practices`
  - Steps: typed API clients for 4.5, mappers, live calculations and the three new topics with their tags.
  - Files: new `features/purchase-orders/{api,types,mappers,calculations}.ts`, `features/suppliers/{api,types}.ts`, `lib/live/topics.ts`, `src/mock/` if the mock transport is still used by tests.
  - Verify: FE check, calculation tests matching backend fixtures.
- [ ] **P4-FE-03** · Frontend · `frontend-developer` · `frontend-design`, `impeccable`, `ui-design-system`
  - Steps: move the dashboard into `features/home/`, build the role blocks and sidebar groups in section 5.
  - Files: new `features/home/`, `features/offers/pages/DashboardPage.tsx` and test (move), `app/router.tsx`, `navigation.ts`, `layout/Sidebar.tsx`, `components/ui/Icon.tsx`, i18n.
  - Verify: `app/App.test.tsx`, `roles.test.tsx`, `aliases.test.tsx` pass; each role sees its layout.
- [ ] **P4-FE-04** · Frontend · `frontend-developer` · `react-best-practices`, `a11y-audit`
  - Steps: queue with filters and cards below `lg`; supplier list, dialog and searchable picker; dialog fields: name, Arabic name, address, city, country, phone numbers, fax, email, tax number, contact person.
  - Files: `features/reviews/pages/ReviewQueuePage.tsx`, `features/suppliers/pages/SuppliersPage.tsx`, `components/SupplierDialog.tsx` (pattern: `features/customers/`), `components/pickers/SupplierPickerModal.tsx` (pattern: `CustomerPickerModal.tsx`).
  - Verify: FE check; keyboard-only and RTL pass.

- [ ] **P4-FE-05** · Frontend · `frontend-developer` · `react-best-practices`, `a11y-audit`
  - Files: new `features/purchase-materials/` (`api.ts`, `types.ts` with `hsCode`, `pages/MaterialsPage.tsx`, `components/MaterialDialog.tsx`), `components/pickers/PurchaseMaterialPickerModal.tsx`, `app/router.tsx`, `navigation.ts`, `lib/live/topics.ts`, `i18n/en.json`, `ar.json`.
  - Steps: list, dialog and picker patterned on `features/products/`; add an optional HS code field (6 to 10 digits, dots allowed) to the dialog, list and picker; leave the sales `MaterialPickerModal.tsx` as it is.
  - Verify: FE check; a new material appears in the PO picker without reload and never among sales products.

- [ ] **P4-FE-07** · Frontend · `frontend-developer` · `react-best-practices`, `a11y-audit`
  - Files: new `features/required-documents/` (`api.ts`, `types.ts`, `pages/RequiredDocumentsPage.tsx`, `components/RequiredDocumentDialog.tsx`), `app/router.tsx` (`/purchase-documents`), `navigation.ts`, `lib/live/topics.ts`, `features/notifications/types.ts`, `formatters.ts`, `features/audit/` labels, `i18n/en.json`, `ar.json`.
  - Steps: list and dialog patterned on `features/customers/`, with search for a long list; Arabic and English names, sort order, active switch; a second tab on the same page for payment terms with the same dialog; under Purchasing in the sidebar; hide write actions by catalog permissions.
  - Verify: FE check; a document added or deactivated in one tab shows in another without reload; RTL and keyboard pass.
- [ ] **P4-FE-06** · Frontend · `frontend-developer` · `react-best-practices`, `webapp-testing`
  - Files: `features/import/types.ts`, `labels.ts`, `components/SourcePicker.tsx`, `PreviewTable.tsx`, `ResultSummary.tsx`, `HistoryTable.tsx`, `src/mock/import.ts`, `importApply.ts`, `i18n/en.json`, `ar.json`.
  - Steps: add the two import kinds to the existing import flow, with the `hs_code` column for PO materials.
  - Verify: FE check; a supplier file and a materials file preview and commit end to end against a local backend.

### Phase 5 — PO builder, list and details

- [ ] **P5-FE-01** · Frontend · `typescript-pro` · `react-best-practices`
  - Steps: draft model, local storage restore, idempotency key and per-step rules; per-line `hsCode` (Foreign only), packaging rows and `onPallets`, `asPer*` fields, `requiredDocumentIds`, and revision drafts prefilled from an issued version.
  - Files: `features/purchase-orders/{draft,draftStorage,stepValidation,builderInit}.ts`, patterned on the offer files; storage key namespaced `technocom.poBuilder.`.
  - Verify: tests for restore, idempotency key, per-step validation (ACID 19 digits, HS format), local/foreign switch dropping ACID, HS codes and import values from the payload, a revision draft carrying the source lines with their HS overrides.
- [ ] **P5-FE-02** · Frontend · `frontend-developer` · `frontend-design`, `emil-design-eng`, `ui-ux-pro-max`
  - Steps: build the five steps; picking a supplier shows its current details, with an optional contact person for this PO; lines are picked from PO materials or typed as free text, each with packaging rows (package type, packages, weight each; reuse the offer builder's packaging editor), an "on wooden pallets" switch and a description tail generated as in the sample, and quantity calculated from packaging; on a Foreign PO each line shows an HS code field filled from the material, editable, with a visible "overridden" state and a reset to the material's value; the ACID number is a manual field in the Import step (Foreign only); the Terms step holds the "As per" fields (type, date, reference), a payment-term select from the catalog with an optional custom-text box, a currency select (EGP, EUR, USD) and, on Local only, a VAT field defaulting to 14%; the Required documents step is a searchable multi-select of active catalog documents (none selected by default, a link to the catalog for users who may add); Sales ends with "Submit for review".
  - Files: `features/purchase-orders/pages/PurchaseOrderBuilderPage.tsx`, `components/builder/` (steps: Supplier, Terms and shipping, Items, Import and documents, Review).
  - Verify: FE check; live totals equal `POST /calculate`.
- [ ] **P5-FE-03** · Frontend · `frontend-developer` · `frontend-design`, `impeccable`
  - Steps: list with status and review filters; details with Review card, versions and gated Print; **Revise PO** action on the latest `Issued` version for Sales and Admin, the version number shown beside the reference in the list, version history and review queue.
  - Files: `pages/PurchaseOrdersListPage.tsx`, `PurchaseOrderDetailsPage.tsx`, `components/PurchaseOrderCard.tsx`, reusing `features/reviews/` and `components/PagedTable.tsx`.
  - Verify: review and print lock behave as for offers; revising an issued PO creates a `Draft` that cannot print until approved, the issued version stays printable, and Revise is hidden from Accountant and Reviewer.

### Phase 6 — Shared PDF and PO document

- [ ] **P6-FE-01** · Frontend · `fullstack-developer` · `senior-frontend`, `clean-code` (**letterhead part blocked by O3**)
  - Steps: follow 6.1 in order, with no visual change to offers; apply O3 once answered.
  - Files: `pdf/shared/DocumentShell.tsx`, `OfferDocument.tsx`, `PrintProvider.tsx`, `OfferDocumentPreview.tsx`.
  - Verify: existing PDF tests unchanged; before and after screenshots of one EN and one AR offer match.
- [ ] **P6-FE-02** · Frontend · `frontend-developer` · `frontend-design`, `taste`
  - Steps: build the blocks in 6.2 inside `DocumentShell`, following the sample PO (4.0): two-box top, items table with packaging lines and the HS Code column on Foreign, totals with amount in words, requested shipping documents, and the Approved by block; each block its own component so v1 feedback can change one block.
  - Files: `pdf/PurchaseOrderDocument.tsx`, `pdf/sections/SupplierBlock.tsx`, `PurchaseItemsTable.tsx`, `ImportDataBlock.tsx`, `RequiredDocuments.tsx`, `pdf/templates/purchaseOrder.{en,ar}.ts`, `features/purchase-orders/document.ts`, `features/settings/types.ts`.
  - Verify: `pdf/purchaseOrderDocument.test.tsx` for local/foreign × EN/AR; HS Code column only on Foreign; a test that reproduces the sample PO's figures and wording; reference prints left to right in Arabic; no documents block when none selected.
- [ ] **P6-FE-03** · Frontend · `debugger` if needed · `webapp-testing`, `design-review`
  - Files: `pdf/document.css`, `pdf/print.css` and the PO document files, as defects require.
  - Steps: render all four variants with 1 and 60 lines and long descriptions; print to PDF.
  - Verify: header and footer identical to offers on every page, no orphan rows, totals block not split, owner approves the Arabic wording.

### Phase 7 — Verification and documentation

- [ ] **P7-BOTH-01** · Both · `general` · `webapp-testing`, `verification`
  - Files: this plan (log rows only); fixes go into the files the defects name.
  - Steps: end to end per role: create → submit → request changes → new version → approve → print → issue. Repeat in Arabic.
  - Verify: results recorded in the log.
- [ ] **P7-BOTH-02** · Both · `security-auditor`, `performance-optimizer` · `senior-security`
  - Files: `BE:sales_portal.tests/RoleAuthorizationTests.cs`; query or index fixes in `infrastructure/Config/` if needed.
  - Verify: BE check and FE check pass; every new endpoint is covered for four roles.
  - Steps: authorization sweep; check queue and list query plans.
- [ ] **P7-BOTH-03** · Both · `documentation-expert` · `unslop`
  - Steps: bring the listed documents in line with the shipped behaviour.
  - Verify: each rule in sections 2 and 3 matches the docs and the running code.
  - Files: `FE:AGENTS.md` (numbering and review rules are outdated there), `BE:docs/API.md`, `docs/DEPLOYMENT.md`, both permission matrices' comments.
- [ ] **P7-BOTH-04** · Both · `deployment-engineer` (backend), `deployment-expert` (frontend) · `vercel-cli`, `deployments-cicd`, `env-vars`
  - Files: `BE:docs/DEPLOYMENT.md`, `FE:vercel.json` (read only).
  - Verify: in production, each role signs in, a new number is correct and a Sales print of an unapproved document is refused.
  - Steps: release backend then frontend; `vercel.json` disables Git auto-deploy, so deploy the frontend explicitly.

### 8.1 Skills and subagents at a glance

The mapping is based on the names and descriptions in your list; the skill files themselves were not read.

| Use for | Subagents | Skills |
| --- | --- | --- |
| Finding code before a task | `explore` | – |
| Splitting a task further, long sessions | `task-decomposition-expert`, `context-manager` | – |
| Schema and migrations | `database-architect` (local database only) | `senior-backend` |
| Backend design and code | `backend-architect` (design only), `fullstack-developer` | `senior-architect`, `senior-backend`, `clean-code` |
| Frontend code | `frontend-developer`, `typescript-pro` | `senior-frontend`, `react-best-practices` |
| Screen design | `ui-ux-designer` | `frontend-design`, `dashboard-design`, `ui-design-system`, `ui-ux-pro-max`, `impeccable`, `emil-design-eng`, `taste`, `oil-ui`, `superdesign` |
| Testing and review | `code-reviewer`, `architect-reviewer`, `debugger`, `error-detective` (production logs only) | `webapp-testing`, `verification`, `code-reviewer`, `design-review`, `a11y-audit`, `ponytail-review`, `ponytail-audit`, `ponytail-debt` |
| Security | `security-auditor` | `senior-security`, `client-side-security` |
| Docs and release | `documentation-expert`, `api-documenter`, `deployment-engineer`, `deployment-expert`, `devops-engineer` | `unslop`, `senior-devops`, `vercel-cli`, `deployments-cicd`, `domains`, `env-vars` |

Pick one or two design skills per task; loading all of them gives conflicting direction.

**Do not use for this update.** The backend is .NET on MonsterASP, so these Vercel and AI skills do not apply,
even where the name matches a need: `queues`, `workflow`, `auth`, `daemons`, `create-a-backend`, `bootstrap`,
`ai-sdk`, `ai-gateway`, `build-agents`, `eve`, `chat-sdk`, the `vercel-*` runtime skills (functions,
services, sandbox, storage, flags, firewall, and so on) and the agent `ai-architect`. Use the existing
`BackgroundJob` queue and JWT policies.

---

## 9. Git workflow and handoff protocol

### 9.1 One feature, one branch, in order

Each row is one branch, with the same name in each repo it touches. Work top to bottom.

| # | Branch | Tasks | Notes |
| - | --- | --- | --- |
| 1 | `feat/yearly-sequence` | P0-BE-01, P0-BE-02, P0-FE-01, P0-BE-03 | **Live before 1 Jan 2027** |
| 2 | `feat/live-details` | P1-BE-06, P1-FE-05 | |
| 3 | `feat/offer-review` | P0-BE-04, P0-FE-02, P1-BE-01 to P1-BE-05, P1-FE-01 to P1-FE-04 | Release backend and frontend the same day |
| 4 | `feat/home-and-review-queue` | P4-FE-01, P4-FE-03, P4-FE-04 (queue part) | Offer content only |
| 5 | `feat/shared-document-layout` | P6-FE-01 | O3 |
| 6 | `feat/purchasing-catalogs` (was `feat/suppliers-and-po-materials`) | P2-BE-01, P2-BE-02, P2-BE-05, P2-BE-07, P3 (supplier, material and required-document parts), P4-FE-02 and P4-FE-04 (supplier parts), P4-FE-05, P4-FE-07 | Suppliers, PO materials with HS code, required documents catalog |
| 7 | `feat/file-imports` | P2-BE-06, P4-FE-06 | Includes `hs_code` column |
| 8 | `feat/purchase-orders` | P2-BE-03, P2-BE-04, P2-BE-08, rest of P3, P4-FE-02, PO blocks of P4-FE-03, P5, P6-FE-02, P6-FE-03 | Includes PO revisions (same reference). After it ships, expect refinements from the business team (section 1) |
| 9 | `feat/release-verification` | P7 | Full regression |

**Gate: do not create the next branch until all of these are true for the current one.**

1. BE check and FE check pass.
2. The owner has tested the feature locally and said it passes.
3. Its pull requests are **merged** into `master` in every repo it touched.
4. The log (9.4) has a row with the merge commit and the owner's test result.

Check the pull request state before branching, then create the branch from the updated `master`. If the gate is
not met, stop and tell the owner. Only the owner may grant an exception. A task split across rows is ticked
when its last part is done; log each part.

- Never push to `master`; open a PR. A merge to the backend `master` deploys, so testing comes before merging.
  Backend merges first.
- One task, one small commit; commit message starts with the Task ID.
- Build and test before every commit. Never run migrations or tests against a shared or remote database.
  Never commit `.env`.
- The development shell has no Unix utilities (`head`, `tail`, `grep`, `sed` and so on); do not pipe to them
  (`FE:AGENTS.md`). If a command fails twice the same way, stop and report it.

### 9.2 Rules for every agent session

1. Read sections 1, 2, 9.1 and the log below, then only the files your task names. Confirm the 9.1 gate before branching.
2. Do not start a task blocked by an open item (2.3). Ask the owner.
3. Do not change a decision in 2.1 or 2.3.
4. When done: tick the box, add a log row (commit SHA, repo, date, test results), record deviations,
   blockers and schema notes, and state the **exact next Task ID**.
5. A task is not done until its verify line has passed. Say what was not run.

### 9.3 Sign-off

| Date | Questions answered | Decisions changed |
| --- | --- | --- |
| 20 Dec 2026 (rev. 6) | O1 and O2 answered; Arabic payment terms approved; custom payment text kept; form code left blank; coding not yet approved, owner reviewing rev. 6 | Currencies EGP, EUR, USD on both PO types; no VAT on Foreign POs, Local 14% editable; payment terms become a catalog with 7 seeded terms (5 English with Arabic translation, 2 Arabic-only), usable on Local and Foreign |
| 16 Dec 2026 (rev. 5) | Sample PO analysed; O3, O4, O5 closed; O6 to O8 and document wording answered | No `REV` marker (serial unchanged across versions); HS Code column on Foreign; letterhead stays fixed; "Approved by Yehia Lotfy" block from a company setting; No. column is a row number; first PO number chosen by the owner; 9 seeded documents; PO design follows the sample |
| 16 Dec 2026 (rev. 4) | O4 clarified, O5 deferred | Superseded by rev. 5 |
| 15 Dec 2026 (rev. 3) | Stakeholder feedback on purchasing | Separate offer and PO counters (reverses the shared counter); review re-affirmed for offers and every PO version; HS code on materials and per PO line; ACID kept manual per Foreign PO; required documents become a catalog; issued POs can be revised (the `REV` prefix was dropped in rev. 5); new open items O4 and O5 (REV part superseded by rev. 5) |
| 14 Dec 2026 | All in 2.3, asked one by one | Differs from the first draft: all numbers reused; no Reject state; old versions printable; Sales deletes any PO; free-text PO lines; imports now; no default documents |

### 9.4 Progress and handoff log

| Date | Task ID | Repo | Commit | Tests | Notes, deviations, blockers | Next Task ID |
| --- | --- | --- | --- | --- | --- | --- |
| 2026-12-13 | plan | both | – | SQL in 4.1 checked on PostgreSQL 16; no code run | First draft | – |
| 2026-12-14 | plan | both | – | Number reuse SQL checked on PostgreSQL 16; no code run | Owner decisions in 2.3; numbers reused; no print before approval; separate PO materials | P0-BE-01 |
| 2026-12-14 | plan | both | – | Documents only | Owner answered each question; O1 and O2 left open; added P2-BE-06 and P4-FE-06 | P0-BE-01 |
| 2026-12-15 | plan | both | – | Documents only | Live details; Admin override; one branch per feature with a test-and-merge gate; new tasks P1-BE-05, P1-BE-06, P1-FE-04, P1-FE-05 | P0-BE-01 |
| 2026-12-15 | plan (rev. 3) | both | – | Revised 4.1 SQL run on PostgreSQL 16 (separate counters, release with REV handling, superseded by rev. 5, parallel allocation); no code run | Stakeholder feedback applied; changed P0-BE-01, P0-BE-02, P0-BE-03, P0-FE-01, P2-BE-01 to P2-BE-06, P2-BE-04, P3-BE-01, P3-BE-04, P4-FE-05, P4-FE-06, P5-FE-01 to P5-FE-03, P6-FE-02; added P2-BE-07, P4-FE-07; branch 6 renamed `feat/purchasing-catalogs`; open O4, O5 | P0-BE-01 |
| 2026-12-16 | plan (rev. 4) | both | – | Documents only | superseded by rev. 5; changed 2.3, 2.2, 5, 6.2, P2-BE-04, P6-FE-02, 9.1 | P0-BE-01 |
| 2026-12-16 | plan (rev. 5) | both | – | Plan SQL re-run on PostgreSQL 16 without `REV`; no code run | Sample PO 0406/2026 analysed (new 4.0); `REV` removed; HS Code column; Approved-by block; company tax number and approver name settings; line packaging; 9 seeded documents; closed O3 to O5; added P2-BE-08; changed 2.1, 2.2, 2.3, 4.1, 4.2, 4.3, 4.5, 5, 6.2, P0-BE-02, P0-BE-03, P0-FE-01, P2-BE-01 to P2-BE-04, P4-FE-04, P4-FE-07, P5-FE-01 to P5-FE-03, P6-FE-02, 9.1 | P0-BE-01 |
| 2026-12-20 | plan (rev. 6) | both | – | Documents only | O1, O2 closed; added `payment_terms` catalog (4.2, 4.3, 4.5, 7.2); changed 2.2, 2.3, 4.0, 6.2, P2-BE-01, P2-BE-03, P2-BE-07, P4-FE-07, P5-FE-02, P6-FE-02, 9.1 | P0-BE-01 |
| 2026-12-22 | P0-BE-01, P0-BE-02, P0-FE-01, P0-BE-03 (docs only) | both | BE `fc31ad4` (PR #45), FE `2f51560` (PR #60); not merged | CI passed on both heads (backend 449 tests); migration SQL checked on PostgreSQL 16 at `1a9005b`; backend not built locally (NuGet blocked); the Postgres concurrency test did not run against a database | Fixed: initials fallback, non-atomic Admin year move, wrong Postgres test assertions, stale restored preview, chosen first number overwritten. Later commits added: sort by sequence year and serial, legacy serial and year kept on new versions, fresh-install detection, year-move guard, and FE alignment of the Admin override with server allocation. P0-BE-03 stays open until the owner backs up, releases and verifies in production (before 1 Jan 2027) | Owner: test, merge backend then frontend, finish P0-BE-03. Then P1-BE-06 (`feat/live-details`) |
| 2026-12-24 | P0-BE-01, P0-BE-02, P0-FE-01 merged and deployed | both | BE merge `b87c3b5` (PR #45), FE merge `cf6432f` (PR #60), 23 Dec | Both CI and deploy runs succeeded; backend `/health` after deploy: Healthy, database Up | Not confirmed: database backup, migration applied in production (`Database__AutoMigrate`), 2027 preview returns 1, owner's test result. `/health` does not show whether the migration ran. P0-BE-03 stays open | Finish P0-BE-03, record the test result, then P1-BE-06 (`feat/live-details`) |
| 2026-12-28 | P1-BE-06, P1-FE-05 (pushed, not merged; boxes left unticked) | both | `feat/live-details`: BE `93b41c8`, FE `708adeb`, 23 Dec; no pull request | FE at `708adeb`: typecheck pass, 748 tests in 123 files pass, build pass. BE: not built or tested here (NuGet blocked), and no CI run without a pull request | Branch 2 was started before the 9.1 gate was met (P0-BE-03 unconfirmed, no owner test result for branch 1); no exception is recorded. To check: the server's offer document now leaves off a deactivated bank account, while the web app chooses the printed banks from its own list; confirm which is intended | Owner: confirm P0-BE-03 and the branch 1 test, then open pull requests for `feat/live-details` |
| 2026-12-28 | P0-BE-03 | backend | `b87c3b5` in production | Owner confirmed on 28 Dec: migration ran and the feature works | Closes branch 1. The database backup and the 2027 preview check were not stated separately. Owner also approved having started branch 2 before this was recorded (exception to 9.1) | – |
| 2026-12-28 | P1-BE-06, P1-FE-05 | both | `feat/live-details`: BE `ad60382` (PR #47), FE `177f16a` (PR #61); not merged | CI passed on both heads; FE locally: typecheck, 751 tests, build | New rule: an issued offer keeps a bank deactivated later (2.3), in both apps; a new version drops it. Offers without a stored selection use the banks in their saved snapshot. A deleted (not deactivated) account still disappears from old offers | Owner: test, merge backend then frontend. Then P0-BE-04 (`feat/offer-review`) |
| 2026-12-28 | P1-BE-06, P1-FE-05 merged | both | BE merge `33dc281` (PR #47; docs PR #46 `e7f4f35`), FE merge `a0bf5bb` (PR #61) | Owner approved merge; CI green on all PRs | Closes branch 2 (`feat/live-details`). Branch 3 (`feat/offer-review`) created from updated `master`/`main` | P0-BE-04 |
| 2026-12-29 | P0-BE-04, P0-FE-02, P1-BE-01 to P1-BE-05, P1-FE-01 to P1-FE-04 | both | `feat/offer-review`: BE `6d2de39`–`974f562`, `f665077` (PR #48); FE `ab85d21`–`b06ed7f` (PR #62); not merged | BE: `dotnet build -c Release` (0 warnings, 0 errors), `dotnet test -c Release` 496/496 passed. FE: `tsc --noEmit`, `vitest run` 769/769 in 125 files passed, `vite build` passed | P1-BE-04 audit passed. Added header Submit/Withdraw on drafts, `/offers/:id/edit` in-place `PUT` draft edits, Step 1 submit when complete, `reviewStatus` list filter, numeric/string role & status normalization, caller `CanPrint` on create/revise, `CanReview` on superseded unapproved issued versions, and force user-delete override audit; removed preview watermark per owner | Owner: restart local BE server, apply `AddReviewWorkflow`, test locally, merge BE PR #48 then FE PR #62. Then P4-FE-01 (`feat/home-and-review-queue`) |
| 2026-12-30 | P1-FE-01 | frontend | `feat/offer-review`: FE `dafd53b` (PR #62); not merged | FE: `tsc --noEmit`, `vitest run` 781/781 in 125 files, `vite build` passed; Chrome CDP screenshots at 320/390/768/1440px EN+AR of the offer card grid | Rebuilt `OfferCard` to the owner-approved 29 Dec anatomy and hierarchy, with short EN/AR card review labels (other screens unchanged), `hover-fine` hover gating, explicit 1-column grid at narrow widths, and permission-gated 44×44 delete that never opens the offer. No backend DTO change or migration needed: the list projection already carries every review and audit field. Not verified: full authenticated Offers page in browser (mock `/jobs` broke the shell, local BE login returned 401); card grid was captured in an isolated harness | Owner: test and merge BE PR #48 then FE PR #62. Then P4-FE-01 (`feat/home-and-review-queue`) |
| 2026-12-30 | P1-FE-01 (label fix) | both | `feat/offer-review`: FE `cf03bfb` (PR #62), BE docs pending on PR #48 | FE: `tsc --noEmit`, `vitest run` 781/781 in 125 files, `vite build` passed | Owner asked to shorten the review badge: `NotSubmitted` is now "Not submitted" / "لم تُرسل" (was "Draft, not submitted" / "مسودة لم تُرسل للمراجعة") and `PendingReview` is "Pending" / "قيد المراجعة" (was "Awaiting review" / "في انتظار المراجعة"). Single `reviews.badges.*` label set used on every screen; duplicate `offers.card.reviewLabels` and unused `compact` removed. Plan section 5 badge table updated. Print lock text "Awaiting review before printing" unchanged | Owner: test and merge BE PR #48 then FE PR #62. Then P4-FE-01 (`feat/home-and-review-queue`) |
