# Demo dataset v2 and the demo loader

Populates a **demo customer stamp** (first target: ACME, `https://spaarke-acme.crm.dynamics.com`) with a coherent,
realistic legal-department story, and removes it again. Data plan D6
(`projects/customer-provisioning-orchestration-r1/notes/data-setup-plan.md`, Tier 4).

| File | Purpose |
|---|---|
| `scripts/Load-DemoSampleData.ps1` | The operator script: load, dry run, reset, redate, files, personas, billing. |
| `scripts/demo-data/demo-records.json` | The dataset (`datasetVersion` 2.2.0). |
| `scripts/demo-data/DemoDataLib.ps1` | Pure functions (table specs, validation, payloads, guard, reset order). No network. Dot-sourced by the loader and the tests. |
| `scripts/demo-data/reference-names.json` | The reference values no seed file carries: choice labels (English) and record types. Taxonomy names and event types are NOT copied here: they are read from the D4 pack (`scripts/seed-data/reference/packs/legal-standard/*.json`) and the event-type seed (`scripts/seed-data/reference/sprk_eventtype_ref.json`) by `Get-DemoSeedReference`, so they cannot drift. |
| `scripts/demo-data/documents/` | The content of the 18 documents, as Markdown (`dc-01.md` ... `dc-18.md`). `-Files` turns each into a .docx. |
| `scripts/demo-data/DemoDocx.ps1` | Markdown to .docx, with no Office and no module. Pure. |
| `scripts/demo-data/DemoBffAuth.ps1` | The operator's browser sign-in to the stamp BFF (PKCE, loopback). |
| `scripts/demo-data/DemoBffClient.ps1` | The stamp BFF calls `-Files`, `-Billing` and a reset make (the Console's own upload and invoice intake routes). |
| `scripts/demo-data/DemoPdf.ps1` | A demo law-firm invoice as a PDF (real text, no module, no Office). Pure. `-Billing` submits it. |
| `tests/scripts/Load-DemoSampleData.Tests.ps1` | Pester 3.4.0 tests. |

This is an **operator** script. It is never a provisioning handler and never runs as part of provisioning.

## Use

Sign in as yourself (`az login`; a service principal is refused, NFR-11). The script never calls `az account set` and
never reads a secret.

```powershell
# 1. See what would happen. Nothing is written. Exit code 1 if anything is missing.
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme -WhatIf

# 2. Load. Safe to run again: rows already loaded are matched and left alone.
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme

# 3. Remove the demo rows (only the ones this script tagged), children first.
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme -Reset -WhatIf
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme -Reset

# 4. Keep the dates current on a demo that has been loaded for a while (see "Keeping the dates current"). A dry run by default.
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme -Redate           # prints the plan, writes nothing
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme -Redate -Apply    # writes

# 5. Give the documents their files (AI summary, search). You sign in once in a browser. See "Documents and files".
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme -Files -WhatIf    # the plan; no sign-in, nothing written
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme -Files

# 6. Give the demo's people their own data (My Work, To Do, Daily Briefing). See "Personas".
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme -Personas -WhatIf # who matches whom, which rows move; nothing written
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme -Personas

# 7. Send the demo invoices through the product's own invoice intake (eBilling). You sign in once. See "eBilling".
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme -Billing -WhatIf  # prerequisites and the plan; no sign-in, nothing sent
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme -Billing
```

`-CustomerId` looks the stamp up in the environment registry (`sprk_dataverseenvironment`, `sprk_customerid`).
`-DataverseUrl https://<org>.crm.dynamics.com` names it directly; the URL is then checked against the same registry.
`-DryRun` is an alias for `-WhatIf`. `-SkipDocuments` / `-SkipCommunications` leave those sections out.

Per-table summary after every run: `Created / Planned / Existing / Skipped / Errors` for a load,
`Deleted / WouldDelete / Kept / Errors` for a reset. The process exit code is 1 when anything was refused, missing or
failed.

### The demo guard

The registry row of the target must be **Environment Type = Demo** and **active**. Otherwise the script refuses.
`-AllowNonDemo` overrides that for a Development, Sandbox, Trial, Partner or Training row, or for "the registry was read
successfully and has no row for this URL", and prints a warning that says which. **A Production row is refused even with
`-AllowNonDemo`.** (The plan says "never on a production customer"; there is no override for it by design.) The ACME
registry row is Demo and active (checked 2026-11-25).

A registry read that **fails** (token, network, permission) stops the script. It is never treated as "no row", because "no
row" is exactly what `-AllowNonDemo` accepts. URLs are compared by host on both sides (case, trailing slash, path, scheme and
port do not matter), a registry value too malformed to read still counts as a match when it mentions the target host, a
Production row that names the URL wins over a Demo row for the same URL (also when `-CustomerId` picked the Demo one), and two
active rows for one URL are an error.

### What is checked before anything is written

Every value the dataset refers to is resolved on the target first: taxonomy rows **by name**
(`sprk_mattertype_ref`, `sprk_practicearea_ref`, `sprk_projecttype_ref`, `sprk_contacttype_ref`,
`sprk_organizationtype_ref`, active rows only, ambiguity is an error), event types by `sprk_eventtypecode`, record types
by `sprk_recordlogicalname`, choice labels from the column metadata, every column the script writes, every lookup
navigation property, and the owner team. **Every missing value is listed**, then the script stops (under `-WhatIf` it
still prints the full plan using placeholders, so you can read what would be created). A half-loaded story with
dangling references is never created.

## The tag (why reset is safe)

Every row the loader creates carries the standard column **`importsequencenumber` = 2026112501**. Reset deletes
`importsequencenumber eq 2026112501` and nothing else.

Why this column: it exists on every table, is writable on create, is filterable, is on no form, and nothing in Spaarke
uses it, so no user edits it by accident and no product code reads it. The alternative, a `[DEMO]` name prefix, can be
renamed away (orphaning the row), clutters every grid, and does not work on contacts (computed full name). The tag is
independent of the natural key, so a user can rename a demo matter and reset still removes it; a user's own matter that
happens to share a name is never touched.

Reset also checks relationships. All Spaarke lookups are RemoveLink, so deleting a tagged matter would silently detach
an **untagged** event someone filed under it, and a cascade-delete relationship (a note or an activity regarding a contact)
would silently delete the child. Reset therefore checks **every** 1:N relationship into the table (system tables included;
only created/modified-by and owner columns are skipped) and every many-to-many association, and **keeps** a tagged row while
any row this reset does not delete still points at it:

- a referencing row blocks unless it is a tagged row that this run has deleted (or, under `-WhatIf`, would delete). Children
  are deleted before parents, so a parent is checked after its demo children are gone; a demo child that is itself kept
  keeps its parent too;
- a many-to-many association blocks unless the other side is also a tagged demo row;
- a relationship that cannot be read keeps every row of that table (**fails closed**) and is listed, and so does a metadata read
  that returns no 1:N relationship at all (every table has some, so none means the operator cannot see them). The only
  exception is an explicit allow-list of two platform tables that the platform refuses to retrieve for anyone
  (`RetrieveMultiple ... does not support entities of type`): `postrole` and `subscriptionmanuallytrackedobject`. They hold
  plumbing a user never files; they are noted, not treated as failures. Any other table that answers that error is
  Unchecked. **`postregarding` is deliberately not on the list.** It answers the same error, but it is the only route from a
  post on a contact or account wall to that row (`post` is not a 1:N relationship of `contact`: checked read-only on ACME,
  2026-11-24), so a post cannot be ruled out. Result: a reset keeps tagged **contacts and organizations** (accounts) and reports
  `postregarding.regardingobjectid` as unreadable. Delete those rows by hand once you have looked at their wall, or lift the
  restriction only with a way to read posts. Matters, projects, events, to-dos, communications and documents are not affected;
- the id lists are queried 20 at a time;
- the summary ends with how many tagged rows were **kept** and what still points at each. The exit code does not change
  (a kept row is the safe outcome).

Re-running a load matches existing rows by **tag + natural key** (matter number, project number, organization name,
contact email, event/to-do/communication/document name). It never adopts or changes an untagged row; if an untagged
row already uses a key, the create is reported as an error.

## Keeping the dates current (`-Redate`)

A load writes every date as an offset from the load day (`-3d`, `+14d 09:30`), so a demo loaded weeks ago shows deadlines in
the past and "upcoming" items that are not. `-Redate` moves the dates forward so the dataset reads as if it were loaded today,
without a reset and reload (demo plan W7).

```powershell
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme -Redate           # dry run: the plan, nothing written
.\scripts\Load-DemoSampleData.ps1 -CustomerId acme -Redate -Apply    # shift the dates
```

- **Dry run by default.** Without `-Apply` it prints, per row, which date columns move and to what, then one line: how many
  rows and date values, and the shift in days. `-Apply -WhatIf` is still a dry run. `-Redate` cannot be combined with `-Reset`;
  `-Apply` is only for `-Redate`.
- **Same guard as a load.** The target's registry row must be an active Demo stamp (`Assert-DemoTargetAllowed`, the same call, run
  before anything is read from the target); a Production row is refused even with `-AllowNonDemo`.
- **What it touches.** Only rows carrying the tag (`importsequencenumber = 2026112501`, read with the tag filter) and only the
  date columns the dataset row sets under `dates`, which are the columns the loader wrote (`Dates` in `Get-DemoTableSpecs`):
  matters, projects, events, to-dos and communications (organizations, contacts and documents have no date column). Nothing
  else on the row is written, and an untagged row is never read for a shift or patched. The update is a PATCH with
  `If-Match: *`, so a row deleted since it was read is an error, never re-created.
- **Whole days; time of day kept.** Every value moves by the same whole number of days. A date-only column stays date-only, a
  date-time column keeps its time (UTC) exactly.
- **The load day needs no record.** Nothing is stored, and nothing needs to be: a column the loader wrote as offset `N` now
  holds `D + N`, where `D` is the day its dates are currently counted from, so `D = current date - N` and the shift is
  `today (UTC) - D`. That has three consequences. It works on data loaded before this mode existed. It is idempotent by
  construction: after a shift `D` is today, so the next run on the same day finds a shift of 0 and writes nothing, and a
  later day shifts only by the days since the last shift. And each row uses its own `D`, so rows loaded on different days
  (a re-run that completed a partial load) are each brought to today. After a redate every row reads exactly as a fresh load
  today would write it.
- **What it skips, and says so.** A row whose date columns no longer agree on one `D` (someone edited a date), a row whose
  dates are later than a load today would write (nothing is ever moved backwards), a row whose columns are all empty or
  unreadable, and a tagged row no dataset row names (renamed by a user, so its offsets are unknown). A date column a person
  cleared is left empty. A row with a single date column (all 12 to-dos) cannot be told apart from an unedited one: a hand-edited
  date there is moved to what the dataset says.
- **Exit code** is 1 when any PATCH or read failed (a failed row is simply picked up by the next run); skipped rows do not fail it.
- Run it as a System Administrator, as for a load: Dataverse hides rows the operator cannot read, and those would not be shifted
  (the next run, by an administrator, completes them).

## Who owns the rows

Rows are created with `ownerid` = the **default Owner team of the customer's business unit**. The unit is named by the
registry row (`sprk_businessunitname`, falling back to `sprk_name`, the same convention the provisioning handler uses
to create it). Override with `-OwnerBusinessUnitName` / `-OwnerTeamName`; `-OwnerIsOperator` leaves the operator as the
owner (they then see the rows only through their own role). The root unit, "Secure Record" and "Spaarke Ontology
Writer" are refused as owners.

Why a team and not the operator: users of the customer unit hold Basic User roles that read the demo tables at
**Deep** (the unit and its children). Rows owned by the operator, who sits in another unit, would be invisible to the
people the demo is for. Read depth was checked per table on ACME: matter, project, event, to-do, document,
organization and contact read at Deep; `sprk_communication` reads at Basic, so it is visible only because the team
owns the row. Re-check (Security roles > Basic User) if a table's depth changes.

## Personas (`-Personas`)

A demo is shown *as someone*. The Console decides what is "mine" in two ways: My Work lists the rows the user **owns**,
and To Do and the Daily Briefing list the rows **assigned to the user's contact**. The product finds that contact in
two directions: the Daily Briefing and the to-do wizard follow the user's `systemuser.sprk_primarycontact`, while Smart
To Do and invoice approval follow the contact's `contact.sprk_systemuser`. After a load the team owns everything and no
user has a contact, so those screens are empty for everyone.

The dataset's `personas` section names the internal people of the story:

| Key | Contact | Role |
|---|---|---|
| `gc` | Sarah Chen (`ct-chen`) | General Counsel |
| `agc` | Marcus Webb (`ct-webb`) | Associate General Counsel, Commercial |
| `legalops` | Priya Raman (`ct-raman`) | Legal Operations Manager |

`-Personas` (after a load) does three things, each write behind `-WhatIf` / ShouldProcess:

1. **Matches** each persona to ONE enabled human user of the customer's business unit with the same name. Dataverse
   shows a guest with no licence as `# Name`; the `#` is ignored. `-PersonaUser @{ gc = 'someone@contoso.com' }`
   matches by e-mail or UPN instead. No name match, two matches, or one user for two personas: the persona is
   reported and owns nothing. A `-PersonaUser` that matches no user, or two, stops the run before anything is written.
2. **Links** the user to the persona's tagged contact (`sprk_primarycontact`). Two cases are left alone and reported:
   - the user is already linked to another contact. A user found by name is then most likely a real person who shares
     the name, so the persona's rows stay with the team too. A user named with `-PersonaUser` still gets the rows,
     and To Do and the Daily Briefing stay empty for them;
   - another user, in any unit, enabled or not, is already linked to the persona's contact. A contact two users link
     to stands for nobody (To Do resolves the assignee to one user), so nothing is linked or re-owned. Clear that
     user's `Primary Contact`, and the contact's `System User`, first if this user should be the persona.

   Both directions count in these two checks: a user whom another contact names in `System User` is linked to that
   contact, and a contact whose `System User` names someone else is held by them.

   Then it points the contact back at the user (`contact.sprk_systemuser`), so Smart To Do finds the persona too.
   **This also grants approval:** invoice approval (`EligibleApproverResolver`) admits a contact that names a user, so
   the persona user can approve invoices on every matter, project or work assignment whose approver-role field names
   the persona's contact. That is the point for a demo of the approval flow; run `-Personas -WhatIf` first on any
   stamp where that matters.
3. **Re-owns** the tagged rows the dataset already files under that person: matters and projects by
   `links.assignedToInternal`, events and to-dos by `links.assignedTo`, documents by their matter or project. Only a
   row the load's team still owns is re-owned; a row someone gave to another owner is left alone. Communications stay
   with the team: `sprk_communication` is read at Basic depth (see "Who owns the rows"), so one owned by a persona
   would vanish for every other user. Everything else is read at Deep, so the unit still sees every row.

Re-running writes nothing. A reset keeps a persona's contact while a user links to it (the reset never edits an
untagged row), so a reload finds the contact, and the link, again.

Known limits:
- **Notes move with their row.** Re-owning a row is a Dataverse assign, and notes (`annotation`) follow their row's
  owner. The demo rows carry no notes after a load; notes someone added since then become the persona's. No other
  relationship of the five tables cascades on assign (checked on ACME, 2026-11-29).
- **The user must be able to own the rows.** Dataverse refuses to give a row to a user with no Read privilege on its
  table (for example a guest whose only roles come from a team role set to team privileges only). The link is then
  written, each refused row is an `ERROR`, and the run ends with exit 1; give the user a role and run it again.
- **Membership-scoped AI data lags.** The owner is written directly, not through the BFF, so the BFF's membership
  events do not fire. The nightly membership reconciliation catches up, as it does after a load.
- **Documents follow the dataset, not the target.** A document goes to its matter's or project's persona even when
  someone gave that matter to another owner by hand.
- **Names are matched on `fullname`.** An org that shows names as "Last, First" matches nobody (reported, safe); use
  `-PersonaUser`.

**The persona users are real sign-ins.** For a Model 1 stamp they are B2B guests: create the accounts in the demo's
home directory with the personas' names, add them to the intake's `users`, and let H11 invite them (an upgrade run).
Sign-in passwords stay with whoever presents the demo. An external (CIAM) contact persona is not possible yet: stamps
do not accept CIAM tokens until T240d step 2.

## Dataset shape

`demo-records.json` sections, in create order: `organizations`, `contacts`, `matters`, `projects`, `budgets`, `events`,
`todos`, `communications`, `documents` (reset runs the reverse). Counts: 15, 18, 10, 9, 8, 29, 12, 12, 18 (131 rows). Two
more sections are not rows the load writes: `personas` (`-Personas`) and `billing` (the invoices `-Billing` submits).

Each row: `key` (stable id used by `links`), `fields` (literal columns), `dates` (day offsets from the load day, e.g.
`-3d`, `+14d 09:30`), `reference` (taxonomy names and the event type code), `options` (choice labels), `links` (the
`key` of another row). Matters and projects are typed (type + practice area / project type), organizations and contacts
are typed, and events use the product's event types (16 of the 17 appear; the system "To Do" type is used by the to-do
table, not here). Events, to-dos and communications are filed under a matter or a project (the typed lookup plus the
`sprk_regarding*` stamp the product itself writes). A matter has no subtype column, so none is written.

Matter numbers are `MTR-DEMO-001`..`010` and project numbers `PRJ-DEMO-001`..`009`, so they cannot collide with the v1
dataset (`MTR-2026-001`..`005`, `PRJ-2026-001`..`003`).

Taxonomy values are the **D4 pack names exactly** (matter types `Patent` and `Trademark`; project type `Intellectual
Property - Patent` with a plain hyphen). Add a row by adding it to the JSON. A taxonomy name that is not in the pack, or an
event type code that is not in the event-type seed, fails the loader's dataset check and the Pester tests; a new choice
label goes in `reference-names.json` in the same change. Run the tests before committing.

## Documents and files

A load writes document rows as **metadata only** (`sprk_hasfile = false`, no file pointer). `-Files` then gives each
tagged document row its file, the way the Console's upload wizard does it, as **you** (demo environment plan W3):

1. It reads the document's content from `documents/<file>` (the dataset's `file`) and builds a .docx (`DemoDocx.ps1`).
2. `PUT /api/obo/records/{sprk_matter|sprk_project}/{id}/files/<name>.docx`: the BFF uploads it into the container it
   derives from the row's matter or project. The script never names a container.
3. `POST /api/v1/documents/{id}/file`: the BFF checks the file and the row, and writes the storage pointer itself.
4. `POST /api/documents/{id}/analyze`: queues the Document Profile (the AI summary, a background job).
5. `POST /api/ai/rag/send-to-index`: indexes the files for search.

**Sign-in.** The stamp BFF accepts user tokens only from clients its app registration pre-authorizes, and the Azure
CLI is not one of them. Provisioning (H3) pre-authorizes **Spaarke Operator Tools (Demo)**
(`scripts/provisioning/Register-OperatorToolsClient.ps1`) on **Demo** stamps only. `-Files` prints a sign-in URL. Open it
in a browser on the same machine and sign in as yourself; the browser comes back to a listener on `http://localhost`.
The token stays in memory for that run. The script stops if the browser signed in as anyone but your `az` account.

**Only rows you created.** The BFF attaches a file only for the user who created the row, and the load creates the rows
as the operator. So the operator who loaded the data runs `-Files`. Any other row is listed as SKIP with the reason.

**Re-running.** A row that has a file and an index is left alone (DONE). A row whose file is attached but whose
indexing never finished is profiled and indexed again (REINDEX); both calls are idempotent on the server. A name that
already exists in the container (a run that uploaded but stopped before the attach) is uploaded again under a new name.

**Reset.** `-Reset` deletes a document that has a file through the BFF (`DELETE /api/documents/{id}`), which removes
the SharePoint Embedded file as well as the row; it asks you to sign in the first time it meets one. Known limit: that
route does not itself remove the document's search chunks, so a search can still find a reset document's text until the
index is rebuilt.

The eight v1 drafts in `sample-documents/` were rewritten into `documents/` (Meridian Corp as the party, consistent
with the dataset) and removed; they are in git history before this change.

## eBilling (`-Billing`)

Demo environment plan W5, owner decision 3 (2026-11-26: eBilling is part of the demo). Two parts:

**Budgets** are an ordinary tagged section (`budgets`, `sprk_budget`): one open annual budget per matter, except the
Woodgrove and insurance-coverage matters, which have none on purpose. The load writes them, `-Reset` deletes them and
`-Redate` moves their dates, like any other row. They are written directly because the table carries no server-side
rule a direct create would skip (its number is the table's own autonumber, never written here). The BFF's child-record
create refuses the tag column, so a budget made there could not be reset or redated.

**Invoices** are never written by the loader. The `billing` section describes eight invoices from the two outside firms
(Baker & Associates, Whitfield Hartman). `-Billing` turns each into a PDF (`DemoPdf.ps1`, in memory only; the layout
follows the eBilling evaluation set's default template, which the product's invoice reader was measured on) and submits
it, as you, to the stamp BFF's own intake, the way the Console's Submit invoice does:

```
POST /api/finance/{matters|projects}/{id}/invoice-submissions?firmId=<organization id>   (multipart: file, firmInvoiceNumber)
GET  /api/finance/invoice-submissions/{submissionId}                                     (until Accepted, Rejected or Failed)
```

The intake's background job reads the PDF and alone writes the invoice, its lines, the findings and the signals. An
accepted invoice is **In Review**: it shows in the Console's invoice review and counts as Pending Spend on its matter.
`-BillingWaitSeconds` (default 180, 0 = do not wait) is how long the run polls; an invoice still being read is reported
PENDING and the next run shows how it ended.

*Why the upload route and not an e-mail.* The product has no mailbox-to-invoice processor: its e-mail channel is the
Outlook add-in's "submit from this e-mail" route, which needs an existing communication and document. The upload route is
the one a user takes, needs the same sign-in as `-Files`, and runs the whole pipeline.

*What the invoices show.* Most are clean. Three carry what a reviewer looks for: one prints an invoice number that
differs from the one the form gives (the intake holds it with a number-mismatch finding), one uses a task code that is
not in the stamp's UTBMS set (`unknownCode` in the dataset; the preflight checks the target does not have it), and one
has an expense with no code. How many lines of the invoice with the unknown code are flagged depends on the stamp: with
a code the firm's own set does not cover, the product codes the whole invoice against the code sets mapped to the matter's
type and practice area (or its default), so a stamp with no set mapped for that matter type flags more than that one line.
One Pinnacle invoice has block billing, vague narratives and an 11.5-hour paralegal day:
those become findings once a billing Procedure (outside-counsel guidelines) is published on the stamp. Publishing one
goes through the product's AI drafting flow and is not part of this loader (follow-up).

*Before anything is sent* (reads only; a real run stops, a `-WhatIf` reports):
- the operator is a System Administrator on the target. "Already submitted" is a read, and Dataverse hides the rows the
  caller cannot read: an operator who cannot see every submission would send the same invoices again, and the intake cannot
  delete them;
- the system policy `BILL-SYSTEM-SUBMISSION` exists, is on and has a version in force today (seed it with
  `scripts/ebilling/Seed-BillingSystemPolicy.ps1 -CustomerBusinessUnit <unit>`);
- every billing code the invoices print is an active `sprk_billingcode` (the UTBMS set), and the planted unknown code is not;
- the invoice tables exist, the tagged matters and firms are there, and each invoice's firm is still an assigned law firm of
  its matter (otherwise that invoice is SKIP).

Whether the stamp's BFF has the intake (and has eBilling turned on, its invoice file store and its invoice reader set up) is
only known when the first submission is answered: a refusal that means no invoice can succeed stops the run there
(NOT RUN for the rest); a refusal about one invoice is an ERROR for that invoice and the run goes on.

*Re-running.* An invoice already submitted for the same matter, firm and number is never sent again, whoever sent it:
Accepted is DONE, Received or Processing is PENDING, Rejected or Failed is SKIP with the tracking number (look at it in the
Console; to send it again, change its number in the dataset). One exception: a submission that failed so early that the
intake rolled it back keeps no invoice number, so it does not match and the next run sends that invoice again (no invoice
was made by the failed attempt, so nothing is doubled).

*Known limits.*
- **Reset does not remove invoices.** The product has no route that deletes an invoice or a submission, and the loader
  does not write those tables. After `-Billing`, `-Reset` keeps the invoices and, through its kept-parent check, the
  matters and firms they point at (reported as KEPT).
- **Redate does not move invoices.** Their dates come from the PDF at submission time. Budgets move.
- Only the matter/firm pairs in the dataset can be used: the intake accepts a firm only when it is one of the record's
  assigned law firms (the dataset validator checks this).

## Prerequisites on the target stamp

- Event types seeded (data plan D2 / ISS-039) and the taxonomy pack seeded (D4, the `legal-standard` pack of §6). Until
  they are, the loader reports exactly which names are missing and writes nothing.
- The taxonomy names come from the D4 pack files. If a pack changes a name, `demo-records.json` must follow: the loader
  checks the dataset against the pack files first, then resolves each name on the target and does not guess.
- The signed-in operator can create and delete rows in the demo tables and read the registry on the admin environment.
- For `-Billing` only: SpaarkeMaster with the eBilling tables, the UTBMS billing codes, the system policy
  `BILL-SYSTEM-SUBMISSION`, and a stamp BFF built from a master that has the invoice intake, with eBilling turned on and
  its invoice file store and invoice reader configured. The budgets need only the `sprk_budget` table.
- **The operator must be a System Administrator on the target** (directly or through a team). Dataverse silently hides rows the signed-in user cannot read, so a reset run by anyone else would not see an untagged row that points at a demo row and would delete the demo row anyway (silently editing that row). The loader checks this up front (WhoAmI, then the user's roles and the roles of the user's teams): **-Reset refuses** when the role is missing or the roles cannot be read; a load prints a warning.

## Upgrading a stamp that has the v1 data

The v1 script created **untagged** rows, and this loader never touches an untagged row, so v1 rows stay next to the v2 story
until you remove them by hand (model-driven app, or Advanced Find then delete). The v1 rows are:

- 5 contacts: `sarah.mitchell@contoso.com`, `james.chen@fabrikam.com`, `maria.rodriguez@northwindtraders.com`,
  `david.kim@adventureworks.com`, `emily.thompson@woodgrove.com`;
- 5 matters `MTR-2026-001`..`005` and 3 projects `PRJ-2026-001`..`003`;
- 5 events (`Contract Renewal Deadline - Contoso`, `GDPR Audit Preparation Meeting`, `IP License Fee Payment Due`,
  `Board Compliance Report`, `Vendor Risk Assessment - Northwind`);
- 8 documents (`Contoso Supply Agreement v3.2`, `Fabrikam Patent License Agreement`, `Northwind DPA - GDPR Compliant`,
  `Employment Non-Compete Analysis`, `Woodgrove Compliance Checklist 2026`, `Vendor Risk Assessment Template`,
  `Q1 2026 Invoice Summary - Fabrikam`, `Board Meeting Minutes - March 2026`);
- the v1 chart definitions and AI seed rows (product configuration; leave them if H12a/H12b seeded the stamp).

Delete the events and documents first, then the projects and matters, then the contacts. v2 uses different numbers
(`MTR-DEMO-*`, `PRJ-DEMO-*`) and `example.com` emails, so loading v2 first does not collide; it only shows both stories.

## What changed from v1

Removed, on purpose: AI seed data (`Deploy-All-AI-SeedData.ps1`), chart definitions, the SharePoint Embedded file
listing and the AI Search index sync (it pointed at the **production** search service), and `-Force`. AI content and charts
are product configuration seeded per stamp (H12a / H12b), not demo data. To rebuild demo rows: `-Reset`, then load.
The old dataset (generic Contoso rows, no taxonomy, no owner, no tag) is replaced, not extended.

## Tests

```powershell
pwsh -NoProfile -Command "Import-Module Pester -RequiredVersion 3.4.0; Invoke-Pester tests/scripts/Load-DemoSampleData.Tests.ps1"
```

Offline (no Dataverse, no az). Pester 3.4.0 only: the 5.x/6.x modules reject the `Should Be` syntax used here, and a
bare `Should Throw` always fails in 3.4, so every throw test passes the expected message.
