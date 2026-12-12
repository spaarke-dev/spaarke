# Task 001 notes — measure the dev baseline after candidate 66

**Status: blocked (partial).** Rigor MINIMAL, sonnet at high effort. Date 2026-12-08.

## What was done

- Step 1: candidate 66 confirmed live on dev by deploy record (finished 2026-12-08 03:00:52Z), restart (03:01:18Z), assembly build times and the field-mapping project's own record. Detail and limits: `baseline-2026-12.md` §1. The deploy finished later than the "about 02:48Z" in the brief.
- Step 4: 7-day route table (top 5 with `by-regarding`) recorded: `baseline-2026-12.md` §4.
- Step 5 (partial): `baseline-2026-12.md` written, with the exact KQL used, validated Finish queries and the owner hand steps.
- Step 6 not done by this task: `TASK-INDEX.md` is updated by the coordinating session (parallel-run rule). The POML status is `blocked`.

## Why blocked (POML escalation trigger)

No Create Matter Finish has run on dev since the deploy (query Q4 in the baseline: zero Finish-route requests from 03:01Z to 17:52Z). The measured Finish rows (wall time, per-call times, send stage breakdown, sender-creation count, with and without attachments) need records created on dev, which only the owner may do. The old-build MAT-000120 trace was not used as a baseline.

## Needed from the owner

Run Create Matter Finish twice on dev (without, then with the wizard files attached to the email) and give the UTC click and success times plus matter numbers; steps in `baseline-2026-12.md` §5. Then rerun §6 F1–F4 and fill §2, §3 and §7; the task then completes at acceptance criteria 1–5.

## Findings worth knowing

- `field-mapping-server-write-path-r1` has not re-timed the create on candidate 66 yet (its notes wait for the owner's go), so there is no figure to reuse; the owner's two runs can serve both projects.
- Telemetry carries no `application_Version` and one role instance, so the live build cannot be read from App Insights alone.
- A KQL column alias named `first` makes `az monitor app-insights query` return `BadArgumentError`; double quotes inside the query are stripped by `az.cmd` (use `''` inside single-quoted PowerShell strings).
- No out-of-scope defect was found, so none was filed.

rework: none task 001
