# Design: Spaarke MCP r3 — create, view and update Spaarke records from Copilot

> **Project:** `spaarkeai-mcp-bff-api-r3` ("mcp-r3") · **Status:** DRAFT v0.3 (2026-12-11). Not yet through `/design-to-spec`.
> **v0.3 changes (owner answers 2026-12-11, `notes/decisions.md` D-001):**
> - **Q1:** the user presses Create; confirmed.
> - **Q3:** pre-fill goal is under 15 s, with a progress indicator. It starts when the draft is staged and uses start + status; there is no 50 s exception.
> - **Q4:** the standard form is Number, Title, Description, Type, Practice Area and Assigned To, as a host-neutral `RecordForm` for Copilot, the SPA and other hosts. A REST form route follows, which changes the Q2 recommendation to Path C.
> - **Q5:** updates from a file cover the pre-fill fields for now.
> - **Q9:** Chat without files is accepted.
> **v0.2 changes (owner review 2026-12-11):** creating a record now opens the Create wizard in a Copilot widget, pre-filled from the user's words and an attached file. Updating opens an edit form with the proposed changes and an "Open in Spaarke" link. A Copilot-friendly record form widget is added for viewing and editing. The model never writes; the user presses Create or Save in the widget. The v0.1 generic create, update and allow-list design moves to §13, "Not taken".
> **Author:** the mcp-r2 session, at the owner's request. Background for a new reader: `notes/mcp-getting-started.md`.
> **Worktree:** `C:\code_files\spaarke-wt-spaarkeai-mcp-bff-api-r3`, branch `work/spaarkeai-mcp-bff-api-r3` (from master 75b7978ab2).
> Code facts below were mapped on master 75b7978ab2 on 2026-12-11. `BFF/` = `src/server/api/Sprk.Bff.Api/`; `UIC/` = `src/client/shared/Spaarke.UI.Components/src/`. "Not verified" marks what was not checked.

## 1. Problem and goal

**Problem.** In Copilot Chat and Cowork, a Spaarke user can read most of Spaarke but can't create or change a matter or project. None of the 25 MCP tools does it (`BFF/Api/Mcp/LegalOperations/**`). The Console's Create Matter and Create Project wizards, and their "upload a file and AI fills the form" step, exist only in the Console.

**What the owner wants (2026-12-11):**

1. **Create.**
   - The user says "create a matter" (or project) in one of two ways: with a little information, or with an attached file plus some information.
   - Copilot opens the **same Create wizard** in a widget, **filled in** with what the user gave.
   - An attached file is used **exactly as when the user uploads it in the wizard**: AI reads it to pre-fill the form, and it is saved to the new record as a document.
2. **Update.**
   - The user types information and/or attaches a file, then says "update the matter".
   - The system reads the file and proposes changes.
   - Copilot shows an **edit form** with a standard set of fields for that record type, the proposed changes marked, and a link to **open the record** in Spaarke.
3. **Record form.**
   - A Copilot-friendly record form shows a record's information in a structured, visual way, and lets the user edit it.

**Goal.** Deliver all three in Copilot Chat and Cowork, for matter and project first:
- through the same server paths and rules as the Console;
- running as the signed-in user;
- with every write confirmed by the user in the widget;
- without making Copilot's routing of the existing tools worse.

**Non-goals (v1):**
- Delete.
- Bulk creates or updates.
- Secure-from-creation roots (`?secure=true`).
- Access-control changes.
- Invoices (EB-D-194).
- A second MCP route or connector (owner Q2).
- Dataverse's built-in MCP for end users.
- Work assignments: phase 3; their wizard is more tied to the Console (§2.3).

## 2. What exists today (verified)

### 2.1 The Create wizards are already reusable components

| Wizard | Component | Steps | Submits to |
|---|---|---|---|
| Matter | `UIC/components/CreateMatterWizard/CreateMatterWizard.tsx` (config `:428-470`) on `CreateRecordWizard` → `Wizard/WizardShell` | Associate To (optional) → **Add file(s)** → **Enter Info** → Next Steps (send email, assign counsel, create event) | `POST /api/v1/child-records/sprk_matter` (`CreateMatterWizard/matterService.ts:252-260`) |
| Project | `UIC/components/CreateProjectWizard/CreateProjectWizard.tsx` | Same `CreateRecordWizard` steps | `POST /api/v1/child-records/sprk_project` (`projectService.ts:197`, `:348`); fails closed and never falls back to `Xrm.WebApi` (`:204`, `:233`) |
| Work Assignment | `UIC/components/CreateWorkAssignmentWizard/WorkAssignmentWizardDialog.tsx` | 7 steps | `POST /api/v1/child-records/sprk_workassignment` |

**Data seam: mostly in place.** The wizard takes its services as props:
- `dataService`, an `IDataService` (`UIC/types/serviceInterfaces.ts:56`);
- `uploadService`, an `IUploadService` (`:171`);
- `navigationService`;
- `authenticatedFetch` and `bffBaseUrl`;
- `initialFormValues`, `initialFileRefs` and `initialAssociation`.

The Console's Xrm adapters are built only in `UIC/utils/useWizardPageBootstrap.ts:22-25`.

**Direct Dataverse calls remain inside the components:**
- `CreateMatterWizard.tsx:75` and `:122` (client URL, `/api/data/v9.0`);
- `CreateProjectWizard.tsx:75-77` (a raw `fetch` for the project↔matter `$ref`).

These must sit behind the seam before the wizard can run in a widget. **No BFF-backed `IDataService` exists** (not found).

### 2.2 File pre-fill and file save, as the wizard does them

- **Pre-fill (BFF):**
  - Routes: `POST /api/workspace/matters/pre-fill` (`BFF/Api/Workspace/WorkspaceMatterEndpoints.cs:45`) and `/api/workspace/projects/pre-fill` (`WorkspaceProjectEndpoints.cs:34`).
  - Input: multipart PDF, DOCX or XLSX, up to 10 MB; the services also parse `.eml`. Text is extracted in memory and nothing is stored.
  - Services: `Services/Workspace/MatterPreFillService.AnalyzeFilesAsync` and `ProjectPreFillService`, through `IWorkspacePrefillAi.RunPrefillActionAsync` (`Services/Ai/PublicContracts/IWorkspacePrefillAi.cs`), keyed by the pre-fill Binding.
- **Pre-fill output** (`Api/Workspace/Models/PreFillResponse.cs:13`, `:46`):
  - matter: type name, practice-area name, matter name, summary, attorney, paralegal and outside-counsel names, confidence, `preFilledFields[]`;
  - project: the same with project type, name and description.
  - The client resolves names to lookups by fuzzy match.
- **Pre-fill timing and behaviour (consolidation-r1, 2026-12-11, PR #4146 task 065):**
  - Signatures and shapes are unchanged.
  - The AI cap is **45 s**.
  - A Binding with no Action returns the empty result. Matter carries `ACTION_NOT_CONFIGURED`; project has no reason field (a contract addition if r3 needs one).
  - consolidation-r1 owns both services and Bindings and sends mcp-r3 any change first.
- **File save after create** (`matterService.ts:342-377`): `uploadAndCreateDocuments` uploads each file into the new record's container and creates a `sprk_document` linked to it. RAG indexing is queued server-side, and a file failure becomes a warning, not an error.
- **Staging precedent:**
  - Assistant chat uploads keep the original file in session-scoped Redis: `DocBinaryResource`, 4 h TTL, 50 MB per file (`BFF/Api/Ai/ChatDocumentEndpoints.cs:42`, `:48`, `:187-202`).
  - A wizard can be pre-seeded from that store (`initialFileRefs` via `UIC/components/CreateRecordWizard/useHandoffFileLeg.ts:95`), and a separate route persists a staged file to a record's SPE container (`:165`).
  - **The Console already hands a chat-attached file to the Create wizard.** r3 does the same from Copilot.

### 2.3 Server create and update paths

- **Create:** `RecordCreationService.CreateAsync` (`BFF/Services/RecordCreation/RecordCreationService.cs:147`) is the one create path, behind `POST /api/v1/child-records/{table}` (`BFF/Api/ChildRecordEndpoints.cs:265`, allow-set `:78`).
  - It applies field mapping (`:356`).
  - It checks Create, AppendTo and field security as the caller, then writes app-only and resolves the owner record-first.
- **Per-table rules:** `RecordTableRules` (`BFF/Services/RecordCreation/RecordTableRules.cs`) holds server-owned, writer-only and fixed-after-create columns (`:613`, `:650`, `:673`).
- **Update: no REST route** updates a matter or project; `PATCH /api/v1/child-records/{table}/{id}` re-files only (`ChildRecordEndpoints.cs:287`, `:706`).
  - The only field update is the Console chat's `DataverseUpdateRecordHandler`: an OBO PATCH, with column checks in `ValidateChat` (`BFF/Services/Ai/Handlers/DataverseUpdateRecordHandler.cs:196-222`).
- **Work Assignment wizard:** calls Xrm directly (`CreateWorkAssignmentWizard/src/main.tsx:25-31`, `Xrm.Utility.lookupObjects` in `SelectWorkStep.tsx:9`). That is why it is phase 3.

### 2.4 Record display components

- **No Copilot-usable record form exists:**
  - `src/client/pcf/RecordHeader` is editable but bound to `Xrm.Page` (`index.ts:22`: "no BFF").
  - `src/client/pcf/RecordSection` is read-only, driven by Xrm metadata.
  - `UIC/components/RecordCardShell` is a layout shell only.
- **No standard field set exists** for a matter or project. The wizards hard-code their fields (`CreateMatterWizard/formTypes.ts:23-48`, `projectService.ts`).
- **Naming conflict, not verified:** `formTypes.ts:32` says `matterName` maps to `sprk_name`, but `matterService.ts` writes `sprk_mattername` and `sprk_matterdescription`. Settle against the Dataverse schema in Phase 0.

### 2.5 How a file gets from Copilot to Spaarke (research by accelerator-r1, #3257)

Source: `projects/spaarke-legal-ai-accelerator-r1/notes/research/cowork-access-to-spe-files-2026-11.md` and `office-surfaces-2026-11/0[2-3]-*.md` on `work/spaarke-legal-ai-accelerator-r1`.

| Host | Route | Status |
|---|---|---|
| **Cowork** | A tool parameter with `contentEncoding: base64`. Cowork reads the file the user attached (workspace file) and sends it to the server: 8 files, 150 MiB per call | **Documented** (cowork-plugin-development, 2026-11-17) |
| **Copilot Chat** | No file channel to a tool is documented ("uploadFile … unsupported" for agent actions). Chat's model reads the attached file as text itself | **Not documented**; needs a test |
| **Widget (both hosts)** | MCP Apps file upload and download APIs are "unsupported". Whether a plain file picker inside the widget works is unknown | **Unknown**; needs a test |

So in Cowork an attached file reaches Spaarke byte for byte. In Chat, today, only the text the model has read does.

## 3. Proposed design: widgets first, the model never writes

Three model-visible tools open two widgets. Every write is an app-only tool the widget calls after the user presses **Create** or **Save**.

```
"create a matter …" (+ file)            "update matter X …" (+ file)             "show matter X"
        │                                        │                                     │
spaarke_create_record (model)           spaarke_update_record (model)          spaarke_show_record (model)
  stage draft + file, no write            stage proposal + file, no write         read only
        │                                        │                                     │
ui://spaarke/record-create.html          ui://spaarke/record.html  ◄───────────────────┘
  Create wizard (Console component)        Record form (new shared component)
  pre-fill started at once, progress shown view mode ⇄ edit mode; proposed changes marked
  user edits → Create                      user accepts/edits → Save · "Open in Spaarke"
        │                                        │
spaarke_commit_record_create (app)      spaarke_save_record (app)
  RecordCreationService + file save       RecordUpdateService (+ optional file save)
```

### 3.1 Create

1. **The user asks.** The model calls `spaarke_create_record` with:
   - `recordType`: matter | project;
   - `fields`: hints in plain words, such as name, type, practice area, attorney, client or description;
   - `files`: optional, `contentEncoding: base64`; Cowork sends attachments, and Chat sends none today (§2.5);
   - `idempotencyKey`.
2. **The server stages a draft and writes nothing to Dataverse.**
   - It checks the caller may create the record type (the same Create-privilege check as the route), validates the files against the pre-fill rules (type, 10 MB), and stores the draft and the files in Redis.
   - Storage reuses the `DocBinaryResource` pattern: tenant- and caller-scoped key, TTL about 4 h.
   - If files are present, it **starts the AI pre-fill at once** (§5.1), so it runs while Copilot renders the widget.
   - It returns a slim model-visible summary ("Draft matter ready for review in the widget; 1 file attached") and opens `ui://spaarke/record-create.html` with the draft id.
3. **The widget runs the Console Create wizard** (§4.1) with MCP adapters:
   - `initialFormValues` come from the model's hints;
   - `initialFileRefs` come from the staged files, so the **Add file(s)** step shows them as added, exactly as the Console's chat hand-off does;
   - **the AI pre-fill shows progress** and fills fields as the result arrives:
     - stages: Reading your file → Finding matter details → Filling the form → Done;
     - the user can type or move on meanwhile; the form isn't blocked;
     - the widget reads status with `spaarke_get_record_draft`;
     - a pre-fill that fails or finds nothing says so in one line and leaves the form editable;
   - the wizard's existing merge rules decide between the model's hints and the AI's values (the user's typed values win; not verified in code).
4. **Lookups** (type, practice area, people, client) use an app-only lookup tool; the wizard's own fuzzy match runs against its results.
5. **The user presses Create.** The widget calls the app-only `spaarke_commit_record_create`, which:
   - re-validates the draft;
   - builds the **same request the child-records route builds** and calls `RecordCreationService.CreateAsync` (field mapping included);
   - uploads the staged files into the new record's container and creates the `sprk_document` rows, as the wizard does; a file failure is a warning;
   - deletes the draft.
6. **The result** shows the record number and name, any file warnings, and **Open in Spaarke**. The model gets `{id, number, name, consoleLink}`.

**Next Steps** (send email, assign counsel, create event): hidden in the Copilot widget for v1. The final message suggests the existing tools: "I can draft an email (`spaarke_compose_email`) or add a task (`spaarke_create_task`)". Owner Q7.

### 3.2 Update

1. **The user asks.** The model calls `spaarke_update_record` with:
   - `recordType`, and `record` (an id, or a name or number the server resolves to exactly one record the caller can read);
   - `changes`: field hints from the user's text;
   - `files`: optional, base64;
   - `idempotencyKey`.
2. **The server builds a proposal and writes nothing.**
   - It loads the record's standard field set (§4.3) and current values as the caller.
   - For files, it runs extraction:
     - v1 reuses the pre-fill services, which cover type, practice area, name, description and the three assignees;
     - a wider extraction (dates, status, other fields) needs a new "record update from document" Action in the JPS catalog, owned with consolidation-r1 (owner Q5).
   - It merges the model's hints and the extraction into a proposal: field, current value, proposed value, source (typed or file).
   - It stages the proposal and the files, and opens `ui://spaarke/record.html` in **edit mode**.
3. **The record form** shows the standard fields with each proposed change marked (old → new, its source, accept or undo per field), plus **Open in Spaarke**. The user edits and presses **Save**.
4. **`spaarke_save_record` (app-only)** applies only the accepted fields through `RecordUpdateService` (§4.4):
   - an OBO PATCH, with the `RecordTableRules` column checks;
   - optimistic concurrency (If-Match on the version read when the form opened), so a change made meanwhile is refused with "the record changed; reload";
   - if the user leaves "Save the file to this matter" ticked, the file is saved as a document on the record (owner Q6).
5. **The result** is the record form in view mode with the saved values, plus a short model-visible summary: which fields changed, no values.

### 3.3 View: the record form

- `spaarke_show_record` (model, read-only) opens `ui://spaarke/record.html` in **view mode** for a matter or project. The form shows:
  - the standard fields (§4.3): Number, Title, Description, Type, Practice Area and Assigned To;
  - **Open in Spaarke**;
  - an **Edit** button that switches to edit mode in place, with no model turn.
- The model sees a slim summary: number, title, type and practice area.
- **Later, not v1:** related counts (documents, tasks, decisions) and the stored AI summary. The AI summary stays with `spaarke_get_matter_summary`.
- Routing must keep "summarise matter X" on `get_matter_summary` and "show or open matter X" on `show_record` (§8).

## 4. Components

### 4.1 Create widget (`src/client/widgets/spaarke-record-create`)

- **Wraps** `CreateMatterWizard` and `CreateProjectWizard` from `@spaarke/ui-components`. This is r2's pattern: one Console component behind a data seam, as the email widget does with `useMcpEmailHostProps`.
- **New MCP adapters:**
  - `IDataService` for lookups and entity-set discovery, using app-only tools;
  - `IUploadService`, under which files are already staged and are saved by the commit tool on the server;
  - an `authenticatedFetch` shim that maps the wizard's two BFF calls to MCP: pre-fill reads the already-started result from `spaarke_get_record_draft`, and create goes to `spaarke_commit_record_create`.
- **Prerequisite seam fixes** in the shared components, with the Console behaviour unchanged and proved by their existing tests:
  - move the `getXrm`/client-URL use (`CreateMatterWizard.tsx:75`, `:122`) behind `dataService`;
  - move the project's raw `$ref` fetch (`CreateProjectWizard.tsx:75-77`) to a BFF call or behind `dataService`. A client-side raw Dataverse write is also an ADR-002 WP-3 question; uac-r2 reviews it.
- **Bundle:** the wizard pulls a lot of shared UI, so the size against the < 1 MB target and 3 MB ceiling is not verified. Measure it in the Phase 1 spike.

### 4.2 The standard record form: one component for every host

The owner asked for a standard form usable in Copilot, the SPA and other hosts (Q4).

- **Shared component** `UIC/components/RecordForm/`:
  - Fluent v9, view and edit modes, a proposed-change display (old → new, its source, accept or undo);
  - driven by the field set (§4.3); host light and dark; keyboard operable;
  - layout through `RecordCardShell` where it fits.
- **Host-neutral by construction.** The component never calls Xrm, `fetch` or MCP itself. The host passes an `IRecordFormDataSource` with five members:
  - `getForm(recordType, id)` returns `{fieldSet, values, version, openUrl}`;
  - `searchLookup(target, text)`;
  - `save(recordType, id, version, changes)`;
  - an optional `proposal`;
  - an optional `onOpenRecord`.
  - An ArchTest-style lint guard keeps Xrm and host globals out of the folder.
- **Hosts:**

| Host | Data source | When |
|---|---|---|
| Copilot widget `src/client/widgets/spaarke-record` | MCP adapter over `spaarke_get_record_form`, `spaarke_search_record_lookup` and `spaarke_save_record` | r3 Phase 0–2 |
| Console (code pages, side pane) | BFF adapter over the REST form routes (§4.4), with `authenticatedFetch` | Optional, phase 3 (Q11) |
| External Access SPA | Needs an external-plane route under its own access rules (`ExternalProjectDataEndpoints` model); not the internal route | Out of v1; the component is ready for it |
| Office add-ins, other hosts | BFF adapter | When a project asks |

### 4.3 Standard field sets (`BFF/Services/Records/RecordFieldSets.cs`)

- **One server-owned definition per record type:** fields, labels, which ones are editable, and lookup targets.
  - It sits beside `RecordTableRules`, and every editable field must pass its column rules (a test).
  - It is served to every host through the form route, so the SPA, Console and Copilot show the same form.
- **v1 is defined in code:** versioned and tested, with one owner.
- **Matter (owner Q4, 2026-12-11):**

| Field | Column | Edit | Notes |
|---|---|---|---|
| Number | `sprk_matternumber` | read-only | Autonumber (`RecordTableRules.cs:190`) |
| Title | `sprk_mattername` *or* `sprk_name` | yes | Code conflict, settled in Phase 0 (§2.4) |
| Description | `sprk_matterdescription` *or* `sprk_description` | yes | Same conflict |
| Matter Type | `sprk_mattertype_ref` (lookup) | yes | |
| Practice Area | `sprk_practicearea_ref` (lookup) | yes | |
| Assigned To | `sprk_assignedtointernal` (contact), the registry's "for" person column (`RecordTableRules.cs:190`) | yes | **Mapping not verified.** The wizard has Assigned Attorney, Paralegal and Outside Counsel instead; Phase 0 confirms which column "Assigned To" means, and which pre-fill value fills it |

- **Project:** Number (`sprk_projectnumber`), Title (`sprk_projectname`), Description (`sprk_projectdescription`), Project Type (`sprk_projecttype_ref`), Practice Area (`sprk_practicearea_ref`), Assigned To; the same check applies.
- **The field set is also the write allow-list:** no field outside it can be written through the form, from Copilot or any other host.

### 4.4 Form routes and `RecordUpdateService` (`BFF/Services/Records/`)

- **`RecordUpdateService`** is extracted from `DataverseUpdateRecordHandler`'s validation and OBO PATCH, so the Console chat, the form routes and Copilot share one owner of the update rules (ADR-002).
  - It adds If-Match concurrency.
  - The chat handler moves onto it with frozen-bytes tests (behaviour unchanged).
- **REST form routes**, for the non-Copilot hosts of the standard form (owner Q4):
  - `GET /api/v1/records/{recordType}/{id}/form` returns the field set, values, version and open URL, read as the caller;
  - `PATCH /api/v1/records/{recordType}/{id}/form` takes changes within the field set and If-Match, through `RecordUpdateService`;
  - `recordType` is limited to the record types with a field set (matter and project in v1); others get 404.
  - The routes use a `Map{Feature}Endpoints` extension with an endpoint filter, `.RequireAuthorization()` and a route-ledger entry.
- **The MCP tools are thin adapters over these routes' services.** This satisfies r2's "adapter over the REST route's service" rule and turns Q2 into Path C (§11).

### 4.5 Draft and proposal store

- Redis (ADR-009) under `ITenantCache`, keyed by tenant + caller `oid` + draft id. A draft is readable only by the caller who made it.
- TTL about 4 h, the same as chat uploads.
- Files up to 10 MB each (the pre-fill limit) and 5 per draft; owner Q8.
- **Not verified:** the MCP endpoint's request-size limit for base64 files (Kestrel's default body limit is 30 MB). Set and test it in Phase 0.

## 5. Tools

| Tool | Visibility | Hints | Purpose | Built on |
|---|---|---|---|---|
| `spaarke_create_record` | model | not read-only; not destructive; idempotent with key | Stage a create draft (fields, files); open the Create widget | Create-privilege check; draft store |
| `spaarke_update_record` | model | not read-only; not destructive; idempotent with key | Stage an update proposal (changes, files, extraction); open the record form in edit mode | Record read as caller; pre-fill extraction; draft store |
| `spaarke_show_record` | model | read-only | Open the record form in view mode | Record read as caller; `RecordFieldSets` |
| `spaarke_get_record_draft` | app | read-only | Widget loads a draft or proposal, including pre-fill stage and result | Draft store |
| `spaarke_search_record_lookup` | app | read-only | Lookup search for type, practice area, people, client | Generalise r1's `spaarke_search_decision_lookup` if it fits (not verified) |
| `spaarke_get_record_form` | app | read-only | Field set, current values, version, links | The `GET` form route's service |
| `spaarke_commit_record_create` | app | not read-only; idempotent with key | Create the record and save its files | `RecordCreationService` (child-records request shape); the wizard's file-save path on the server |
| `spaarke_save_record` | app | not read-only; idempotent with key | Save the accepted fields (and optionally the file) | The `PATCH` form route's service, `RecordUpdateService` |

- **Model-visible tools: +3, to 22.** The model can't create or change anything by itself: every write is app-only and needs the user's press.
### 5.1 Pre-fill: fast, with visible progress (owner Q3)

**Target:** p95 ≤ 15 s from the user's request to a filled form, for a typical file (one DOCX or PDF of about 20 pages or fewer; the exact definition is set in Phase 0). The pre-fill services' own cap stays 45 s (consolidation-r1); no tool waits for it.

**Start at once, never wait in a tool:**
- `spaarke_create_record` (and `spaarke_update_record`, when files are present) starts the pre-fill as soon as the files are staged, then returns. The AI works while Copilot is still rendering the widget.
- The pre-fill runs detached **as the caller**:
  - it reuses r2's detached caller-run mechanism (ADR-052 amendment accepted 2026-11-26, `DetachedPlaybookRunner`) if that covers an Action run through `IWorkspacePrefillAi` (**not verified**);
  - otherwise it needs a one-line amendment note, recorded as an ADR tension at spec time.
- It writes its stage and result into the draft: queued → reading file → extracting → done / failed / nothing found.
- The widget polls `spaarke_get_record_draft` about once a second (cheap, from Redis). It shows the stage as a progress indicator and fills the fields when the result lands, while the form stays editable.
- No tool call goes over 30 s, so r2's rule holds and no exception is needed.

**Making it fast** (Phase 0 measures, Phase 1 tunes):
1. **Baseline.** Measure the Console pre-fill route today: p50 and p95, and time split between text extraction and the AI call (App Insights on `/api/workspace/matters/pre-fill`). **Not measured yet.**
2. **Extraction.** Use native DOCX and PDF text first, and Document Intelligence only for scans; extract several files in parallel.
3. **Input size.** Send the model only what it needs to find the fields, for example the first pages plus headings, not the whole document. The exact cut is agreed with consolidation-r1, who own the Action and its prompt.
4. **Model.** Use a fast model deployment for the pre-fill Action, chosen in the Binding by consolidation-r1. The scope catalog (`.claude/catalogs/`) lists the options.
5. **Early start.** The pre-fill overlaps with widget rendering (above). The user sees progress from the first second.

If the baseline p95 is far above 15 s, Phase 0 reports the gap and the levers to the owner before Phase 1 commits to a number.

## 6. Rules carried over from r1 and r2 (binding)

1. **Thin adapter, run as the caller.** Each tool wraps the service its REST route uses. A null or unauthenticated caller gets `isError UserContextRequired`; there is no app-only fallback (ADR-028 A10). No authorization check is copied into a tool.
2. **Errors** are `isError` results with a reason code (ADR-019).
3. **Metadata.** Every tool carries `[McpArea(McpEndpoints.LegalOperationsArea)]` (`BFF/Api/Mcp/McpToolCatalog.cs:16`), explicit hints, a title, and a "use for / not for" description of 1,024 characters or less.
4. **Time and size.** Every call answers within 30 s, except an approved exception (§5). Every result is under 64 KiB.
5. **Writes** need the user's press in a widget and an idempotency key (`McpIdempotency`). Nothing relies on the host's consent prompt (NFR-06).
6. **Model-visible output** is minimal: no field values in update summaries, no file content (ADR-015).
7. **Logs** carry the tool, outcome, latency and correlation only. Never field values, file names, file text or query text (NFR-05).
8. **Ledger.** The MCP ledger file `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp.Records.cs` lands in the same diff as its tool. The conformance host stays green.
9. **Widgets.**
   - One Console component per widget, behind a data seam.
   - `_meta.ui.csp` empty; all data through MCP tools.
   - Fluent v9 tokens, host light and dark, keyboard operable.
   - Bundle under 1 MB target, 3 MB ceiling.
   - The Console's own uses of the wizards keep passing their existing tests unchanged.
10. **Kill switch.** `Mcp:Enabled=false` turns everything off (ADR-032).
11. **Review.** uac-r2 reviews every caller-path diff.

## 7. Authorization and safety

| # | Threat | Control |
|---|---|---|
| T1 | Prompt injection, from a document or email, makes Copilot create or change a record | The model can only stage; nothing is written until the user presses Create or Save in the widget. The widget shows every value |
| T2 | Wrong lookup (the wrong client, attorney or record) | Exactly one match, or the candidates shown in the widget; update targets resolve to one record or are refused |
| T3 | Writing server-owned, writer-only or fixed columns | Field sets allow only listed fields, and every one passes `RecordTableRules` (a test); create goes through `RecordCreationService` step 2 |
| T4 | Escalation through `RecordCreationService`'s app-only write | Unchanged: Create, AppendTo and field security are checked as the caller first; the owner is resolved record-first; uac-r2 review |
| T5 | Another user reads or commits my draft | Draft keys bind tenant + caller `oid`; a mismatch is refused, as not found |
| T6 | Lost update: someone else changed the record meanwhile | If-Match on the version read at form open; refused with "the record changed; reload" |
| T7 | Malicious or oversized file | The pre-fill allow-list (type, 10 MB), a per-draft count cap, and the existing upload validation when the file is saved |
| T8 | File or field content leaks into logs or model text | NFR-05 logging; a test pins the absence of a sentinel value; model summaries carry field names, not values |
| T9 | Routing regressions | Three new tools with disjoint descriptions; a routing eval each phase over all tools |
| T10 | A stale draft committed | The commit re-validates the lookups and the caller's rights; the TTL expires drafts |

## 8. Routing-eval impact

- +3 model-visible tools (19 → 22).
- New prompt rows for each tool, with files and without, and in Chat and Cowork. Controls for the nearby tools:
  - `find_records` ("find matter X");
  - `get_matter_summary` ("summarise matter X");
  - `create_task` ("add a task to matter X");
  - `compose_email`;
  - Microsoft 365's own "create" actions.
- Bar: FR-17, each tool picked in 7 of 8 prompts, controls picked at most 1 in 12. Owner-accepted guidance still holds: say "in Spaarke".
- **Expected risk:** "update the matter" with an attached file may go to Copilot's own file handling. The tool description and a `spaarke-records` Copilot skill (`src/solutions/CopilotPlugins/spaarke/skills/`) address it, as `spaarke-email` did in r2.

## 9. Component justification (root §11)

| New surface | Existing | Extension? | Cost of doing nothing |
|---|---|---|---|
| Create widget + MCP adapters | Console `CreateMatterWizard` / `CreateProjectWizard`; r2 widget transport | Wraps the existing wizard behind its existing seam | Copilot can't create a matter or project |
| `spaarke_create_record`, `spaarke_get_record_draft`, `spaarke_commit_record_create` | child-records route + `RecordCreationService`; the chat hand-off file leg | Same service and request shape; same staging pattern | The same |
| Detached pre-fill start (inside `create_record` / `update_record`) | `MatterPreFillService` / `ProjectPreFillService`; r2's detached caller run | Calls the services unchanged; reuses the detached-run mechanism if it fits | An attached file can't pre-fill the form (owner requirement 1), or the user waits with no progress (owner Q3) |
| `RecordForm` component + record widget | `RecordHeader` / `RecordSection` PCFs (Xrm-bound), `RecordCardShell` (shell) | None of them runs outside Dataverse; reuses `RecordCardShell` | No structured view or edit in Copilot (owner requirement 3), and no standard form for the SPA and other hosts (owner Q4) |
| REST form routes `GET`/`PATCH /api/v1/records/{recordType}/{id}/form` | No matter or project update route; `PATCH child-records` re-files only | New routes on `RecordUpdateService` and `RecordFieldSets`, which are needed anyway | The standard form has no data source outside Copilot (owner Q4), and the MCP update tool has no REST service to adapt (r2 rule) |
| `spaarke_show_record`, `spaarke_get_record_form` | `find_records` (rows), `get_matter_summary` (AI text) | Different output: the structured record | The same |
| `spaarke_update_record`, `spaarke_save_record`, `RecordUpdateService` | `DataverseUpdateRecordHandler` | Extract its checks into one service both use | No Copilot update; or the update rules duplicated (ADR-002) |
| `RecordFieldSets` | Hard-coded wizard fields; `RecordTableRules` | Beside the registry, checked against it | No standard form; no limit on which fields Copilot can write |
| `spaarke_search_record_lookup` | r1 `spaarke_search_decision_lookup` | Generalise it if its shape fits (not verified) | The wizard's lookups have no data source in the widget |
| Draft store | `DocBinaryResource` chat staging | Same cache pattern, its own key | Files and proposals can't move between the model call and the widget |

## 10. Placement justification (`.claude/constraints/bff-extensions.md`)

- **In the BFF:** the tools are on the existing MCP host, and the services are BFF services. No new host and no new package.
- **CRUD→AI boundary:** pre-fill is consumed through the existing `IWorkspacePrefillAi` facade (`Services/Ai/PublicContracts/`), so there is no new direct AI dependency.
- **Size and CVE:** each PR measures the publish-size delta against a fresh master build. Two widgets are embedded like the existing five, about 1–3 MB together (not verified). Each PR also checks for no new HIGH CVE.

```
<hot-path-declaration>
  <bff>Y — Api/Mcp/LegalOperations/Records/** (tools, 2 widget resources); Api/Records/RecordFormEndpoints (GET/PATCH form routes); Services/Records/** (RecordFieldSets, draft store); Services/RecordCreation/** (RecordUpdateService extracted from the chat update handler; server-side file save after commit); Services/Ai/Handlers/DataverseUpdateRecordHandler (moves onto RecordUpdateService); csproj (widget embeds)</bff>
  <spaarkeai>N — src/solutions/SpaarkeAi/** untouched. Shared Spaarke.UI.Components changes: CreateMatterWizard / CreateProjectWizard seam fixes (Console behaviour unchanged, existing tests), new RecordForm component</spaarkeai>
  <ci-workflows>Y — publish-bff-artifact.yml builds and verifies two more widgets; ci-tier1-blocking.yml runs their jest</ci-workflows>
  <skill-directives>N (mcp-tool-handler / widget-design may gain a "record widgets" note at wrap-up)</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

## 11. ADR tensions

- **ADR-028 A10 and the app-only write inside `RecordCreationService`.** This is the existing amended model, used by the Console. **Path C, comply.**
- **ADR-002 (one owner per invariant).** `RecordUpdateService` moves the update rules out of the chat handler into one service. **Path C.**
- **r2's "adapter over the REST route's service" for updates.**
  - v0.3 adds REST form routes (§4.4) because the standard form serves other hosts (owner Q4). The MCP tools adapt those routes' service, so this is **Path C, comply**. It replaces v0.2's Path A recommendation.
  - Q2 asks the owner to confirm.
- **r2's 30 s rule and the pre-fill.** The pre-fill runs detached and the widget polls (§5.1), so no tool exceeds 30 s. **Path C.**
- **ADR-052 and the detached pre-fill run.**
  - If r2's detached caller-run amendment covers an Action run, this is **Path C**.
  - If not, a one-line extension of that amendment is needed (**Path B**), decided at spec time with uac-r2.
- **ADR-002 WP-3, the project wizard's client-side raw `$ref` write.** It moves behind the seam; uac-r2 decides whether it becomes a BFF call.

## 12. Phases

| Phase | Content | Exit |
|---|---|---|
| **0. Foundation and proofs** | **Spikes:** (a) does Chat pass a `contentEncoding: base64` file to a tool? (b) does a file picker work inside a widget in Chat and Cowork? (c) does r2's detached caller run cover a pre-fill Action run? (d) MCP request-size limit with base64. (e) **Pre-fill baseline:** p50 and p95 of today's Console pre-fill, with the extraction vs AI time split. **Settle:** matter and project field sets against Dataverse (Title and Description columns; which column "Assigned To" is). **Build:** `RecordFieldSets`, `RecordUpdateService` (read side), the `GET` form route, `RecordForm` (view mode, host-neutral), draft store, `spaarke_show_record` + `get_record_form` + record widget; ledger files; routing baseline | Record view live on dev in Chat and Cowork; spike answers and the pre-fill baseline reported to the owner; owner confirms the field-set columns |
| **1. Create** | Pre-fill speed work with consolidation-r1 (target p95 ≤ 15 s); wizard seam fixes; create widget with MCP adapters and the pre-fill progress indicator; `create_record` (detached pre-fill start), `get_record_draft`, `search_record_lookup`, `commit_record_create`; server-side file save; `spaarke-records` skill if routing needs it | Matter and project created from Cowork with a file (pre-filled within target, progress shown, file saved) and from Chat with text; routing eval; uac-r2 review |
| **2. Update** | `PATCH` form route and `RecordUpdateService` write side (chat handler moved onto it); `RecordForm` edit mode with proposed changes; `update_record`, `save_record`; save-the-file option | Update from typed text and from a file in Cowork; concurrency refusal tested; routing eval |
| **3. More** | Work assignment (its Xrm seam first); a wider extraction Action for updates (with consolidation-r1); more record types by demand; `RecordForm` in the Console and, through an external-plane route, the SPA | Per item |
| **Wrap-up** | Docs (MCP tool guide records section, architecture), user guidance, test diet | Standard 090 |

Each dev deploy goes through uac-r2 with the owner's per-SHA go. No Dataverse schema change is expected; if Phase 0 finds one, it needs the owner's go.

## 13. Not taken (v0.1 options)

- **Generic `spaarke_create_record` / `spaarke_update_record` that write directly behind a table allow-list** (v0.1 option A, and the child-table part of C). Not taken: the owner wants the wizard and the form, and direct model writes rely on the host's consent prompt (NFR-06). Simple child records (to-do, memo) can come later as field sets on the same record form.
- **One tool per record type** (option B). Not taken: routing cost, and duplication of what field sets express.

## 14. Risks

- **R1 — Copilot Chat may give no file to the tool.** Then "create a matter with this file" in Chat pre-fills from the text the model read: the model passes hints, and the file is not saved to Spaarke. The user adds it in the Console afterwards, unless spike (b) shows an in-widget picker works. Cowork is unaffected. Say this in user guidance.
- **R2 — wizard bundle size** in a widget (the 3 MB ceiling). Mitigation: a Phase 1 spike first, and lazy-load the steps.
- **R3 — wizard seam gaps** beyond the three found (`IDataService` callers assuming Xrm metadata). Mitigation: a Phase 1 spike runs the wizard with a fake BFF-backed data service before the tools are built.
- **R4 — the pre-fill covers only the create fields.** Updates from a file can propose only those fields until a wider extraction Action exists (owner Q5).
- **R5 — r2 still owns `Api/Mcp/**`** until its wrap-up: sequence or agree file ownership (owner Q10).
- **R6 — `RecordUpdateService` extraction** must keep the Console chat's update behaviour byte for byte (frozen-bytes tests).
- **R7 — routing:** "show / open / update matter X" overlaps `find_records` and `get_matter_summary`.
- **R8 — pre-fill speed.** Today's latency is not measured; the AI cap is 45 s. If the baseline is far above 15 s, the levers (§5.1) depend on consolidation-r1's Action and Binding choices. Phase 0 reports before Phase 1 commits.
- **R9 — "Assigned To" may not map to one column.** The wizard uses three assignee lookups. If "Assigned To" is a new single field, that is a schema change and needs the owner's go.

## 15. Coordination

| With | What |
|---|---|
| uac-r2 | Caller-path review of every tool, `RecordUpdateService` and the draft store; the dev deploy gate; the project wizard `$ref` write |
| mcp-r2 | `Api/Mcp/**` and ledger ownership until its wrap-up; the widget transport; the routing-eval method |
| consolidation-r1 | Owner of `MatterPreFillService`, `ProjectPreFillService` and their Bindings: sends r3 any contract change first (agreed 2026-12-11); a project "not configured" reason field if needed; a wider extraction Action |
| Owners of the shared wizards (`Spaarke.UI.Components` CreateRecordWizard, Create Matter and Create Project) | Seam fixes, Console behaviour unchanged |
| Field-mapping and `RecordTableRules` owners | Field sets checked against the registry; field mapping on Copilot creates |
| spaarke-ontology-platform-r1 | Record-type and field labels in the form and the tool descriptions |
| spaarke-legal-ai-accelerator-r1 | File research (#3257); keep Cowork file findings in one place |
| ebilling-r1 | Invoices stay out (EB-D-194) |

## 16. Owner questions

**Answered 2026-12-11** (`notes/decisions.md` D-001):

| Q | Answer |
|---|---|
| 1. Widgets first | Yes: the user presses Create |
| 3. Pre-fill time | As fast as possible, goal under 15 s, with a progress indicator (§5.1) |
| 4. Field sets | Number (auto), Title, Description, Matter/Project Type, Practice Area, Assigned To; a standard form usable in the SPA and other hosts (§4.2, §4.3) |
| 5. Update extraction | The pre-fill fields are OK for now |
| 9. Chat without files | OK: pre-fill from what Copilot read, with Cowork as the full path |

**Still open:**

2. **Updates:** v0.3 adds REST form routes for the standard form, so the MCP tools adapt them (Path C). Confirm, or keep updates Copilot-only (Path A, no REST route)?
6. **Files on update:** save the attached file to the record by default (a "Save the file to this matter" tick, on), off by default, or never?
7. **Next Steps in the Copilot wizard:** hide them in v1 and suggest `compose_email` / `create_task` in text, or run them inside the widget?
8. **File limits per draft:** 5 files of 10 MB each, the pre-fill limit; agree?
10. **Sequencing:** start r3 now, alongside r2's wrap-up, under agreed file ownership; or after r2's 090 merges?
11. **Hosts after Copilot:** the form is built host-neutral (Q4). Which host comes next after Copilot: the Console, or the External Access SPA (which needs an external-plane route under its own access rules)?
12. **Assigned To:** is it the matter's existing "assigned to" person (`sprk_assignedtointernal`, a contact), or the Assigned Attorney the wizard sets? Phase 0 checks the schema either way.
