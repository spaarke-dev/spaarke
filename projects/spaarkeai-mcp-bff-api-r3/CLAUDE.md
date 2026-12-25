# Spaarke MCP r3 (spaarkeai-mcp-bff-api-r3) — project operating manual

> Read with `current-task.md` (current state). Repo-wide rules are in root `CLAUDE.md`; this file holds only what is specific to this project. Guidance: `.claude/skills/project-setup/references/claudemd-template.md`.

## 1. Scope and status

mcp-r3 lets Spaarke for Microsoft 365 Copilot (Chat and Cowork) create, view and update **matters and projects**. It adds model-visible `spaarke_create_record`, `spaarke_show_record`, `spaarke_update_record`; app-only `spaarke_get_record_draft`, `spaarke_get_record_card`, `spaarke_search_record_lookup`, `spaarke_commit_record_create`, `spaarke_save_record_changes`; widgets `spaarke-record-create` (the Console Create wizard) and `spaarke-record-card` (summary + confirm). **Out:** full edit forms, Console/SPA surfaces, delete, bulk, secure-from-creation, invoices, a REST update route, a second MCP route, Chat file upload, attorney/paralegal/law-firm/external updates, work assignments (Phase 3, separate decisions).

Tasks: 26 (Phase 0: 001–019; Phase 1: 020–039; Phase 2: 040–049; wrap-up: 080, 090); waves and groups in `tasks/TASK-INDEX.md`. Status: see `tasks/TASK-INDEX.md` and `current-task.md`. Spec: `spec.md`. Design: `design.md` (v0.5, kept unchanged). Plan: `plan.md`.

## 2. Binding rules for this project

- MUST: model-visible tools stage only; every Dataverse or SPE write is in an app-only tool called after the user presses Create or Save in a widget (NFR-04).
- MUST: every tool runs as the caller; a missing caller is `isError UserContextRequired`; no app-only fallback (ADR-028 A10).
- MUST: call the Console's services — `RecordCreationService.CreateAsync` (same request as the child-records route), `RecordUpdateService`, the pre-fill services. Never copy an authorization check into a tool (FR-06, FR-13).
- MUST: `RecordFieldSets` is the Copilot write allow-list; a field outside it is `record.field_not_editable` naming the editable fields (FR-10, FR-14).
- MUST: the pre-fill runs only as the `sdap-jobs` `IJobHandler`, carrying draft id + tenant + caller `oid`, never bytes; idempotent per draft; needs no user token (FR-03, ADR-004/015/052).
- MUST: drafts in `ITenantCache`, keyed tenant + `oid` + draft id, versioned, 4 h TTL, deleted on Create/Save/Cancel; never cache authorization decisions — commit and save re-check (FR-15, ADR-009).
- MUST: file limits 5 files, 10 MB each, 30 MB total decoded, `.pdf .docx .xlsx .eml`; reason codes `record.files_too_many`, `record.files_too_large`, `record.file_type_not_allowed`, `record.file_invalid` (FR-02).
- MUST: Copilot saves use the versioned PATCH (`IDataverseUserClient.PatchAsync(..., expectedVersion)`); 412 → `record.changed`. The Console chat keeps `If-Match: *` (FR-12, FR-13).
- MUST: tool results < 64 KiB; every call < 30 s; model-visible text names fields, never values; no file content (NFR-01/02, FR-01f, FR-10c).
- MUST: logs carry only tool name, reason code, latency, counts, sizes, correlation id, opaque `oid`/`tid` — never field values, file names, file text, names or UPNs; a sentinel test pins it (NFR-05).
- MUST: each tool tagged `[McpArea(McpEndpoints.LegalOperationsArea)]` with explicit `readOnlyHint`/`destructiveHint`/`idempotentHint`, a title and a ≤ 1,024-char "use for / not for" description; its ledger entry in `RouteAuthorizationGuardTests.Mcp.Records.cs` lands in the same diff (NFR-08).
- MUST: `Mcp:Enabled=false` turns off every new tool and both widgets (NFR-06, ADR-032).
- MUST NOT: change the Console wizards' or the Console chat update's behaviour; prove it with the existing wizard tests and frozen-bytes tests (FR-13, FR-16).
- MUST: each BFF-touching task records its publish-size delta against a fresh master build and the CVE check (NFR-10, root §10). Widget bundles < 3 MB (gate script).
- Deferred work and newly found issues: `/project-defer-issue-tracking` writes `notes/defer-issues.md` AND a GitHub issue — never one without the other.

ADR tensions approved for this project (root CLAUDE.md §6.5; spec "ADR Tensions"):
- r1/r2 "each MCP tool wraps its REST route's service" — **path A** (owner D-003): update tools wrap `RecordUpdateService`, no REST route. Cite in every update-tool PR; code review approves explicitly.
- ADR-002 one owner — **C**: `RecordUpdateService` extraction makes one owner for chat and Copilot.
- ADR-052 / 004 / 013 — **C**: pre-fill as an `sdap-jobs` job; no amendment.
- ADR-015 cache — **C**: owner approved 4 h cache (D-004).
- ADR-028 A10 — **C**: create path is the existing amended model; the job reads only the caller's staged files. uac-r2 reviews.
- ADR-002 WP-3 `$ref` write in the wizards — **decided 2026-12-13 (owner): BFF call, path C** (task 027).

## 3. Owner directives and standing decisions

- 2026-12-11 — the user presses Create/Save; Copilot never writes by itself (D-001 Q1).
- 2026-12-11 — pre-fill p95 goal ≤ 15 s with a progress indicator (D-001 Q3).
- 2026-12-11 — Next Steps hidden in Copilot; summary card in Adaptive Card style; conversational edits only; Copilot only (D-002 Q7, Q11).
- 2026-12-11 — on update with a file, ask "Save this file to the matter's documents?", nothing preselected (D-002 Q6).
- 2026-12-11 — no new server route for updates; follow the standard (D-003 Q2).
- 2026-12-12 — route body limit raised so 30 MB of files fit (~42 MB); 30 MB total, 10 MB per file; pre-fill as a job; 4 h cache approved (D-004).
- 2026-12-12 — Assigned To = `sprk_assignedtointernal` on matter and project (D-005).
- 2026-12-12 — project registered under Epic #421.

## 4. Coordination

- **mcp-r2** (`local` session mcp-r2, worktree `C:\code_files\spaarke-wt-spaarkeai-mcp-bff-api-r2`) — owns `Api/Mcp/**`, the MCP ledger, `widgets/shared/mcp/` and the routing-eval method until its 090 wrap-up. Agree file ownership per task before editing; `McpEndpoints.MaxRequestBodyBytes` (task 020) needs its explicit OK.
- **ai-platform-consolidation-r1** — owns `MatterPreFillService`/`ProjectPreFillService`, their Bindings and speed levers. Task 021's overload is theirs to add or approve.
- **unified-access-control-r2 (uac-r2)** — reviews every caller-path diff (tools, `RecordUpdateService`, draft store, job handler); decides the `$ref` write question; runs dev deploys with the owner's per-SHA go.
- **Shared wizard owners** (`Spaarke.UI.Components` Create wizards) — seam fixes and the hide-Next-Steps prop keep Console behaviour.
- **spaarke-ontology-platform-r1** — record-type and field labels in cards and tool descriptions.

## 5. Environment and live actions

- Dev deploys only through uac-r2 with the owner's go per SHA. DEV is held on candidate 79 (2026-12-12) until the owner says to retry candidate 80.
- Copilot package uploads follow `.claude/constraints/copilot-tenant.md` R1–R8: register row first; the owner makes every admin-portal change.
- No Dataverse schema change is planned; any found needs the owner's go.
- Dataverse MCP may be unavailable in a session; the field-set columns come from `src/dataverse/solutions/SpaarkeMaster/Entities/*/Entity.xml` (D-005).

## 6. Gotchas — do not re-learn

- 2026-12-12 — matter and project have no `sprk_assignedto`; that column is on events and work assignments only. Use `sprk_assignedtointernal`.
- 2026-12-12 — `ChatDocumentEndpoints.PersistDocumentAsync` is not the file-save source: it uploads to the staging container and creates no `sprk_document`. Task 022 composes the wizard's server pipeline (`OBOEndpoints.cs:102` → child-records `sprk_document` → `DocumentContainerRelocator.AttachFileAsync` + indexing).
- 2026-12-12 — the pre-fill services take `IFormFileCollection` + `HttpContext` only; the job needs the overload from task 021.
- 2026-12-12 — `RecordCreationService.CreateAsync` is `internal` (same assembly — fine for tools).
- 2026-12-12 — the routing eval has no harness; it is run by hand at deploy points, as mcp-r2 did (`projects/spaarkeai-mcp-bff-api-r2/notes/decisions.md`).
- 2026-12-12 — matter type / practice area lookup columns are `sprk_mattertype` / `sprk_practicearea` (the `_ref` names are the target tables); project type is `sprk_projecttype_ref`.
- 2026-12-12 — widget resources are NOT found by attribute scan: list each in `McpModule.cs` resources, add a `WarnIfWidgetMissing` line in `McpEndpoints.cs` and the name in `scripts/Deploy-BffApi.ps1` `$McpWidgetNames` (`McpWidgetEmbedListGuardTests` checks they agree). MCP tool tests live in `tests/integration/{auth,contract,data-mutation}/Mcp/`.
- 2026-12-12 — there is no Null `ITenantCache`; an unavailable cache throws, so draft tools fail closed with a reason code.
- 2026-12-12 — Cancel is an action (`discard`) on `spaarke_commit_record_create` and `spaarke_save_record_changes`, not a separate tool.
- 2026-12-12 — files written after 08:52 on 2026-12-12 under the old memory overclock may be zero-filled; check suspicious files against git.
- 2026-12-23 — merging to master publishes the Console to DEV at once: `.github/workflows/deploy-spaarke-ai.yml` runs on any push touching `src/solutions/SpaarkeAi`, `src/client/shared/**` packages it lists, or `src/solutions/LegalWorkspace`. The BFF deploys later, by build. A client change that needs a new BFF route must merge after that route is live, or the client must cope without it. PR 4566 broke "BFF first" this way.

## 7. Key documents

- `spec.md` · `design.md` · `plan.md` · `notes/decisions.md` · `notes/reuse-scan.md` · `notes/mcp-getting-started.md` · `notes/defer-issues.md`
- Applicable ADRs: 001, 002, 004, 007, 008, 009, 010, 012, 013, 015, 017, 019, 021, 028, 032, 044, 052 (`.claude/adr/`)
- Guides: `docs/guides/HOW-TO-ADD-AN-MCP-TOOL.md`, `docs/architecture/SPAARKE-MCP-SERVER-ARCHITECTURE.md`, `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`
- Related projects: `spaarkeai-mcp-bff-api-r1`, `spaarkeai-mcp-bff-api-r2`, `spaarke-ai-platform-consolidation-r1`, `unified-access-control-r2`

