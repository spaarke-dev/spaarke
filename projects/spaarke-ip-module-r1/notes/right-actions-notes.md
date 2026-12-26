# Right actions notes: change an IP right's stage, base dates and key fields after create

> Branch `ip-r1/right-actions` (cut from `work/spaarke-ip-module-r1` at 29fba88565). Owner approval 2026-12-20; reviewed by uac-r2.
> Live state: NOTHING applied to any environment. The code page upload, the launcher script upload, the FormWizardHost rebuild and
> the ribbon import are the live steps below (owner go needed).

## What was built

Before this slice no UI called the three typed routes, so a right's stage, base dates and key fields could not change after create.
A "Right actions" button on the `sprk_ipright` main form now opens ONE dialog with three sections:

| Section | Route | Body (exactly) |
|---|---|---|
| Change stage | `PATCH /api/ip/rights/{id}/stage` | `{ "sprk_stageid": "<guid>" }`; a stage whose lifecycle is Closed adds `"sprk_closedreasonid": "<guid>"` |
| Set dates | `PATCH /api/ip/rights/{id}/base-date` | each changed date only: `"sprk_filingdate"` / `"sprk_nationalphaseentrydate"`, `"yyyy-MM-dd"` or `null` (cleared) |
| Change key fields | `PATCH /api/ip/sprk_ipright/{id}/key-fields` | each changed field only: lookups as bare GUID or `null`, choices as number or `null`, text trimmed or `null` |

- No route takes an If-Match or a row version: each reads the right's `versionnumber` itself and writes conditional on it (a change
  in between is 409 `ip_change_conflict`). The dialog sends none.
- Reads (as the caller, `dataService`): the right (`sprk_name`, `sprk_iptype`, stage, `sprk_lifecycle`, closed reason, filing type,
  office, parent, family, both numbers, the four fact columns, both dates, with the formatted lookup names), the live stages of its
  IP type (closing stages included), the live closed reasons. The office, filing-type and allowed-parent lists are the create
  wizard's BFF lookups (`/api/ip/lookups/*`, `ipRightService.ts`). Per DATA-ACCESS-DECISION-CRITERIA: reads through the data
  service, every write through the BFF.
- No native write: the data service's `createRecord`, `updateRecord` and `deleteRecord` are never called (dialog tests assert the
  spies untouched; `noClientRegistryCreate` scans the new files with the rest of `src/`, and `ipRightForm.test.ts` is unchanged).
- Errors: a 400/403/404/409/500 is shown verbatim (ProblemDetails `title` as the bar title, `detail` as its text) in the dialog's
  error area, with the dialog still open. A 409 adds "Reload to see its current values." and a Reload button (reads the right
  again and resets the forms). A stage move refused with 400 `ip_base_date_required` adds a "Set dates" button that opens that
  section; the stage section also says up front that leaving Planned needs the base date.
- Success: the dialog closes; the launcher refreshes the form (`primaryControl.data.refresh()`, the wizards' convention), for the
  navigateTo dialog and the in-app modal alike.
- Non-routine close: the stage route itself writes the close with its Decision Record entry in one transaction (task 023), so the
  dialog needs no Decision flow of its own. It says "recorded in the Decision Record" when the chosen reason is non-routine; a
  403 `ip_close_access_unverified` is shown verbatim like any refusal.

## Files

| Piece | Where |
|---|---|
| Dialog, sections, data side | `src/client/shared/Spaarke.UI.Components/src/components/IpRightActions/` (`IpRightActionsDialog.tsx`, `IpRightActionsSections.tsx`, `ipRightActionsService.ts`, `index.ts`; exported from `components/index.ts`) |
| Tests | `IpRightActions/__tests__/ipRightActionsService.test.ts`, `IpRightActions/__tests__/IpRightActionsDialog.test.tsx`, `utils/adapters/__tests__/ipRightActionsLauncher.test.ts`; additions to `InAppWizardHost.formHost.test.tsx` and `projectMatterSubgridCommands.test.ts` (lists now eleven) |
| Code page | `src/solutions/IpRightActions/` (copy of `CreateIpRightWizard`: shared `vite.wizard.shared.ts`, `useWizardPageBootstrap` auth and theme, `embedded`); entry `sprk_iprightactions` in `scripts/Deploy-WizardCodePages.ps1` (not run) |
| In-app host (SprkModal) | `wizardLaunchers.ts` (`IN_APP_WIZARD_NAMES`, `DEFAULT_IN_APP_WIZARD_NAMES`), `InAppWizardHost.tsx` case `sprk_iprightactions` (non-embedded: `FormModal`, the `SprkModal` light-edit preset) |
| Launcher | `src/client/webresources/js/sprk_wizard_commands.js` `openIpRightActionsFromForm(primaryControl)`; `sprk_iprightactions` in `IN_APP_WIZARDS` there and in `sprk_secure_child_ribbon.js` (the parity test keeps the two lists equal); SpaarkeMaster mirrors `WebResources/sprk_wizard_commands` and `WebResources/sprk_/scripts/secure_child_ribbon.js` synced (WebResourceMirrorParityGuard) |
| Ribbon | `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_ipright/RibbonDiff.xml`: button `sprk.IpRightActions.sprk_ipright.Form` at `Mscrm.Form.sprk_ipright.MainTab.ModernClient.Controls._children` (sequence 19, after New IP Right); display rules `FormStateRule State="Existing"` (hidden on create) and `EntityPrivilegeRule Write Basic`; no enable rules (as the wizard's commands) |
| IpRibbons | `infrastructure/dataverse/ribbon/IpRibbons/README.md`: one bullet saying the command is in the SpaarkeMaster RibbonDiff, not in the merge list |

## Component justification (CLAUDE.md §11)

1. **Existing**: `CreateIpRightWizard` (create only; its pickers and BFF lookups are reused here, not copied), `IpAdministration`
   (reference data, not a right's own values), the generic update paths (they refuse these columns by design).
2. **Extension**: the create wizard is a `CreateRecordWizard` wrapper whose one action is a POST of a new right; a change of an
   existing right's stage, dates and key fields through three PATCH routes is a different flow, so it is a sibling component that
   reuses the wizard's service functions. A new code page follows the one-page-per-dialog convention every wizard uses
   (`Deploy-WizardCodePages.ps1`); a mode on the create wizard's page would mix a create seed with a change of a saved right.
3. **Cost of doing nothing**: a right cannot leave Planned, be closed, get its filing or national-phase entry date, or have its
   office, filing type, parent, numbers or facts corrected after create from any UI: the three routes exist and nothing calls them.

## Decisions

- **Key-field scope.** The route's closed set for a right also has `sprk_iptype` and `sprk_familyid`. The dialog offers the office,
  filing type, parent, application and international numbers and the four facts (entity size, mark form, kind of mark, register),
  not the IP type (it invalidates the stage list and every lookup) and not the family (a family move re-derives the owner and
  re-stamps children; it needs its own family picker). Both are left out rather than half-built; see Unresolved.
- **The four facts are always shown**, whatever the IP type: which facts a filing type requires is the BFF's rule; the dialog does not
  copy it. A "None" choice clears a fact.
- **Office change** resets the filing type (a filing type is valid per office) unless the office is changed back; Apply stays disabled
  with "Choose a filing type valid at the office." until one is chosen. A filing type whose parent rule is `none` clears the parent.
- **Stage body** for a non-closing stage is the stage alone (the route clears the closed reason itself). Approval columns
  (`sprk_approvedbyuserid`, `sprk_approvedbycontactid`, `sprk_approvedtofileon`) are not offered: the route stamps the acting user
  and today on a move to Approved to file.
- **Dates** use `Input type="date"` (native, keyboard and screen-reader friendly, `yyyy-MM-dd` by construction; `min` 1753-01-01,
  the route's floor, also checked before sending).
- **Navigator side pane**: not registered. The page is dialog-only (precedent: `CreateIpRightWizard`, `CreateReportCardWizard`).
- **Embedded vs modal**: as the wizards: the code page renders embedded under the platform dialog chrome (navigateTo fallback); the
  form-level host renders the same component in `FormModal` (SprkModal, ADR-050). Theme: the page's `FluentProvider` with the
  code-page theme listener; in-app it inherits the host's provider.

## Tests and counts

- `Spaarke.UI.Components` jest, the affected suites (`components/IpRightActions`, `components/Wizard`, `components/WorkspaceShell`,
  `utils/adapters/__tests__`): 43 suites, 672 tests, all pass. New: 32 tests in the two IpRightActions suites, 4 launcher tests,
  2 in-app host tests; the parity test now pins eleven names.
- Fail-before: the new launcher, host and parity tests run against the previous `sprk_wizard_commands.js`,
  `sprk_secure_child_ribbon.js`, `InAppWizardHost.tsx` and `wizardLaunchers.ts`: 8 failed. A mutation of the service (a stray
  `sprk_closedreasonid` on an open stage, refusals swallowed) fails 11 of the 32 dialog and service tests.
- Lint: `eslint` clean on every changed TS/TSX file. Type-check: `tsc --noEmit` on the package reports only the 10 errors it reports
  without this change (`@spaarke/auth` is not built in this worktree), none in the changed files.
- Code page: `npm run build` (the page's documented build; it has no `build:prod`) clean, single-file `dist/index.html` 994 kB; the
  three route paths and the three lookups are in the bundle.
- ArchTests: `dotnet test tests/Spaarke.ArchTests` 3818 passed, 0 failed; the mirror-parity, tsconfig-census and IP field-security guards re-run after the last mirror sync: 82 passed.

## What deploying needs (owner go; none of it was run)

1. Build and upload the code page: `npm install --legacy-peer-deps --no-audit --no-fund` and `npm run build` in
   `src/solutions/IpRightActions`, then `scripts/Deploy-WizardCodePages.ps1` (or the single `sprk_iprightactions` entry).
2. Upload the launcher scripts `sprk_wizard_commands` (new `openIpRightActionsFromForm`) and `sprk_secure_child_ribbon` (list only).
3. Rebuild and deploy the FormWizardHost PCF (it bundles `InAppWizardHost`), or the in-app path stays unavailable and the launcher
   falls back to the platform dialog (which works without it).
4. Import the ribbon: the `sprk_ipright` RibbonDiff carries the new command. A ribbon-only import through `IpRibbons` must include it
   (the merge script does not add it); then publish, and expect the command bar cache lag.

## Unresolved

- IP type and family changes are not in the dialog (see Decisions). A family move would reuse the create wizard's family lookup
  (navigation service side pane) and is the next candidate if the owner wants it here.
- The rules engine is not told of a changed base date (the base-date route's own documented limit).
- `sprk_iprightactions` is not in the SpaarkeMaster solution source, like `sprk_createiprightwizard` (task 046 drift finding); it
  reaches an environment through the deploy script until an Assemble adds both.
- The dialog's section text is English only, as the wizard's.

## uac-r2 fix: ids are GUIDs before they reach a URL or a body

Finding: `cleanGuid` only strips braces and lower-cases, and the right id went straight into the PATCH paths, so a crafted link
(`rightId=x/../../<route>`) could send the user's own PATCH to another BFF route.

- One check, `bareGuidOrEmpty` (`ipRightActionsService.ts`): brace-stripped, lower-cased, then `guid.ts`'s one validator
  (`normalizeRecordRef`, the BARE_GUID pattern). Anything else is `''`.
- Where it applies: the launch id (`readIpRightActionsLaunch`, used by the code page and the in-app host); the dialog's `rightId`
  prop (anything else shows "No IP right was named" and nothing is read or fetched); the read of the right (refused before
  `retrieveRecord`); the three PATCH paths (`rightPathId`, refused before the fetch); every lookup id read from Dataverse (the right's
  lookups, stage and closed-reason rows; a malformed one becomes "none"); the body ids (`sprk_closedreasonid`, and the office, filing
  type and parent in the key-field body: a non-GUID makes the body `null`, so nothing is sent). The family id reaches the
  allowed-parents lookup only from the validated read, and as an encoded query value.
- Tests (must fire): a path-like id and a GUID with a trailing `/x` give no read, no fetch, and the message, in the service (all three
  routes) and the dialog; a non-GUID closed reason or key-field lookup sends nothing; a malformed read id becomes none. Must not
  fire: a braced upper-case GUID is accepted and sent bare and lower-case (path and body).
- Mutation: with the check removed (`bareGuidOrEmpty` = brace strip and lower-case only), exactly the 7 must-fire tests fail; the
  must-not-fire tests pass.
- Counts: the affected shared-library suites (IpRightActions, Wizard, WorkspaceShell, adapters tests, architecture scans) 45 suites,
  701 tests, all pass; eslint clean on the folder; `tsc` unchanged (the 10 pre-existing `@spaarke/auth` errors only); code page rebuilt.
