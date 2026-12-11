# Design: Spaarke MCP r3 — create and update Spaarke records from Copilot

> **Project:** `spaarkeai-mcp-bff-api-r3` ("mcp-r3") · **Status:** DRAFT v0.1 for the owner's review (2026-12-11). Not yet through `/design-to-spec`.
> **Author:** the mcp-r2 session, at the owner's request. Background for a new reader: `notes/mcp-getting-started.md`.
> **Worktree:** `C:\code_files\spaarke-wt-spaarkeai-mcp-bff-api-r3`, branch `work/spaarkeai-mcp-bff-api-r3` (from master 75b7978ab2).
> Code facts below were mapped on master 75b7978ab2 on 2026-12-11. `BFF/` = `src/server/api/Sprk.Bff.Api/`. "Not verified" marks what was not checked.

## 1. Problem and goal

**Problem.** In Copilot Chat and Cowork, a Spaarke user can read most of Spaarke but can create or change almost nothing. The 25 MCP tools on `/mcp/legal-operations` write only:
- tasks: `spaarke_create_task`, `spaarke_complete_task`;
- AI runs: `spaarke_run_playbook`, `spaarke_start_analysis`;
- email: `spaarke_send_email`, sent by the user from the compose widget;
- through the Decision wizard: a first budget (`create-budget`) and an assigned task (`assign-task`), per `BFF/Services/Signals/Actions/DecisionActionCatalog.cs`.

No tool creates or updates a matter, project, work assignment, contact or organization (`BFF/Api/Mcp/LegalOperations/**`, 25 `[McpArea]` classes). A user who says "open a new matter for Acme's lease dispute" in Cowork gets nothing from Spaarke.

**Goal.** Let a signed-in user create and update the Spaarke records they work with every day, from Copilot Chat and Cowork. Copilot must:
- go through the same server path and the same rules as the Console;
- run as that user;
- let the user see and confirm anything that is hard to undo;
- leave Copilot's routing of the existing tools no worse.

**Non-goals (v1).**
- Delete from Copilot.
- Creating documents (an SPE file is required; the chat create already refuses file-less `sprk_document`, `BFF/Services/Ai/Handlers/DataverseCreateRecordHandler.cs:94`).
- Invoice review, approval or creation (EB-D-194; finance writers only).
- Bulk or batch creates.
- Secure-from-creation roots (`?secure=true`).
- Access-control changes.
- A second MCP route or connector (owner Q2).
- Dataverse's built-in MCP for end users (r2 Q8).

## 2. What exists today (verified)

### 2.1 One server create path, already used by the Console wizards

`RecordCreationService.CreateAsync(RecordCreationRequest, RecordCreationPrincipal, CancellationToken)` (`BFF/Services/RecordCreation/RecordCreationService.cs:147`) is the one server create path. Its 12 steps (header, `:19-55`):
1. resolve the principal as the caller;
2. refuse server-owned columns;
3. apply field mapping, fill-only, reading the source as the caller (`RecordCreationService.Mapping.cs`, called from `:552`);
4. check Create, AppendTo and field security as the caller;
5. choose the owner record-first;
6. stamp core ancestors;
7. make one app-only create, with an alternate-key retry for autonumber;
8. run post-create work that never throws: secure-root completion, share sync and "Assigned *" grants.

An unregistered or generic-create-refused table gets `record_creation.table_unsupported` (`:190`).

**REST surface.** `POST /api/v1/child-records/{table}` (`BFF/Api/ChildRecordEndpoints.cs:265`) calls `CreateAsync` (`:367`) for an allow-set, `CreateTables` (`:78`). Code comments (`:78-92`) say the Console's Matter, Project and Work Assignment wizards create through this route. The allow-set covers:
- `sprk_matter`, `sprk_project`, `sprk_workassignment`;
- `sprk_todo`, `sprk_event`, `sprk_memo`, `sprk_reportcard`, `sprk_analysis`;
- `sprk_document`, `sprk_budget`, `sprk_kpiassessment`.

The route builds field mapping (`:356`), and matter and project infer the mapping source from their filing (`InferMappingSourceTables`, about `:100`). Authorization: `.RequireAuthorization()` plus the `dataverse-query` rate limit (`:258-261`); the caller's own Dataverse rights are checked inside the service.

**Other callers of `CreateAsync`:**
- events, `BFF/Services/Events/EventsCapability.cs:654` (REST `POST /api/v1/events` and `spaarke_create_task`);
- Office quick-create and to-do (`OfficeService.cs:3589`, `:4153`);
- analysis start (`AnalysisStartService.cs:103`);
- the chat create handler (`DataverseCreateRecordHandler.cs:546`);
- email drafts (`EmailDraftToolHandler.cs:457`).

### 2.2 One registry of per-table rules

`RecordTableRules` (`BFF/Services/RecordCreation/RecordTableRules.cs`, list `All` at `:184`) records, per table:
- root or child;
- the autonumber column;
- server-owned columns (common set `:57`, root set `:82`);
- writer-only columns;
- fixed-after-create columns;
- the "for" person column;
- whether generic create is refused (`GenericCreateRefused`), or whether the table is created only by its own writer (`CreatedOnlyByItsWriter`).

The update and delete checks are `RefuseFixedAfterCreateColumns` (`:613`), `RefuseWriterOnlyTableUpdate` (`:650`), `RefuseWriterOnlyColumns` (`:673`) and `RefuseWriterOnlyTableDelete` (`:701`).

### 2.3 The Console assistant's generic record tools

`BFF/Services/Ai/Handlers/Dataverse{Create,Update,Delete,Describe,ReadQuery,SearchData}*Handler.cs` are the Console chat's generic record tools.

**Identity.** They run as the user, with these app-only steps:
- the create is checked as the caller and written app-only through `RecordCreationService` for registry tables (`DataverseCreateRecordHandler.cs:546`); other tables go to `PostAsync` directly (about `:586`);
- update is a user-OBO PATCH, with app-only steps only for an owner re-assignment and the ancestor restamp (header `:42-82`).

**Confirmation.** A side-effect gate asks the user first (`BFF/Services/Ai/Chat/SideEffectGateAIFunction.cs:107`; `PendingPlanManager.RequiresConfirmation`; `ConfirmationPolicyEngine`; suspension at `:313` emits `action_confirmation`). Validation runs before the dialog, and the confirm leg re-validates (`TypedHandlerResumeExecutor`).

**Gaps that matter for Copilot:**
- **No allow-list.** The model may name any table the caller can reach. Only deny lists exist: the registry flags and `ServerWrittenInvoiceFamilyTables` (`:142`).
- **No field mapping on chat create.** The handler sets no `Mapping` (`RecordTableRules.cs:521` says so), so a chat-created matter can differ from a wizard-created one.
- **No REST update route** for matter, project, contact or organization fields. Updates exist only in the chat handler (OBO PATCH) and as re-file (`PATCH /api/v1/child-records/{table}/{id}`, `ChildRecordEndpoints.cs:287`). Events have their own update routes (`Api/Events/EventEndpoints.cs:133`, `:151`, `:169`).

### 2.4 Tables in scope: inventory

| Table | Kind (`RecordTableRules`) | Create today | Update today | In Copilot today | Notes |
|---|---|---|---|---|---|
| `sprk_matter` | Root, autonumber `sprk_matternumber` (`:190`) | REST child-records (Matter wizard) | Chat OBO PATCH only | none | Server-owned: container id, security BU, inherited access (`:82`); "for" person `sprk_assignedtointernal` |
| `sprk_project` | Root, autonumber `sprk_projectnumber` (`:223`) | REST child-records (Project wizard) | Chat only | none | Same as matter |
| `sprk_workassignment` | Root (`:252`) | REST child-records (wizard) | Chat only | none | `sprk_assignedto` copies `sprk_assignedtointernal` |
| `sprk_event` (task, deadline, …) | Child, autonumber (`:297`) | `POST /api/v1/events` | Events routes: filing, due/assignee, complete | create, complete, list, get | Engine stamps are writer-only; source is fixed after create |
| `sprk_todo` | Child (`:284`) | REST child-records; Office | not found | none | |
| `sprk_memo` | Child (`:326`) | REST child-records | re-file only | none | |
| `sprk_budget` | Child, autonumber (`:379`) | REST child-records; Decision wizard | Decision wizard (revise) | via Decisions | |
| `contact` | Child (`:524`) | no REST route; chat create | chat | none | Excluded from field mapping (`:759`) |
| `account` / `sprk_organization` | `account` registered (`:525`); `sprk_organization` not registered | no REST route | chat | none | **Not verified** which table is Spaarke's organization (`sprk_organization` appears 53 times in BFF source) |
| `sprk_document`, invoice family, signals, decisions, runs, processing jobs | various | own writers only | own writers | n/a | Out of scope (§1) |

**Not verified:**
- the required fields and business rules of each table, beyond the registry (for example a matter's required client, matter type or practice area);
- which fields users edit most.

The inventory step (Phase 0) settles both from Dataverse metadata and the Console wizards.

## 3. Options

All three options keep r2's tool rules (§5) and use `RecordCreationService` for every create.

**A. Generic tools only.** Three new model-visible tools: `spaarke_describe_record_type`, `spaarke_create_record` and `spaarke_update_record`. A server allow-list of tables and columns sits on top of `RecordTableRules`.
- *For:* +3 tools only, so routing barely moves. One enforcement point, and it reuses the existing pieces.
- *Against:* the model fills raw fields and lookup ids for complex roots. Matter creation (client, type, team, container) has no preview, so mistakes become real records. The host's consent prompt is the only check before a matter exists, and NFR-06 says not to rely on it.

**B. One tool per table and operation.** For example `create_matter`, `update_matter`, `create_contact`, `update_contact`, …
- *For:* precise descriptions, typed inputs and validation per table.
- *Against:* two tools per table, so 8 tables is +16 tools. r2's routing eval showed picks degrade as similar tools multiply (run C, `routing-eval-summary.md`). It also duplicates per-table code that the registry already expresses.

**C. Hybrid (recommended).**
- Generic create and update for simple child tables (todo, memo; contact and organization once the table question is settled).
- A draft step for root records (matter, project, work assignment): the model proposes the record, the server validates it and renders a preview widget, and the record is created only when the user presses Create in the widget. This is the email compose/send pattern already accepted in r2 (D-040; `send_email` is app-only).
- Events keep their existing dedicated tools.
- *For:* about +4 model-visible tools. Hard-to-undo creates get a real preview and confirmation that doesn't depend on the host. Simple rows stay cheap, and it reuses `RecordCreationService`, `RecordTableRules`, the child-records route and r2's widget transport.
- *Against:* one new widget to build and keep, and two create shapes (direct and draft) that the descriptions must keep apart.

**Recommendation: C.** It is the only option that gives roots a confirm step the server controls without growing the tool list per table.

## 4. Proposed tools (option C)

| Tool | Visibility | Hints | What it does | Built on |
|---|---|---|---|---|
| `spaarke_describe_record_type` | model | readOnly | For one allow-listed table: the creatable and updatable fields, their labels, types, required flags, choice values and lookup targets, as the caller sees them. Slim; no row data | Metadata read as the caller, filtered by the r3 allow-list and `RecordTableRules`; reuse `DataverseDescribeHandler`'s metadata path where it fits (not verified) |
| `spaarke_create_record` | model | not readOnly, not destructive, idempotent with key | **Child tables in the allow-list:** creates the row now and returns `{id, name, consoleLink}`. **Root tables:** writes nothing; validates the draft (lookups resolved, required fields, mapping preview), returns a short summary, and opens the record-draft widget | Child: `RecordCreationService.CreateAsync` with field mapping, exactly as `ChildRecordEndpoints` builds the request. Root: the same validation without the write |
| `spaarke_commit_record_draft` | **app** (widget only) | not readOnly, idempotent with key | Creates the root record from the draft the user confirmed or edited in the widget | `RecordCreationService.CreateAsync`, the child-records request shape |
| `spaarke_update_record` | model | not readOnly, not destructive, idempotent with key | Updates allow-listed columns of one row the caller can write. Refuses fixed-after-create, writer-only and server-owned columns | **A new server update path** (§6, Q4), with the same column checks as `DataverseUpdateRecordHandler.ValidateChat` (`:196-222`) |
| widget `ui://spaarke/record-draft.html` | resource | — | Fluent v9 preview and edit form for a root draft; lookups resolved with the r1 lookup tool (`spaarke_search_decision_lookup`) | r2 widget transport (`src/client/widgets/shared`); a Console form component, if one fits (not verified) |

**Event tasks stay on the existing tools.** The generic tools refuse tables that already have a dedicated tool:
- `sprk_event` goes to `spaarke_create_task`;
- `sprk_analysis` goes to `spaarke_start_analysis`;
- `sprk_budget` goes through the Decision wizard, unless the owner says otherwise (Q6).

This keeps the descriptions disjoint for routing.

**Lookups.** The model may pass names ("Acme"). The server resolves each name to exactly one id the caller can read. If there are several or none, a child create is refused with `record.lookup_ambiguous` or `record.lookup_not_found`, and a root draft shows the candidates in the widget. The server never guesses.

**Answers.** Every result is minimal and model-visible: id, primary name, number, consoleLink, and the reason code on refusal. The widget gets the draft detail through an app-only read.

## 5. Rules carried over from r1 and r2 (binding)

1. **Thin adapter, run as the caller.** Each tool wraps the service its REST route uses. A null or unauthenticated caller gets `isError UserContextRequired`; there is no app-only fallback (ADR-028 A10). No authorization check is copied into a tool.
2. **Errors** are `isError` results with a reason code (ADR-019, `McpToolResults`).
3. **Metadata.** Every tool carries `[McpArea(McpEndpoints.LegalOperationsArea)]` (`BFF/Api/Mcp/McpToolCatalog.cs:16`), explicit `readOnlyHint`, `destructiveHint` and `idempotentHint`, a title, and a "use for / not for" description of 1,024 characters or less.
4. **Time and size.** Every call answers within 30 s, and every result is under 64 KiB.
5. **Writes** take an idempotency key (`McpIdempotency`). The server validates everything, and nothing relies on the host's consent prompt (NFR-06). Roots need the user's press in the widget.
6. **Logs** carry the tool, outcome or reason code, latency, row count and correlation only; never field values, names or query text (NFR-05, ADR-015).
7. **Ledger.** The MCP ledger entry (`tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp*.cs`, a new `Mcp.Records.cs`) lands in the same diff as its tool. The conformance host stays green.
8. **Kill switch.** `Mcp:Enabled=false` turns everything off (ADR-032).
9. **Review.** uac-r2 reviews every caller-path diff.

## 6. Authorization and safety

**Allow-list, fail-closed.** A new server list of tables, and of columns per table, that Copilot may create or update. It is an extension of `RecordTableRules`, not a fork of it. Anything not listed is refused (`record.table_not_allowed`, `record.column_not_allowed`). This closes the chat handler's gap (§2.3), where any reachable table can be named.

**Update path (Q4).** No REST update route exists for these tables, so r2's rule "adapter over the REST route's service" has nothing to wrap. Proposed: one server `RecordUpdateService` that owns the column checks:
- it runs as the caller, with an OBO PATCH, as the chat handler does today;
- the chat handler and the new MCP tool both call it, so the invariant has one owner (ADR-002);
- a REST `PATCH /api/v1/records/{table}/{id}` is added only if the Console needs it (not proposed).

**Threats**

| # | Threat | Control |
|---|---|---|
| T1 | Prompt injection from a document or email makes Copilot create or change records | Roots need the user's press in the widget; child creates and updates need the host consent plus server validation; allow-listed tables and columns only; no bulk; the run-as-caller rights limit the blast radius |
| T2 | Wrong lookup (the wrong client or matter) | Exact single match or refusal; roots show the resolved names in the widget before create |
| T3 | Writing server-owned, writer-only or fixed columns | `RecordTableRules` refusals, applied before any write (`:613`, `:650`, `:673`) |
| T4 | Privilege escalation through the app-only write in `RecordCreationService` | Unchanged: Create, AppendTo and field security are checked as the caller first (step 5); the owner is resolved record-first; uac-r2 review |
| T5 | Duplicate records on retry | Idempotency key; the same key with different inputs is refused (`McpIdempotency`) |
| T6 | Secure records created without the secure flow | `?secure=true` is not offered; secure roots are out of v1 |
| T7 | Leaking field values in logs or telemetry | NFR-05 logging; a test pins the absence of a sentinel value, as r2 and consolidation-r1 do |
| T8 | Routing regressions: new tools steal prompts from existing ones | Disjoint descriptions (§4); a routing eval each phase over the old and new tools |
| T9 | A draft committed later with stale data | The draft is re-validated at commit; the commit refuses if a lookup no longer resolves or the caller lost rights |

## 7. Preview and confirm UX

- **Child create or update:** the host prompt appears ("Allow once" in Chat, "Approve" in Cowork). Copilot answers with the record's name, number and an "Open in Spaarke" link.
- **Root create:**
  1. Copilot replies with a one-line summary, and the record-draft widget opens. It shows the fields, the resolved lookups (with a change control), the mapping-filled defaults marked as such, and the required fields still missing.
  2. The user edits and presses **Create**. The widget calls `spaarke_commit_record_draft`.
  3. The result shows the new number and "Open in Spaarke".
  4. Cancel writes nothing.
- Fluent v9 semantic tokens, host light and dark, keyboard operable; the bundle stays under 1 MB (r2 widget rules).
- **Not verified:** whether a Console form component (a Create Matter wizard step) can be reused behind a data seam, as r2 did for the briefing, search and email widgets. That is the Phase 1 reuse spike.

## 8. Routing-eval impact

- Adds about 4 model-visible tools to the 19 model-visible tools today: describe, create and update; commit is app-only.
- Every phase that adds or changes a description re-runs r2's routing eval (FR-17: 7 of 8 per tool, controls ≤ 1 of 12) over **all** tools, with new rows for create and update prompts and controls for the nearby tools (`create_task`, `start_analysis`, the Decisions tools).
- The owner-accepted guidance still holds: say "in Spaarke".

## 9. Component justification (root §11)

| New surface | Existing | Extension? | Cost of doing nothing |
|---|---|---|---|
| `spaarke_describe_record_type` | `DataverseDescribeHandler` (Console chat) | Wraps its metadata path behind the allow-list; not a new metadata reader | The model can't know required fields or choice values, so creates fail or guess |
| `spaarke_create_record` | `ChildRecordEndpoints` + `RecordCreationService` | Thin adapter over the same service and request shape | No Copilot create for any Spaarke record but tasks |
| `spaarke_commit_record_draft` + widget | Email compose/send pair; r2 widget transport | Same pattern and transport | Roots are created with no preview, relying on host consent (NFR-06) |
| `spaarke_update_record` + `RecordUpdateService` | `DataverseUpdateRecordHandler` (checks in `ValidateChat`) | Extract the existing checks into one service both callers use | No Copilot update; or the checks duplicated in a second place (ADR-002 one owner) |
| Copilot allow-list | `RecordTableRules`, `ChildRecordEndpoints.CreateTables` | New columns or flags on the registry, not a second registry | The model can reach any table the caller can (the chat gap) |
| Ledger file `RouteAuthorizationGuardTests.Mcp.Records.cs` | Per-area ledger files | Same pattern | ArchTests fail for unledgered tools |

## 10. Placement justification (`.claude/constraints/bff-extensions.md`)

- **In the BFF:** the tools are on the existing MCP host and the services are in the BFF; no new host and no new package.
- **CRUD→AI boundary:** none. These are record tools, not AI services; no `PublicContracts` facade is needed.
- **Size and CVE:** each PR measures the publish-size delta against a fresh master build (expected well under +1 MB; the widget is embedded like the other five) and checks for no new HIGH CVE.

```
<hot-path-declaration>
  <bff>Y — Api/Mcp/LegalOperations/Records/** (new tools, widget resource); Services/RecordCreation/** (allow-list on RecordTableRules; RecordUpdateService extracted from the chat update handler); Services/Ai/Handlers/DataverseUpdateRecordHandler (calls the extracted service); csproj (widget embed)</bff>
  <spaarkeai>N — src/solutions/SpaarkeAi/** untouched; a shared form component may gain a data seam consumed unchanged by the Console (Phase 1 spike)</spaarkeai>
  <ci-workflows>Y — publish-bff-artifact.yml builds and verifies one more widget; ci-tier1-blocking.yml runs its jest</ci-workflows>
  <skill-directives>N (mcp-tool-handler skill may gain a "record tools" note at wrap-up)</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

## 11. ADR tensions

- **ADR-028 A10 (run as the caller) and the app-only write inside `RecordCreationService`.** This is the existing amended model (check as the caller, write app-only, owner resolved record-first) used by the Console and the chat. r3 changes nothing here. **Path C, comply**; uac-r2 confirms.
- **ADR-002 (one owner per invariant).** The update checks live in the chat handler today. Extracting them into `RecordUpdateService` *strengthens* compliance. **Path C.**
- **r2 rule "adapter over the REST route's service" for updates.** No REST update route exists. Either:
  - (a) accept the shared service as the adapter target (**Path A**, a project exception), or
  - (b) add a REST update route the Console doesn't need yet.
  - Recommend (a). The owner chooses (Q4).

## 12. Phases

| Phase | Content | Exit |
|---|---|---|
| **0. Foundation** | Inventory (fields, required fields, most-edited fields from the wizards and Dataverse metadata); allow-list on `RecordTableRules`; `spaarke_describe_record_type`; `spaarke_create_record` for 2–3 child tables (todo, memo, and contact or organization once Q3 is settled); ledger file; routing baseline with the new rows | Routing eval ≥ bar on old and new tools; dev E2E Chat + Cowork on test matter MCP-R2-049-TEST |
| **1. Roots** | Draft mode in `spaarke_create_record` for matter and project; `spaarke_commit_record_draft`; record-draft widget (Console component reuse spike first); lookup resolution | Matter and project created from Cowork and Chat through the widget; routing eval; uac-r2 review |
| **2. Updates** | `RecordUpdateService` (extracted; chat handler moved onto it); `spaarke_update_record` for the most-edited fields of matter, project and the Phase 0 children | Update E2E; chat-handler regression tests unchanged; routing eval |
| **3. More tables** | Work assignment (root, widget), more children by the inventory's rank; Copilot skill (`src/solutions/CopilotPlugins/spaarke/skills/spaarke-records`) if routing needs it | Per table: allow-list row, tests, routing rows |
| **Wrap-up** | Docs (HOW-TO-ADD-AN-MCP-TOOL record section, architecture doc), user guidance, test diet | Standard 090 |

Each dev deploy goes through uac-r2 with the owner's per-SHA go. Each schema or seed change needs the owner's go (none expected).

## 13. Risks

- **R1 — the organization table is unclear** (`account` vs `sprk_organization`). The wrong choice creates rows the app does not show. Settle in Phase 0 (Q3).
- **R2 — required fields and business rules for matter and project are not in `RecordTableRules`.** They live in the wizards (client) and Dataverse. A Copilot create could pass the server yet produce a record the wizard would not. Phase 0 inventory; consider moving any wizard-only rule server-side (ADR-002 WP-2).
- **R3 — routing.** Generic verbs ("create", "add", "update") overlap with Microsoft 365's own actions (calendar, To Do, Outlook). Expect a "say in Spaarke" known limit, like r2's.
- **R4 — r2 still owns `Api/Mcp/**`** until its wrap-up. Sequence r3's first PR after r2's 090, or agree file ownership with the mcp-r2 session.
- **R5 — chat handler parity.** Moving the chat update handler onto a shared service must keep its behaviour byte-for-byte (frozen-bytes tests, as r2 did for extractions).
- **R6 — field mapping** on Copilot creates (the route's behaviour) differs from chat creates (no mapping) today. Users may see Console chat and Copilot produce different records. Decide whether the chat should also map (Q7).

## 14. Coordination

| With | What |
|---|---|
| uac-r2 | Caller-path review of every tool and of `RecordUpdateService`; the dev deploy gate |
| mcp-r2 | `Api/Mcp/**` and ledger ownership until its wrap-up; routing-eval method and prompt sets |
| Field-mapping and `RecordTableRules` owners | Allow-list as registry flags; field mapping on Copilot creates |
| spaarke-ai-platform-consolidation-r1 | Writer-only columns it added; keep one write path |
| spaarke-ontology-platform-r1 | User-facing names of record types and fields in descriptions and the widget |
| ebilling-r1 | Invoice tables stay out (EB-D-194) |
| specialist-legal-agents-r1 | Future routes on the same host; the record tools stay on legal-operations |

## 15. Open questions for the owner

1. **Option C (hybrid)**: accept, or prefer A (generic only) or B (per-table tools)?
2. **Tables for v1**: matter, project, work assignment, todo, memo, contact, organization. Add or remove any? Is anything a must for the first release?
3. **Organization**: which table is Spaarke's organization, `account` or `sprk_organization`?
4. **Updates**: accept a shared `RecordUpdateService` as the adapter target (Path A exception to "adapter over the REST route"), or require a REST update route first?
5. **Root confirm**: is the record-draft widget, with the user pressing Create, required for matter and project? Or is the host's "Approve / Allow once" enough?
6. **Budget**: keep budget creation in the Decision wizard only, or also allow it in the generic create?
7. **Field mapping**: Copilot creates apply field mapping as the Console wizards do. Should the Console chat's create also start applying it, for parity?
8. **Delete**: confirm it stays out of Copilot v1.
9. **Sequencing**: start r3 now, in parallel with r2's wrap-up, under agreed file ownership; or after r2's 090 merges?
10. **Who may create**: any user with Create rights on the table, as in the Console; or a narrower set (for example a security role or a feature switch per tenant) for the first release?
