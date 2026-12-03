# Task 022 notes - one URL-flag routine, MDA-only, with a ribbon parity test

Spec FR-12, assumptions 2, 4, 7. Rigor FULL.
- Status: implemented, uncommitted. The main session reviews, commits and updates TASK-INDEX and the POML status (not edited here).
- `<ui-tests>` were not run: they are live checks on dev (task 046). No dev write, deploy or import was made.
- ThemeEnforcer: verdict RETIRE after 041/046, placement list in `themeenforcer-placement.md`. Not filed as an issue and `defer-issues.md` not edited (coordinator files it; text is in the placement note).

## 1. Changed files

| File | Change |
|---|---|
| `src/client/shared/Spaarke.UI.Components/src/utils/themeStorage.ts` | New exported pure `buildMdaThemeUrl(currentUrl, theme): string \| null`. `applyMdaTheme` is now only the guard (`window.top \|\| window`; `location.pathname.toLowerCase() === '/main.aspx'`; any throw, including a cross-origin `top`, is swallowed) and the assignment. The old `MDA_DARK_MODE_FLAG` string and its `indexOf`/`replace` chain are gone. |
| `src/client/webresources/js/sprk_ThemeMenu.js` (CRLF kept) | `Spaarke.Theme.buildThemeUrl(url, theme)` (plain ES5, same algorithm), two private helpers (`flagEntryKey`, `parseFlags`) and `isDarkUrl`. `setTheme` and `init` route through `buildThemeUrl`; `updateLogo` reads `isDarkUrl` (the parsed `themeOption` entry) instead of `indexOf`. Header names `buildMdaThemeUrl` as the original and the parity test as the guard. The 021 persist-before-reload code (`persistToDataverse`, `navigateAfterPersist`) is untouched. Checked with `node --check` and `acorn --ecma5`. |
| `src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_ThemeMenu.js` | Byte-identical mirror (`cmp`). |
| `src/client/shared/Spaarke.UI.Components/src/__tests__/themeMenuUrlParity.test.ts` (new) | One case table (33 cases) run through both copies; stability test; source scan of `setTheme`/`init`; `updateLogo` tests. |
| `src/client/shared/Spaarke.UI.Components/src/utils/__tests__/applyMdaTheme.topWindow.test.ts` (new, node env) | `applyMdaTheme` with a stand-in top window (see section 4). |
| `src/client/shared/Spaarke.UI.Components/src/utils/__tests__/themeStorage.test.ts` (CRLF kept) | `buildMdaThemeUrl` purity test; `applyMdaTheme` against the real jsdom location. |
| `src/client/shared/Spaarke.UI.Components/src/hooks/__tests__/useTheme.test.tsx` | `ThemeToggle`/`useTheme` outside a model-driven app, with the real `applyMdaTheme`. |

`useTheme.ts` is **not changed**. The POML lists it as a file to modify (the unconditional `applyMdaTheme` call), but after 021 the hook already calls `applyMdaTheme` after the write settles, and the MDA-host guard inside `applyMdaTheme` is what stops a non-MDA page from navigating. Per the coordinator's instruction the hook was not restructured.

## 2. The algorithm (both copies)

Input: absolute URL, theme. Output: URL or `null` (no change).
1. `new URL(url)` throws -> `null` (only an absolute URL can be navigated to).
2. Split the string, not the parsed URL: fragment at the first `#`; query after the first `?`; segments on `&`. Every segment other than `flags` is kept as raw text; the query is never re-serialised.
3. For each segment, `new URLSearchParams(segment).has('flags')` decides whether it is a `flags` parameter; its value is decoded and split on `,` into entries (empty entries dropped). All `flags` parameters are read (the old code could leave two).
4. Dark: the first `themeOption` entry becomes `themeOption=darkmode`, other `themeOption` entries are dropped, and with none the entry is appended. Light: every `themeOption` entry is dropped.
5. New entries equal old entries -> `null` (this also means no rewrite for an encoding-only difference such as an unencoded `=`).
6. Otherwise the first `flags` segment is replaced by `flags=` + each entry `encodeURIComponent`-encoded, joined by a literal `,`; further `flags` segments are dropped; with no entries `flags` is removed (and `?` with it if the query is now empty); with no existing `flags` it is appended (replacing a trailing empty `&` segment). The fragment is re-attached.

Encoding decision: `=` stays `%3D`, as in the existing flag that works on dev; entries are joined with a literal `,`, as Microsoft documents the list (`flags=DisableFormHandlers=true,DisableWebResourceControls=true`, Learn "Troubleshoot form issues in model-driven apps"). A `%2C` in an input is read the same.

## 3. Acceptance criteria

| # | Criterion | Result | Evidence |
|---|---|---|---|
| 1 | The eight named results, in both copies | pass | parity cases: dark no query / `?appid=x` / `#view` / existing `flags=FCB.A%3Dtrue&appid=x` (one `flags`, both entries); light only entry removes `flags`; light keeps others; dark already dark null; light no flag null |
| 2 | `data=a%20b%2Bc` keeps its raw text | pass | three parity cases (dark, dark+merge, light) |
| 3 | Negative: `applyMdaTheme('dark')` with top at `http://localhost/`, `/WebResources/sprk_x`, or a throwing `location`: no navigation, no throw | pass | `applyMdaTheme.topWindow.test.ts` (fake top, setter never called; throwing `location`; throwing `pathname`) and `themeStorage.test.ts` (real jsdom top, a navigation attempt shows as jsdom's "Not implemented: navigation"; positive control on `/main.aspx` and `/MAIN.ASPX`) |
| 4 | `ThemeToggle`/`useTheme` on a non-MDA page changes the theme with no navigation | pass | `useTheme.test.tsx` "a theme change outside a model-driven app": real `applyMdaTheme`, two non-MDA URLs, plus a `/main.aspx` control that does attempt the navigation |
| 5 | Parity test fails when either copy differs | pass | seeding proof, section 5 |
| 6 | `setTheme`/`init` have no URL concatenation or flag `.replace`; both call `buildThemeUrl`; mirror equals source | pass | source-scan test; `cmp` of source and mirror; `WebResourceMirrorParity` ArchTest |
| 7 | `themeenforcer-placement.md` lists placements and a verdict; a retire verdict has a defer issue in `defer-issues.md` and on GitHub | **partly** | note written, verdict RETIRE. Issue deliberately not filed and `defer-issues.md` not edited, per the coordinator; the issue text is in the placement note |
| 8 | Test scope: stated contract plus named edge cases; the rest justified | pass | section 4 |
| 9 | UIC build and touched tests pass; the mirror ArchTest passes | pass | section 6 |

## 4. Test-scope justifications (cases and tests beyond the named list)

Parity table extras:
- *dark replaces another `themeOption` entry in place* and *light drops a `themeOption` entry whatever its value*: both are stated in the algorithm constraint.
- *"flags=" inside the fragment* and *a parameter whose value contains the flag text*: the old `indexOf` code failed these; they pin "parse, don't substring" and fragment safety (FR-12).
- *fragment and no query*, *empty query before a fragment*, *trailing `&`*: URL shapes the old concatenation got wrong (`?` or `&` in the wrong place).
- *repeated `flags`* (dark merge and light removal): the old code appended a second `flags=`, so these URLs exist; FR-12 acceptance is "one correct flag".
- *unencoded `=`/`,` in an existing value*, and *literal-comma list*: Microsoft documents the unencoded list form; without them a differently-encoded URL would trigger a pointless reload.
- *a relative URL returns null*: the one input guard.
- Stability test: `init()` reloads until the URL matches the stored theme, so a result that is not stable (asking again gives non-null) would reload-loop on every page load.
- Source scan: acceptance criterion 6 is testable and has no other guard.
- `updateLogo` tests: step 3 changes that function's dark check. Before, a combined `flags` value and a `ref=flags=...` value were misread.

Other files:
- `applyMdaTheme.topWindow.test.ts` is a new file under `@jest-environment node` (precedent: `services/sdap/__tests__/uploadFailureShapes.test.ts`; `jest.setup.js` guards `window`). jsdom's `window.top` and `window.location` are non-configurable (checked: `Object.defineProperty(window,'top',...)` throws "Cannot redefine property: top"), so a jsdom test cannot give `top` another path, a throwing `location`, or a `href` setter to observe. Needed for the throwing-`top` criterion and for asserting the exact assigned URL. The jsdom cases in `themeStorage.test.ts` cover the same guard against the real `Location`.
- `themeStorage.test.ts` purity test: the contract says "pure".
- `useTheme.test.tsx` control case (`/main.aspx` navigates): proves the navigation detector can fire, so "no navigation" is not vacuous.

## 5. Seeding proof (step 4)

All against the final implementation; each run restored the file and `cmp` confirmed it (and the mirror) afterwards.
- **A: ribbon drops fragment handling** (`var fragment = '';`): 7 failed / 34 passed of 41: dark with fragment, dark query+fragment, light keeps fragment, light only-flag + fragment, `flags=` in fragment, dark `#view` no query, dark `?#view`.
- **B: TS copy joins entries with `%2C`**: 6 failed / 35 passed: dark merge, light theme-entry-first, dark merge keeps data, dark replaces in place, repeated flags, literal-comma list.
- **C: ribbon appends the theme entry instead of replacing in place**: 2 failed / 39 passed: dark replaces in place; the stability test.
- An earlier round on the first (`%2C`) implementation gave the same kind of result (7, 5 and 12 failed).

Before-change proof (old `themeStorage.ts` and `sprk_ThemeMenu.js` copied back from `HEAD`, new tests kept): 4 suites, **52 failed / 110 passed of 162**; restored, then 163/163 pass.

## 6. Verification

| Check | Result |
|---|---|
| `npx jest src/__tests__/themeMenuUrlParity.test.ts src/utils/__tests__/themeStorage.test.ts src/hooks/__tests__/useTheme.test.tsx` (+ `applyMdaTheme.topWindow.test.ts`) | 4 suites, **163 passed**, 0 failed |
| `npm run build` in UIC (`tsc`) | exit 0 (run after the last source edit) |
| `dotnet test tests/Spaarke.ArchTests --filter WebResourceMirrorParity` | 28 passed, 0 failed |
| `node --check sprk_ThemeMenu.js`; `acorn --ecma5` | ok |
| eslint on the changed TS files | 0 errors; 1 warning at `themeStorage.ts:189` (unused `eslint-disable`, from task 020, not touched) |
| prettier on the new/changed LF files | clean (`themeStorage.test.ts` and the ribbon are CRLF and were not reformatted) |
| Lock files | none changed |

## 7. Escalation triggers

1. ThemeEnforcer on a main form or another surface: **not fired** (sitemap subarea only; dev has 0 forms, 0 userforms, 0 dependencies).
2. `flags` separator other than a comma, or MDA rejecting the re-encoded segment: **no live evidence either way**. A live MDA session on dev was not available to this agent (no authenticated browser; Web API GETs only). Evidence for the comma: Microsoft Learn documents `flags=A=true,B=true`. Not verified live: that MDA accepts `%3D` inside a multi-entry list (the single-entry `themeOption%3Ddarkmode` form is the one r2 verified). Task 046 should check one URL that already has another flag.
3. A real MDA host using a top path other than `/main.aspx`: **no live evidence either way**. Repo evidence: every sitemap URL and navigation in the repo uses `/main.aspx` (including this sitemap's `/main.aspx?pagetype=control&...`). The guard is exact (`/main.aspx` any case); `/apps/main.aspx` and `/main.aspx/extra` are rejected on purpose (tested). Task 046 should confirm the top-window path in each app on dev; if one differs, the guard needs the owner's decision.

## 8. Bundling consumers needing a rebuild (task 045)

Behavioural consumers of `applyMdaTheme` (via `useTheme`/`ThemeToggle`), found by import search at this commit:
- `src/solutions/SpaarkeAi` (`App.tsx`, `useTheme`)
- `src/solutions/LegalWorkspace` (`LegalWorkspaceApp.tsx` `useTheme`; `components/Shell/PageHeader.tsx` `ThemeToggle`)
- `src/solutions/sprk_communicationconversationpage` (`main.tsx`)
- `src/client/external-spa` (`components/AppHeader.tsx` `ThemeToggle`): the FR-12 fix (no URL rewrite) lands here
- `DataGridPageShell` pages: named in the POML; no `useTheme`/`ThemeToggle` import in them yet at this commit, so task 045 recomputes from the graph after the Wave 4 tasks that add the toggle
- Built bundle in the repo that carries the old routine: `src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_spaarkeai` (rebuilt through `/code-page-deploy`)
- Upload (owner go): `sprk_ThemeMenu.js` (source and mirror are identical)
- PCFs that import `themeStorage` bundle the new module but never call `applyMdaTheme`; `themeStorage.ts` changed in 020, 021 and 022, so NFR-07's "bundles a changed shared component" wording puts them in the import-graph recompute.
- Office add-ins have their own `useTheme` and are out of scope.

## 9. Noticed, not changed

- `.claude/constraints/theme-consistency.md` still lists the URL `flags` tier and navbar detection in the code-page chain, and `.claude/` is outside this agent's write boundary. It belongs to the rule-document task.
- `docs/architecture/ui-dialog-shell-architecture.md` URL-flag section: task 051's.
- ThemeEnforcer's own copy of the routine is left as it is (retire, not fix).
- `ThemeEnforcer/index.ts` and `themeStorage.ts:189` carry unused or stale directives from earlier tasks.

## Main-session review and quality gates (2026-11-30)

- Code review (Step 9.5): no F-class finding in the task's code.
  - Fixed: the unused `eslint-disable` directive above `getEffectiveDarkMode` (left by the 021 `void context;` fix). eslint on the touched files: 0 errors, 0 warnings.
  - Known limit (K4): a `+` inside an existing `flags` value decodes to a space and is written back as `%20` when the URL is rewritten; no real flag carries a `+`.
  - Known limit (K4): the comma separator and the `/main.aspx`-only guard are not checked live; task 046 confirms on dev with a URL that already carries another flag.
  - Found in passing (task 023, FR-13): `sprk_ThemeMenu.js` `init` reads `localStorage` without a try/catch (pre-existing).
- ADR check: clean. The ribbon copy is the parity-tested copy ADR-006 revision 2.2 (c) allows; `buildMdaThemeUrl` is justified in the POML (§11); no BFF or PCF manifest touched.
- Re-run: the four touched suites 163 of 163 pass; mirror byte-identical (`cmp`); no `DARK_MODE_FLAG` or flag `.replace` left in `setTheme`/`init`.
- ThemeEnforcer retirement filed as DI-004 / #3418.

rework: none task 022
