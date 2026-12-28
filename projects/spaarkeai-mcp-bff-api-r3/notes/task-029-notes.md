# Task 029 notes: record-create widget (FR-04)

## 2026-12-13: run 1, BLOCKED at the adapter gate (POML escalation trigger 2)

Executed by an implementer sub-agent in the shared worktree (HEAD 77f2906eab). Per the brief: no merge of origin/master, no commit,
TASK-INDEX.md and the POML `<status>` left alone, no `.claude/` edits, no publish-size measurement. Rigor FULL (POML).

### Step 1 done: scaffold and bundle size

- `src/client/widgets/spaarke-record-create/` scaffolded from `spaarke-email-compose` (index.html, package.json, tsconfig.json,
  vite.config.ts, jest.config.cjs, jest.setup.cjs, scripts/check-bundle-size.mjs, src/main.tsx). `src/App.tsx` is a **probe only**: it mounts
  `CreateMatterWizard` or `CreateProjectWizard` (deep imports, `hideNextSteps`) with refusing stubs, so the bundle holds both wizards.
- `vite build`: `dist/index.html` = **1,723,412 bytes (1.64 MB)**, gzip 471 KB. `check-bundle-size.mjs`: WARN over the 1 MB aim, under the
  3 MB ceiling; no external loads. Trigger 1 (> 3 MB) did not fire. Lazy-loading was not tried: vite-plugin-singlefile inlines dynamic
  chunks into the one file, so it would not change the size.
- `npm audit --omit=dev`: 0 vulnerabilities. Full `npm audit`: moderate dev-only advisories (esbuild dev server, glob, minimatch), none HIGH.

### Why the adapters stop here (trigger 2: "any call that the three adapters cannot serve")

Traced in `Spaarke.UI.Components` (no file changed):

1. **The staged files cannot be both "listed as added" and left to task 026.** The only way into a wizard's Add file(s) list is
   `config.initialFiles` (`CreateMatterWizard.tsx:390`, `CreateProjectWizard.tsx:424`), fed by the hand-off file leg (`initialFileRefs` →
   `GET /api/ai/chat/sessions/{sessionId}/documents/{fileId}/content`, which needs the file BYTES; `spaarke_get_record_draft` returns names
   and sizes only). The same list is (a) what `useAiPrefill` needs to run at all (`useAiPrefill.ts:171`, so the pre-fill and the wizard's own
   merge rules, FR-04e, depend on it) and (b) what Finish uploads after the create: `MatterService.createMatter` →
   `_fileWizardDocuments` → `EntityCreationService.uploadAndCreateDocuments` (`matterService.ts:295, 367`) and
   `CreateProjectWizard.tsx:787` (PUT `/api/obo/records/...`, `sprk_document` create, attach, analyze). In the widget those calls can only be
   refused, so every Create with files would end on "File upload failed (2 of 2). Files can be added from the matter record." although
   `spaarke_commit_record_create` saved them; answering them would mean inventing upload and document ids. Leaving the files out of the
   wizard instead means no Add file(s) list, no `useAiPrefill` run and no merge (criteria 2-3 and FR-04e fail). `IUploadService` is not a
   seam of either wizard (`CreateProjectWizard` takes `uploadService` and ignores it, `:260`; `CreateMatterWizard` has none), so an
   `mcpUploadService` adapter would serve nothing. The Add file(s) step also lets the user add or remove files, which the commit would not see
   (an added file silently dropped; a removed staged file still saved).
2. **A direct Dataverse fetch on Finish.** `discoverNavProps` (`services/PolymorphicResolverService.ts:484-498`) calls `globalThis.fetch`
   on `/api/data/v9.0/EntityDefinitions(...)` with `credentials: 'include'`; it runs in `MatterService.createMatter` (`matterService.ts:190`),
   `ProjectService.createProject` (`projectService.ts:252`) and for the document nav prop. It does not take `authenticatedFetch`, so
   `recordCreateFetch` never sees it (FR-04g "every network call goes through MCP tools"; criterion "zero real fetch"). Functionally it
   degrades (the iframe CSP blocks it, discovery returns `[]`, binds fall back to logical names, and `DataverseWriteItemMapper` matches nav
   props case-insensitively, so the server would accept them), but the call is made.
3. **Minor (no UIC change needed):** the wizards' success screen shows the name only (`CreateMatterWizard.tsx:707-735`); the number and
   console link of criterion 6 need a widget-rendered success view. `onClose` serves both Cancel and the success Close, so the widget must
   track whether the commit ran before it sends `action: "discard"`.

### What was verified to work through the planned adapters (for the next run)

- Pre-fill read: `useAiPrefill` POSTs `FormData` once to `{bff}/api/workspace/{matters|projects}/pre-fill` with a 60 s abort. `createMcpFetch`
  refuses a non-string body (400), so `recordCreateFetch` must answer this route itself: ignore the body, await the widget's single poller
  (bounded under 60 s), and answer 200 with the wizard's keys (`matterName`, `summary`, `matterTypeName`, `practiceAreaName`; project:
  `projectName`, `description`, `projectTypeName`, `practiceAreaName`, confirmed at `CreateProjectStep.tsx:324-343`).
- Merge rule (spec assumption "Hints vs AI values"): `APPLY_AI_PREFILL` (`CreateRecordStep.tsx:130-150`) writes every non-empty AI value over
  the form, so **an AI value wins over a hint** for the same field; empty AI values leave the hint. Pre-fill runs when the user reaches Enter
  Info (the step mounts there), not when the widget opens.
- Lookups: the wizards' resolvers call `dataService.retrieveMultipleRecords` with `?$select=<id>,<name>&$filter=contains(<name>,'x')`
  on `sprk_mattertype_ref`, `sprk_practicearea_ref`, `sprk_projecttype_ref` (map to `spaarke_search_record_lookup` fields `type` /
  `practiceArea`; rows keyed by the tool's `idColumn` / `nameColumn`), `contact` (attorney / paralegal only: neither form has Assigned To, so
  every contact search is declined, task 025 note) and `sprk_organization` (outside counsel: declined). The `assignedTo` hint has no form field
  in either wizard and cannot be seeded.
- Create: `createRecordViaBffWithWarnings` POSTs JSON to `/api/v1/child-records/{sprk_matter|sprk_project}` and reads `{ id, warnings }`
  (`bffChildWriteAdapter.ts:276-285`), compatible with 026's `{ id, number, title, consoleLink, warnings }`.
- With no `navigationService`, the Associate-To step is absent; the AI-summary button's SSE route is refused by the shim and shows the
  wizard's own "AI draft is unavailable" line.

### Options for the owner (escalated)

- **A (recommended): an opt-in UIC seam, Console defaults unchanged** (the shared wizard owners / a 027 follow-up): wizard props for
  host-staged files — shown read-only as added, passed to the pre-fill, never uploaded at Finish, drop zone hidden — and a fetch seam for
  `discoverNavProps` (or skip discovery when the host creates server-side). Then 029 runs as written with the three adapters.
- **B: widget-only workaround** (no UIC change): placeholder `File` objects (zero bytes of the staged size) through a third, locally answered
  shim route; replace `globalThis.fetch` in the iframe with a refusal; unmount the wizard as soon as the commit answers and render the widget's
  own success view, leaving the wizard's refused upload chain to run unseen. Breaks the POML's "only the two routes / three adapters"
  constraints, relies on work continuing after unmount, and leaves the add/remove-file mismatch (silent drop) open. Not recommended.
- **C: no files in the wizard**: the widget lists the staged files and shows progress itself and seeds pre-fill values through
  `initialFormValues`. Values arriving after the user reaches Enter Info are lost or reset the form (`CreateMatterWizard.tsx:309-314`), and
  the wizard's merge rules are bypassed (FR-04e). Not recommended.

### Not done (blocked)

Adapters, App, progress, tests, `RecordCreateWidgetResource`, `CreateRecordTool` literal switch, McpModule / McpEndpoints / csproj /
Deploy-BffApi.ps1 / workflow / run-conformance.sh edits, mcp-r2 message (no `Api/Mcp/**` file touched), code-review and adr-check (no
production code beyond the probe scaffold).

---

## Resumed run (2026-12-13, after task 030 / aafd729c64) — what changed since the block

Option A landed as task 030 (`hostStagedFiles`, `navPropFetch`). 029 now runs as written; nothing above under "Not done" is still open.

### Built

- Widget `src/client/widgets/spaarke-record-create/src/`: `App.tsx` (shell, draft loader, create surface, success summary),
  `draft/draft.ts` (draft/commit parsing, field-set keys → wizard keys, hint form values), `adapters/mcpDataService.ts` (lookups through
  `spaarke_search_record_lookup`; contact and `sprk_organization` declined; every write rejects without a call), `adapters/mcpUploadService.ts`
  (refuses, no call), `adapters/recordCreateFetch.ts` (pre-fill POST answered from the poller; own-table child-records POST →
  `spaarke_commit_record_create {draftId, action:"commit", payload}`; everything else 404 unmapped; `navPropFetch` answers
  `EntityDefinitions(` with `{"value":[]}`), `progress/usePrefillProgress.ts` + `PrefillProgress.tsx`.
- BFF: `RecordCreateWidgetResource` (copy of `RecordCardWidgetResource`), registered in `McpModule` resources, `WarnIfWidgetMissing` line,
  csproj `EmbeddedResource`, `Deploy-BffApi.ps1 $McpWidgetNames`, three workflows + `run-conformance.sh` as task 013 did.
  `CreateRecordTool` `resourceUri` now uses `RecordCreateWidgetResource.Uri` (the private literal is gone).
- Tests: `RecordCreateWidgetResourceTests` (new); `DecisionsWidgetResourceTests` resources list + `CreateRecordToolsContractTests` (pins the
  descriptor to `RecordCreateWidgetResource.Uri` and the literal) updated; ArchTest `McpSdkBypass_Controls` must-not-fire set and the
  `ResourceCollection` regex include the new widget.

### Design decisions

- Pre-fill: one poller, 2 s interval, bounded by 27 reads AND 55 s wall clock (review fix: a slow read must not outlast the wizard's 60 s
  abort). It stops at a terminal stage, at the bound (`timed_out`), or on `record.draft_not_found` (`failed`). No poll with no files or a
  terminal stage on open. Progress shows 4 steps (Reading your file / Finding details / Filling the form / Done); "Filling the form" = values
  ready, "Done" = the wizard took them.
- Merge rule (unchanged from the block finding): hints seed `initialFormValues` (title, description; type/practice area only once resolved to a
  lookup row, ids `cleanGuid`'d); the wizard's `APPLY_AI_PREFILL` lets a non-empty AI value win over a hint. `assignedTo` has no form field.
- Cancel: ignored while a commit runs (wizard `guardedClose` + widget ref); after a create it only closes; otherwise ONE discard. A discard
  `isError` (e.g. outcome unknown) shows a warning with the server message, never "nothing was created".
- Success: widget `SuccessSummary` (number · title, "Open in Spaarke" via the host `openLink`, http(s) only); warnings shown after Close so
  they do not duplicate the wizard's own line.
- **Secure Project toggle — follow-up, not hidden.** UIC has no prop to hide it and 029 may not change UIC. The shim refuses
  `?secure=true` (422, clear message) before any tool call, fail closed; any other query is refused too. Needs a UIC prop
  (`hideSecureToggle` or similar) — file with the shared wizard owners.
- `tsconfig` `noUnusedLocals/Parameters` relaxed (UIC sources compiled through the alias raise TS6133; same as playbook-run, briefing,
  search-results). Widget src checked separately with the flags on: clean.

### Known limits

- The wizard shows its own skeleton while its pre-fill request waits on the poller (wizard behaviour).
- Built page carries unreached text `fetch(`×1, `Bearer`×1, `Xrm`×1 from UIC (`useSseStream` no-fetchImpl branch, `xrmContext` probe);
  pinned as an exact baseline in `widgetSurface.test.ts` so a new occurrence fails.
- Bundle 1,756,557 bytes (1.68 MB; gzip ~480 KB): over the 1 MB aim (NFR-03), under the 3 MB ceiling — the UIC wizards + Lexical.
- npm audit: `--omit=dev` 0; full audit 20 (19 moderate, 1 high: dev-only `vite` ≤ 6.4.x dev-server advisories, same as every sibling
  widget; not shipped — the output is one static HTML file).

### Evidence

- Widget jest 92/92 (adapters 27, App 15, widgetSurface 50); `tsc --noEmit` clean; build + size gate pass (WARN over aim).
- Fail-before: placeholder App → App suite 14/14 fail; secure/query refusals removed → 3 fail; terminal-stop disabled → 3 fail;
  wall-clock bound disabled → the new bound test fails; all restored → pass.
- BFF: build 0 warnings; `WidgetResourceTests|CreateRecordToolsContractTests` 94 pass / 7 skip (unbuilt-widget variants) / 0 fail
  (before the list/ArchTest updates: 2 fail — resources list and the bypass control); ArchTests filtered (Mcp|Widget|RouteAuthorization)
  136/136; conformance host exit 0 (baseline check passed); `dotnet format whitespace --verify-no-changes` clean on changed .cs.
- Full ArchTests: 3402/3403 first run — `NavPropDiscoveryRatchetTests` flagged a doc comment in `recordCreateFetch.ts` naming the
  discovery query; comment reworded (the widget never builds that query; UIC `discoverNavProps` does, through `navPropFetch`). Ratchet 5/5.

---

## Fix round 1 (2026-12-13, after the review's F1-a/b/c and K findings; uncommitted, shared worktree)

### F1-a: discovery answered empty, so a project lost its lookups (fixed)

- Cause: `createNavPropFetch` answered `{"value":[]}`. `MatterService` falls back to the column name; `ProjectService.createProject` uses
  `findNavProp` (by referenced entity) and skips each lookup bind it cannot find (`projectService.ts` ~332-339), so a project was created
  without Project Type and Practice Area and the user saw success. The task 030 note's "binds use the column logical names" was true for the
  matter only (corrected in `task-030-notes.md`).
- Fix: `recordCreateFetch.ts` `NAV_PROPS`, a static `{ ReferencingAttribute, ReferencingEntityNavigationPropertyName, ReferencedEntity }`
  list per table, answered for any `EntityDefinitions(LogicalName='<table>')` GET (unknown table: `{"value":[]}`). Names come from
  `SpaarkeMaster/Other/Relationships/*.xml`: matter `sprk_MatterType`, `sprk_PracticeArea`, `sprk_AssignedAttorney1`,
  `sprk_AssignedParalegal1`, `sprk_AssignedLawFirm1`; project `sprk_ProjectType_Ref` (column `sprk_projecttype_ref`), `sprk_PracticeArea`
  and the same three. Only the columns the wizards bind are listed, so `findNavProp` by referenced entity is never ambiguous (the two
  contact columns are told apart by the wizard's `attorney` / `paralegal` hint). The matter bind keys are now the nav-prop names
  (`sprk_MatterType@odata.bind`, was `sprk_mattertype@odata.bind`); the server matches case-insensitively, so the create is unchanged.
- The `NavPropDiscoveryRatchetTests` marker (the literal `ManyToOneRelationships`) is not in the widget source; the table is matched by
  `EntityDefinitions(LogicalName='x')` only. Ratchet 5/5.

### F1-b: lookup text with `&`, `%`, `=` was mangled (fixed)

- Cause: `readLookupQuery` split the wizard's OData on `&` and URL-decoded. The wizards build the string UNENCODED (only `'` doubled, e.g.
  `matterService.ts` `searchMatterTypes`), so "M&A" and "Banking & Finance" became "" (the lookup tool then returned unrelated rows) and
  "50%41" became "50A". No call site encodes the query, so there is no encoded form to handle and no double decoding.
- Fix: match `/\$filter=contains\(\s*[\w.]+\s*,\s*'((?:[^']|'')*)'\s*\)/` on the raw string, no split, no decode; quotes un-doubled. `$select`
  read by `/\$select=([\w.,\s]*)/`.

### F1-c: a commit with no answer said "The host did not answer." (fixed)

- When the commit gets no tool answer (`widget.host_unavailable` / `widget.host_timeout`, no `structuredContent`), the wizard now gets a
  500 ProblemDetails with `commitUnknownDetail(recordType)`: "Spaarke did not confirm the create, so the matter/project may have been
  created. Press Finish again to finish it without making a second one, or check in Spaarke." (The wizard's button is **Finish**, so the
  text says Finish, not Create. The existing `SECURE_REFUSED` text still says "press Create again": pre-existing, not changed here.)
  The reasonCode stays the transport's. A domain failure keeps the tool's own message. A second Finish calls the commit again (the commit
  is once per draft on the server, task 026), so it finishes the create instead of making a second record.
- K: a discard with no answer shows `MESSAGES.cancelUnknown` (was the transport line "The host did not answer."); a discard with a tool
  body still shows the tool's message.

### Notes corrections

- #4272 (Back then Next re-runs the pre-fill and overwrites edits) is covered in the widget by task 030's host guard (a host-mode pre-fill
  that completed is not re-run); the Console keeps its own behaviour, tracked in #4272.
- The task 030 claim that the column-name fallback works for a project is corrected above and in `task-030-notes.md`.

### Evidence

- Widget jest 108/108 (adapters 27 -> 39, added: nav-prop matter / project / unknown table, 2 no-answer commit variants x both record
  types, domain failure kept, 7 lookup-text cases; App 15 -> 19, added: project binds, no-answer commit then replay, discard no answer, Cancel
  while the commit is pending sends no discard; widgetSurface 50). `tsc --noEmit` clean; `npm run build` + size gate pass (1,757,966
  bytes, WARN over the 1 MB aim, same as before; surface test 50/50).
- Fail-before (old `recordCreateFetch.ts`, `mcpDataService.ts`, `App.tsx` restored): 11 fail: matter and project discovery, matter commit
  payload (bind keys), project binds, both no-answer commit variants, no-answer commit replay, no-answer discard, and the `&`,
  `Banking & Finance` and `%41` lookup cases. New tests that pass before as well (they pin existing behaviour): Cancel while the commit
  is pending sends no discard, `=`, lone `%`, `+` and doubled-quote lookup cases, domain commit failure kept. All restored: 108/108.
- BFF: `dotnet test Sprk.Bff.Api.Tests --filter RecordCreateWidget|CreateRecordTool` 65 pass / 1 skip / 0 fail; ArchTests
  `NavPropDiscoveryRatchet` 5/5.

## Completion (2026-12-13)

One opus adversarial pass (F1 project binds dropped by empty discovery; F1 '&' in lookup text lost; F1 commit no-answer shown as failed; F4 FR-04(b) form locked during pre-fill -> owner accepted, decisions.md) -> fix round 1 (static nav-prop answers, raw regex query parse, unknown-outcome text, no-answer discard text). Secure Project toggle: refused at Finish before any tool call; #4275 filed for a hide prop. Gates: widget jest 108/108, tsc clean, build + size gate (1.68 MB < 3 MB); BFF RecordCreateWidget|CreateRecordTool 65 passed / 1 skipped; filtered ArchTests 136/136 and NavPropDiscoveryRatchet 5/5; conformance OK (implementer run). Full ArchTests + publish size verified at the commit in a fresh worktree (decisions.md). Live E2E at 039.
