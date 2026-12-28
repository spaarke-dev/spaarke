# Task 030 notes: host-staged files and nav-prop discovery fetch in the Create wizards (FR-04, FR-04g, FR-16)

## 2026-12-13: run 1, done (implementer sub-agent, shared worktree, HEAD 30e67d2cce)

Per the brief: no merge of origin/master, no commit, TASK-INDEX.md and the POML `<status>` left alone, no `.claude/` edits,
`src/client/widgets/spaarke-record-create/**` untouched. Rigor FULL (POML). Neither escalation trigger fired: no pre-existing
test needed an edit, and the pre-fill runs from host-staged files without sending bytes.

### The new props (what task 029 uses)

Both on `CreateMatterWizard` (`ICreateMatterWizardProps`) and `CreateProjectWizard` (`ICreateProjectWizardProps`), both optional:

```ts
hostStagedFiles?: ReadonlyArray<IHostStagedFile>;
navPropFetch?: typeof fetch;

// components/FileUpload/fileUploadTypes.ts (exported from the FileUpload barrel and the package root)
export interface IHostStagedFile {
  hostFileId: string;   // the host's own id, opaque to the wizard
  name: string;         // shown; its extension picks the icon
  sizeBytes: number;    // shown
  contentType?: string; // picks the icon when the name has no recognised extension
}
```

**`hostStagedFiles`** (set, even to `[]`, means host mode):
- Add file(s) lists the files read-only (the existing `UploadedFileList`, new `readOnly` prop: no remove button). No drop zone,
  no file input, no existing-record picker. Subtitle: "These files are added to the {matter|project} and used to pre-fill its
  details." (`[]`: "No files are added to this {matter|project}." and no list).
- The wizard's own file list stays empty: `initialFiles` is ignored and `initialFileRefs` is not fetched, so
  `IFinishContext.uploadedFiles` is `[]` and Finish makes no upload, no `uploadAndCreateDocuments`, no OBO route call and no
  `sprk_document` create (both wizards already skip the chain on an empty list).
- AI pre-fill (non-empty list only): when the user reaches Enter Info, `useAiPrefill` makes ONE request through the injected
  `authenticatedFetch`:
  - `POST {bffBaseUrl}/api/workspace/matters/pre-fill` (project: `/api/workspace/projects/pre-fill`)
  - headers `Content-Type: application/json`; body is a **string**: `{"hostFileIds":["<id>", ...]}` (no FormData, no bytes);
  - `signal` = the hook's 60 s abort.
  The host answers it with the endpoint's usual JSON (matter: `matterName`, `summary`, `matterTypeName`, `practiceAreaName`;
  project: `projectName`, `description`, `projectTypeName`, `practiceAreaName`; task-029 notes). The answer goes through the
  wizard's own merge: a non-empty AI value replaces a hint, an empty one keeps it. A hint (`initialFormValues`) no longer skips
  the pre-fill when host files are present (same rule as a carried hand-off file). A non-2xx/throw shows the wizard's own
  pre-fill error state.
- **For 029:** pass a stable (memoized) array. A new identity each render re-renders the wizard config every render; the
  pre-fill itself is keyed on the ids, so it still runs once.

**`navPropFetch`**: every `discoverNavProps` call on the wizard's own Finish path runs through it:
`MatterService.createMatter` (`sprk_matter`, and `sprk_document` for uploads, which host mode never reaches),
`ProjectService.createProject` (`sprk_project`) and the project's account link (`associateProjectWithAccount`). The request is
`GET /api/data/v9.0/EntityDefinitions(LogicalName='<entity>')/ManyToOneRelationships?$select=ReferencingAttribute,ReferencingEntityNavigationPropertyName,ReferencedEntity`
with `{ credentials: 'include' }` (a relative URL). **For 029:** answer it with `{ "value": [] }` (200): binds then use the
column logical names, which `DataverseWriteItemMapper` accepts case-insensitively (task-029 notes), and the result is cached
for the page. **CORRECTION (029 fix round 1): this holds for the MATTER only** (`navPropMap[col] ?? col`). `ProjectService.createProject` resolves by referenced entity (`findNavProp`) and SKIPS every lookup bind it cannot find, so an empty list creates a project with no Project Type or Practice Area; 029 answers with a static list instead (see task-029-notes, Fix round 1). Type is `typeof fetch` (the `fetchImpl` type of `discoverNavProps`, unchanged), so wrap a `(url: string) => ...`
shim as `((input, init) => shim(String(input), init)) as typeof fetch`.
- Not covered: the Next Steps follow-ons (`WorkAssignmentService`, `EventService` in `CreateEventWizard/`, which the POML
  forbids changing) keep their own discovery through the global fetch. 029 sets `hideNextSteps`, so they never run.

### Files changed (all under `src/client/shared/Spaarke.UI.Components/src/`)

- `components/FileUpload/fileUploadTypes.ts`: `IHostStagedFile`, `IUploadedFileListItem`; `IUploadedFileListProps.files`
  widened to `ReadonlyArray<IUploadedFileListItem>`, `onRemove` optional, new `readOnly`.
- `components/FileUpload/UploadedFileList.tsx`: `readOnly` hides the remove button (default unchanged).
- `components/FileUpload/FileUploadZone.tsx`: exported `resolveUploadedFileType(name, mime)` (wraps the zone's private rule).
- `components/FileUpload/index.ts`: exports the two types.
- `components/CreateRecordWizard/types.ts`, `CreateRecordWizard.tsx`: `config.hostStagedFiles` (host mode as above).
- `hooks/useAiPrefill.ts`: `hostStagedFiles` config; JSON-ids request instead of multipart when non-empty.
- `components/CreateMatterWizard/{CreateMatterWizard.tsx,CreateRecordStep.tsx,formTypes.ts,matterService.ts}` and
  `components/CreateProjectWizard/{CreateProjectWizard.tsx,CreateProjectStep.tsx,projectService.ts}`: the two props, threaded;
  `MatterService` 6th / `ProjectService` 4th optional constructor parameter `navPropFetch`.
- New test `components/CreateRecordWizard/__tests__/CreateRecordWizard.hostStagedFiles.test.tsx` (5 tests).

### Verification

- Pre-existing wizard jest files (`CreateRecordWizard`, `CreateMatterWizard`, `CreateProjectWizard` `__tests__`): baseline
  47 suites / 363 tests green; after the change the same 47 / 363 green with zero edits (`git diff` shows no test file
  changed). With the new file: 48 / 368. Wider run (FileUpload, hooks, CreateWorkAssignmentWizard, SummarizeFilesWizard,
  InvoiceSubmission, services): 99 / 1385 green.
- New tests fail before / pass after: with the 14 source files reverted to HEAD, 4 of 5 fail (the 5th is the Console
  control "drop zone shown without hostStagedFiles", which must pass both ways); restored, 5 / 5 pass.
- Tests (ADR-038: only `IDataService` and the fetch functions are doubles; real wizards, steps, hook and services): generic
  read-only list + `initialFiles` ignored + `uploadedFiles: []` at Finish; empty list; matter and project end-to-end: read-only
  list, one pre-fill POST with `{hostFileIds}` string body, AI value replaces the name hint, empty AI description keeps the
  hint, Finish creates through the child-records route, no upload / `sprk_document` / `dataService.createRecord`, `navPropFetch`
  called for the entity, `globalThis.fetch` spy never called during the whole flow.
- `npm run build` (UIC, tsc): pass. Consumers: `LegalWorkspace` typecheck pass; `SpaarkeAi` typecheck pass (surface-owned 0);
  `CreateMatterWizard` / `CreateProjectWizard` solutions have no typecheck script and no `@spaarke/ui-components` link, so
  checked with a scratch tsconfig mirroring the vite source aliases: 25 errors, **identical set before and after** (unused
  locals under the solutions' stricter flags, `main.tsx` passing `uploadService` to the matter wizard); `Spaarke.AI.Widgets`
  `tsc --noEmit` fails only in `Spaarke.Communication.Components` (missing react types there), none in UIC. No consumer edited.
- ESLint on changed files: 0 errors; 2 pre-existing warnings. Prettier: clean.

### Quality gates

- code-review: no F-class finding in the change. K-class / notes: the pre-fill JSON body is meaningful only to a host that
  answers it (documented on the props; a Console host never sets the prop) — K4.
- adr-check: ADR-002, -012 (plain data + a fetch function; Copilot appears in JSDoc only, as task 027 did), -021 (reuses the
  token-styled list), -022 (no new React API), -028 (no raw bearer fetch; injected fetches only), -038: compliant. No violation.

### Component justification (root §11) for surface beyond the POML's own

- `UploadedFileList` `readOnly` + `IUploadedFileListItem`: existing = `UploadedFileList` (the Add file(s) list); extended, not
  copied (ADR-021 "mirror the existing look"); without it the host files would show a remove button that cannot work.
- `resolveUploadedFileType`: existing = the zone's private `resolveFileType`/`getExtension`; exported wrapper instead of a
  third extension map; without it host files get a wrong or generic icon.

### Found in passing (not changed; for the operator to file)

1. Re-entering Enter Info re-runs the AI pre-fill when files are present (matter and project): the step remounts, the hook's
   attempt guard is per mount, and `skipIfInitialized` is false while files exist, so values the user edited are overwritten by
   the AI's again. Pre-existing Console behaviour; host mode inherits it. Medium confidence (inferred from code, not run).
2. `src/solutions/CreateMatterWizard/src/main.tsx:38` passes `uploadService`, which `ICreateMatterWizardProps` does not have
   (TS2322 when the page is typechecked against source; vite builds without typechecking).
3. `CreateProjectWizard.tsx` keeps its own hand-off file leg (`HANDOFF_EXT_TO_FILE_TYPE`: pdf/docx/xlsx) instead of the shared
   `useHandoffFileLeg` (adds `.eml`), so a hand-off `.eml` attaches to a new matter but is skipped for a new project.
4. ESLint (pre-existing): `CreateMatterWizard.tsx` config `useMemo` misses `tenantId` (unused by `MatterService`, harmless);
   `CreateProjectWizard.tsx:384` unused `eslint-disable` directive.

## 2026-12-13: Fix round 1 (F1, F4)

**F1 (host mode: Back then Next re-ran the pre-fill over the user's edits).** `CreateMatterWizard` and `CreateProjectWizard` each keep
`hostPrefillDoneRef` (reset in an `[open]` effect), set by a new `onHostPrefillApplied` callback the info step calls at the end of its
`handlePrefillApply`; the wizard passes the ref's current value into `renderContent` as `hostPrefillDone`. In the step:
`skipIfInitialized = hostStagedFiles?.length ? hostPrefillDone : <today's exact expression>` (project keeps its `!authFetch ||`
guard in host mode too). The Console path (no host files) is byte-for-byte the old expression; the same re-run there is pre-existing
and filed as GitHub #4272. A pre-fill that errors or is cancelled (Back while loading) does not set the flag, so Next retries.
Files: `CreateMatterWizard/{CreateMatterWizard,CreateRecordStep,formTypes}.ts(x)`, `CreateProjectWizard/{CreateProjectWizard,CreateProjectStep}.tsx`.

**F4 (Console pre-fill request unpinned).** Two control tests (matter, project; props omitted; a real `File` added through the
drop-zone input): exactly one POST through `authenticatedFetch` to the pre-fill URL, body a `FormData` with `getAll('files')` length 1,
`init.headers` undefined (no Content-Type). Plus two host-mode Back-then-Next tests (matter, project): edit kept, one pre-fill POST.
All four are in `CreateRecordWizard/__tests__/CreateRecordWizard.hostStagedFiles.test.tsx` (now 9 tests).

Fail-before: with the two `skipIfInitialized` host branches mutated to ignore `hostPrefillDone`, both Back-then-Next tests fail
(value reverts to the AI name); with `body: formData` deleted from `useAiPrefill`, both Console controls fail (body undefined, not a
FormData). Both mutations restored (byte-compared to backups).

Verification: `npx jest src/components/Create src/components/FileUpload src/hooks`: 117 suites / 1075 tests pass (before this round the
new file had 5 tests, now 9; no pre-existing test file edited, `git diff --stat -- '*__tests__*'` empty). `tsc --noEmit` and
`npm run build`: clean. ESLint on changed files: 0 errors, the same 2 pre-existing warnings. Prettier clean.

## Completion (2026-12-13)

One opus adversarial pass (F1 host Back->Next re-ran the pre-fill and overwrote edits; F4 Console pre-fill request unpinned) -> fix round 1. Main-session gates: UIC jest (Create, FileUpload, hooks) 117 suites / 1,075 tests; UIC tsc and build clean; LegalWorkspace typecheck gate clean (44 baselined errors outside src, none new); full ArchTests 3,403/3,403. Pre-existing wizard tests unedited. Filed #4272 (Console has the same re-run; confirmed), #4273, #4274. Live UI tests (Console Create Matter, dark mode) run with the 039 deploy.
