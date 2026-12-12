# Task 061 — record launches hand off to the form-level host (FR-20)

Implemented 2026-12-08 on `work/spaarke-mda-darkmode-theme-r3`: 4f2530b9b6 (ribbon scripts, copies, tests, host comment), 94b8d37ae8 (VisualHost). Not deployed: the web resource upload and the PCF import are task 065, each behind the owner's go. The task is not closed here; the main session closes it after review, and merges it in the same PR as task 062 (ADR-006 revision 2.4).

## Step 1 — inputs

- Spike A verdict: **PASS** (`notes/spikes/spike-a-form-host.md`, "Verdict: PASS").
- Opener (task 060, `wizardLaunchers.ts`): `window.top.__sprkInAppWizardOpener` (`IN_APP_WIZARD_OPENER_GLOBAL`), `{ version: 1, open(name, data) → Promise<'closed'|'busy'|'not-handled'>, isAlive() }`, `open` never rejects.

## What changed

- **`sprk_wizard_commands.js`** — a private `launchInAppOr(webresourceName, data, onClosed, fallback)` and `inAppOpener()`, used only by `openWizardDialog`. Every launcher that reaches `openWizardDialog` (form launchers, the standalone launchers, `openCreateReportCardFromForm`, `openLinkedWizardFromSubGrid`, through `openWizardWithBff`) goes through it. `IN_APP_WIZARDS` is the closed list of the nine FR-20 wizards; any other page (Find Similar, Playbook Library, the email page) goes straight to the unchanged `navigateTo` call.
- **`sprk_secure_child_ribbon.js`** — the same helper shape, used only by `openPage`; `ns.IN_APP_WIZARDS` (same nine) is public on the namespace as `ns.WIZARDS` is. `refresh(selectedControl, primaryControl)` runs after an in-app close. `VERSION` 1.1.0 → 1.2.0; header notes revision 2.4.
- **SpaarkeMaster copies** — `WebResources/sprk_wizard_commands` and `WebResources/sprk_/scripts/secure_child_ribbon.js` copied from the sources (`cp`, `cmp` identical). No other exported solution file was touched.
- **VisualHost** — new `control/services/inAppWizardHandOff.ts` (`openCreateWizard(page, data, navigate, getTop?)`); `handleCreateClick` now calls `await openCreateWizard(page, data, () => xrm.Navigation.navigateTo(pageInput, navOptions))`. The two toasts and the envelope are unchanged. Version 1.4.43 → **1.4.44** (manifest version + description, footer, `solution.xml`, `pack.ps1`; `Solution/Controls/.../ControlManifest.xml` is copied from build output at deploy, task 065).
- **`InAppWizardHost.tsx`** — header comment only: the ribbon scripts and the VisualHost "+" now reach the host through the published opener.

### Behaviour per opener answer (all three launch paths)

| Opener state | Result |
|---|---|
| `closed` | The wizard ran in-app. Ribbon: the same refresh as after the dialog closes (`refreshAfterClose` / `refresh(selectedControl, primaryControl)`). VisualHost: nothing, as after its dialog today. |
| `busy` | Nothing opens, nothing refreshes, no navigateTo, no error. |
| `not-handled` | Today's `navigateTo` call, then today's refresh. |
| No `window` / no `window.top` / no opener / `version !== 1` / `open` not a function / reading `window.top` throws (cross-origin) | Today's `navigateTo` call, synchronously, exactly as before (no microtask in between). |
| `open` throws, rejects, or answers anything else | Today's `navigateTo` call (warning logged). |

Document Upload has no in-app renderer yet (task 060 notes), so the opener answers `not-handled` and it opens with `navigateTo` as today. The call is wired anyway, so it opens in-app once a renderer exists. Invoice corrections (`correctionInvoiceId`) are refused by the opener itself (`NAVIGATE_TO_ONLY`, task 060); no launch path here sends one.

## Acceptance criteria and evidence

Test files: `projectMatterSubgridCommands.test.ts` (PM), `secureChildRibbonScript.test.ts` (SC), `VisualHost/control/services/__tests__/inAppWizardHandOff.test.ts` (VH).

| # | Criterion | Result | Evidence |
|---|---|---|---|
| 1 | Opener present: each of the nine in-scope wizards from either script goes to the opener with the same name and data; navigateTo not called | Pass | PM "…: the opener gets the same web resource and data navigateTo would get" for all 13 launchers that reach `openWizardDialog` (Matter, Project, Event, To Do, Document Upload, Summarize Files, Report Card from form, link-grid New, and the five standalone launchers incl. Work Assignment); SC per wizard table (To Do, Event, Invoice, Report Card, Document Upload). Each compares against the `data` the same launcher passes `navigateTo` with no host. Nine distinct pages covered: Matter, Project, Event, To Do, Report Card, Invoice (SC), Work Assignment (PM), Document Upload, Summarize Files (PM). |
| 2 | Opener present: VisualHost "+" for Event, Invoice, Report Card calls the opener, not navigateTo | Pass | VH "…: the opener gets the page and the same data; navigateTo is not called" x3; VH text test pins `handleCreateClick` → `openCreateWizard(page, data, () => xrm.Navigation.navigateTo(pageInput, navOptions))` and one `navigateTo(` in the handler. |
| 3 | In-app completion refreshes the form and launching subgrid as after navigateTo; VisualHost unchanged after close | Pass | PM "after an in-app wizard closes, the form and the launching subgrid refresh" (and no navigateTo); SC per-table (subgrid refresh once, no navigateTo) and "with no subgrid, the form refreshes" (`refresh(false)`, as `refresh()` does after the dialog). VisualHost: nothing runs after either close (unchanged; `closed` → returns). |
| 4 | No opener: every launch calls navigateTo with today's arguments | Pass | PM/SC/VH fallback cases (no window, no `window.top`, no opener): `navigations` deep-equal the no-host call, with refresh after; PM and SC "with no host … keeps today's navigateTo call" pin page input + dialog options literally. These pass on the original scripts too (they were run against them), which is the evidence the arguments are unchanged. VH "with no host, navigateTo runs synchronously in the click". |
| 5 | not-handled / busy: falls back, or reports busy without a second wizard; never throws | Pass | PM, SC and VH: `not-handled`, another version, `open` not a function, cross-origin throw, `open` throws, `open` rejects, unknown answer → navigateTo once (PM also asserts the launcher does not throw; SC asserts no error alert); `busy` → no navigateTo, no refresh, no alert. |
| 6 | Find Similar, Playbook Library, email page, create-then-open tables unchanged | Pass | PM `openFindSimilarDialog`, `openPlaybookLibrary`, `openPlaybookWithIntent`, `openNewEmailStandalone`: opener never called, navigateTo identical to the no-host call. SC email page: same. SC `sprk_budget`, `sprk_kpiassessment`: opener never called, BFF POST + `openForm` as today. |
| 7 | Authorization: no token to the opener; data matches today | Pass | PM "the launch data reaches the opener as navigateTo gets it": exact string (values encoded once, `Acme%20%26%20Co`, envelope not re-encoded), exactly two arguments, no `token`/`bearer`/`authorization`; SC per-table same checks (the SC sandbox's `BffAuth.getToken` returns a token, which never appears). `bffBaseUrl` is the base URL only. |
| 8 | SpaarkeMaster copies byte-identical; VisualHost build:prod under 5 MB | Pass | `cmp` identical for both copies; PM and SC "the solution copy of the script is the source copy". build:prod Succeeded, `bundle.js` 790,915 B (see below). |
| 9 | /conflict-check recorded; tests cover the contract; all pass | Pass | "Conflict check" below; results below. |

## Build and test results (2026-12-08)

- **Before the change** (the original two scripts, their two copies and `VisualHostRoot.tsx` copied back from `HEAD`, `inAppWizardHandOff.ts` removed, then restored with `cmp`): PM + SC **24 failed**, 113 passed (the 24 are exactly the new hand-off cases: 17 PM, 7 SC; the fallback, no-host, out-of-scope and solution-copy cases pass on the original scripts, as they should). VH: suite fails to compile (`Cannot find module '../inAppWizardHandOff'`), 0 run.
- **After:** UIC 12 suites / **463 passed** (PM 50, SC 87, plus `parseDataParams`, `InAppWizardHost.formHost`, every `WorkspaceShell/__tests__` suite incl. `wizardLaunchers.handOff`, and `themeGuards`; `--testTimeout=60000` under machine load). VisualHost full jest: 8 suites / **115 passed** (VH 21, `wizardDialogTitles` 10, the rest unchanged). New cases: PM 31, SC 20, VH 21. Pester `tests/scripts/Test-NativeCreateSurfaces.Tests.ps1` (reads `ns.TABLES` from the secure-child script): **57 passed** under Pester 5.7.1. Under the default Pester 6.2.0 on this machine every container fails to load (`Export-ModuleMember … can only be called from inside a module`, in Pester's own `Pester.ScriptScope.ps1`): a local tooling problem, unrelated to this change (`Import-Module Pester -RequiredVersion 5.7.1` first).
- **Type-check:** VisualHost `npx tsc --noEmit -p tsconfig.json` exit 0; UIC `npx tsc --noEmit` exit 0. `node --check` passes on both scripts.
- **`npm run build:prod`** (VisualHost 1.4.44): Succeeded, 3 size-advisory warnings only. `out/controls/control/bundle.js` = **790,915 B**; the same build of the original sources = 790,090 B, so **+825 B**. The opener name is in the bundle once; `registerInAppWizardHost` and the rest of `wizardLaunchers` are tree-shaken out (UIC `"sideEffects": false`); no wizard is bundled. Note: the last build in `out/` is the baseline run; task 065 rebuilds before packing.
- **Prettier:** the changed `.ts`/`.tsx` files were formatted with the repo prettier.

## New surface — justification (root CLAUDE.md §11)

**`launchInAppOr` / `inAppOpener` / `IN_APP_WIZARDS` in each ribbon script (private; `ns.IN_APP_WIZARDS` visible on the namespace)**
1. Existing: `wizardLaunchers.ts` `navigateToWebResourceSurfaceAsync` and `tryOpenInApp` (try in-app, else navigateTo) for code bundled with the seam; reuse-scan capability 5.
2. Extension: no — a plain web resource has no module system and cannot import the seam (the POML justification); the opener task 060 publishes is the only reachable surface. The two scripts cannot share a file either, so each holds the same ~40 lines; `projectMatterSubgridCommands.test.ts` "offers the same nine wizards" fails if the two lists drift.
3. Cost of doing nothing: with the host on the form, every record launch still opens the light `navigateTo` frame with two headers; FR-20 and Success Criterion 6 fail.

**`openCreateWizard` (`VisualHost/control/services/inAppWizardHandOff.ts`, new file)**
1. Existing: the same seam in `wizardLaunchers.ts`; its module-level registration is per bundle and VisualHost's bundle never has a host registered, so `navigateToWebResourceSurfaceAsync` would always fall back.
2. Extension: VisualHost imports only `IN_APP_WIZARD_OPENER_GLOBAL` and the opener type from `wizardLaunchers` (no second copy of the name). The routing lives in its own small module rather than inline in `handleCreateClick` because `VisualHostRoot.tsx` cannot be imported under jest (PCF-generated `ManifestTypes`), and the routing contract needs a behavioural test.
3. Cost of doing nothing: the "+" on a form with the host still opens the light dialog (FR-20 criterion 2 fails).

## Tests beyond the named cases (one line each)

- "with no host, navigateTo runs synchronously in the click" (VisualHost): pins that the no-opener path does not add an await before `navigateTo` (byte-identical timing, criterion 4).
- "a navigateTo rejection still reaches the caller" (VisualHost): pins that the existing `catch` (user cancel, logged at info) still sees it.
- "offers the same nine wizards as sprk_secure_child_ribbon.js": drift guard between the two hand-synced lists.
- "the solution copy of the script is the source copy" (secure child): criterion 8 for the second script (the wizard-commands one already existed).

## Conflict check (step 7)

Ran 2026-12-08 over the 12 files this task changes, after `git fetch origin master`:
- **Open PRs:** 35 open, each PR's full file list read with `gh api --paginate .../pulls/<n>/files` (FAILURE-MODES G-29). **No overlap.**
- **Master since the merge base:** one commit touches a file here, 8e6c72ccff (field-mapping-r1, #3190), which removes one line (`resolveUserBuDefaults={...}`, ~line 326) from `InAppWizardHost.tsx`. This task changes only that file's header comment (lines 26-30), so the merge is textual and clean.
- Hot paths: none of the files is under `src/solutions/SpaarkeAi/**` or the BFF.

## Found in passing

No defect found in the code read for this task.

- Not a defect, recorded for task 065: the opener path adds a microtask hop before `navigateTo` whenever an opener is present and answers `not-handled` (Document Upload today). No user-visible difference is expected (`navigateTo` needs no user gesture), but the live check should include one Document Upload launch from a form that has the host.
- Unverified live (task 065): the `window.top` read from the ribbon script instance and from the VisualHost PCF on dev with the FormWizardHost placed; refresh of the Matter form and the To Do subgrid after an in-app close; dark-mode check of every launch point (the POML's UI tests).

## Deviations

- Step 9 (TASK-INDEX) not done: the brief says the main session closes the task.
- Step 7 ran as a scoped check (my changed files against `origin/master` since the merge base and against every open PR's file list), not the full skill run.

## Review (main session, 2026-12-08)

One Opus adversarial pass over the three 061 commits. No F1/F3/F4. Every launch path ends in exactly one outcome (in-app, `navigateTo`, or a deliberate `busy` no-op); the tests assert no double open and no refresh on `busy`/`not-handled`; both scripts parse as ES5; SpaarkeMaster copies byte-identical.

- **F2, fixed:** `VisualHost/control/services/inAppWizardHandOff.ts` imported the shared library's `src/` path (against `src/client/pcf/CLAUDE.md`: PCF code imports `dist/` paths). Now `@spaarke/ui-components/dist/components/WorkspaceShell/wizardLaunchers`. VisualHost `tsc --noEmit` exit 0; hand-off suite 21/21; build:prod re-run after the fix: succeeded, `bundle.js` 791,376 B (React not bundled; under 5 MB).
- **K, task 065 live check:** a launch from a record form opened in a platform dialog (`navigateTo` entityrecord, target 2) shares the top window, so it reaches the host of the form underneath; if `SprkModal` paints under the platform dialog the wizard is out of sight and later clicks return `busy`. If it reproduces, the fix is host-side (report `not-handled` while a platform dialog covers the host).
- **K (rule 1b behaviour):** `busy` gives no feedback; reachable while a lookup/dialog yield leaves the command bar clickable. Compliant with ADR-006 rule 1b; raise with the owner only if common.
- **K:** the in-app wizard list exists in three copies (two scripts, the shared library); drift is harmless (the host answers `not-handled` for a name it cannot open) and the two script lists are drift-tested.

rework: 1 finding fixed in the main session, task 061
