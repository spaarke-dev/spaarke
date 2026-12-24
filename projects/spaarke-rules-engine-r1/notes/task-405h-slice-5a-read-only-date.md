# Task 405h, slice 5 (client part): the base date is read-only on engine rows

Counting, refusal codes and events on the server are the other part of slice 5. Nothing here ran against any environment.

## What it does

| Where | Behaviour |
|---|---|
| `sprk_event_sidepane_form.js` 1.31.0, `onLoadBaseDateLock` | Reads `sprk_source` of the saved row. Disables every `sprk_basedate` control first, and enables it again only when the read succeeds, carries the column, the value is not 5 and the form still shows that record. A new record, and a control the form itself disabled, are left as they are. It does not start the side pane behaviour of `onLoad`. |
| `EventDetailSidePane` | The header load selects `sprk_source`. Base Date is read-only when it is 5 or was not read, and takes no value then, so nothing about it is saved. The other fields are unchanged. |
| `TaskReconcileTab.tsx` | Before: a refused base date showed "Create failed — try again." Now: "The task was created, but the other changes were not saved: the base date of this task is set by the rules engine and cannot be changed here." Other failures keep the earlier words. |

## Live step (owner's go; not done here)

- Web resource: `sprk_event_sidepane_form.js` (upload 1.31.0 and publish).
- On each of the four forms, add an OnLoad handler: library `sprk_event_sidepane_form.js`, function `Spaarke.EventSidePaneForm.onLoadBaseDateLock`, pass execution context: yes.

| Form | Id | Loads the library today |
|---|---|---|
| Event Assign Work main form | `835b8ee8-ba1d-f111-88b3-7ced8d1dc988` | No, add the library |
| Event modal form | `90d2eff7-6703-f111-8407-7ced8d1dc988` | No, add the library |
| Event Action side pane form | `c4c2a2ba-c302-f111-8407-7c1e520aa4df` | Yes (`onLoad`); add the second handler |
| Event main form | `eaf22dcb-9aff-f011-8406-7c1e525abd8b` | No, add the library |

The library column is read from the solution source in the repository.

## Seeds (one change each, the named suite run, then restored)

Web resource, `eventSidePaneForm.baseDate.test.ts` (17 tests):

| Seed | Failing tests |
|---|---|
| W1 engine row is released too | engine event stays read-only; late answer ignored |
| W2 a readable other origin is not released | editable for 0, 1, null; every place; form-disabled control; same form goes on to a person's event |
| W3 a failed read releases the field | read fails |
| W4 the field is not disabled before the read | engine event; still being read; read fails; read cannot be started; answer without the origin; every place; late answer |
| W5 an answer without the column counts as a value | answer without the origin |
| W6 a new record is treated as saved | new record; new record after an engine event |
| W7 a form without the field is not handled | form without the field |
| W8 a control the form disabled is taken over | form-disabled control; same form goes on; new record after an engine event |
| W9 another field is disabled too | touches no other field |
| W10 only the first place is locked | every place; late answer |
| W11 a late answer is applied | late answer |
| W12 an earlier lock is not released on the next load | new record after an engine event |
| W13 the side pane behaviour starts | starts none of the side pane behaviour |

Pane, `baseDateReadOnly.test.ts` (9 tests):

| Seed | Failing tests |
|---|---|
| P1 the engine field is not disabled | engine event; answer without the origin; before load |
| P2 every origin counts as engine | editable for 0, 1, null; takes the value on a person's event |
| P3 an unread origin counts as not engine | answer without the origin; before load |
| P4 the header load does not select the origin | editable for 0, 1, null; takes the value on a person's event |
| P5 the lock takes every field | engine event; answer without the origin; before load; takes no value |
| P6 a locked field still takes a value | takes no value |
| P7 the form read-only state is dropped | whole form read-only |

Tab, `TaskReconcileTab.test.tsx` (18 tests):

| Seed | Failing tests |
|---|---|
| T1 the refusal is not recognised | proposal and new task say so in plain words |
| T2 every failure reads as the refusal | other failure keeps the general message |
| T3 the new-task path keeps the general words | new task says so in plain words |
| T4 the proposal path keeps the general words | proposal says so in plain words |

## Runs

Node 22.18.0. Packages installed with `npm install --legacy-peer-deps --no-audit --no-fund`; no lock file changed.

`src/client/shared/Spaarke.UI.Components`, `eventSidePaneForm.baseDate` and `ipRightForm`:

```
Test Suites: 2 passed, 2 total
Tests:       55 passed, 55 total
```

The new web resource suite against the script as it was before:

```
Test Suites: 1 failed, 1 total
Tests:       17 failed, 17 total
```

`src/solutions/EventDetailSidePane`, before any change and before `Spaarke.Auth` was built (`childRecordWrites.test.ts` could not resolve `@spaarke/auth`):

```
Test Suites: 1 failed, 3 passed, 4 total
Tests:       30 passed, 30 total
```

The same after the build, before any change:

```
Test Suites: 4 passed, 4 total
Tests:       34 passed, 34 total
```

The first run of the new pane suite did not load it (`Must use import to load ES Module: ...Spaarke.Auth\dist\index.js`); the suite now mocks `childRecordWrites`, as the service suites do. Then:

```
Test Suites: 5 passed, 5 total
Tests:       43 passed, 43 total
```

The new pane suite against `SectionRenderer.tsx` and `EventRecord.ts` as they were before:

```
Test Suites: 1 failed, 1 total
Tests:       4 failed, 5 passed, 9 total
```

`TaskReconcileTab`, the new tests before the change, then after:

```
Tests:       2 failed, 16 passed, 18 total
Tests:       18 passed, 18 total
```

`src/client/shared/Spaarke.Communication.Components`, whole package:

```
Test Suites: 61 passed, 61 total
Tests:       699 passed, 699 total
```

`src/client/shared/Spaarke.UI.Components`, whole package, two workers:

```
Test Suites: 13 failed, 632 passed, 645 total
Tests:       11 failed, 9852 passed, 9863 total
Time:        1203.635 s
```

The 13 failed suites again, in band:

```
Test Suites: 11 failed, 2 passed, 13 total
Tests:       10 failed, 435 passed, 445 total
Time:        364.834 s, estimated 386 s
```

After the whole-package runs, the fake form in the new web resource suite was corrected to hand out the other fields too (so that disabling one is seen); the two-suite run and the W seeds above were repeated on it. This change adds one test file to that package and changes no source in it; none of the failed suites is the new one or imports it. In the in-band run: three suites do not load (`Must use import to load ES Module: ...d3-force.mjs`); the theme guard names `thin-scrollbar ... IpRightActions/IpRightActionsDialog.tsx`; the failed tests are in `BulkQuickClose`, `QuickCloseButton`, `RecordCommandBar`, `WizardShell.characterization`, `DataGrid.ipSection`, `DecisionWizard` and `DecisionWizard.displayDi186`. These suites were not run on the base commit on their own.

Type check (`tsc --noEmit`):

- `EventDetailSidePane`: 14 `TS2307` errors before `Spaarke.UI.Components` was built (`Cannot find module '@spaarke/ui-components'`); none after, with the change in.
- `Spaarke.UI.Components`: no errors.
- `Spaarke.Communication.Components`: 3 errors, the same before and after, none in a changed file (`EmailCardList.tsx(241,3)`, `EmailReadingPaneShell.tsx(95,3)`, `ReconciliationBrowseShell.tsx(79,3)`).
- Web resource: `node --check` passes.

ESLint: `client-lint.mjs check` for `communication-components` and for `ui-components`: `ok`. The pane and the web resources have no ESLint configuration.

Prettier: the changed files of the two shared packages pass. The web resource did not pass before this change and was not reformatted. `src/solutions/` is in `.prettierignore`.

rework: none task 405h
