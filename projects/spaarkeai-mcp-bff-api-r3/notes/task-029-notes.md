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
