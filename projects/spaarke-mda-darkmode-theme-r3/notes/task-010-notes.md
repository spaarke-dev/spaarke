# Task 010 notes - WizardStepHeader + step-header migration

Status: implemented, uncommitted. rework: none task 010

## Delivered
- `Wizard/WizardStepHeader.tsx` (props: title, subtitle?, className?), exported with `IWizardStepHeaderProps` from `Wizard/index.ts` (reaches the package barrel via `components/index.ts` `export * from './Wizard'`).
- `Wizard/__tests__/WizardStepHeader.test.tsx` (4 tests). Seeded check: with `display: 'block'` removed from the component, the h2/p "not inline" test fails; restored, it passes.
- Migrated (own stepTitle/stepSubtitle styles and Text pair removed): CreateRecordWizard.tsx, CreateEventStep.tsx, CreateReportCardStep.tsx, CreateTodoStep.tsx, WizardFollowOns/steps/CreateEventFollowOnStep.tsx (also dropped its now-unused `Text` import).

## The 14 "already correct" files: none migrated
Rule (POML constraint): migrate only when the style entries hold only display/color/margin with the same tokens as WizardStepHeader and the markup is exactly the Text h2 + Text pair.
- 12 files (CreateMatterWizard/CreateRecordStep, CreateProjectWizard/CreateProjectStep, CreateWorkAssignmentWizard/{AddFilesStep,AssignWorkStep,CreateFollowOnEventStep,EnterInfoStep,SelectWorkStep}, DocumentEmailWizard/DocumentEmailWizard, SummarizeFilesWizard/SummarizeAnalysisStep, WizardFollowOns/{FollowOnGrid,steps/AssignWorkFollowOnStep,steps/SendEmailFollowOnStep}): styles hold colour only, no display/margin; the header sits in a `headerText`/`stepHeader` flex-column container with its own gap. Swapping in WizardStepHeader would add margins and change layout, so not mechanical. Left unchanged; stepTitle/stepSubtitle remain for the task 050 baseline.
- SummarizeFilesWizard/SummarizeFilesDialog.tsx: matches the rule (same tokens, plain Text pair) but is the canonical visual reference and was outside this task's edit list in a parallel wave; left unchanged for the task 050 baseline (subtitle there is a Text span with display block, not `as="p"`).
- SummaryResultsStep.tsx: never edited here (task 012).
- DocumentEmailWizard has two header pairs (lines ~737, ~950); same reason as above.

## Out-of-task observations
- None blocking. Wrapper `<div>` around the header in the five files was kept to avoid markup changes beyond the constraint.

## Bundling consumers for the task 045 rebuild list (import grep, src/solutions and src/client, excluding the library)
Changed files are reached through the wizards below. Rebuild candidates:
- src/solutions: CreateEventWizard, CreateMatterWizard (record step via CreateRecordWizard), CreateProjectWizard (CreateRecordWizard), CreateReportCardWizard, CreateTodoWizard, RecordFamily, SmartTodo, SpaarkeAi (carries LegalWorkspace), LegalWorkspace, WorkspaceLayoutWizard
- src/client: shared/Spaarke.AI.Widgets (workspace wizard widgets), shared/Spaarke.Communication.Components (launchCreate), shared/Spaarke.SmartTodo.Components, external-spa (NdaAssessmentWizard), office-addins (CreateTodoView and launcher)
Confirm each actually bundles the changed modules (some only open a wizard by name via launcher) before 045 lists it.

## Verification
- Jest (run against the main checkout's node_modules through a scratchpad config because this worktree has no node_modules and `npm install` is off limits): Wizard, CreateRecordWizard, CreateEventWizard, CreateReportCardWizard, CreateTodoWizard, WizardFollowOns = 54 suites, 447 tests, 2 snapshots, all pass.
- tsc --noEmit over WizardStepHeader, the 5 migrated files and the Wizard barrel (their import graph, 81 library files): no errors.
- `npm run build` and the full UIC suite NOT run (wave override); main session runs them after the wave.
- Grep: no `stepTitle`/`stepSubtitle` left in the five migrated files.
- Code review and ADR check done inline: ADR-021 (tokens only), ADR-012 (shared library, React-16-safe, no useId), ADR-038 (behavioural test). No findings.
