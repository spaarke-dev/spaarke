# Design: Spaarke MCP r3 — create, view and update Spaarke records from Copilot

> **Project:** `spaarkeai-mcp-bff-api-r3` ("mcp-r3") · **Status:** v0.5 (2026-12-11), ready for `/design-to-spec`. No owner questions are open.
> **v0.5 changes (owner answers, `notes/decisions.md` D-003):**
> - **Request size:** the 30 MB request limit stays; a call's files must fit in it after base64 encoding (§4.4).
> - **Q2:** no new server route. The update tools call the shared `RecordUpdateService`, recorded as a documented exception (§11).
> - **Q12:** "Assigned To" is the record's own Assigned To field. Assigned Attorney and Assigned Paralegal are not in the v1 field set (§4.3).
> **v0.4 changes (owner answers 2026-12-11, `notes/decisions.md` D-002):**
> - **View:** a read-only **summary card** in an Adaptive Card style.
> - **Edit:** conversational ("update the title to …", "change who it's assigned to"), confirmed on a small card that shows only the changed fields. There is no full edit form.
> - **Surfaces:** Copilot only, not the Console or the SPA. The host-neutral `RecordForm` and the REST form routes from v0.3 are dropped.
> - **Files:** the user is asked whether to save an attached file to the documents.
> - **Wizard:** Next Steps are hidden.
> - **Limits:** 5 files of 10 MB each per draft.
> - **Start:** now, alongside r2's wrap-up.
> - **Q2 and Q12** were answered in v0.5.
> **Earlier:**
> - v0.3: owner answers D-001 (Q1 the user presses Create; Q3 pre-fill under 15 s with a progress indicator; Q4 the field set; Q5; Q9).
> - v0.2: create opens the Create wizard in Copilot.
> - v0.1: generic tools (§13, "Not taken").
> **Author:** the mcp-r2 session, at the owner's request. Background for a new reader: `notes/mcp-getting-started.md`.
> **Worktree:** `C:\code_files\spaarke-wt-spaarkeai-mcp-bff-api-r3`, branch `work/spaarkeai-mcp-bff-api-r3` (from master 75b7978ab2).
> Code facts below were mapped on master 75b7978ab2 on 2026-12-11. `BFF/` = `src/server/api/Sprk.Bff.Api/`; `UIC/` = `src/client/shared/Spaarke.UI.Components/src/`. "Not verified" marks what was not checked.

## 1. Problem and goal

**Problem.** In Copilot Chat and Cowork, a Spaarke user can read most of Spaarke but can't create or change a matter or project. None of the 25 MCP tools does it (`BFF/Api/Mcp/LegalOperations/**`). The Console's Create Matter and Create Project wizards, and their "upload a file and AI fills the form" step, exist only in the Console.

**What the owner wants (2026-12-11):**

1. **Create.**
   - The user says "create a matter" (or project) with a little information, or with an attached file plus some information.
   - Copilot opens the **same Create wizard** in a widget, **filled in** with what the user gave.
   - An attached file is used **exactly as when the user uploads it in the wizard**: AI reads it to pre-fill the form, and it is saved to the new record as a document.
   - The user presses **Create** (Q1). Pre-fill is fast (goal under 15 s) and shows progress (Q3).
2. **View.**
   - "Show matter X" returns a **read-only summary card**, styled like an Adaptive Card, with the standard fields and a link to open the record in Spaarke (Q11).
3. **Update.**
   - The user says what to change: "update the title to …", "assign it to …".
   - Alternatively the user attaches a file and says "update the matter", and the system reads the file and proposes changes.
   - A small **confirm card** shows only the changed fields (old → new) and asks whether to save an attached file to the documents (Q6). The user presses **Save**.
   - There are **no full record-editing screens** (Q11).

**Goal.** Deliver all three in Copilot Chat and Cowork, for matter and project first:
- through the same server paths and rules as the Console;
- running as the signed-in user;
- with every write confirmed by the user in a widget;
- without making Copilot's routing of the existing tools worse.

**Non-goals (v1):**
- Full edit forms.
- Showing these widgets in the Console or the External Access SPA, which have different requirements (Q11).
- Delete.
- Bulk creates or updates.
- Secure-from-creation roots (`?secure=true`).
- Access-control changes.
- Invoices (EB-D-194).
- A second MCP route or connector.
- Dataverse's built-in MCP for end users.
- Work assignments: phase 3, because their wizard is more tied to the Console (§2.3).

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
- **Pre-fill timing and behaviour (consolidation-r1; #4146 task 065 merged e4b139499c, on dev in candidate 80):**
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

### 2.4 Record display

- **No Copilot-usable record view exists:**
  - `src/client/pcf/RecordHeader` and `RecordSection` are bound to Xrm.
  - `UIC/components/RecordCardShell` is a layout shell only.
- **No standard field set exists** for a matter or project. The wizards hard-code their fields (`CreateMatterWizard/formTypes.ts:23-48`, `projectService.ts`).
- **Naming conflict, not verified:** `formTypes.ts:32` says `matterName` maps to `sprk_name`, but `matterService.ts` writes `sprk_mattername` and `sprk_matterdescription`. Settle against the Dataverse schema in Phase 0.

### 2.5 How a file gets from Copilot to Spaarke (research by accelerator-r1, #3257)

Source: `projects/spaarke-legal-ai-accelerator-r1/notes/research/cowork-access-to-spe-files-2026-11.md` and `office-surfaces-2026-11/0[2-3]-*.md` on `work/spaarke-legal-ai-accelerator-r1`.

| Host | Route | Status |
|---|---|---|
| **Cowork** | A tool parameter with `contentEncoding: base64`. Cowork reads the file the user attached (workspace file) and sends it to the server: 8 files, 150 MiB per call | **Documented** (cowork-plugin-development, 2026-11-17) |
| **Copilot Chat** | No file channel to a tool is documented ("uploadFile … unsupported" for agent actions). Chat's model reads the attached file as text itself | **Not documented**; needs a test. Owner accepts text-only pre-fill for Chat (Q9) |
| **Widget (both hosts)** | MCP Apps file upload and download APIs are "unsupported". Whether a plain file picker inside the widget works is unknown | **Unknown**; needs a test |

## 3. Proposed design: the model stages, the user confirms in a widget

Three model-visible tools open two widgets. Every write is an app-only tool the widget calls after the user presses **Create** or **Save**.

```
"create a matter …" (+ file)        "show matter X"                 "update the title of X to …" / "assign X to …"
        │                                 │                                    (+ file: "update the matter")
spaarke_create_record (model)      spaarke_show_record (model)     spaarke_update_record (model)
  stage draft + files                read only                        resolve record + changes, stage proposal
  start pre-fill at once                  │                                    │
        │                                 ▼                                    ▼
ui://spaarke/record-create.html     ui://spaarke/record-card.html  ──────── same widget, confirm mode
  Create wizard (Console component)   summary card (Adaptive-Card style)   changed fields only: old → new
  progress → fields fill in           standard fields · Open in Spaarke    "Save the file to the documents?"
  user presses Create                                                      user presses Save / Cancel
        │                                                                          │
spaarke_commit_record_create (app)                                         spaarke_save_record_changes (app)
  RecordCreationService + file save                                         RecordUpdateService (+ file save on Yes)
```

### 3.1 Create

1. **The user asks.** The model calls `spaarke_create_record` with:
   - `recordType`: matter | project;
   - `fields`: hints in plain words, such as title, type, practice area, assigned to or description;
   - `files`: optional, `contentEncoding: base64`, up to 5 files of 10 MB each; Cowork sends attachments, and Chat sends none today (§2.5);
   - `idempotencyKey`.
2. **The server stages a draft and writes nothing to Dataverse.**
   - It checks the caller may create the record type (the same Create-privilege check as the route) and validates the files against the pre-fill rules (type, 10 MB, 5 files).
   - It stores the draft and the files in Redis (§4.4).
   - If files are present, it **starts the AI pre-fill at once** (§5.1).
   - It returns a slim model-visible summary ("Draft matter ready for review; 1 file attached") and opens `ui://spaarke/record-create.html` with the draft id.
3. **The widget runs the Console Create wizard** (§4.1) with MCP adapters:
   - `initialFormValues` come from the model's hints;
   - `initialFileRefs` come from the staged files, so **Add file(s)** shows them as added, exactly as the Console's chat hand-off does;
   - **progress indicator**: Reading your file → Finding matter details → Filling the form → Done. The fields fill when the result lands, and the form stays editable meanwhile;
   - a pre-fill that fails or finds nothing says so in one line;
   - the wizard's existing merge rules decide between the model's hints and the AI's values (not verified in code).
4. **Lookups** (type, practice area, people) use an app-only lookup tool; the wizard's own fuzzy match runs against its results.
5. **Next Steps are hidden** in the Copilot wizard (Q7). After Create, Copilot can offer the existing tools in text, such as `spaarke_compose_email` or `spaarke_create_task`.
6. **The user presses Create.** The widget calls the app-only `spaarke_commit_record_create`, which:
   - re-validates the draft;
   - builds the **same request the child-records route builds** and calls `RecordCreationService.CreateAsync` (field mapping included);
   - uploads the staged files into the new record's container and creates the `sprk_document` rows, as the wizard does; a file failure is a warning;
   - deletes the draft.
7. **The result** shows the number, the title, any file warnings and **Open in Spaarke**. The model gets `{id, number, title, consoleLink}`.

### 3.2 View: the summary card

- `spaarke_show_record` (model, read-only) takes `recordType` and `record` (an id, or a title or number the server resolves to exactly one record the caller can read). It opens `ui://spaarke/record-card.html`.
- **The card**, read-only and styled like an Adaptive Card (§4.2):
  - a header with the record-type icon, number and title;
  - a fact list: Description, Type, Practice Area, Assigned To;
  - **Open in Spaarke**;
  - a hint line: "To change a field, tell Copilot, for example 'update the title to …'."
- The model sees a slim summary: number, title, type and practice area.
- Routing must keep "summarise matter X" on `spaarke_get_matter_summary`, the AI narrative, and "show or open matter X" on `spaarke_show_record` (§8).

### 3.3 Update: conversational changes, confirmed on a card

1. **The user asks.** The model calls `spaarke_update_record` with:
   - `recordType` and `record`, resolved as in §3.2;
   - `changes`: a list of `{field, value}` from the user's words ("title" → "…", "assigned attorney" → "Jane Smith"), where field names match the field set's labels and synonyms;
   - `files`: optional, base64, the same limits;
   - `idempotencyKey`.
2. **The server builds a proposal and writes nothing.**
   - It reads the record as the caller.
   - It refuses a field outside the field set (§4.3) with `isError record.field_not_editable`, naming the editable fields.
   - It resolves lookup values to exactly one match the caller can read. If there are several or none, the card shows the candidates to pick from.
   - For files, it runs the pre-fill extraction (§5.1), which proposes changes for the pre-fill fields only for now (Q5).
   - It stages the proposal and the files and opens `ui://spaarke/record-card.html` in **confirm mode**.
3. **The confirm card** shows only the changed fields:
   - old → new for each, its source (typed or file), and a per-field include tick;
   - when a file is attached, the question **"Save this file to the matter's documents?"** with no preselected answer (Q6);
   - **Save**, **Cancel** and **Open in Spaarke**.
   - It is not a form: no other field can be edited here.
4. **`spaarke_save_record_changes` (app-only)** applies the ticked changes through `RecordUpdateService` (§4.3):
   - an OBO PATCH, with the `RecordTableRules` column checks;
   - optimistic concurrency (If-Match on the version read when the proposal was built), so a change made meanwhile is refused with "the record changed; ask again";
   - on Yes, the file is saved as a `sprk_document` on the record.
5. **The result** is the summary card with the saved values, plus a short model-visible summary: which fields changed, no values.

## 4. Components

### 4.1 Create widget (`src/client/widgets/spaarke-record-create`)

- **Wraps** `CreateMatterWizard` and `CreateProjectWizard` from `@spaarke/ui-components`. This is r2's pattern: one Console component behind a data seam, as the email widget does with `useMcpEmailHostProps`.
- **New MCP adapters:**
  - `IDataService` for lookups and entity-set discovery, using app-only tools;
  - `IUploadService`, under which files are already staged and are saved by the commit tool on the server;
  - an `authenticatedFetch` shim: pre-fill reads the already-started result from `spaarke_get_record_draft`, and create goes to `spaarke_commit_record_create`;
  - a prop that hides Next Steps (Q7). The Console keeps them.
- **Prerequisite seam fixes** in the shared components, with the Console behaviour unchanged and proved by their existing tests:
  - move the `getXrm`/client-URL use (`CreateMatterWizard.tsx:75`, `:122`) behind `dataService`;
  - move the project's raw `$ref` fetch (`CreateProjectWizard.tsx:75-77`) to a BFF call or behind `dataService`. A client-side raw Dataverse write is also an ADR-002 WP-3 question; uac-r2 reviews it.
- **Bundle:** the wizard pulls a lot of shared UI, so the size against the < 1 MB target and 3 MB ceiling is not verified. Measure it in the Phase 1 spike.

### 4.2 Record card widget (`src/client/widgets/spaarke-record-card`)

- **A Copilot-only widget** (Q11). It is built in the widget folder, not in `Spaarke.UI.Components`; nothing needs it outside Copilot.
- **Two modes, one bundle:**
  - **summary:** header, fact list, Open in Spaarke;
  - **confirm:** changed fields old → new, include ticks, a lookup candidate pick, the file question, Save and Cancel.
- **Adaptive Card look in Fluent v9:**
  - a compact container with the record-type icon, number and title;
  - a FactSet-style two-column label/value list;
  - right-aligned action buttons;
  - host light and dark through semantic tokens; keyboard operable; no custom fonts.
  - It is not an actual Adaptive Card: MCP Apps is the rich-UI path for an MCP connector in Copilot (§2.5).
- **Data** only through the app-only tools `spaarke_get_record_card`, `spaarke_get_record_draft`, `spaarke_search_record_lookup` and `spaarke_save_record_changes`.
- **Reuse:** r2's shared widget transport (`src/client/widgets/shared/mcp/`). `RecordCardShell` is used only if it brings no Xrm dependency (not verified).
- **Expected size:** small, well under 1 MB.

### 4.3 Field sets and `RecordUpdateService` (`BFF/Services/Records/`)

- **`RecordFieldSets`** is one server-owned definition per record type: fields, labels, synonyms for the model ("name" → Title), which ones are editable, and lookup targets.
  - It sits beside `RecordTableRules`, and every editable field must pass its column rules (a test).
  - It is the **Copilot write allow-list**: no field outside it can be changed from Copilot.
- **Matter (owner Q4, 2026-12-11):**

| Field | Column | Edit | Notes |
|---|---|---|---|
| Number | `sprk_matternumber` | read-only | Autonumber (`RecordTableRules.cs:190`) |
| Title | `sprk_mattername` *or* `sprk_name` | yes | Code conflict, settled in Phase 0 (§2.4) |
| Description | `sprk_matterdescription` *or* `sprk_description` | yes | Same conflict |
| Matter Type | `sprk_mattertype_ref` (lookup) | yes | |
| Practice Area | `sprk_practicearea_ref` (lookup) | yes | |
| Assigned To | The record's own Assigned To column, likely `sprk_assignedtointernal` (a contact; the registry's "for" person, `RecordTableRules.cs:190`) | yes | **Q12, owner 2026-12-11:** Assigned To, not Assigned Attorney 1 / Paralegal 1. Phase 0 confirms the column by its display name |

- **Not in the v1 field set:** Assigned Attorney 1, Assigned Paralegal 1 and similar lookups (`sprk_assignedattorney`, `sprk_assignedparalegal`, `sprk_assignedlawfirm` in `matterService.ts`).
  - A request to change them is refused with `record.field_not_editable`, naming the editable fields.
  - Adding them later is a field-set change, not a new tool.
  - The Create wizard keeps setting them as it does today.

- **Project:** Number (`sprk_projectnumber`), Title (`sprk_projectname`), Description (`sprk_projectdescription`), Project Type (`sprk_projecttype_ref`), Practice Area (`sprk_practicearea_ref`), Assigned To; the same check applies.
- **`RecordUpdateService`** is extracted from `DataverseUpdateRecordHandler`'s validation and OBO PATCH, so the Console chat and Copilot share one owner of the update rules (ADR-002).
  - It adds If-Match concurrency.
  - The chat handler moves onto it with frozen-bytes tests (behaviour unchanged).

### 4.4 Draft and proposal store

- Redis (ADR-009) under `ITenantCache`, keyed by tenant + caller `oid` + draft id. A draft is readable only by the caller who made it.
- TTL about 4 h, the same as chat uploads.
- Up to 5 files per draft, 10 MB each (Q8).
- **Request size (owner 2026-12-11):** the MCP route keeps the default 30 MB request limit.
  - Base64 adds about a third, so one call carries at most about 22 MB of files.
  - A larger set is refused with `record.files_too_large`, whose message names the limit and suggests fewer or smaller files.
  - Phase 0 confirms the limit that actually applies to `/mcp/legal-operations` (Kestrel default; not verified) and that the refusal is an `isError` result, not a transport error.

## 5. Tools

| Tool | Visibility | Hints | Purpose | Built on |
|---|---|---|---|---|
| `spaarke_create_record` | model | not read-only; not destructive; idempotent with key | Stage a create draft (fields, files), start pre-fill, open the Create widget | Create-privilege check; draft store; pre-fill services |
| `spaarke_show_record` | model | read-only | Open the summary card | Record read as the caller; `RecordFieldSets` |
| `spaarke_update_record` | model | not read-only; not destructive; idempotent with key | Stage targeted changes (and a file's proposed changes), open the confirm card | Record read as the caller; `RecordFieldSets`; pre-fill services; draft store |
| `spaarke_get_record_draft` | app | read-only | Widget loads a draft or proposal, with pre-fill stage and result | Draft store |
| `spaarke_get_record_card` | app | read-only | Card values, version, open link | Record read as the caller; `RecordFieldSets` |
| `spaarke_search_record_lookup` | app | read-only | Lookup search for type, practice area and people | Generalise r1's `spaarke_search_decision_lookup` if it fits (not verified) |
| `spaarke_commit_record_create` | app | not read-only; idempotent with key | Create the record and save its files | `RecordCreationService` (child-records request shape); the wizard's file-save path on the server |
| `spaarke_save_record_changes` | app | not read-only; idempotent with key | Save the ticked changes, and the file on Yes | `RecordUpdateService` |

- **Model-visible tools: +3, to 22.** The model can't create or change anything by itself: every write is app-only and needs the user's press.

### 5.1 Pre-fill: fast, with visible progress (owner Q3)

**Target:** p95 ≤ 15 s from the user's request to a filled form, for a typical file (one DOCX or PDF of about 20 pages or fewer; the exact definition is set in Phase 0). The pre-fill services' own cap stays 45 s (consolidation-r1); no tool waits for it.

**Start at once, never wait in a tool:**
- `spaarke_create_record`, and `spaarke_update_record` when files are present, starts the pre-fill as soon as the files are staged, then returns.
- The pre-fill runs detached **as the caller**:
  - it reuses r2's detached caller-run mechanism (ADR-052 amendment accepted 2026-11-26, `DetachedPlaybookRunner`) if that covers an Action run through `IWorkspacePrefillAi` (**not verified**);
  - otherwise it needs a one-line amendment note (§11).
- It writes its stage and result into the draft: queued → reading file → extracting → done / failed / nothing found.
- The widget polls `spaarke_get_record_draft` about once a second (cheap, from Redis), shows the stage, and fills the fields when the result lands.
- No tool call goes over 30 s, so r2's rule holds.

**Making it fast** (Phase 0 measures, Phase 1 tunes):
1. **Baseline.** Measure the Console pre-fill route today: p50 and p95, and time split between text extraction and the AI call (App Insights on `/api/workspace/matters/pre-fill`). **Not measured yet.**
2. **Extraction.** Use native DOCX and PDF text first, and Document Intelligence only for scans; extract several files in parallel.
3. **Input size.** Send the model only what it needs to find the fields, not the whole document. The exact cut is agreed with consolidation-r1, who own the Action and its prompt.
4. **Model.** Use a fast model deployment for the pre-fill Action, chosen in the Binding by consolidation-r1.
5. **Early start.** The pre-fill overlaps with widget rendering. The user sees progress from the first second.

If the baseline p95 is far above 15 s, Phase 0 reports the gap and the levers to the owner before Phase 1 commits to a number.

## 6. Rules carried over from r1 and r2 (binding)

1. **Thin adapter, run as the caller.** Each tool wraps the service its REST route uses (exception for updates: §11). A null or unauthenticated caller gets `isError UserContextRequired`; there is no app-only fallback (ADR-028 A10). No authorization check is copied into a tool.
2. **Errors** are `isError` results with a reason code (ADR-019).
3. **Metadata.** Every tool carries `[McpArea(McpEndpoints.LegalOperationsArea)]` (`BFF/Api/Mcp/McpToolCatalog.cs:16`), explicit hints, a title, and a "use for / not for" description of 1,024 characters or less.
4. **Time and size.** Every call answers within 30 s. Every result is under 64 KiB.
5. **Writes** need the user's press in a widget and an idempotency key (`McpIdempotency`). Nothing relies on the host's consent prompt (NFR-06).
6. **Model-visible output** is minimal: no field values in update summaries, no file content (ADR-015).
7. **Logs** carry the tool, outcome, latency and correlation only. Never field values, file names, file text or query text (NFR-05).
8. **Ledger.** The MCP ledger file `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp.Records.cs` lands in the same diff as its tool. The conformance host stays green.
9. **Widgets.**
   - `_meta.ui.csp` empty; all data through MCP tools.
   - Fluent v9 tokens, host light and dark, keyboard operable.
   - Bundle under 1 MB target, 3 MB ceiling.
   - The Console's own uses of the wizards keep passing their existing tests unchanged.
10. **Kill switch.** `Mcp:Enabled=false` turns everything off (ADR-032).
11. **Review.** uac-r2 reviews every caller-path diff.

## 7. Authorization and safety

| # | Threat | Control |
|---|---|---|
| T1 | Prompt injection, from a document or email, makes Copilot create or change a record | The model can only stage; nothing is written until the user presses Create or Save. The widget shows every value that will be written |
| T2 | Wrong lookup or wrong record ("assign matter X to Jane") | Exactly one match, or the candidates shown on the card; a target record resolves to exactly one or the call is refused |
| T3 | Writing server-owned, writer-only or fixed columns | Only field-set fields can change, and every one passes `RecordTableRules` (a test); create goes through `RecordCreationService` step 2 |
| T4 | Escalation through `RecordCreationService`'s app-only write | Unchanged: Create, AppendTo and field security are checked as the caller first; the owner is resolved record-first; uac-r2 review |
| T5 | Another user reads or commits my draft | Draft keys bind tenant + caller `oid`; a mismatch is refused, as not found |
| T6 | Lost update | If-Match on the version read when the proposal was built; refused with "the record changed; ask again" |
| T7 | Malicious or oversized file | The pre-fill allow-list (type, 10 MB, 5 files) and the existing upload validation when the file is saved |
| T8 | File or field content leaks into logs or model text | NFR-05 logging; a test pins the absence of a sentinel value; model summaries carry field names, not values |
| T9 | Routing regressions | Three new tools with disjoint descriptions; a routing eval each phase over all tools |
| T10 | A stale draft committed | The commit re-validates the lookups and the caller's rights; the TTL expires drafts |

## 8. Routing-eval impact

- +3 model-visible tools (19 → 22).
- New prompt rows for each tool, with files and without, and in Chat and Cowork:
  - "create a matter …";
  - "show matter X";
  - "update the title of matter X to …";
  - "assign matter X to …";
  - "change the assigned attorney on X" (a control: must reach the tool and be refused as not editable in v1);
  - "update the matter from this file".
- Controls for the nearby tools:
  - `find_records` ("find matter X");
  - `get_matter_summary` ("summarise matter X");
  - `create_task` ("add a task to matter X");
  - `compose_email`;
  - Microsoft 365's own "create" and "update" actions.
- Bar: FR-17, each tool picked in 7 of 8 prompts, controls picked at most 1 in 12. Owner-accepted guidance still holds: say "in Spaarke".
- **Expected risk:** "update the matter" with an attached file may go to Copilot's own file handling. The tool description and a `spaarke-records` Copilot skill (`src/solutions/CopilotPlugins/spaarke/skills/`) address it, as `spaarke-email` did in r2.

## 9. Component justification (root §11)

| New surface | Existing | Extension? | Cost of doing nothing |
|---|---|---|---|
| Create widget + MCP adapters | Console `CreateMatterWizard` / `CreateProjectWizard`; r2 widget transport | Wraps the existing wizard behind its existing seam | Copilot can't create a matter or project |
| `spaarke_create_record`, `spaarke_get_record_draft`, `spaarke_commit_record_create` | child-records route + `RecordCreationService`; the chat hand-off file leg | Same service and request shape; same staging pattern | The same |
| Detached pre-fill start | `MatterPreFillService` / `ProjectPreFillService`; r2's detached caller run | Calls the services unchanged; reuses the detached-run mechanism if it fits | An attached file can't pre-fill (owner requirement 1), or the user waits with no progress (Q3) |
| Record card widget (summary + confirm) | `RecordHeader` / `RecordSection` PCFs (Xrm-bound), `RecordCardShell` (shell) | None of them runs outside Dataverse | No view (requirement 2) and no confirm step for changes (requirement 3, Q1) |
| `spaarke_show_record`, `spaarke_get_record_card` | `find_records` (rows), `get_matter_summary` (AI text) | Different output: the record's fields | The same |
| `spaarke_update_record`, `spaarke_save_record_changes`, `RecordUpdateService` | `DataverseUpdateRecordHandler` | Extract its checks into one service both use | No Copilot update; or the update rules duplicated (ADR-002) |
| `RecordFieldSets` | Hard-coded wizard fields; `RecordTableRules` | Beside the registry, checked against it | No standard card; no limit on which fields Copilot can write |
| `spaarke_search_record_lookup` | r1 `spaarke_search_decision_lookup` | Generalise it if its shape fits (not verified) | Lookups have no data source in the widgets |
| Draft store | `DocBinaryResource` chat staging | Same cache pattern, its own key | Files and proposals can't move between the model call and the widget |

## 10. Placement justification (`.claude/constraints/bff-extensions.md`)

- **In the BFF:** the tools are on the existing MCP host, and the services are BFF services. No new host, no new route outside `/mcp`, no new package.
- **CRUD→AI boundary:** pre-fill is consumed through the existing `IWorkspacePrefillAi` facade (`Services/Ai/PublicContracts/`), so there is no new direct AI dependency.
- **Size and CVE:** each PR measures the publish-size delta against a fresh master build. Two widgets are embedded like the existing five: the wizard widget's size is not verified, and the card widget is small. Each PR also checks for no new HIGH CVE.

```
<hot-path-declaration>
  <bff>Y — Api/Mcp/LegalOperations/Records/** (tools, 2 widget resources); Services/Records/** (RecordFieldSets, RecordUpdateService, draft store); Services/RecordCreation/** (server-side file save after commit); Services/Ai/Handlers/DataverseUpdateRecordHandler (moves onto RecordUpdateService); csproj (widget embeds)</bff>
  <spaarkeai>N — src/solutions/SpaarkeAi/** untouched. Shared Spaarke.UI.Components changes: CreateMatterWizard / CreateProjectWizard seam fixes and a "hide Next Steps" prop (Console behaviour unchanged, existing tests)</spaarkeai>
  <ci-workflows>Y — publish-bff-artifact.yml builds and verifies two more widgets; ci-tier1-blocking.yml runs their jest</ci-workflows>
  <skill-directives>N (mcp-tool-handler / widget-design may gain a "record widgets" note at wrap-up)</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

## 11. ADR tensions

- **ADR-028 A10 and the app-only write inside `RecordCreationService`.** This is the existing amended model, used by the Console. **Path C, comply.**
- **ADR-002 (one owner per invariant).** `RecordUpdateService` moves the update rules out of the chat handler into one service. **Path C.**
- **r2's rule "each Copilot tool wraps the service its REST route uses" — the update tools (owner Q2, explained).**
  - **The rule:** mcp-r2 required every Copilot tool to call the same server code that an ordinary BFF web route (REST API) uses, so Copilot and the Console can never apply different rules.
  - **The gap:** Spaarke has **no** web route that updates a matter's or project's fields. The only update code sits inside the Console chat's update tool (`DataverseUpdateRecordHandler`).
  - **"The new server route"** in v0.3 was a proposed `GET`/`PATCH /api/v1/records/{type}/{id}/form`, added so the Console and the SPA could use the same form. You decided the Console and the SPA don't need it (Q11), so v0.4 drops it.
  - **What remains:** both the Copilot update tool and the Console chat call one shared `RecordUpdateService`. One owner of the rules, but no web route in front of it.
  - **Decision (owner 2026-12-11, D-003):** "no new server route; follow our standard."
    - The update tools wrap `RecordUpdateService`, the service the Console chat also uses, because no REST update route exists.
    - Recorded as a documented project exception under the root CLAUDE.md §6.5 standard (**Path A**). The spec carries it in its ADR Tensions section, and the PRs cite it.
- **r2's 30 s rule and the pre-fill.** The pre-fill runs detached and the widget polls (§5.1), so no tool exceeds 30 s. **Path C.**
- **ADR-052 and the detached pre-fill run.**
  - If r2's detached caller-run amendment covers an Action run, this is **Path C**.
  - If not, a one-line extension of that amendment is needed (**Path B**), decided at spec time with uac-r2.
- **ADR-002 WP-3, the project wizard's client-side raw `$ref` write.** It moves behind the seam; uac-r2 decides whether it becomes a BFF call.

## 12. Phases

| Phase | Content | Exit |
|---|---|---|
| **0. Foundation and proofs** | **Spikes:** (a) does Chat pass a `contentEncoding: base64` file to a tool? (b) does a file picker work inside a widget in Chat and Cowork? (c) does r2's detached caller run cover a pre-fill Action run? (d) the 30 MB MCP request limit with base64 files, and its refusal as an isError result. (e) **Pre-fill baseline:** p50 and p95 of today's Console pre-fill, with the extraction vs AI split. **Settle:** field-set columns against Dataverse (Title, Description, Assigned To). **Build:** `RecordFieldSets`, draft store, `spaarke_show_record` + `spaarke_get_record_card` + record card widget (summary mode); ledger file; routing baseline | Summary card live on dev in Chat and Cowork; spike answers and the pre-fill baseline reported to the owner; owner confirms the field-set columns |
| **1. Create** | Pre-fill speed work with consolidation-r1 (target p95 ≤ 15 s); wizard seam fixes and the hide-Next-Steps prop; create widget with MCP adapters and the progress indicator; `create_record` (detached pre-fill start), `get_record_draft`, `search_record_lookup`, `commit_record_create`; server-side file save; `spaarke-records` skill if routing needs it | Matter and project created from Cowork with a file (pre-filled within target, progress shown, file saved) and from Chat with text; routing eval; uac-r2 review |
| **2. Update** | `RecordUpdateService` (chat handler moved onto it); card confirm mode; `update_record`, `save_record_changes`; the save-file question | "Update the title to …" and "assign it to …" in Chat and Cowork; update from a file in Cowork; concurrency refusal tested; routing eval |
| **3. More** | Work assignment (its Xrm seam first); a wider extraction Action for updates (with consolidation-r1); more record types and fields by demand | Per item |
| **Wrap-up** | Docs (MCP tool guide records section, architecture), user guidance, test diet | Standard 090 |

- r3 starts now, alongside r2's wrap-up (Q10). Each task that touches `Api/Mcp/**`, the MCP ledger or the widget transport is agreed with the mcp-r2 session first.
- Each dev deploy goes through uac-r2 with the owner's per-SHA go.
- No Dataverse schema change is expected; if Phase 0 finds one, it needs the owner's go.

## 13. Not taken

- **Generic create and update tools that write directly behind a table allow-list** (v0.1). Not taken: the owner wants the wizard and confirm cards, and direct model writes rely on the host's consent prompt (NFR-06).
- **One tool per record type** (v0.1). Not taken: routing cost, and duplication of what field sets express.
- **A host-neutral `RecordForm` with REST form routes for the Console and the SPA** (v0.3). Not taken: the owner wants Copilot only and no full edit screens (Q11).

## 14. Risks

- **R1 — Copilot Chat may give no file to the tool.** Chat pre-fills from the text the model read, and the file is not saved (accepted, Q9). Cowork is unaffected. Say this in user guidance.
- **R2 — wizard bundle size** in a widget (the 3 MB ceiling). Mitigation: a Phase 1 spike first, and lazy-load the steps.
- **R3 — wizard seam gaps** beyond the three found. Mitigation: a Phase 1 spike runs the wizard with a fake BFF-backed data service before the tools are built.
- **R4 — the pre-fill covers only the create fields.** Updates from a file can propose only those fields (accepted, Q5).
- **R5 — r2 still owns `Api/Mcp/**`** until its wrap-up. r3 starts now, so file ownership is agreed per task with mcp-r2.
- **R6 — `RecordUpdateService` extraction** must keep the Console chat's update behaviour byte for byte (frozen-bytes tests).
- **R7 — routing:** "show / update matter X" overlaps `find_records` and `get_matter_summary`.
- **R8 — pre-fill speed.** Today's latency is not measured; the AI cap is 45 s. Phase 0 reports before Phase 1 commits.
- **R9 — users may ask to change Assigned Attorney or Paralegal.** Those are not in the v1 field set (Q12). The refusal names the editable fields; watch for it in the routing eval and the E2E.
- **R10 — file size per call.** The 30 MB request limit stays, so about 22 MB of files per call. Users with larger sets get a clear refusal; raising the limit is a later owner decision.

## 15. Coordination

| With | What |
|---|---|
| uac-r2 | Caller-path review of every tool, `RecordUpdateService` and the draft store; the dev deploy gate; the project wizard `$ref` write |
| mcp-r2 | `Api/Mcp/**`, ledger and widget-transport ownership until its wrap-up (r3 starts now: agree per task); the routing-eval method |
| consolidation-r1 | Owner of `MatterPreFillService`, `ProjectPreFillService` and their Bindings: sends r3 any contract change first (agreed 2026-12-11); pre-fill speed levers (Action input, model); a project "not configured" reason field if needed; a wider extraction Action later |
| Owners of the shared wizards (`Spaarke.UI.Components` CreateRecordWizard, Create Matter and Create Project) | Seam fixes and the hide-Next-Steps prop, Console behaviour unchanged |
| Field-mapping and `RecordTableRules` owners | Field sets checked against the registry; field mapping on Copilot creates |
| spaarke-ontology-platform-r1 | Record-type and field labels on the cards and in the tool descriptions |
| spaarke-legal-ai-accelerator-r1 | File research (#3257); keep Cowork file findings in one place |
| ebilling-r1 | Invoices stay out (EB-D-194) |

## 16. Owner questions

**Answered 2026-12-11** (`notes/decisions.md` D-001, D-002):

| Q | Answer |
|---|---|
| 1. Widgets first | Yes: the user presses Create |
| 3. Pre-fill time | As fast as possible, goal under 15 s, with a progress indicator (§5.1) |
| 4. Field set | Number (auto), Title, Description, Matter/Project Type, Practice Area, Assigned To (§4.3) |
| 5. Update extraction | The pre-fill fields are OK for now |
| 6. Files on update | Ask the user whether to save the file to the documents (§3.3) |
| 7. Next Steps | Hide them in the Copilot wizard |
| 8. File limits | 5 files, 10 MB each |
| 9. Chat without files | OK: pre-fill from what Copilot read, with Cowork as the full path |
| 10. Sequencing | Start now |
| 11. View and edit | A read-only summary card in an Adaptive Card style; conversational edits ("update the title to …"), no full edit screens; Copilot only, not the Console or the SPA |

| 2. Update tools | No new server route; the tools call the shared `RecordUpdateService`, as a documented exception (§11) |
| 12. Assigned To | The record's own Assigned To field; Assigned Attorney / Paralegal are not in v1 (§4.3) |
| Request size | Keep the 30 MB limit for now (§4.4) |

**No questions are open.** Next: `/design-to-spec` in the mcp-r3 session.
