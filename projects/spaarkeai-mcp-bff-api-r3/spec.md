# Spaarke MCP r3 — create, view and update records from Copilot - AI Implementation Specification

> **Status**: Ready for Implementation
> **Created**: 2026-12-12
> **Source**: design.md (v0.5, 2026-12-11) plus the owner's answers in the design-to-spec interview (`notes/decisions.md` D-004)
> **Code facts** were checked on origin/master 8599517c8b. `BFF/` = `src/server/api/Sprk.Bff.Api/`; `UIC/` = `src/client/shared/Spaarke.UI.Components/src/`.

## Executive Summary

Spaarke for Microsoft 365 Copilot can read most of Spaarke but cannot create or change a matter or project. mcp-r3 adds three model-visible MCP tools and two MCP App widgets to the existing `/mcp/legal-operations` server:
- **Create:** the Console's own Create Matter or Create Project wizard opens in Copilot, pre-filled from the user's words and attached files.
- **View:** a read-only summary card.
- **Update:** conversational changes confirmed on a small card.

Every write happens only when the user presses Create or Save in a widget, runs as the signed-in user, and goes through the same server services the Console uses.

## Scope

### In Scope
- Matter and project records, in Copilot Chat and Cowork.
- **Create:** `spaarke_create_record` stages a draft with field hints and up to 30 MB of attached files, then opens the Create wizard in the record-create widget. AI pre-fill runs as a background job and shows its progress. The user presses Create; the record is created through `RecordCreationService`, and the files are saved as documents on the new record.
- **View:** `spaarke_show_record` opens a read-only summary card in an Adaptive Card style: Number, Title, Description, Type, Practice Area, Assigned To, and Open in Spaarke.
- **Update:** `spaarke_update_record` stages targeted field changes from the user's words, or proposals from an attached file. A confirm card shows only the changed fields and asks whether to save the file to the record's documents. The user presses Save; the changes are saved through a new shared `RecordUpdateService`.
- **App-only tools for the widgets:** `spaarke_get_record_draft`, `spaarke_get_record_card`, `spaarke_search_record_lookup`, `spaarke_commit_record_create`, `spaarke_save_record_changes`.
- **Supporting changes:**
  - a server-owned `RecordFieldSets` (the Copilot write allow-list);
  - a Redis draft store;
  - a pre-fill job handler on the existing `sdap-jobs` queue;
  - extracting `RecordUpdateService` out of the Console chat's `DataverseUpdateRecordHandler`;
  - raising the MCP route's request-body limit;
  - seam fixes and a hide-Next-Steps prop on the shared Create wizards;
  - a `spaarke-records` Copilot skill if routing needs it;
  - a routing eval;
  - docs.

### Out of Scope
- Full record-edit forms or screens (owner Q11).
- Showing these widgets in the Console or the External Access SPA (Q11).
- Delete; bulk creates or updates; secure-from-creation roots (`?secure=true`); access-control changes.
- Invoices (EB-D-194).
- A second MCP route or connector (r1 Q2). Dataverse's built-in MCP for end users.
- Assigned Attorney, Assigned Paralegal, Assigned Law Firm and other fields outside the field set, for **update**. The Create wizard keeps setting them as it does today (Q12).
- A new REST route for updating records (D-003 Q2).
- Work assignments, more record types and a wider extraction Action for updates: Phase 3, separate decisions.
- Sending files from Copilot Chat to a tool. This is not documented for Chat, and the owner accepts text-only pre-fill there (Q9). Phase 0 spike (a) only checks it.
- Raising the 10 MB per-file pre-fill limit, which consolidation-r1 owns.

### Affected Areas
- `BFF/Api/Mcp/LegalOperations/Records/` (new): eight tools and two widget resources. Patterns: `LegalOperations/Tasks/CreateTaskTool.cs`, `Decisions/CompleteDecisionTool.cs`, `Email/` (compose → app-only send).
- `BFF/Api/Mcp/McpEndpoints.cs`: `MaxRequestBodyBytes`, currently 256 KiB, at `:44`. Owned by mcp-r2 until its wrap-up; agree the change with it.
- `BFF/Services/Records/` (new): `RecordFieldSets`, `RecordUpdateService`, the draft store.
- `BFF/Services/RecordCreation/` and `BFF/Services/Documents/`: server-side file save after commit (a service composing the wizard's server file pipeline, task 022) and `RecordTableRules` checks of the field set.
- `BFF/Services/Ai/Handlers/DataverseUpdateRecordHandler.cs`: moves onto `RecordUpdateService` with unchanged behaviour.
- `BFF/Services/Jobs/` (or `Services/Records/Jobs/`): a new `IJobHandler` for the record pre-fill, on `sdap-jobs`.
- `BFF/Services/Workspace/MatterPreFillService.cs`, `ProjectPreFillService.cs`: an entry point that takes tenant + staged files, owned by consolidation-r1 (Dependencies).
- `BFF/Infrastructure/DI/*Module.cs`: registrations in an existing module (ADR-010).
- `UIC/components/CreateMatterWizard/`, `CreateProjectWizard/`, `CreateRecordWizard/`: seam fixes and a hide-Next-Steps prop, with the Console's behaviour unchanged.
- `src/client/widgets/spaarke-record-create/` and `src/client/widgets/spaarke-record-card/` (new), using `src/client/widgets/shared/mcp/`.
- `src/solutions/CopilotPlugins/spaarke/`: tool descriptions, an optional `spaarke-records` skill, the package version.
- `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp.Records.cs` (new ledger file); `tests/integration/Mcp.Conformance.Host/`.
- `.github/workflows/publish-bff-artifact.yml`, `ci-tier1-blocking.yml`: build, verify and test the two widgets.
- `docs/guides/HOW-TO-ADD-AN-MCP-TOOL.md`, `docs/architecture/SPAARKE-MCP-SERVER-ARCHITECTURE.md`: a records section.

## Requirements

### Functional Requirements

**Create**

1. **FR-01 — Stage a create draft (`spaarke_create_record`, model-visible).**
   - **Inputs:** `recordType` (`matter` | `project`), `fields` (plain-word hints: title, type, practice area, assigned to, description), optional `files` (`contentEncoding: base64`, each with name and content) and `idempotencyKey`.
   - **Behaviour:**
     - Checks that the caller may create the record type, with the same privilege check the child-records route uses.
     - Validates the files (FR-02).
     - Writes the draft to the draft store (FR-14), queues the pre-fill job when files are present (FR-03), and returns.
     - Writes nothing to Dataverse.
   - **Acceptance:**
     - (a) It returns a slim summary ("Draft matter ready for review; N files attached") with `structuredContent` `{draftId}` and opens `ui://spaarke/record-create.html`.
     - (b) A caller without Create privilege gets `isError` with the route's reason code and no draft is stored.
     - (c) A null or unauthenticated caller gets `isError UserContextRequired`.
     - (d) The same `idempotencyKey` returns the same draft.
     - (e) The call answers in under 30 s with a 30 MB file set.
     - (f) The model-visible text carries no field values from files and no file content.

2. **FR-02 — File limits.**
   - **Limits:** at most 5 files per draft, at most 10 MB each, at most 30 MB in total (decoded). The pre-fill allow-list applies: `.pdf`, `.docx`, `.xlsx`, `.eml` (`MatterPreFillService.AllowedExtensions`).
   - **Acceptance:**
     - (a) A 6th file, a file over 10 MB, a total over 30 MB, or a disallowed type is refused with `isError`:
       - `record.files_too_many`;
       - `record.files_too_large` (the message names the limit and suggests fewer or smaller files);
       - `record.file_type_not_allowed`.
       Nothing is staged in any of these cases.
     - (b) Bad base64 gets `record.file_invalid`.
     - (c) The per-file rule matches the Console wizard (`FileUploadZone.tsx:35`, 10 MB).

3. **FR-03 — Pre-fill as a queued job, with stages.**
   - **Behaviour:**
     - The job carries the draft id, tenant and caller `oid`, and no file bytes (ADR-015, ADR-004).
     - The handler reads the files from the draft store and calls the existing pre-fill services unchanged (`MatterPreFillService` / `ProjectPreFillService`, the bound Action through `IWorkspacePrefillAi`).
     - It writes the stage and result into the draft. The stages are `queued → reading → extracting → done | nothing_found | not_configured | failed`.
     - It is idempotent per draft (ADR-052 MUST).
   - **Acceptance:**
     - (a) `spaarke_get_record_draft` shows each stage as it is reached.
     - (b) A Binding with no Action gives `not_configured`. An extraction with no text gives `nothing_found`. An AI timeout (the services' 45 s cap) gives `failed`. None of these fails the draft: the form stays usable.
     - (c) A redelivered job message does not run the AI twice for the same draft.
     - (d) No tool call waits on the job.
     - (e) The job needs and holds no user token.

4. **FR-04 — Create widget (`ui://spaarke/record-create.html`, `src/client/widgets/spaarke-record-create`).**
   - **What it is:** it hosts `CreateMatterWizard` / `CreateProjectWizard` from `@spaarke/ui-components` behind MCP adapters:
     - `IDataService` (lookups, through FR-05);
     - `IUploadService` (files already staged; they are saved by FR-06);
     - an `authenticatedFetch` shim that reads the pre-fill result from `spaarke_get_record_draft` and sends Create to `spaarke_commit_record_create`.
   - **Seeding:** `initialFormValues` come from the model's hints. The staged files show as added on **Add file(s)**.
   - **Acceptance:**
     - (a) A progress indicator shows "Reading your file → Finding details → Filling the form → Done" from the job's stages, polled about once a second.
     - (b) The fields fill when the result lands, and the form stays editable meanwhile.
     - (c) A `failed`, `nothing_found` or `not_configured` outcome says so in one line.
     - (d) Next Steps are not shown (FR-16 prop).
     - (e) The wizard's existing merge rules decide between hints and AI values.
     - (f) It works in light, dark and high-contrast, and by keyboard.
     - (g) `_meta.ui.csp` is empty, and every call goes through MCP tools.
     - (h) The bundle is under 1 MB if possible and under 3 MB in any case (measured in Phase 1).

5. **FR-05 — Lookup search (`spaarke_search_record_lookup`, app-only).**
   - **Behaviour:** returns candidates for matter type, project type, practice area and contact (Assigned To), searched as the caller. The wizard's own fuzzy match runs on them.
   - **Acceptance:**
     - (a) It returns only rows the caller can read.
     - (b) Results are capped and under 64 KiB.
     - (c) It is built by generalising r1's `SearchDecisionLookupTool` if its shape fits; otherwise the task records why not (§11).
     - (d) It is not model-visible.

6. **FR-06 — Commit (`spaarke_commit_record_create`, app-only).**
   - **Behaviour:**
     - Re-validates the draft: it belongs to the caller, it hasn't expired, the caller still has the rights, and the lookups still resolve.
     - Builds the **same request the child-records route builds** and calls `RecordCreationService.CreateAsync`, field mapping included.
     - Saves each staged file into the new record's container as a `sprk_document` linked to the record, as the wizard does today. This runs on the server, composing the wizard's existing server file pipeline (record container upload `OBOEndpoints.cs:102` → `sprk_document` via child records → `DocumentContainerRelocator.AttachFileAsync` and its indexing enqueue) in one service (task 022) over `SpeFileStore` (ADR-007). Corrected 2026-12-12: the chat persist endpoint uploads to a staging container and creates no `sprk_document`, so it is not the source.
     - Deletes the draft.
   - **Acceptance:**
     - (a) It returns `{id, number, title, consoleLink}` and any file warnings.
     - (b) A file that fails to save is a warning; the record still stands.
     - (c) A second call with the same idempotency key creates nothing new.
     - (d) Another user's or an expired draft id is refused as not found.
     - (e) Writer-only and server-owned columns cannot be set (`RecordTableRules`).
     - (f) RAG indexing of the saved files is queued as for wizard uploads.

**View**

7. **FR-07 — Show a record (`spaarke_show_record`, model-visible, read-only).**
   - **Inputs:** `recordType` and `record` (an id, a number or a title).
   - **Behaviour:** resolves `record` to exactly one record the caller can read, then opens `ui://spaarke/record-card.html` in summary mode.
   - **Acceptance:**
     - (a) No match, or more than one, is `isError` with the candidates' numbers and titles (at most 5) and no card.
     - (b) The model-visible text is number, title, type and practice area only.
     - (c) "Summarise matter X" stays on `spaarke_get_matter_summary`, and "find matter X" on `spaarke_find_records` (routing eval, FR-18).

8. **FR-08 — Card data (`spaarke_get_record_card`, app-only, read-only).**
   - **Behaviour:** returns the field-set values, the row version and the Open in Spaarke link, read as the caller.
   - **Acceptance:**
     - (a) Only `RecordFieldSets` fields are returned.
     - (b) Secured fields the caller can't read are omitted, never shown empty as if blank (NFR-07).
     - (c) Under 64 KiB.

9. **FR-09 — Record card widget (`src/client/widgets/spaarke-record-card`).**
   - **Two modes in one bundle:**
     - **summary:** a header with record-type icon, number and title; a FactSet-style list (Description, Type, Practice Area, Assigned To); Open in Spaarke; the hint "To change a field, tell Copilot, for example 'update the title to …'".
     - **confirm:** FR-11.
   - **Acceptance:**
     - (a) Fluent v9 tokens; light, dark and high-contrast; keyboard operable; no custom fonts; empty CSP.
     - (b) It is not an actual Adaptive Card.
     - (c) The bundle is well under 1 MB.
     - (d) It uses `RecordCardShell` only if that brings no Xrm dependency.

**Update**

10. **FR-10 — Stage changes (`spaarke_update_record`, model-visible).**
    - **Inputs:** `recordType`, `record` (resolved as in FR-07), `changes` (`{field, value}[]` using field-set labels and synonyms), optional `files` (FR-02 limits) and `idempotencyKey`.
    - **Behaviour:**
      - Reads the record and its version as the caller.
      - Validates each field against `RecordFieldSets`.
      - Resolves each lookup value to exactly one readable match, or to a list of candidates.
      - When files are present, queues the pre-fill job (FR-03), which proposes changes for the pre-fill fields only (Q5).
      - Stages the proposal and opens the card in confirm mode.
      - Writes nothing to Dataverse.
    - **Acceptance:**
      - (a) A field outside the field set (for example "assigned attorney") is refused with `isError record.field_not_editable`, naming the editable fields.
      - (b) A field set to its current value is dropped; if nothing is left to change, the result says so and no card opens.
      - (c) Model-visible text names the fields, never the values.
      - (d) The same `idempotencyKey` returns the same proposal.

11. **FR-11 — Confirm card (confirm mode of FR-09).**
    - **Shows:** only the changed fields, each as old → new, with its source (typed or file) and an include tick. Several or no lookup matches show a candidate pick. File proposals arrive when the job finishes, with progress shown.
    - **File question:** when a file is attached, "Save this file to the matter's documents?" (or the project's), with no answer preselected (Q6).
    - **Buttons:** Save, Cancel, Open in Spaarke.
    - **Acceptance:**
      - (a) No other field can be edited.
      - (b) Save is disabled until every ticked lookup has exactly one value and the file question is answered.
      - (c) Cancel deletes the proposal.

12. **FR-12 — Save (`spaarke_save_record_changes`, app-only).**
    - **Behaviour:** applies the ticked changes through `RecordUpdateService` with `If-Match` on the version read in FR-10. On Yes, it saves the file as a `sprk_document` on the record (the FR-06 path).
    - **Acceptance:**
      - (a) A record changed meanwhile is refused with `isError record.changed` ("the record changed; ask again") and nothing is written.
      - (b) It returns the summary card with the saved values; the model sees which fields changed, not their values.
      - (c) The same idempotency key doesn't write twice.
      - (d) A file-save failure is a warning, and the field changes still stand.

**Supporting**

13. **FR-13 — `RecordUpdateService` (`BFF/Services/Records/`).**
    - **What it is:** one owner of the record-update rules (ADR-002), extracted from `DataverseUpdateRecordHandler`: its column checks (`ValidateChat`), its read-needing pre-confirm refusal (`ValidateChatBeforeConfirmAsync`), its execute-time checks and its OBO PATCH.
    - **Concurrency:**
      - Copilot uses `IDataverseUserClient.PatchAsync(path, body, expectedVersion, ct)`, which sends `If-Match: W/"{version}"` (`IDataverseUserClient.cs:128`).
      - The Console chat keeps `If-Match: *`.
    - **Acceptance:**
      - (a) The chat handler's behaviour is unchanged, proved by frozen-bytes tests written before the move.
      - (b) Both callers go through the one service: no copied checks (ArchTest or review).
      - (c) A 412 from Dataverse maps to `record.changed`.

14. **FR-14 — `RecordFieldSets` (`BFF/Services/Records/`).**
    - **What it is:** one server definition per record type: fields, labels, model synonyms ("name" → Title), editable flags and lookup targets. It is the Copilot write allow-list.
    - **Matter:**
      - Number (`sprk_matternumber`, read-only);
      - Title (`sprk_mattername`) and Description (`sprk_matterdescription`) (D-005);
      - Matter Type (`sprk_mattertype`, lookup to `sprk_mattertype_ref`; `RecordTableRules.cs:219`);
      - Practice Area (`sprk_practicearea`, lookup to `sprk_practicearea_ref`);
      - Assigned To (`sprk_assignedtointernal`, contact; `RecordTableRules.cs:202`).
    - **Project:**
      - Number (`sprk_projectnumber`);
      - Title (`sprk_projectname`);
      - Description (`sprk_projectdescription`);
      - Project Type (`sprk_projecttype_ref`, the lookup column carries the table's name; `RecordTableRules.cs:247-248`);
      - Practice Area (`sprk_practicearea`, lookup to `sprk_practicearea_ref`);
      - Assigned To (`sprk_assignedtointernal`, contact; D-005).
    - **Not editable in v1:** Assigned To External (`sprk_assignedtoexternal`), Assigned Attorney 1/2, Assigned Paralegal 1/2, Assigned Law Firm 1/2. A request to change them is refused with the editable fields named.
    - **Acceptance:**
      - (a) A test proves every editable field passes `RecordTableRules`: not server-owned, not writer-only, not fixed after create.
      - (b) The columns above match the SpaarkeMaster solution schema (checked 2026-12-12, D-005); Phase 0 re-checks them against DEV Dataverse by display name.

15. **FR-15 — Draft store (Redis, `ITenantCache`, ADR-009).**
    - **What it is:** drafts and proposals with their files and the pre-fill result, keyed by tenant + caller `oid` + draft id. TTL 4 h, the chat-upload pattern (`ChatDocumentEndpoints.cs:91`, `DocBinaryResource`).
    - **Acceptance:**
      - (a) A different caller, or a different tenant, reads the draft as not found.
      - (b) Create, Save and Cancel delete the draft and its files.
      - (c) Expiry after 4 h.
      - (d) Authorization decisions are never cached: commit and save re-check (ADR-009).
      - (e) When the cache is unavailable (it throws; there is no Null `ITenantCache` — `CacheModule` registers Redis, in-memory only in Development/Testing), the tools fail closed with an `isError` reason code and stage nothing (ADR-032 spirit, corrected 2026-12-12).

16. **FR-16 — Wizard seam fixes and the hide-Next-Steps prop (`UIC`).**
    - **What changes:**
      - The direct Dataverse calls in `CreateMatterWizard.tsx` (`:75`, `:122-125`, the project↔matter `$ref`) and `CreateProjectWizard.tsx` (`:75-77`) move behind `dataService` or a BFF call.
      - `CreateProjectStep.tsx:313`'s plain-`fetch` fallback is removed or kept behind the seam.
      - A new prop hides the Next Steps step.
    - **Acceptance:**
      - (a) The Console's uses of both wizards pass their existing tests unchanged.
      - (b) The Console keeps its Next Steps.
      - (c) The wizard runs in a test harness with a fake non-Xrm `IDataService` (the Phase 1 spike).
      - (d) uac-r2 decides whether the `$ref` write becomes a BFF call (ADR-002 WP-3, ADR Tensions).

17. **FR-17 — MCP request-body limit.**
    - **What changes:** raise `McpEndpoints.MaxRequestBodyBytes` from 256 KiB so 30 MB of decoded files plus the JSON-RPC envelope fit in one call, about 42 MB (owner, D-004).
    - **Acceptance:**
      - (a) A 30 MB file set reaches the tool.
      - (b) A request over the route limit gets Kestrel's 413, a known limit: it can't be an `isError` result.
      - (c) Authentication and the rate limit still run, and the Origin check is unchanged.
      - (d) Agreed with mcp-r2 before the change lands. The XML doc on the constant says why.

18. **FR-18 — Routing eval.**
    - **What it covers:** +3 model-visible tools (19 → 22). New prompt rows, with and without files, in Chat and Cowork:
      - "create a matter …";
      - "show matter X";
      - "update the title of matter X to …";
      - "assign matter X to …";
      - "change the assigned attorney on X" (must reach `update_record` and be refused as not editable);
      - "update the matter from this file".
      Controls: `find_records`, `get_matter_summary`, `create_task`, `compose_email`, and Microsoft 365's own create and update.
    - **Acceptance:** r2's FR-17 bar (each tool picked in 7 of 8 prompts; each control misrouted in at most 1 of 12), in every phase that adds or renames a tool or changes a description. A `spaarke-records` skill is added if the bar isn't met without one.

19. **FR-19 — Docs and user guidance.**
    - **Acceptance:**
      - The MCP tool guide and the MCP architecture doc gain a records section.
      - User guidance says Chat pre-fills from text only, gives the file limits, says Assigned Attorney and Paralegal can't be changed from Copilot in v1, and recommends saying "in Spaarke".

### Non-Functional Requirements
- **NFR-01 — Time.** Every tool call answers within 30 s (r2 rule). The pre-fill never runs inside a tool call. Exception (owner, 2026-12-29): `spaarke_commit_record_create` with about 30 MB of files may take longer (`notes/decisions.md`).
- **NFR-02 — Size.** Every tool result is under 64 KiB at realistic maxima.
- **NFR-03 — Pre-fill speed.** p95 ≤ 15 s from the user's request to a filled form, for a typical file (one DOCX or PDF of about 20 pages or fewer; the exact definition is set in Phase 0).
  - Phase 0 measures the Console baseline (p50/p95, extraction vs AI split) and reports the gap and the levers (input cut, model deployment, parallel extraction, queue delay) to the owner before Phase 1 commits to the number.
  - Speed levers inside the pre-fill services and Bindings are consolidation-r1's to apply.
- **NFR-04 — Writes.**
  - Every write needs the user's press in a widget.
  - Model-visible tools stage only.
  - Write tools take an idempotency key (`McpIdempotency`).
  - Nothing relies on the host's consent prompt (r2 NFR-06).
- **NFR-05 — Logging.** Logs carry only the tool name, outcome or reason code, latency, counts, sizes and correlation id; `oid`/`tid` only as opaque ids. Never field values, file names, file text, query text, tokens, names, emails or UPNs. A test pins the absence of a sentinel value in logs and model text.
- **NFR-06 — Kill switch.** `Mcp:Enabled=false` turns off every new tool and both widgets (ADR-032).
- **NFR-07 — Data exposure.** No privileged or secured field appears in model-visible output or in a card the caller couldn't read in Spaarke.
- **NFR-08 — Conformance.** The MCP conformance host stays green with every tool registered. The ledger entry lands in the same diff as each tool.
- **NFR-09 — Accessibility and theme.** WCAG 2.1 AA; light, dark and high-contrast (ADR-021).
- **NFR-10 — BFF hygiene.** Each BFF-touching task measures its publish-size delta against a fresh master build (≥ +5 MB needs justification; ≤ 60 MB total) and adds no new HIGH CVE. The two embedded widget bundles count towards it.

## Technical Constraints

### Applicable ADRs
- **ADR-001 / ADR-008**: minimal API; the MCP route keeps its endpoint filters (auth, connector token, Origin check, rate limit).
- **ADR-002**: no plugins; one server-side owner per write invariant; wizards preview only; security fails closed; no product-code `Xrm.WebApi` write of a registered-invariant table (WP-3).
- **ADR-004 / ADR-017**: the pre-fill runs as an `IJobHandler` on `sdap-jobs`; idempotent; status visible.
- **ADR-007**: SPE file writes only through `SpeFileStore`.
- **ADR-009**: Redis through `IDistributedCache`/`ITenantCache`; versioned keys; no cached authorization decisions.
- **ADR-010**: concrete registrations in an existing feature module; no interface without a seam.
- **ADR-012 / ADR-021**: shared components stay host-agnostic; Fluent v9 only; semantic tokens; dark and high-contrast.
- **ADR-013**: CRUD-side code reaches AI only through `Services/Ai/PublicContracts/` (`IWorkspacePrefillAi`, through the pre-fill services).
- **ADR-015**: minimum text to the model; log identifiers, sizes and timings only; no document bytes in Service Bus payloads; cached sensitive content needs the owner's approval (given, D-004).
- **ADR-019**: errors are `isError` results with stable reason codes; no content in errors.
- **ADR-028 (A10)**: MCP tools run as the caller; no app-only fallback; `UserContextRequired`.
- **ADR-032**: kill switch and Null-Objects for gated services consumed by unconditional endpoints.
- **ADR-044**: GUIDs bare and lowercase at every boundary (`cleanGuid` in TS).
- **ADR-052**: background work placement; no new hand-rolled `BackgroundService`; the caller's token doesn't leave the request (the pre-fill job needs none).

### MUST Rules (from ADRs)
- ✅ MUST run every tool as the caller and refuse a missing caller with `UserContextRequired` (ADR-028 A10).
- ✅ MUST call the shared service the Console uses (`RecordCreationService`, `RecordUpdateService`, the pre-fill services); never copy an authorization check into a tool.
- ✅ MUST keep each invariant in one server-side owner: `RecordTableRules` for column rules, `RecordUpdateService` for update rules (ADR-002).
- ✅ MUST run background AI work through the Job Contract (ADR-004 / ADR-013), with the draft id in the payload and the bytes in Redis (ADR-015).
- ✅ MUST make the job handler idempotent per draft (ADR-052).
- ✅ MUST route SPE writes through `SpeFileStore` (ADR-007).
- ✅ MUST use `ITenantCache` with versioned keys, a 4 h TTL and caller-bound keys (ADR-009, ADR-015 approval).
- ✅ MUST return `isError` results with reason codes (ADR-019; r2 rule).
- ✅ MUST tag every tool `[McpArea(McpEndpoints.LegalOperationsArea)]` with explicit `readOnlyHint`/`destructiveHint`/`idempotentHint`, a title, and a "use for / not for" description of ≤ 1,024 characters.
- ✅ MUST qualify "playbook" in user-facing text (D-209).
- ❌ MUST NOT write to Dataverse from a model-visible tool.
- ❌ MUST NOT put file bytes in a Service Bus message, or log file names, file text or field values (ADR-015, NFR-05).
- ❌ MUST NOT cache authorization decisions (ADR-009).
- ❌ MUST NOT add a REST route for updates (D-003), a second MCP route, or a new package without §10 justification.
- ❌ MUST NOT build a detached `HttpContext` or carry a user token outside its request (ADR-052).
- ❌ MUST NOT change the Console's wizard behaviour (FR-16).

### Existing Patterns to Follow
- MCP write tool + idempotency: `BFF/Api/Mcp/LegalOperations/Tasks/CreateTaskTool.cs`, `Decisions/CompleteDecisionTool.cs`, `Api/Mcp/McpIdempotency.cs`.
- Model-visible stage → widget → app-only commit: `LegalOperations/Email/` (`spaarke_compose_email` → `spaarke_send_email`) and `src/client/widgets/spaarke-email-compose` (`useMcpEmailHostProps`, a Console component behind a seam).
- Widget polls a status tool: `src/client/widgets/spaarke-playbook-run` (`useRunController`) with `GetPlaybookRunTool`.
- Lookup tool: `LegalOperations/Decisions/SearchDecisionLookupTool.cs`.
- Job handler on `sdap-jobs` for AI over a file: `BFF/Services/Ai/Jobs/AppOnlyDocumentAnalysisJobHandler.cs` (idempotency key helper `:61`), producer `Services/Office/OfficeProfileQueue.cs`.
- Redis staging of files: `BFF/Api/Ai/ChatDocumentEndpoints.cs` (`DocBinaryResource` `:91`, write `:1118`). Save a file to a record as the wizard does: `Api/OBOEndpoints.cs:102` (record container upload), `DocumentContainerRelocator.AttachFileAsync` (`:534`) and its indexing enqueue (`:1123`) — not `ChatDocumentEndpoints.PersistDocumentAsync`, which targets a staging container.
- Create path: `BFF/Services/RecordCreation/RecordCreationService.cs` (`CreateAsync`), request shape from `Api/ChildRecordEndpoints.cs`.
- Versioned PATCH: `Infrastructure/Dataverse/IDataverseUserClient.cs:128`.
- Recipes: `docs/guides/HOW-TO-ADD-AN-MCP-TOOL.md`; skills `mcp-tool-handler`, `widget-design`, `fluent-v9-component`.

## Placement & New Components (per CLAUDE.md §10 / §11)

### Hot-Path Declaration

Copied from design.md §10, then updated for the owner's answers in D-004: `Api/Mcp/McpEndpoints.cs` and a job handler are now touched. design.md is kept unchanged as the owner's record.

```xml
<hot-path-declaration>
  <bff>Y — Api/Mcp/LegalOperations/Records/** (tools, 2 widget resources); Api/Mcp/McpEndpoints.cs (request-body limit, agreed with mcp-r2); Services/Records/** (RecordFieldSets, RecordUpdateService, draft store, pre-fill job handler); Services/RecordCreation/** (server-side file save after commit); Services/Ai/Handlers/DataverseUpdateRecordHandler (moves onto RecordUpdateService); Services/Workspace pre-fill entry point (consolidation-r1); csproj (widget embeds)</bff>
  <spaarkeai>N — src/solutions/SpaarkeAi/** untouched. Shared Spaarke.UI.Components changes: CreateMatterWizard / CreateProjectWizard seam fixes and a "hide Next Steps" prop (Console behaviour unchanged, existing tests)</spaarkeai>
  <ci-workflows>Y — publish-bff-artifact.yml builds and verifies two more widgets; ci-tier1-blocking.yml runs their jest</ci-workflows>
  <skill-directives>N (mcp-tool-handler / widget-design may gain a "record widgets" note at wrap-up)</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

**Placement justification** (`.claude/constraints/bff-extensions.md`; the ≤ 60 MB publish-size ceiling applies per task):
- **MCP tools:** on the existing MCP host in the BFF; no new route outside `/mcp`, no new host.
- **`RecordUpdateService` and `RecordFieldSets`:** BFF services beside `RecordCreationService` and `RecordTableRules`, which they extend and are checked against.
- **Draft store:** the BFF's existing Redis via `ITenantCache`.
- **Pre-fill job:** in-BFF, on the existing `sdap-jobs` Service Bus queue through `IJobHandler` (ADR-052 host: the BFF job processor). The signals:
  - It is user-triggered, short (≤ 45 s cap) and needs no user token.
  - It must survive a restart (the lesson from Office #1086).
  - It must not block a 30 s tool call.
  - No new host, timer or `BackgroundService`.
- **AI boundary:** pre-fill only through `IWorkspacePrefillAi` (PublicContracts) inside the existing services; no new direct AI dependency.
- **Packages:** none planned.
- **Widgets:** two embedded bundles like the existing five. The wizard widget's size is not measured yet (Phase 1 spike); the card widget is small.

### New Components (§11 three-question gate)

Overlaps come from `notes/reuse-scan.md`.

| New component | Existing overlap (`notes/reuse-scan.md`) | Can extend instead? | Cost-of-doing-nothing (concrete failure) |
|---|---|---|---|
| Record-create widget + MCP adapters | `CreateMatterWizard`/`CreateProjectWizard` (UIC); r2 transport `src/client/widgets/shared/mcp/`; email widget pattern | Yes: wraps the existing wizards behind their existing `IDataService`/`IUploadService` seam; no new wizard | Copilot can't create a matter or project (owner requirement 1) |
| `spaarke_create_record`, `spaarke_get_record_draft`, `spaarke_commit_record_create` | child-records route + `RecordCreationService.CreateAsync`; chat hand-off file leg (`useHandoffFileLeg.ts`) | Yes: same service and request shape; staging copies the chat pattern | The same: no draft to move from the model call to the widget, and no create |
| Record pre-fill job handler | `AppOnlyDocumentAnalysisJobHandler` (pattern); `MatterPreFillService`/`ProjectPreFillService` (logic) | Partly: a new `IJobHandler` is needed because the existing one profiles a saved `sprk_document`, not a draft; it calls the pre-fill services unchanged | An attached file can't pre-fill within the 30 s tool rule, or the user waits with no progress (Q3) |
| Pre-fill service entry point taking tenant + staged files | `MatterPreFillService.AnalyzeFilesAsync(IFormFileCollection, userId, HttpContext, ct)` | Yes: an overload on the existing services (consolidation-r1) | The job can't call the services without an `HttpContext` and form files |
| Record-card widget (summary + confirm) | `RecordCardShell`, `RecordHeaderShell` (UIC); `RecordHeader` PCF (Xrm-bound) | No: none is a FactSet card that runs outside Dataverse; `RecordCardShell` is reused for layout if it has no Xrm dependency | No view (requirement 2) and no confirm step for changes (requirement 3, Q1) |
| `spaarke_show_record`, `spaarke_get_record_card` | `spaarke_find_records` (rows), `spaarke_get_matter_summary` (AI narrative), `MatterSummaryWorkflow` reads | No: different output (the record's field-set values for a card); reads reuse the caller-read paths | The same as the card widget |
| `spaarke_update_record`, `spaarke_save_record_changes` | `DataverseUpdateRecordHandler` (Console chat) | Yes: through the extracted `RecordUpdateService` | No Copilot update (requirement 3) |
| `RecordUpdateService` | `DataverseUpdateRecordHandler` validation + PATCH; `IDataverseUserClient.PatchAsync(expectedVersion)` | Extraction, not new logic: the chat handler moves onto it | Update rules duplicated between chat and Copilot (ADR-002 one-owner breach) |
| `RecordFieldSets` | `RecordTableRules` (create, writer-only and fixed rules); hard-coded wizard fields | No: `RecordTableRules` says what may never be written, not which fields Copilot may write or how to label them; it sits beside it and is tested against it | No standard card, and no limit on which fields Copilot may write (T3) |
| `spaarke_search_record_lookup` | `SearchDecisionLookupTool` (r1) | Generalise it if its shape fits (Phase 1 decides) | The widgets have no lookup data source |
| Draft store | `DocBinaryResource` chat staging over `ITenantCache`; `McpIdempotency` storage | Yes: the same cache, its own resource key | Files and proposals can't move between the model call, the job and the widget |
| `McpEndpoints.MaxRequestBodyBytes` raise | — (modification of an existing constant) | Modify only | Files over 256 KiB can't reach the tool (owner: ≥ 30 MB) |
| Hide-Next-Steps prop | none found (searched `hideSteps`, `showNextSteps`, `skipSteps`, `hiddenSteps`, `enableNextSteps`) | Added to the existing wizard config | Next Steps (email, counsel, event) show in Copilot against the owner's Q7 |

## ADR Tensions (per CLAUDE.md §6.5)

| ADR | Rule challenged | Conflict | Path | Rationale |
|---|---|---|---|---|
| mcp-r1/r2 spec rule (ADR-028 A10 practice) | "Each MCP tool wraps the service its REST route uses" | No REST route updates a matter's or project's fields; the only update logic is in the Console chat's handler | **A** (owner D-003) | The update tools wrap `RecordUpdateService`, the one service the Console chat also uses. One owner of the rules, no new route (owner: "no new server route; follow our standard"). Cited in every update-tool PR; code review approves explicitly |
| ADR-002 | "One server-side owner per invariant" | Update rules live inside an AI chat handler | **C** | Extracting `RecordUpdateService` makes it the single owner for chat and Copilot |
| ADR-052 / ADR-004 / ADR-013 | Background work placement; the caller's token never leaves the request (detached-run exception limited to rows 1a/1b) | Pre-fill must not block a 30 s tool call; `DetachedPlaybookRunner` doesn't cover a run with no record | **C** (owner D-004) | The pre-fill runs as an `IJobHandler` on `sdap-jobs`, the pattern documents already use. It needs no user token, because the linear pre-fill uses only `tid` and the trace id. No amendment |
| ADR-015 | "MUST NOT cache sensitive content without explicit approval" | Drafts hold files and extracted values in Redis | **C** (owner approved, D-004) | 4 h TTL, caller-bound keys, deleted on Create, Save or Cancel; the same pattern as chat uploads |
| ADR-028 A10 | No app-only fallback for MCP tools | `RecordCreationService` writes app-only after caller checks; the pre-fill job runs without a user identity | **C** | The create path is the existing amended model the Console uses (caller's Create/AppendTo/field security checked first). The job reads only files the caller staged and writes only into the caller's draft; it reads no Dataverse data. uac-r2 reviews both |
| ADR-002 WP-3 | No product-code client write of a registered-invariant table | The project wizard's raw `$ref` write (`CreateProjectWizard.tsx:75-77`, `CreateMatterWizard.tsx:122-125`) | **Open → uac-r2** | It moves behind the seam in FR-16; uac-r2 decides between a BFF call (C) and a documented exception (A) before the Phase 1 seam task |

## Success Criteria
1. [ ] A matter and a project are created from Cowork with an attached file: pre-filled with progress shown, the user presses Create, and the file is saved as a document on the new record. Verify by: dev E2E in Cowork on the test matter context, with App Insights tool lines.
2. [ ] A matter is created from Chat from text only. Verify by: dev E2E in Chat.
3. [ ] Pre-fill p95 ≤ 15 s for a typical file, or the owner accepts the measured gap reported in Phase 0. Verify by: App Insights over the E2E runs and the Phase 0 baseline.
4. [ ] "Show matter X" shows the summary card in both hosts. Verify by: dev E2E.
5. [ ] "Update the title to …" and "assign it to …" save after Save; "change the assigned attorney" is refused as not editable; a concurrent change is refused with `record.changed`. Verify by: dev E2E plus integration tests.
6. [ ] An update from a file in Cowork proposes pre-fill fields and asks the file question; the file is saved only on Yes. Verify by: dev E2E.
7. [ ] No model-visible tool writes to Dataverse; every write needs the widget press. Verify by: tool tests plus the ledger ArchTest (`RouteAuthorizationGuardTests.Mcp.Records.cs`).
8. [ ] The Console chat's update behaviour is unchanged. Verify by: frozen-bytes tests written before the extraction.
9. [ ] The Console wizards behave as before. Verify by: their existing tests unchanged and green.
10. [ ] The routing eval meets the bar for the 3 new tools and the controls. Verify by: the eval write-up in `notes/`.
11. [ ] The conformance host is green, the kill switch turns everything off, and logs and model text carry no sentinel value. Verify by: CI plus targeted tests.
12. [ ] The publish-size delta and CVE check are recorded on each BFF task, and the widget bundles are under 3 MB. Verify by: task notes plus the bundle gate scripts.

## Dependencies

### Prerequisites
- Merge master into `work/spaarkeai-mcp-bff-api-r3` before the first task. The branch predates consolidation-r1 task 065 (pre-fill services now linear only) and later master work.
- mcp-r2 agrees file ownership for `Api/Mcp/**`, the ledger and the widget transport per task until its 090 wrap-up, including the `McpEndpoints.MaxRequestBodyBytes` change.
- consolidation-r1 adds (or approves) the pre-fill entry point that takes tenant + staged files, and owns the speed levers (Action input, model deployment).
- uac-r2 reviews every caller-path diff (tools, `RecordUpdateService`, draft store, job handler) and decides the `$ref` write question before the seam task.
- Phase 0 re-checks the field-set columns (D-005) against DEV Dataverse.

### External Dependencies
- Copilot Chat and Cowork behaviour: base64 file parameters in Cowork (documented); Chat (not documented, spike a); file pickers in widgets (spike b); whether hosts or App Service accept a ~42 MB MCP request (spike d).
- Azure Service Bus `sdap-jobs`, Azure Managed Redis and Azure OpenAI (the pre-fill Binding) on dev.
- Dev BFF deploys through uac-r2 with the owner's go per SHA. A Copilot package upload follows `.claude/constraints/copilot-tenant.md` R1–R8: register the row first; the owner makes the admin-portal changes.

## Owner Clarifications

| Topic | Question | Answer | Impact |
|-------|----------|--------|--------|
| Q1 widgets first (D-001) | Does the user confirm every create? | "yes user presses create" | Model tools stage only; writes are app-only after a press |
| Q3 pre-fill time (D-001) | How long may pre-fill take? | "as fast as possible … goal should be under 15 seconds; needs a progress indicator" | NFR-03 p95 ≤ 15 s; staged progress in the widget |
| Q4 field set (D-001) | Which fields? | Number (auto), Title, Description, Matter/Project Type, Practice Area, Assigned To | FR-14 |
| Q5 update extraction (D-001) | May file updates propose only pre-fill fields? | "yes ok for now" | FR-10 |
| Q9 Chat without files (D-001) | Is text-only pre-fill in Chat acceptable? | "yes that's ok" | Chat is text only; Cowork is the full path |
| Q6 files on update (D-002) | Save an attached file on update? | "ask user if want to save to Document repository" | FR-11 file question, no answer preselected |
| Q7 Next Steps (D-002) | Show the wizard's Next Steps? | "yes hide them" | FR-16 prop |
| Q10 sequencing (D-002) | When to start? | "can start now" | Alongside r2's wrap-up; ownership agreed per task |
| Q11 view and edit (D-002) | Form, card, which surfaces? | Read-only summary card in an Adaptive Card style; conversational edits; no full edit screens; Copilot only | FR-07–FR-12; Console/SPA out of scope |
| Q2 update route (D-003) | REST route for updates? | "no new server route; follow our standard" | ADR Tensions Path A |
| Q12 Assigned To (D-003) | Which person field? | "for now let's use 'Assigned To'"; D-005: "Yes, use Internal" | `sprk_assignedtointernal` on matter and project; external, attorney, paralegal and law firm not editable |
| Request size (D-004, C-1) | The MCP route accepts 256 KiB, not 30 MB; what limit? | Raise it (30 MB) | FR-17 |
| Attachment total (D-004, C-2) | 5 × 10 MB didn't fit one call | "we need to address the file size limit … at the least we need to accommodate 30 MB" | FR-02: 30 MB total per draft; FR-17: about 42 MB route limit |
| Per-file size (D-004, C-2) | Per-file limit within 30 MB total? | "30 MB total, 10 MB per file" | FR-02, the same as the Console wizard |
| Pre-fill run (D-004, C-3) | How should the background pre-fill run? | "this has already been resolved in other … components … research fully"; then "use the correct technical approach that does not fall trap to Copilot's timeout limit" | FR-03: an `sdap-jobs` job, the saved-document pattern; ADR-052 Path C |
| Draft cache (D-004, C-4) | Approve caching files and extracted values (ADR-015)? | "Approve, 4 h" | FR-15 |

## Assumptions
- **Update with a file**: assuming the confirm card opens with the typed changes at once, and the file's proposals appear when the job finishes, with progress shown. Affects FR-10, FR-11.
- **RecordUpdateService scope**: assuming the extraction carries every check of the chat handler (`ValidateChat`, `ValidateChatBeforeConfirmAsync`, the execute-time checks), the chat path keeps `If-Match: *`, and Copilot uses the versioned PATCH. Affects FR-13.
- **Pre-fill entry point**: assuming consolidation-r1 accepts an overload that takes tenant + staged files (no `IFormFileCollection`/`HttpContext`). The linear path uses `HttpContext` only for `tid` and the trace id today. Affects FR-03 and the job handler.
- **Route-limit refusal**: assuming a request above the route limit (about 42 MB) is refused by Kestrel with 413 before any tool runs, accepted as a known limit; anything within the limit but over 30 MB of files is an `isError`. Affects FR-02, FR-17.
- **Queue delay**: assuming `sdap-jobs` pickup adds about a second or less to the pre-fill (not measured; Phase 0 measures it as part of NFR-03).
- **Redis capacity**: assuming 30 MB drafts with a 4 h TTL fit the dev and customer Redis tiers at expected volumes, as 50 MB chat uploads already do. Phase 0 checks the configured max value size. Affects FR-15.
- **Hints vs AI values**: assuming the wizard's existing merge rules decide (not verified in code). Affects FR-04.

## Unresolved Questions
- [ ] Spike (a): does Copilot Chat pass a `contentEncoding: base64` file to a tool? - Blocks: nothing (Chat is text only by owner decision); changes user guidance if yes.
- [ ] Spike (b): does a plain file picker work inside a widget in Chat and Cowork? - Blocks: nothing in v1; an option for Chat files later.
- [ ] Spike (d): do Copilot/Cowork and App Service accept a ~42 MB MCP request, and what does the user see on a 413? - Blocks: FR-17 value and the user guidance on limits.
- [ ] Spike (e): Console pre-fill baseline (p50/p95, extraction vs AI split) and queue delay. - Blocks: Phase 1's commitment to NFR-03.
- [x] Matter Title/Description columns and the project Assigned To column. - Resolved 2026-12-12 (D-005): `sprk_mattername`, `sprk_matterdescription`; Assigned To = `sprk_assignedtointernal` on both tables.
- [ ] `$ref` write: BFF call or documented exception (uac-r2). - Blocks: the FR-16 seam task.
- [ ] Does `SearchDecisionLookupTool`'s shape generalise to record lookups? - Blocks: the FR-05 build choice (Phase 1).

---

*AI-optimized specification. Original design: design.md*
