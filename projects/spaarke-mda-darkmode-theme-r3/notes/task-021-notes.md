# Task 021 notes - Dataverse theme sync inside useTheme

Spec FR-11, NFR-01..03.
- Status: implemented, uncommitted. The main session reviews, commits and updates TASK-INDEX and the POML status.
- `<ui-tests>` were not run: they are live checks on dev for task 046.

## 1. Escalation checks (2026-11-30, read-only)

### 1a. Open PRs
`gh pr list --state open --json number,title,files --limit 100` returned 31 PRs. #3259 (563 files) and #2528 (298 files) overflow the `files` list, so I read their full lists through the REST files API.

| File | Open PR touching it | Action |
|---|---|---|
| `SpaarkeAi/src/App.tsx` | none | edited |
| `LegalWorkspaceApp.tsx`, `useTheme.ts`, `themeStorage.ts`, `sprk_ThemeMenu.js` | none | edited |
| SmartTodo / Daily Briefing files edited below | none | edited |
| `Spaarke.DailyBriefing.Components/src/components/DailyBriefingApp.tsx` | **#3259** (draft, spaarkeai-mcp-bff-api-r2) | **not edited**; comment-only reference |
| `Spaarke.DailyBriefing.Components/src/hooks/useBriefingPreferences.ts` | **#3259** | **not edited**; comment-only reference |
| `Spaarke.DailyBriefing.Components/test/useBriefingPreferences.test.ts` | **#3259** | not edited; it mocks `preferencesService`, so it holds no table names |
| `Spaarke.DailyBriefing.Components/src/types/notifications.ts` | **#1507** (ontology D-104b) | **not edited**; comment-only reference |

POML trigger 2 (open PR on the `App` lines) did not fire. The `/conflict-check` result is the table above. Re-run it before the PR.

### 1b. Dev schema (spaarkedev1, read-only Web API GETs)
The first pass found that the code queried a table that does not exist on dev, and the task stopped. **Owner decision (2026-11-30): "Fix code everywhere", with no schema change.**

| Code used | Dev and `SpaarkeMaster/Entities/sprk_UserPreferences/Entity.xml` (now used) |
|---|---|
| `sprk_userpreference` | `sprk_userpreferences` (logical name; entity set `sprk_userpreferenceses`) |
| `sprk_userpreferenceid` | `sprk_userpreferencesid` |
| `_sprk_user_value` | `_sprk_userid_value` (lookup `sprk_userid` to systemuser) |
| `sprk_User@odata.bind` | `sprk_UserId@odata.bind` (navigation property `sprk_UserId`) |

Also confirmed:
- `modifiedon` is present (DateTime).
- `sprk_preferencetype` 100000003 is "Theme Preference". It is also in the exported solution (`Entity.xml:603`), which corrects regression-inventory C06's note.

Evidence:
- `EntityDefinitions(LogicalName='sprk_userpreference')` returns `0x80060888` "does not exist".
- The table holds 0 rows of any type.
- So no theme, kanban or Daily Digest preference has ever saved on dev.

Issue #684 said the singular name "works today". The coordinator comments on #684.

Xrm.WebApi takes the **logical** name, so the code passes `sprk_userpreferences`. The entity-set name `sprk_userpreferenceses` is never needed: no raw OData URL is built.

## 2. Changed files

### Theme (task 021)
| File | Change |
|---|---|
| `src/client/shared/Spaarke.UI.Components/src/utils/themeStorage.ts` | Adds private constants for the real table names and the stamp key `spaarke-theme-changed-at`. Adds a private `storeThemePreference(theme, changedAt)`. `setUserThemePreference` now also writes the stamp as now; a blocked stamp write is ignored. Adds a private `getThemeChangedAt()`: a blocked, missing or non-numeric stamp reads as null. `syncThemeFromDataverse` selects `modifiedon` and lets Dataverse win only when there is no stamp or `modifiedon` is strictly later. A winning, differing value is stored with stamp = `modifiedon`. `persistThemeToDataverse` uses the real names. **No new export.** |
| `src/client/shared/Spaarke.UI.Components/src/hooks/useTheme.ts` | Signature is now `useTheme(sync?: { webApi?: IThemeWebApi; userId?: string })`; the parameter type is inline, so there is no new exported symbol. **Sync:** one read on load, keyed on `configured` + `userId`; `webApi` is held in a ref, so a new config object per render does not re-run it. A changing sync re-renders through the change event and calls `applyMdaTheme(after)`. **Persist:** a module-scope `registeredPersister` (not exported, cleared on unmount). `setDarkLightMode` stores the value and stamp, re-renders at once, then writes through its own or the registered persister, and calls `applyMdaTheme` after the write settles or 2000 ms. With no persister it calls `applyMdaTheme` at once, as before. Never throws. `IUseThemeResult` and `DarkLightMode` are unchanged. |
| `src/solutions/SpaarkeAi/src/App.tsx` (hot path) | Imports only, the `App` JSDoc theme paragraph, and the two theme statements. They become `useState(() => ({ webApi: getXrm("webApi")?.WebApi, userId: cleanGuid(getCurrentUserId()) }))` and `useTheme(themeSync)`. `AppWithAuth`, `useUiScale`, `ensureNavigatorPane` and the render are untouched. `getXrm('webApi').WebApi` (`XrmWebApi`) type-checks as `IThemeWebApi`, so trigger 3 did not fire. |
| `src/solutions/LegalWorkspace/src/LegalWorkspaceApp.tsx` | `useTheme(embedded ? undefined : { webApi, userId: cleanUserId })`. Both hand-written effects are deleted, along with 4 unused imports. One comment that pointed at the old effects is reworded. |
| `src/client/webresources/js/sprk_ThemeMenu.js` | `setTheme` writes the stamp (try/catch) and computes the URL as before. It then calls `navigateAfterPersist`, which navigates once, when `persistToDataverse` settles or after 2000 ms. `persistToDataverse` now returns a Promise that never rejects and uses the real names. Plain ES5 (checked with `acorn --ecma5`). The URL routine itself is unchanged; that is task 022's. |
| `src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_ThemeMenu.js` | Byte-identical mirror. |
| `src/client/shared/Spaarke.UI.Components/src/hooks/__tests__/useTheme.test.tsx` | Hook sync/persist suite (10 tests) and ribbon "persist before reload" suite (4 tests). |
| `src/client/shared/Spaarke.UI.Components/src/utils/__tests__/themeStorage.test.ts` | Stamp-on-user-change test; sync names, newer-wins, negative, reject; persist update and create names. |

### Other preference consumers (owner-widened scope: names only, no behaviour change)
| File | Change |
|---|---|
| `src/client/shared/Spaarke.SmartTodo.Components/src/services/TodoDataverseService.ts` | `getUserPreferences` / `saveUserPreferences`: entity, id, filter and bind names |
| `src/client/shared/Spaarke.SmartTodo.Components/src/types/entities.ts` | `IUserPreferenceRecord` fields `sprk_userpreferencesid`, `_sprk_userid_value` |
| `src/client/shared/Spaarke.SmartTodo.Components/src/hooks/useTodoKanbanPreferences.ts` | Reads `record.sprk_userpreferencesid` (follows the type), plus one comment |
| `src/client/shared/Spaarke.DailyBriefing.Components/src/services/preferencesService.ts` | `fetchDigestPreferences` / `saveDigestPreferences`: entity, id, filter and bind names |
| `src/solutions/SmartTodo/src/types/entities.ts` | `IUserPreference` field names (the interface is not referenced anywhere; it is kept accurate) |
| `src/client/shared/Spaarke.SmartTodo.Components/__tests__/todoDataLayer.test.tsx` | Existing assertions renamed; new test pins the query entity, filter, select and update |
| `src/client/shared/Spaarke.DailyBriefing.Components/test/autoPopupPreferenceContract.test.ts` | Fixtures renamed; new describe pins the fetch query, recordId, update and create bind |
| `src/solutions/SpaarkeAi/src/components/shell/__tests__/dailyDigestAutoPopup.parity.test.tsx` | Fixture renamed; asserts entity `sprk_userpreferences` and `_sprk_userid_value` for the LegalWorkspace auto-popup hook |

Not edited:
- `LegalWorkspace/src/hooks/useDailyDigestAutoPopup.ts`: it queries through the shared `TodoDataverseService.getUserPreferences`, so it is fixed by that file. Two comments still say `sprk_userpreference`.
- Comment-only singular references, left so the diff stays names-in-code:
  - `SmartTodo/src/SmartTodoApp.tsx:137`;
  - `SmartTodoKanban.tsx:146`;
  - `useKanbanColumns.ts:283,320`;
  - `PreferencesDropdown.tsx:17`;
  - DailyBriefing `types/index.ts:67`;
  - the 3 PR-blocked files in 1a.
- `Sprk.Bff.Api/.../DailyBriefingCollector.cs:150`: comment only. The BFF never queries the table (`OwnedChildWrite.cs:173` already uses the plural).
- Built bundles under `SpaarkeMaster/WebResources` (`sprk_spaarkeai`, `sprk_smarttodo`, `sprk_dailyupdate`): rebuilt by task 045.

## 3. Acceptance criteria (closed set)
| # | Criterion | Result | Evidence |
|---|---|---|---|
| 1 | `useTheme()` no arg makes zero webApi calls; existing tests pass | PASS | `zero webApi calls` test (no arg, and with `userId` missing); the original 4 `useTheme` tests pass |
| 2 | No stamp, local light, Dataverse dark: stores dark, stamp = modifiedon, `webDarkTheme`, `applyMdaTheme('dark')` once | PASS | hook test plus themeStorage test |
| 3 | Negative: stamp later than modifiedon keeps the local choice | PASS | hook test; themeStorage `later than` / `equal to` cases |
| 4 | No echo in every sync branch | PASS | `it.each` over newer, older, equal, none, `auto`, query-rejects: 0 create/update |
| 5 | Display-size change and `storage` event cause zero writes | PASS | covers `setDisplaySizePreference`, the display-size and theme `storage` events, and `THEME_CHANGE_EVENT` |
| 6 | `setDarkLightMode('dark')` writes once; `applyMdaTheme` only after settle, or at 2000 ms | PASS | the update path is held on a deferred promise; the create path never settles and is checked at 1999 and 2000 ms with fake timers |
| 7 | `ThemeToggle` click with a different sync-configured instance: same single write before reload | PASS | `Page` (configured) + `ThemeToggle` (no config) test |
| 8 | Embedded LegalWorkspace makes no theme call; Console makes exactly one sync read | PASS at hook level | `useTheme(undefined)` makes no call; a configured instance makes 1 read across re-renders with a fresh config object. App and LegalWorkspaceApp are not rendered in a test (see section 5). |
| 9 | Ribbon `setTheme('dark')` writes the stamp, makes one write, navigates after settle or 2000 ms; mirror equals source | PASS | 4 ribbon tests; `WebResourceMirrorParity` 28/28 |
| 10 | A rejected query or write does not throw (hook or ribbon); the local value stays | PASS | hook rejected-write test, themeStorage rejected-query test, ribbon rejected-query test |
| 11 | App.tsx diff limited to imports and the theme lines of `App`; conflict check recorded | PASS | `git diff` covers imports, the JSDoc theme paragraph, and 2 statements become 5 lines; section 1a |
| 12 | Test scope | see section 5 | |
| 13 | UIC, SpaarkeAi and LegalWorkspace build; touched tests pass | see section 4 | |

## 4. Verification
| Check | Result |
|---|---|
| UIC `npx jest themeStorage.test.ts colorScheme.test.ts useTheme.test.tsx` | 3 suites, 114 of 114 pass (was 86; 28 new) |
| SmartTodo.Components `npx jest __tests__/todoDataLayer.test.tsx` | 40 of 40 pass |
| Daily Briefing.Components `npx jest autoPopupPreferenceContract useBriefingPreferences` | 2 suites, 15 of 15 pass |
| SpaarkeAi `npx jest dailyDigestAutoPopup.parity.test.tsx` | 11 of 11 pass |
| UIC `npx tsc --noEmit -p .` | exit 0 |
| UIC `npm run build` (tsc) | exit 0 |
| SmartTodo.Components / Daily Briefing.Components `npx tsc --noEmit -p .` | exit 0 / exit 0 |
| UIC `eslint` (4 changed files); `prettier --check` on changed UIC, SmartTodo.Components and Daily Briefing files | 0 errors; clean after `--write` on my added test lines |
| `sprk_ThemeMenu.js` ES5 parse (`acorn --ecma5`) | ok; mirror is byte-identical |
| `dotnet test tests/Spaarke.ArchTests --filter WebResourceMirrorParity` | 28 of 28 pass |
| SpaarkeAi `npm run build` | exit 0 (surface-owned tsc errors 0). `spaarkeai.html` 6,511,437 B |
| SmartTodo `npm run build` | exit 0. `smarttodo.html` 1,699,733 B |
| DailyBriefing (Daily Digest page) `npm run build` | exit 0 (surface-owned 0). `sprk_dailyupdate.html` 1,581,871 B |
| LegalWorkspace `npm run build` | **exit 1 at the tsc-surface-gate**, from the 3 pre-existing errors in section 6. There are 0 errors in its own `src/**`, so `LegalWorkspaceApp.tsx` compiles. `npx vite build` alone: exit 0, `index.html` 5,997,673 B |

Bundle sizes:
- I did not measure a same-commit "before" build. It would mean swapping shared sources (UIC `themeStorage.ts`) for several minutes while task 032 builds UIC in the same worktree.
- Rough reference, the last committed deploy artifacts (2026-11-16, older source):
  - `sprk_spaarkeai` 6,413,947 B;
  - `sprk_smarttodo` 1,381,892 B;
  - `sprk_dailyupdate` 1,568,938 B.
- This task adds about 3 KB of source in total, so the differences against those artifacts come from other changes since 2026-11-16.

Installs:
- `npm install --legacy-peer-deps --no-audit --no-fund` ran in SmartTodo.Components, Daily Briefing.Components, SpaarkeAi, LegalWorkspace, SmartTodo and DailyBriefing.
- The rewritten `package-lock.json` files were restored with `git checkout --`: SmartTodo.Components, SmartTodo and DailyBriefing.

## 5. Deviations and decisions
1. **The stamp is written inside `setUserThemePreference`.** The POML says "by `setDarkLightMode`", which calls it.
   - Why: a stamp helper exported for `useTheme.ts` would be a new exported symbol (forbidden).
   - Side effect: external-spa `TeamsHostAdapter` host-theme calls also stamp. That is harmless, because the external SPA never syncs with Dataverse.
2. **`syncThemeFromDataverse` keeps `Promise<void>`.** The hook detects a change by comparing the stored value before and after the read. This avoids changing the exported signature.
3. **A `modifiedon` that is missing or unparseable** loses to any local stamp. With no stamp the value still wins, and the stamp becomes now.
4. **No `$orderby` on the query.** With duplicate theme rows, `$top=1` picks an arbitrary row (pre-existing). Not changed: it is beyond the brief.
5. **Accepted by design (POML notes):**
   - client stamp vs server `modifiedon` clock skew is not corrected;
   - a failed persist is not repaired until the next change.
6. **Test scope beyond the named cases**, one line each:
   - the themeStorage `equal to` stamp case pins "strictly newer";
   - the `earlier than` case shows Dataverse can still win when a stamp exists;
   - the persist create/update name tests pin the dev schema (owner request 3);
   - the "stamp on user change" test pins constraint 3;
   - the hook rejected-write test covers NFR-03 for persist;
   - the consumer name tests are owner request 3.
7. **Acceptance 8 at hook level only.** Rendering the Console `App` needs `AppWithAuth`, `ThreePaneShell` and `ensureNavigatorPane` mocked. LegalWorkspace has no Jest setup. Both call sites are one line each (`git diff`). The hook tests prove "no config, no call" and "one read across re-renders".
8. **Fail-before / pass-after proof:**
   - **Theme:** I copied HEAD's `themeStorage.ts`, `useTheme.ts` and `sprk_ThemeMenu.js` (and its mirror) into place, then restored mine; restoration was verified with `cmp`. 20 of 100 tests failed (all the new sync, persist, echo, timeout, toggle, stamp and name tests). These new tests passed against HEAD, because they pin behaviour that must not change: no-arg zero calls, stamp earlier lets Dataverse win, rejected query/write, display-size zero writes, and mirror equality.
   - **Consumers:** HEAD's `preferencesService.ts`, `TodoDataverseService.ts`, `useTodoKanbanPreferences.ts` and `entities.ts` gave:
     - SmartTodo.Components: 3 of 40 failed;
     - Daily Briefing contract: 2 of 9 failed;
     - SpaarkeAi parity: 1 of 11 failed.

     Sources were restored and verified.

## 6. Defects found, not mine (reported, not fixed: outside this brief)
- **The LegalWorkspace `npm run build` fails on HEAD of this branch, before my change.** `tsc-surface-gate --baseline tsc-baseline.json` reports 3 new errors outside `src/**`. The gate keys on file+code+message, not line:
  - `Spaarke.UI.Components/src/utils/themeStorage.ts`: TS6133 `'context' is declared but its value is never read` (`getEffectiveDarkMode(context?)`). It came from task 020 (a3ae4c8a43), whose eslint-disable does not silence tsc `noUnusedParameters`. One-line fix: `void context;`, or add it to the baseline with the owner's approval.
  - `CreateEventWizard/CreateEventStep.tsx:29` and `CreateTodoWizard/CreateTodoStep.tsx:34`: TS6133 unused `Text` import, from task 010 (81aecc3926). Fix: drop the import.
- The SpaarkeAi gate runs without a baseline (reports "440 pre-existing in shared libs", surface-owned 0), so it passes.

## 7. Bundling consumers (task 045 rebuild list)
- **`themeStorage.ts` / `useTheme.ts`:** same graph as task 020's notes ("Bundling consumers"):
  - the 18 PCFs on `dist/utils/themeStorage`;
  - all code pages and SPAs using `useTheme`, `ThemeToggle`, `resolveCodePageTheme` or `setupCodePageThemeListener`.
  - A behaviour change reaches only code that calls `useTheme`, `setUserThemePreference` or the sync/persist functions. Each of those still needs rebuilding, because they bundle the module.
  - **SpaarkeAi** and **LegalWorkspace** are the two surfaces whose behaviour changes.
- **`sprk_ThemeMenu.js`:** web resource upload (ADR-006 rev 2.2 already merged with task 020).
- **`Spaarke.SmartTodo.Components`** (`TodoDataverseService`, `useTodoKanbanPreferences`, `entities`):
  - SmartTodo (`sprk_smarttodo`);
  - LegalWorkspace (`sprk_corporateworkspace`);
  - SpaarkeAi (`sprk_spaarkeai`, Vite alias).
- **`Spaarke.DailyBriefing.Components`** (`preferencesService`):
  - DailyBriefing (`sprk_dailyupdate`);
  - LegalWorkspace;
  - SpaarkeAi (Vite alias).

## Main-session review (2026-11-30)

- Diffs reviewed (useTheme sync and persister, Console App.tsx, LegalWorkspaceApp.tsx). The Console still sets root `color-scheme` (FR-06): `useTheme` initialises, listens and switches through `resolveCodePageTheme`, which calls `applyColorScheme`.
- Fixed the three pre-existing type errors that blocked the LegalWorkspace build gate: `void context;` in `getEffectiveDarkMode` (from 020) and the unused `Text` imports in `CreateEventStep.tsx` and `CreateTodoStep.tsx` (from 010).
- After the wave: UIC `npm run build` passes; LegalWorkspace `npm run build` passes (tsc gate clean, `corporateworkspace.html` 5,991.66 kB); full UIC jest 537 suites, 7,997 of 7,997 pass.
- #684 commented with the rule and the fix; the project PR closes it.
