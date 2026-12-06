# Issue triage — eBilling R1 open issues (2026-12-06)

> Status report `notes/status-report-2026-12-06.md` §11 step 3.2. Checked against `origin/master` f17c580edf (read-only). **Classes are proposals until the owner OKs them.**
>
> FIX-R1 = fix before R1 wrap-up. R2 = move to the next release. CLOSE-RESOLVED = already fixed; close with a pointer. HAND-OFF = owned elsewhere; relabel.

| Issue | Title | Proposed class | Why | Size |
|---|---|---|---|---|
| #1957 | ISS-007 invoice status changed outside the lifecycle service | **FIX-R1** | `InvoiceLifecycleService` is the only code writer, but the task 029 ribbon hide of Activate/Deactivate on `sprk_invoice` is not on master, so a user can move a Paid invoice back through the form. Direct Web API writes stay an accepted L4 limit. | S |
| #2641 | DEF-062 dormant snapshot job ignores the approve-record rule | **FIX-R1** (retire) | Nothing enqueues `SpendSnapshotGeneration` (`FinanceModule.cs:435`) but the handler is still registered (`:468`). Retire the job type and `SpendSnapshotService` so a future enqueue cannot produce a wrong counted-spend figure. | S–M |
| #1923 | DEF-004 SpendSnapshotService ignores cost type / approved amount | **CLOSE-RESOLVED with #2641** | Same dormant service; retiring it closes this. If the owner keeps the service instead, move to R2. | — |
| #2274 | DEF-039 ruleset firm-visibility columns need app-only write refusal | **FIX-R1** | The issue's trigger ("first consumer") has fired: `GetFirmClauseAsync` is wired (`FinanceModule.cs:181`). Add the columns to the access-column refusal set with a must-fire test. | S |
| #2454 | Sweep for invoices left Approved without a Decision Record | **R2** | Needs an approver who never retries after an Incomplete answer; recoverable by repeating the approval. A new scheduled job is beyond R1 scope. | M |
| #1929 | DEF-005 UTBMS LOC 2013 / IP codes not seeded | **R2** | Waits on an owner decision on the UTBMS revision; nothing breaks. | S after decision |
| #2375 | ISS-013 ContentConflict re-stage can replace a concurrent delivery's staged copy | **R2** | Needs an expired lock plus an unchanged row version; fails closed (submission undone, resubmittable). | M |
| #1968 | DEF-014 eBilling containers refused for internal reads | **CLOSE-RESOLVED** | Task 124 retired the containers; files are Stored Files. | — |
| #1975 | DEF-015 external document lists show Procedure Library rows | **CLOSE-RESOLVED** | Procedure files are no longer `sprk_document` rows (116 census: 0); the general limit stays in the deny tests. | — |
| #1829 | External users create invoices with +New | **CLOSE-RESOLVED** | `/invoices/submit` (`InvoiceSubmitPage.tsx`) replaced it (task 051, on master). | — |
| #1973 | Invoice-family guard review | **HAND-OFF → unified-access-control-r2 (pending)** | A review request on uac-r2's open questions, not an R1 defect. uac-r2 is in wrap-up: it puts taking this on to the owner in its own session. Relabel only after the owner says yes there AND uac-r2 confirms. | — |
| #2901 | ISS-040 field-secure `sprk_visibletofirms` | **HAND-OFF → release** | Fixed on master (#2904) and applied on dev 2026-11-17; waits on the SpaarkeMaster release import. | — |
| ISS-009 | `CONTENT_UNDERSTANDING_ENDPOINT` merge gate | **Owner / Azure check** | The repo cannot close it: stamp provisioning covers it, but no repo file supplies the token for non-stamp environments. Someone must confirm in Azure that each token set defines it (empty is valid). | — |

## Drift found

- `notes/defer-issues.md` is ahead of GitHub: DEF-014 and DEF-015 are resolved/narrowed there while #1968 and #1975 are still open.
- DEF-039's entry still says "do it with the first consumer"; the consumer exists.
- #1829 and #1973 say "still on work/ebilling-r1"; the code is on master.

## If the owner OKs these classes

1. FIX-R1 (#1957, #2641 + #1923, #2274): one PR, filtered tests plus ArchTests including `InvoiceFamilyCoreLookupWriterGuard` where relevant, Step 9.5 review.
2. CLOSE-RESOLVED: close #1968, #1975, #1829 (and #1923 with #2641) with a pointer comment; flip `defer-issues.md`.
3. R2: relabel #2454, #1929, #2375 for the R2 design.
4. HAND-OFF: swap labels on #1973 (unified-access-control-r2) and note #2901 as a release item.

## Owner decision (2026-12-06)

The owner approved the classes as proposed ("Yes, as proposed"). Applied the same day:

- CLOSE-RESOLVED: closed #1968, #1975 and #1829 with pointer comments; `defer-issues.md` DEF-014 and DEF-015 flipped to Done. #1923 closes with the #2641 fix.
- R2: #2454, #1929 and #2375 labelled next-round with a comment; their `defer-issues.md` rows say "Moved to R2".
- #2901: commented as a release item.
- #1973: still pending. It is relabelled only after the owner says yes in uac-r2's session AND uac-r2 confirms.
- ISS-009: still an owner Azure check.
- FIX-R1 (#1957, #2641 + #1923, #2274): one PR after task 121's PR. Not started.
