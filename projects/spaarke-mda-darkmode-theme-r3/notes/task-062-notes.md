# Task 062 notes — ADR-006 revision 2.4: form-level wizard host

2026-12-08, main session (touches `.claude/`). Spike A verdict: PASS (`notes/spikes/spike-a-form-host.md`). Host and opener names from task 060 (`notes/task-060-notes.md`, including review round 1, which added `isAlive` to the opener).

## Changes

| File | Change |
|---|---|
| `docs/adr/ADR-006-prefer-pcf-over-webresources.md` | Header updated; surface-table ribbon row, decision rule 3, allowed-web-resources row, exception rule 1 now name the opener-with-fallback; new **Exceptions rule 1b** (one host per main form, one token-free opener `{ version: 1, open, isAlive }`, caller side: closed/busy/not-handled + fallback, Code Pages stay deployable, nothing else); AI guidance (2 lines); Revision History **2.4**. |
| `.claude/adr/ADR-006-pcf-over-webresources.md` | Status line, Last Updated, ribbon row, revision 2.4 amendment paragraph, MUST (ribbon scripts) and a new MUST NOT (second host / other host UI / wizard logic in scripts). |
| `.claude/adr/INDEX.md` | ADR-006 status cell: amended 2026-12-08. |
| `.claude/patterns/ui/record-modal-selection.md` | "navigateTo only from hostless ribbon scripts" replaced by the record-launch outcome (in-app via the form host; navigateTo fallback; home grid decided in task 063). Last Reviewed bumped. |
| `.claude/patterns/CAPABILITY-INDEX.md` | Row 67: in-app wizard host (paths exist). |
| `docs/standards/MODAL-DESIGN-SYSTEM.md` §6 | Record-launch line updated (task 051 was done, so this task adds it, per the POML note). |

## Acceptance criteria

1. Both files carry revision 2.4, dated 2026-12-08, Path B, owner-approved, spaarke-mda-darkmode-theme-r3; same allowance and limits. ✅
2. Allowance names the host mounting the shared `InAppWizardHost`, the ribbon-script call and the fallback; no other host UI, no other script behaviour. ✅
3. Revision 2.2/2.3 text (rule 1a, the concise 2.2 paragraph) unchanged: the diff touches neither. ✅
4. Negative: rule 1 still "No business logic, no remote calls"; rule 1b ends "no ribbon script gains any other behaviour"; the concise 2.2 paragraph still says every other ribbon script stays invocation-only. ✅
5. record-modal-selection.md states the outcome; CAPABILITY-INDEX row 67's paths exist. ✅
6. ADR-050: its launch rule reserves `navigateTo` for hostless contexts (ribbon scripts) and puts PCFs with the component in their bundle on the in-app side. Revision 2.4 keeps both: the host is such a PCF; the ribbon script hands off to it and stays on `navigateTo` when no host answers. No contradiction remains. ✅
7. No person named; merges in the same PR as task 061 (one branch, one PR). ✅ (PR number recorded at merge time.)

`scripts/quality/Test-InstructionPaths.ps1`: 248 files, missing 18 (baseline 18, new 0).

rework: none task 062
