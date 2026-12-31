# mcp-r3 decisions log

## D-001 — owner answers on design v0.2 (2026-12-11)

| Q | Owner answer | Effect on the design (v0.3) |
|---|---|---|
| Q1 widgets first | "yes user presses create" | Copilot only stages; every write is an app-only tool called after the user presses Create or Save |
| Q3 pre-fill time | "as fast as possible; 50 seconds is a long time (goal should be under 15 seconds); needs a progress indicator" | No 50 s exception. Target p95 ≤ 15 s. Pre-fill starts as soon as the draft is staged; the widget shows staged progress; start + status, so no tool call waits on the AI |
| Q4 field set | "Number (auto created), Title, Description, Matter Type (Project Type), Practice Area, Description; Assigned To; if possible this should be a standard form that can also use in SPA and other contexts" | Field set = Number (read-only), Title, Description, Matter/Project Type, Practice Area, Assigned To. (The "SPA and other contexts" part is superseded by D-002 Q11.) |
| Q5 update extraction | "yes ok for now" | v1 updates from a file propose only the pre-fill fields |
| Q9 Chat without files | "yes that's ok" | Chat pre-fills from what Copilot read, without saving the file; Cowork is the full path with files |

## Coordination note — consolidation-r1 #4146 (task 065) merged e4b139499c (2026-12-11)
- `MatterPreFillService` / `ProjectPreFillService` run only the Action bound to their Binding; no engine fallback. Signatures and response shapes unchanged; a Binding with no Action returns empty (matter: `ACTION_NOT_CONFIGURED` in `DebugRawAiResponse`; project: log only). Lands on dev in candidate 80 with #4145 and #4148.

## D-002 — owner answers on design v0.3 (2026-12-11)

| Q | Owner answer | Effect on the design (v0.4) |
|---|---|---|
| Q2 update route | "i'm not following--what is 'the new server route'" | Explained in v0.4 §11. With Q11 below, the REST form routes are dropped (no other surface needs them); recommendation back to Path A: the MCP update tools use the shared `RecordUpdateService` directly. Awaiting the owner's yes |
| Q6 files on update | "ask user if want to save to Document repository" | The update confirm card asks "Save this file to the matter's documents?" with no preselected answer; the file is saved only on Yes |
| Q7 Next Steps | "yes hide them" | Next Steps hidden in the Copilot wizard for v1 |
| Q8 file limits | "yes 5 file / 10 MB per is ok" | 5 files per draft, 10 MB each |
| Q10 sequencing | "can start now" | r3 starts now, alongside r2's wrap-up; `Api/Mcp/**` file ownership agreed with mcp-r2 per task |
| Q11/Q12 view and edit | "read only this needs to be more of a summary type card (MCP app, i guess); style like an adaptive card; for editing let's create the tool so that a user could write 'update the title to...' or 'change the assigned attorney' BUT we do not need to build full record editing screens; also we do not need to display these in Console or SPA (those surfaces have different requirements)" | View = a read-only summary card widget in an Adaptive Card style. Edit = conversational: the model sends targeted field changes; a small confirm card shows only the changed fields (old → new) with Save / Cancel. No full edit form; no host-neutral `RecordForm`; Copilot only, not Console or SPA |

## D-003 — owner answers on design v0.4 (2026-12-11)

| Topic | Owner answer | Effect on the design (v0.5) |
|---|---|---|
| Request size | "we can leave the 30MB limit for now" | The MCP request body limit stays at the default 30 MB. A call's files must fit in it after base64 (about 22 MB of files per call); larger sets are refused with a reason code naming the limit. The 5 files / 10 MB each limits still apply |
| Q2 update tools | "no new server route; follow our standard" | No REST update route. The update tools call the shared `RecordUpdateService` (the service the Console chat's update also uses), recorded as a documented project exception under the root CLAUDE.md §6.5 standard (Path A). If the spec session reads "follow our standard" differently, ask the owner once |
| Q12 Assigned To | "Assigned To is a field; we also have Assigned Attorney 1, Assigned Paralegal 1, etc. for now let's use 'Assigned To'" | The field set uses the record's own Assigned To column (likely `sprk_assignedtointernal`, the registry's "for" person; Phase 0 confirms the column). Assigned Attorney / Paralegal lookups are not in the v1 field set: a request to change them is refused with the editable fields named; adding them later is a field-set change |

No owner questions remain open on the design. Next: `/design-to-spec` in the mcp-r3 session.

## D-004 — owner answers in the design-to-spec interview (2026-12-11/12)

The spec session checked design v0.5 against the code (origin/master 8599517c8b). Two design premises were wrong; design.md is kept unchanged and spec.md carries the corrections.

| # | Finding | Owner answer | Effect (spec.md) |
|---|---|---|---|
| C-1 | `/mcp/legal-operations` accepts **256 KiB** per request (`Api/Mcp/McpEndpoints.cs:44`), not the 30 MB D-003 assumed | "Raise to 30 MB" | FR-17: raise the route limit; agreed with mcp-r2, which owns `McpEndpoints.cs` |
| C-2 | 5 files × 10 MB = 50 MB per draft cannot fit one call, and no tool adds files | "we need to address the file size limit; it is not uncommon to have large attachment payloads — at the least we need to accommodate 30 MB"; then "30 MB total, 10 MB per file" | FR-02: ≤ 5 files, ≤ 10 MB each, ≤ 30 MB total per draft, in one call; FR-17: route limit about 42 MB (30 MB after base64 + envelope) |
| C-3 | `DetachedPlaybookRunner` covers only runs on an existing record (ADR-052 rows 1a/1b); a create draft has none. Pre-fill (linear only since consolidation 065) uses `HttpContext` for `tid` and the trace id only | "already resolved in other context and components … research fully"; then "use the correct technical approach that does not fall trap to Copilot's timeout limit" | Research: the Console wizard waits synchronously on the pre-fill route (`useAiPrefill.ts`, 60 s); a saved document is profiled by an `sdap-jobs` job (`AppOnlyDocumentAnalysisJobHandler`; Office moved there in #1086 because a restart lost work). Spec FR-03: the pre-fill runs as an `IJobHandler` on `sdap-jobs` carrying the draft id, and the widget polls. ADR-052 Path C, no amendment |
| C-4 | ADR-015 needs explicit approval to cache sensitive content | "Approve, 4 h" | FR-15: files and extracted values in Redis, caller-bound, 4 h TTL, deleted on Create/Save/Cancel |

## D-005 — Assigned To column and matter/project name columns (2026-12-12)

Checked against the SpaarkeMaster solution (`src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Matter|sprk_Project/Entity.xml`). Matter and project have no plain `sprk_assignedto` (that column is on events and work assignments only; `docs/data-model/sprk_ebillingsetting.md` says the same). Both tables have `sprk_assignedtointernal` ("Assigned To Internal") and `sprk_assignedtoexternal` ("Assigned To External"), both contact lookups.

| Topic | Owner answer | Effect (spec.md) |
|---|---|---|
| Assigned To column | "Yes, use Internal" | Assigned To = `sprk_assignedtointernal` (contact) on both matter and project. `sprk_assignedtoexternal`, Assigned Attorney 1/2, Assigned Paralegal 1/2 and Assigned Law Firm 1/2 are not editable in v1 |
| Title / Description columns | (schema fact, no question) | Matter: `sprk_mattername`, `sprk_matterdescription`. Project: `sprk_projectname`, `sprk_projectdescription`. The spec's open column question is closed |
| File save source (task authoring) | (code fact) | `ChatDocumentEndpoints.PersistDocumentAsync` uploads to a staging container and creates no `sprk_document`; FR-06/FR-12 file save composes the wizard's server pipeline instead (task 022). Spec FR-06 corrected |
| Cancel path (task authoring) | (spec gap) | No tool deleted a draft or proposal on Cancel (FR-11c, FR-15b). Added as action `discard` on `spaarke_commit_record_create` (026) and `spaarke_save_record_changes` (043); no ninth tool |
| Type / Practice Area lookup columns | (schema fact, found during task authoring) | The spec named the target tables, not the columns. Matter Type = `sprk_mattertype` (→ `sprk_mattertype_ref`); Practice Area = `sprk_practicearea` on both tables (→ `sprk_practicearea_ref`); Project Type = `sprk_projecttype_ref` (column carries the table name). `RecordTableRules.cs:219/:248`. Spec FR-14 corrected |

| MCP route body limit value (spike 001, 2026-12-12) | DECIDED — owner 2026-12-12: **48 MiB** (50,331,648 bytes); supersedes D-004's "about 42 MB" | D-004 says about 42 MB; 30 MiB of files base64-encoded is 41.9 MB, and host JSON escaping could add up to ~4 MB. Spike recommends at least 48 MiB until task 039 measures. |
| Redis capacity for drafts (task 011, 2026-12-12) | OPEN — owner; put to the owner 2026-12-23, issue #4586 | Bicep default Balanced_B0 (~0.5 GB, AllKeysLRU). A full 30 MB draft is ~40 MB of JSON, so about a dozen concurrent full drafts could evict other features' cache keys. Confirm tier and expected volume. |

## Task 022 — staged-file save: reuse decision (step 1, 2026-12-12) — BLOCKED on an escalation

Traced on the server: wizard pipeline (`EntityCreationService.uploadAndCreateDocuments`) = `PUT /api/obo/records/{entity}/{id}/files/{name}` (record route filter, upload overload, `entity.associate_document`; `RecordContainerResolver.ResolveForRecordAsync`; `SpeFileStore.ResolveDriveIdAsync` + `UploadSmallAsync` app-only, conflict `fail`; `UploadAttribution.RecordItemAsync`, item deleted if that fails) → `POST /api/v1/child-records/sprk_document` (`RecordCreationService.CreateAsync`, caller principal, body `sprk_documentname`/`sprk_filename`/`sprk_filesize` + `sprk_Matter@odata.bind` or `sprk_Project@odata.bind`; no mapping source for `sprk_document`) → `POST /api/v1/documents/{id}/file` (`DocumentAuthorizationFilter("write")`, then `AttachFileAsync` with explicit oid/tenant + modifier person, then `EnqueueAttachedFileIndexingAsync`) → `POST /api/documents/{id}/analyze` (`DocumentAuthorizationFilter("write")`, then a Document Profile `JobContract`). A refused attach makes the wizard delete the row as the caller (`Xrm.WebApi.deleteRecord`, best effort).

| Topic | Decision | Reason |
|---|---|---|
| Chat persist endpoint | Stays unchanged; not moved onto the service | Not byte-identical: it uploads as the user (`UploadSmallToStagingAsUserAsync`) into `EmailProcessing:DefaultContainerId`, creates no `sprk_document` and queues no indexing |
| Components the service calls | `RecordContainerResolver`, `SpeFileStore`, `UploadAttribution`, `RecordCreationService`, `DocumentContainerRelocator.AttachFileAsync`, the attach route's indexing enqueue (moved to a shared helper taking oid/tenant/correlation id explicitly), the analyze route's job build (shared helper) | The wizard's server components; no new check, store or upload stack |
| How the caller checks are reached without `HttpContext` | **OPEN — escalated to the owner and uac-r2** | `DecideRouteRecordAsync` needs the caller's bearer token (passable explicitly through a small overload). But the attach and analyze routes' `DocumentAuthorizationFilter("write")` (which `AttachFileAsync`'s own remarks name as its precondition) runs through `InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync` / `ClassifyCallerAsync`, which read `HttpContext.RequestServices` and `HttpContext.User`; the ArchTest `EveryDocumentResourceGrant_GoesThroughTheNarrowingHelper` makes that helper the only door. The modifier person (`DocumentModifierPerson.ResolveAsync`) needs the caller's `ClaimsPrincipal`. POML trigger 2 fired. Options: (A) the service takes the current request's `HttpContext` as an explicit argument, as `EventsCapability` and `ListDocumentsTool` do (never detached) — recommended; (B) refactor the narrowing helper and the route decision to take principal, services and token explicitly (shared auth code outside this task); (C) skip the document Write gate and rely on `AttachFileAsync`'s creator check — weaker than the wizard, not recommended |
| Peer OKs for tasks 012, 020, 021 (2026-12-12) | DECIDED — owner: "yes approved to proceed" | mcp-r2 and consolidation-r1 sessions did not accept messages; the owner approved 012 (Api/Mcp Records tools + McpModule/ledger lines), 020 (McpEndpoints limit) and 021 (pre-fill overload) in their place. Tell both sessions when they are back; their review at PR time still applies. |

| MCP route body limit — host findings and memory (task 020, 2026-12-12) | DONE — value 48 MiB applied; mcp-r2's OK replaced by the owner's approval | Kestrel global limit not set (route metadata overrides the 30,000,000 default); dev App Service is Linux (`az webapp show`: `app,linux`), so IIS/ANCM does not apply; the SDK has no size limit and a 48 MiB - 1 byte call reaches the tool whole. Measured memory for one 48 MiB call (probe echoes the body back, so over-stated): 0.5-1.0 GiB allocated, ~250-420 MiB working-set growth per concurrent call; the `mcp` rate limit (60/min per caller) does not cap concurrency — owner to decide on a concurrency cap or lower ceiling. Details: `task-020-notes.md`. |
| Task 022 auth inputs (2026-12-12) | DECIDED — owner: "022- yes option A" | StagedDocumentPersistService takes the current request's HttpContext as an explicit argument and passes it unchanged to the wizard's existing checks (InternalPlaneDocumentNarrowing, DocumentModifierPerson, DecideRouteRecordAsync), as EventsCapability/ListDocumentsTool do. Never detached or stored; only called inside an MCP tool call. Supersedes the POML's no-HttpContext line. uac-r2 review still owed at PR (session unreachable). |

## Task 022 — implementation decisions under option A (2026-12-12)

| Topic | Decision | Reason |
|---|---|---|
| Request state | `SaveAsync(request, HttpContext http, ct)`: `http` is the current MCP tool call's context, passed unchanged to `DecideRouteRecordAsync`, `InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync`, `DocumentModifierPerson.ResolveAsync`, the attach route's index helper and the child-records route's memos/access window. Never stored in a field or closure; every step (cleanups too) is awaited inside the call | Owner option A (row above) |
| Caller identity | The request also carries tenant + oid (the draft's keys). Both must be GUIDs AND equal the `http` caller's oid/tid, or `staged_document.caller_required` before any Graph/Dataverse call | Defence in depth: a draft of another caller or tenant is never saved under this caller |
| Record decision | `DecideRouteRecordAsync(..., entity.associate_document, ...)` (Read + AppendTo, gate form). The OBO upload route's own filter asks AppendTo only (no Read) through the non-gate probe; this path is stricter by Read | The brief names DecideRouteRecordAsync; a Copilot save targets a record the user is viewing |
| Document Write gate | Asked ONCE before the attach (as the attach route's filter); the analyze route's identical Write gate is not asked a second time for the profile job | Same caller, same row, same request, nothing changed between; saves a Dataverse round trip under the 30 s budget |
| sprk_document create | Real `RecordCreationService.CreateAsync` with the child-records route's request (memos, access window, `ForCaller(user, oid)`); body = the wizard's (`sprk_documentname`, `sprk_filename`, `sprk_filesize`, `sprk_Matter@odata.bind` / `sprk_Project@odata.bind`) | The matter wizard discovers the nav prop live (`_resolveNavProp`), the project wizard hard-codes `sprk_Project`; `sprk_Matter` is the live casing (ScriptedUserClient metadata, EntityCreationService docs) |
| Unattached row | Deleted AS THE CALLER (`IDataverseUserClient.DeleteAsync`), best effort, as the wizard's `_deleteUnattachedDocument` (`Xrm.WebApi.deleteRecord`). The uploaded SPE file is NOT deleted when the create or attach fails — the wizard leaves it too (orphan in the record's own container; its attribution expires in 24 h) | Wizard parity (POML: "match the wizard") |
| Shared helpers | `DataverseDocumentsEndpoints.EnqueueAttachedFileIndexingAsync` private→internal, now returns `bool` queued (route ignores it); `DocumentOperationsEndpoints.BuildDocumentProfileJob(documentId, correlationId, source)` extracted, route passes `"MatterCreationWizard"`, service `"CopilotStagedDocumentSave"`. Characterization tests written and green BEFORE the change, unchanged after | POML step 2 |
| Content type | Not an input: the wizard pipeline sends none (upload has no content type; the attach index request sends `ContentType: null`) | No dead parameter |
| Name conflict | Upload uses `ConflictBehavior.Fail` (the wizard omits conflictBehavior); a Graph 409 maps to `staged_document.file_name_taken` so task 026/043 can say so | Wizard parity + an actionable code |
| ArchTest row | `SpeWriteSinkContainerProvenanceGuardTests` needs two AllowList rows for the new sinks (UploadSmallAsync #1, DeleteFileAsync #1 in `Services/Documents/StagedDocumentPersistService.cs`); NOT added by the task agent (roster edits are the main session's) — exact rows in `022-task-notes.md` | Brief: do not edit guard rosters |

### Task 022 — review-round changes (2026-12-13; supersede the rows above where they differ)

| Topic | Decision | Reason |
|---|---|---|
| Uploaded file when no document keeps it | DELETED again (app-only, best effort) when the row is not created or the file not attached — supersedes "the uploaded SPE file is NOT deleted" above. Only the item this call created under `conflictBehavior=fail` | Review pass 1 F1: a left-behind file makes every retry of the same save `file_name_taken` (FR-12 "save this file?" → Yes would fail for good). A deliberate deviation from the wizard, which leaves it |
| Cancellation | The call's token applies until the upload has stored the file; from then on attribution, row, attach, cleanups and queueing run with `CancellationToken.None` (bounded by their clients' timeouts) | Both review passes F1: a cancel mid-attach left a row without its file; a cancel after attach lost the saved id |
| Request-scoped read memos | Not passed (`MetadataReads`, `OwnerConfigurationReads` stay null): ISS-010 K2/D1 reserve them to the routes; one create per save gains nothing | ArchTests ISS-010 K2 / D1 |
| File name | Validated with the OBO route's own `ValidatePathForOBO` (made internal) plus "no '/'"; stored and named through `SpeUploadPath.SanitizeFileName` | Review F2 (copied rule had drifted: `a..b`); flat-upload-path rule 2 |
| Logs | Exception TYPE and status only, never the exception object | Review F4: Graph's 409 message names the file (NFR-05) |
| Notes file | The AllowList rows and gate record are in `notes/task-022-notes.md` (not `022-task-notes.md` as written above) | — |
| MCP memory per 48 MiB call (task 020, 2026-12-13) | DECIDED — owner: measure later unless known | Not known that a limit is needed (probe echo overstates). Tracked as #4242 + notes/defer-issues.md; task 039 has the measurement criterion. |
| Task 021 parse-failure logging (2026-12-13) | DECIDED — owner: option A, do not defer | Remove model output from the pre-fill parse-failure log lines (Console too), keep non-content diagnostics, add PARSE_FAILED sentinel tests. |
| Guard edits for 041 and 022 (2026-12-13) | DECIDED — owner: "yes" | Applied the 041 roster script (14 ArchTests repointed to RecordUpdateService; InvoiceFamilyFieldLockGuardTests pin 0->1 for the Copilot versioned PATCH; RequestScope.Of 3rd caller) and the two 022 SinkSite rows. |

## Publish size (wave 2: tasks 012, 020, 021, 022, 041) — 2026-12-13

BFF Hygiene §10 + NFR-01 verified: merge-base e919ae9070 = 42.86 MB, branch tip b194cfb137 = 42.93 MB, **delta +0.07 MB**; 185 files both sides. `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/`, framework-dependent linux-x64, Release, `Compress-Archive -CompressionLevel Optimal`, PDBs included; fresh worktrees under C:\tmp\pubsize (removed). `dotnet list package --vulnerable --include-transitive`: no vulnerable packages.

| mcp-r2 file ownership for 013, 024, 025 (2026-12-13) | DECIDED — owner: "Yes approve" | Owner approves in mcp-r2's place (mcp-r2 not accepting messages), as for 012/020/021. |
| ADR-002 WP-3: project wizard project-to-matter $ref write (2026-12-13) | DECIDED — owner (in uac-r2's place): BFF call, ADR-002 path C | Task 027 moves CreateProjectWizard.tsx:75-77 raw $ref fetch (and CreateMatterWizard.tsx:122-125 if it is the same shape) to a BFF call; no client-side raw Dataverse write remains in the wizards. |

## Task 025 — spaarke_search_record_lookup: FR-05c decision (2026-12-13)

| Topic | Decision | Reason |
|---|---|---|
| FR-05c: generalise `DecisionLookupSearch`? | **The plan-driven entry is not generalised; the shared read is extracted (fix round 1).** The record lookup is a new static `SearchRecordLookupTool.SearchAsync` (in the tool's file), not a second entry on `IDecisionLookupSearch`. `DecisionLookupSearch` gained `internal static` helpers that both searches call: `ReadAsCallerAsync` (the caller read, catch filter, `IsSuccess` check, UserContextRequired / Forbidden / Unavailable mapping, no-row-list check, logging) and `ReadCandidates` (the row reader, optional clip, a `hasMore` flag). Its private path delegates to them; `IDecisionLookupSearch` and the decision lookup tests are unchanged | `SearchAsync(http, signalId, parameterCode, query, ct)` is wired to a Signal's decision plan (access check, plan resolution, matter scope); a field-driven entry would share none of that and would put a second public method on an interface other tests mock. What the two searches do the same is now one implementation, called from both, not copied: `Literal` (escaping), `MaxResults` (25), `MinQueryLength` (2), `MaxQueryLength` (100), `DecisionLookupCandidate`, the caller read and the row reader. Only the field-driven path builder and target map stay in the tool. (Round 1 of two adversarial reviews: the first cut copied the read and row reader, against the POML.) Escalation triggers did not fire |
| Target table / columns | From `RecordFieldSets` (field -> `RecordFieldLookup.TargetEntity`, `SearchColumns`). A closed map in the tool gives entity set + id column for the four targets (`contact`, `sprk_mattertype_ref`, `sprk_practicearea_ref`, `sprk_projecttype_ref`); a lookup with no map entry fails closed (`record.unavailable`), and a test walks every lookup in `RecordFieldSets.All` so a new one fails a test, not production | The id column of a reference table is `<logical>id`; the map avoids guessing a table from a string |
| Search columns vs email | Filter matches `SearchColumns` only, and Assigned To's are now `fullname` and `emailaddress1` (`RecordFieldSets`), as the Console's picker (`userLookup.ts`) and the decision lookup match. `emailaddress1` is also selected for a contact as the returned value (round 1: K1) | Criterion: "queries only the target entity and columns RecordFieldSets names"; FR-05 asks for the email as a result field; typing an address finds the person |
| Empty query | A reference table (type, practice area) lists its first 25 active rows by name (the read asks for 26; a 26th row sets `truncated: true`); a contact search under 2 characters reads nothing and answers `candidates: []` with `tooShort: true, minQueryLength: 2` (as the decision lookup reads nothing) | A dropdown of 10-30 values needs no typing; a person search over every contact does |
| Reason codes | `record.field_not_lookup` (400): not a lookup, not editable, unknown field, unknown or empty record type. `mcp.invalid_argument` (400): missing/extra/non-text argument, query over 100 characters. `record.unavailable` (503, "the choices could not be read right now. Try again shortly"): a faulted or malformed read, or any non-403 refusal. `record.unavailable` (**403**, "You do not have access to these choices ... Ask your Spaarke administrator", no retry advice): Dataverse 403 on the target table (round 1: K2; no existing `record.*` code means "not permitted to read a table", `record.not_found` is the no-oracle record answer). Neither carries a list. Result body also carries `idColumn`, `nameColumn` of the target table (K5) | Fail closed: never a partial or empty-looking list |
| Task 003 escalation trigger 2 | Did not fire: task 003 notes do not say the target tables are unreadable for ordinary users. The tool reads as the caller, so a caller without Read on a table gets `record.unavailable`, never an app-only read | `notes/dev-fieldset-columns.md` checks the field-set columns only; table-level privilege of the four targets for an ordinary user is not recorded there. First DEV run should confirm (deploy 019) |
| mcp-r2 gate | Owner approved working in mcp-r2-owned files for 025 (2026-12-13 row above). Files touched there: `Api/Mcp/McpToolAuthorization.cs` (one `AppOnlyTools` line), `McpHostContractTests` and `McpCallerPathTests` pins (one line each), `RouteAuthorizationGuardTests.Mcp.cs` (one area-list line) | — |

## Wave 3 publish size (2026-12-13)

Merge-base e919ae9070 = 42.86 MB; tip a34737fa75 (013, 025, 027) = 42.95 MB; **+0.09 MB**; 185 files each side; Compress-Archive Optimal, framework-dependent linux-x64, PDBs included. Fresh worktrees do not build the widget pages, so neither side embeds any widget html (csproj `Condition=Exists`); CI builds them, and the record-card page adds about 0.21 MB more (task 013's own measurement with the page built: 42.939 -> 43.145 MB). `dotnet list package --vulnerable --include-transitive`: no vulnerable packages.

## Task 028 publish size and ArchTests (2026-12-13)

Fresh worktree at 1aefd237eb vs merge-base e919ae9070: 42.86 -> 42.95 MB (same as wave 3; 028 adds < 0.01 MB), 185 files each side, Compress-Archive Optimal. Full ArchTests at 1aefd237eb: 3,403/3,403 (the in-tree Task 167 r1 failure is task 024's uncommitted CreateRecordTool.cs only).

## Task 024 — create decision at staging (owner, 2026-12-13)

`RecordCreationService.DecideOnlyAsync` refuses an empty payload (`'item' must contain at least one column`). Owner chose option A: `spaarke_create_record` decides on a payload whose only column is the primary name (`sprk_mattername` / `sprk_projectname`, from RecordFieldSets "title") set to null. No value is invented, no user text enters the decision, the refusal is the Console's own (`record_creation.denied`). The staged draft (RecordDraftStore, ITenantCache, 4 h) stays the only holding area; no placeholder Dataverse row, no client cache. Commit (task 026) decides the real row again. Rejected: title text in the decision (B), a new table-only decide entry (C), no staging decision (D, would change FR-01b).

## Task 024 — draft store reason code (2026-12-13)

| Decision | Choice | Reason |
|---|---|---|
| Store-failure reason code in `spaarke_create_record` / `spaarke_get_record_draft` | `record.draft_store_unavailable`, not the POML's `record.draft_unavailable` | Task 011 defines `record.draft_store_unavailable` as the single store-failure code (`RecordDraftStore.UnavailableReasonCode`), used in the store, both tools and the 011 tests; a second spelling for the same failure would give the widget two codes to handle |

## Task 024 publish size (2026-12-13)

Fresh worktree at 77f2906eab vs merge-base e919ae9070: 42.86 -> 42.97 MB (+0.11 MB cumulative for the project; 024 adds about +0.02 MB over 028), 185 files each side, Compress-Archive Optimal; widget pages not built on either side. No vulnerable packages (024 notes).

## #4249 — file names in upload logs (owner, 2026-12-13)

Owner chose option A: `UploadSessionManager` (shared app-only upload path) stops writing the file name/path into log lines, exception messages and trace tags; it logs drive/container id, item id, size and extension instead. Applies to every caller (Console wizard, chat, Copilot), not only mcp-r3. Done inside task 026 with a sentinel test that the name appears in no log line, trace tag or exception message. Reason: legal file names often carry client and matter names, and these logs go to shared telemetry (NFR-05).

## Task 029 — record-create widget: bundle size and adapter gate (2026-12-13)

| Topic | Decision | Reason |
|---|---|---|
| First-step bundle (FR-04h) | MEASURED — both wizards (`CreateMatterWizard` + `CreateProjectWizard`, deep imports, `hideNextSteps`) in one single-file build: **1,723,412 bytes (1.64 MB)**, gzip 471 KB; `check-bundle-size.mjs` WARN (over the 1 MB aim), under the 3 MB ceiling. Lazy-loading not applied (vite-plugin-singlefile inlines dynamic chunks) | Trigger 1 did not fire |
| Hints vs AI values (spec assumption) | RECORDED — the wizard's `APPLY_AI_PREFILL` (`CreateRecordStep.tsx:130-150`) writes every non-empty AI value over the form: an AI value wins over a hint for the same field; an empty AI value leaves the hint | FR-04e: the wizard's own rule decides |
| Adapter gate (POML trigger 2) | **OPEN — escalated to the owner.** The staged files feed both the wizard's pre-fill and its Finish upload chain (one list, `config.initialFiles`); in the widget the upload chain can only be refused, so every Create with files would report "File upload failed" though 026 saved them. `discoverNavProps` makes a `globalThis.fetch` to `/api/data/v9.0` on Finish that no adapter sees. Options A (opt-in UIC seam for host-staged files + a discovery fetch seam; recommended), B (widget-only workaround), C (no files in the wizard). Detail: `task-029-notes.md` | UIC changes are outside 029 (ADR-012 constraint; 027's scope) |


## Task 026 — commit idempotency is once per DRAFT (2026-12-13)

| Topic | Decision | Reason |
|---|---|---|
| Idempotency of `spaarke_commit_record_create` | **Once per draft, not per `idempotencyKey` (the POML says per key).** The retry entry is keyed by the draft id (per caller), fail closed with a pending entry; `idempotencyKey` is accepted, optional and unused | A double press sends two keys. Keyed by the key, both would read the draft (deleted only after the file saves) and create two records. Keyed by the draft, the second press answers "in progress" or replays the first record. Task 029 may send a key or not |
| Cancel (discard) shares the commit's key | Discard runs through the same key and entry (`RetryEntry`), so it cannot overlap a commit: while a commit runs it is refused; after a commit that created the record it answers `record.already_created` and deletes nothing; after an outcome-unknown commit it deletes the draft and says it could not confirm whether the record was created; a commit after a discard is `record.draft_not_found` | Fix round 1 (F1-a): a separate discard scope deleted the draft and said "nothing was created" while the record existed |

## Task 029 — host-staged files (owner, 2026-12-13)

Owner chose option A: a new task 030 adds opt-in props to the shared Create Matter / Create Project wizards — files staged by the host are shown read-only as added, fed to the AI pre-fill through the injected fetch, never uploaded at Finish, drop zone hidden — plus a host fetch for nav-prop discovery at Finish. Console behaviour unchanged (pre-existing wizard tests unedited; shared-wizard owners review at PR). Rejected: B (widget-only placeholder files and a global-fetch replacement — fragile, silent file drops) and C (no files in the wizard — loses the AI pre-fill and its merge rules). Users change files by telling Copilot, not in the widget (v1). The wizard's own Finish stays (create through the widget's adapter to spaarke_commit_record_create) rather than a full hand-off, which would move the wizard's follow-on steps to the server.

## Task 026 publish size (2026-12-13)

Fresh worktree at 8dbf01fb8c vs merge-base e919ae9070: 42.86 -> 42.99 MB (+0.13 MB cumulative for the project; 026 adds about +0.02 MB over 024), 185 files each side, Compress-Archive Optimal; widget pages not built on either side. No vulnerable packages; no package changed.

## Task 030 — host-staged files contract (2026-12-13)

Implementer choices within option A: `hostStagedFiles` set (even `[]`) puts Add file(s) in host mode (read-only list, no drop zone, `initialFiles`/`initialFileRefs` ignored, nothing uploaded at Finish); the pre-fill sends the ids only, as a JSON string `{"hostFileIds":[...]}` POSTed through the injected `authenticatedFetch` to the usual pre-fill route, which the host answers. `navPropFetch` is typed `typeof fetch` (discoverNavProps unchanged) and covers the matter/project create and the project account link; Next Steps follow-ons keep the global fetch (029 sets `hideNextSteps`). Detail: notes/task-030-notes.md.

## 2026-12-13 — task 029 record-create widget: merge rule and bundle size

- Hints vs AI values: hints seed the wizard's `initialFormValues`; the wizard's own `APPLY_AI_PREFILL` writes every non-empty AI value over
  the form, so an AI value wins over a hint for the same field, and an empty AI value leaves the hint. Lookup hints seed only once resolved to
  a row. `assignedTo` has no form field in either wizard.
- `ui://spaarke/record-create.html` bundle: 1.68 MB (1,756,557 bytes) — over the 1 MB aim, under the 3 MB ceiling (UIC wizards + Lexical).
- Secure Project toggle stays visible (no UIC prop); the widget refuses `?secure=true` before any tool call. Follow-up: a UIC prop to hide it.

## Task 029 — form locked during the AI pre-fill (owner, 2026-12-13)

Owner accepted (option A): in the Copilot create window the Enter Info step shows the shared wizard's loading placeholders until the AI pre-fill answers, exactly as the Console does, instead of FR-04(b) "the form stays editable meanwhile". The wait is bounded (55 s poll, p95 goal ≤ 15 s, D-001 Q3) and the four-step progress is shown. No UIC change. Deviation from spec FR-04(b), recorded here; revisit only if users report it.

## Task 029 publish size (2026-12-13)

Fresh worktrees, `dotnet publish -c Release`, Compress-Archive Optimal, no widget pages built on either side: master merge-base 42.864 MB → 029 commit 06fd3cf807 42.989 MB (+0.125 MB for the project so far; 029 itself adds only RecordCreateWidgetResource.cs, the embed is conditional on a built page). Built page 1.68 MB (1,757,979 bytes), under the 3 MB ceiling. No package change; no new CVE. Follow-up fix 7f4119bd06: the widget failed `tsc` in a clean checkout (UIC chat hook's pdfjs-dist / mammoth) — type-only declarations, proven in a clean worktree.

## Task 044 — lookups proposed from a file (2026-12-13, technical decision)

A lookup the pre-fill job proposes from a file arrives as a display name with no candidates, so the card cannot offer FR-11b's pick. Decision: task 042's draft view resolves file-proposed lookups into caller-readable candidates the same way as typed lookups (one exact match is selected, otherwise up to 25 candidates with nothing selected); the card treats any lookup row without candidates as not saveable. Rejected: resolving loosely at save (writes a guessed row) and dropping file lookups (loses the pre-fill's value).

## Task 042 publish size (2026-12-13)

Fresh worktrees, `dotnet publish -c Release`, Compress-Archive Optimal, no widget pages built: master merge-base 42.864 MB → 042 commit a435748048 43.011 MB (+0.147 MB project total; 042 itself +0.022 MB over 029's 42.989). No package change; no new CVE. Well under the 55 MB review line.

## Task 043 publish size (2026-12-14)

Fresh worktrees, `dotnet publish -c Release`, Compress-Archive Optimal, no widget pages built: master merge-base 42.864 MB → 043 commit 93c2ca4d95 43.034 MB (+0.170 MB project total; 043 itself +0.023 MB over 042's 43.011). No package change; no new CVE.

## NFR-01 — a create with about 30 MB of files may exceed 30 s (owner, 2026-12-29)

Owner accepted: `spaarke_commit_record_create` with a draft near the file limit (5 files, about 30 MB) may take longer than the 30 s target. Measured on DEV: 33.3 s (build 109) and 29.5 s (build 110). Copilot stops waiting at about 30 s; since PR 4870 the server finishes, keeps every file, and the form asks again and shows the result, with one record. Every other tool call keeps the 30 s target. Rejected: saving the files in a background job (files would appear on the record later; more to build and test).

## Copilot skill for the record tools — not needed (2026-12-30)

FR-18 allows a skill only if routing misses the bar. Run 2 met it for every tool (`routing-eval-final.md`), so no `spaarke-records` skill was written and the Copilot package stays as it is.

## #4242 — limit on large requests (owner, 2026-12-30)

The owner chose "Add the limit". PR 5025 (`fe9f303b24`): two requests over 4 MiB at a time per instance, six more wait up to 15 s, then 429; 15 s for the body to arrive, else 408. Alternatives rejected: a rate-limiter policy (it runs before the body and would have to trust `Content-Length`); limiting pre-fill as well (already capped at 5 jobs). Known limits are in the PR and in `docs/architecture/SPAARKE-MCP-SERVER-ARCHITECTURE.md`.

## `Api/Mcp/**` state — mcp-r2's confirmation (2026-12-30, for task 090)

mcp-r2, as owner of the Ask tools: "Api/Mcp/** on master is fine", no change needed before close. It read the source diff of PR 5025 (`fe9f303b24`) and the file list of PR 5029; it ran no tests, did not check DEV and did not re-review the record tools or earlier PRs. Not an owner approval.

Known limit it named: `spaarke_send_email` has no cap of its own on the message body and a send may take up to 5 minutes, so a send over 4 MiB would hold one of the two large-request places that long, and its 408/429 text talks about files. No real case is known. Add it to "Known limits" when `McpLargeBodyLimit.cs` or the MCP architecture document is next edited.

## Close-out review — known limits (2026-12-30)

Final code review: no security, cross-user, double-write or data-loss defect. Two findings fixed (the record card's wait, #4961; a wrong comment). ADR check: no violation. Accepted as they are:

- Save (`spaarke_save_record_changes`) with about 30 MB was not timed; the owner's acceptance of more than 30 s covers Create only.
- If the first read of a new window fails, the window ends with an error and the user asks again.
- Not checked again in this review: refusal of secured columns (FR-08b), theme and keyboard use (FR-09), the DEV columns (FR-14). They rest on the tests and checks of their own tasks.
- The wizards' browser-console lines: filed as #5054.
