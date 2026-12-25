# Task 303: sprk_rulesimulation table script and docketing settings (notes)

Date: 2026-12-09. Status: written and proved in memory; **nothing applied anywhere** (live apply is task 700, owner's go). Rigor STANDARD.

## Delivered

| File | What |
|---|---|
| `scripts/rules/Deploy-RulesSimulationTable.ps1` | Table `sprk_rulesimulation` (17 columns) plus, with `-IncludeStoredFile`, purposes 100000005/6 and the two secured parent lookups on `sprk_storedfile`. Modes `-PlanOnly` (no connection), `-WhatIf`, `-Apply` (DEV only), `-Verify`; exit 0/1/2. |
| `tests/scripts/Deploy-RulesSimulationTable.Tests.ps1` | 33 Pester 5.7.1 tests on an in-memory Dataverse: plan offline, WhatIf writes nothing, Apply creates once then nothing, Verify, 14 conflict escalations. |
| `docs/data-model/sprk_rulesimulation.md` (+ INDEX row) | Every column and its security, secure-matter conditions a and b, stored-file additions, settings-as-policy rows and the Q5 conditions, hand-offs. |
| `content/docketing/schema/settings.schema.json` | Closed JSON Schema for the `DK-SETTINGS` body. |
| `content/docketing/settings/default-settings.json` | Seed (profile Standard, releaseApply Approve, legal-status fields Confirm, pollers and AI parts off). |
| `content/docketing/schema/examples/settings.*.json` + `manifest.json` | One valid example, four invalid controls (unknown key, wrong type, manual values off, scope value kind). |
| `scripts/ci/rules-content-ajv.cjs`, `content/docketing/README.md` | `settings` group; folder-map and layout rows (`LayoutTests` needs the row). |
| `scripts/ebilling/Deploy-EbillingStoredFileSchema.ps1` + its Pester 3 test and fixture | `$PurposeChoice.Labels` now seven (adds Import report, Rules release bundle, Rules simulation report). Goes to ebilling-r1 as a PR. |

## Deviations and decisions to confirm

1. **`sprk_kind` gains Recalculation 100000004** (appended; approved 4.6 lists four). Task 413 needs a kind for its change sets. Owner/lead to confirm.
2. **The `sprk_storedfile.sprk_ruleset` lookup is created by this script**, not 302 (policy-store-fit 4.7 said "302 or 304"); 302 must not duplicate it.
3. **Import report 100000004** is not inserted by the script: it is required to exist (exit 2 otherwise) so the values keep ebilling's order. Included in the ebilling labels as asked.
4. **Settings body**: `severityOverrides` and `creationTimeDateFacts` sit at the top level so the error pointer `/severityOverrides/{id}` from `AnalysisSettings.Create` stays literal. A per-record engine scope is not in the body (IP right record). Expectations (`projection.expectations`) live in settings, empty by default; O-114-1 (settings or content) is still open.
5. **Defaults are proposals**: projection horizon P20Y, maxSteps 200, reminders horizon P6M, kill switches (engine/missSweep/reminderSweep on; USPTO pollers and AI parts off).
6. POML step 4 (edit TASK-INDEX.md and run the drift check) was **not done**: the dispatch forbids editing TASK-INDEX.md and current-task.md; the main session applies it.
7. Idempotency was proved on the in-memory fake only; a real environment was not touched (dispatch rule).

## Hand-offs

- 418: body shape, seed as version 1, owns `sprk_currentversion`/`sprk_inforceto`, precedence order of `ruleApplicability` (Helios R14).
- 700: `-PlanOnly`, `-WhatIf`, `-Apply -IncludeStoredFile` twice, `-Verify`; Docketing administrator Org-depth Read on `sprk_rulesimulation`; insert 100000005/6 before the ebilling script is run again.
- 414/413: `RecordTableRules` writer-only, `CitationLookups`, owner without parents, secure-matter exclusion, `Recalculation` kind. 201/210: StoredFileContracts and reconcile-job sites.
- Terminology PR: one line in component model 4.11 on system rule types.
