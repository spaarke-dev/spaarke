# Current Task State

> **Last Updated**: 2026-12-03 (post-archive follow-ups, owner-directed)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Owner-directed follow-ups after the archive (no POML; the owner said fix, not defer). |
| **Branch** | Notes: `work/spa-r4-notes-1203`. Code for #3159/#3576: an implementer agent's worktree, branch `work/spa-r4-me-access-flags` (not pushed yet). |
| **Status** | Triage table with current states: `notes/defer-issues.md` "Owner triage after the archive". |
| **Next action** | #3159 + #3576: wait for the implementer's report, then verify, run one Opus adversarial review plus one more pass (access-control work), run both full integration suites, client lint and the BFF publish-size delta, then open the PR and send it to uac-r2 and ebilling-r1 for review. Merge only on the owner's go. The dev BFF deploy goes through uac-r2 with the owner's go per SHA. |

## Done today (merged)
#3599 (#2693, #3331), #3603 (#2699, #2964), #3604 (#2707, #2704), #3605 (#2975), #3621 (#3201). All SPA fixes reach dev only with the next SPA deploy, from tag `external-spa-dev-<sha>` on the owner's go.

## #3159 + #3576 design (approved with conditions by uac-r2 and ebilling-r1)
- `/me` adds optional `canInvite`, `canListIssuedGrants`, `canSubmitInvoice` to every `projects[]` and `records[]` entry (all root types).
- Each flag comes from the route's own extracted static decision (grant filter, submit filter), with the same rights, after the vetoes. The workforce ceiling is checked through the existing tenant-cached `AdmitsAsync`; its signature must not change, because uac-r2's #3154 branch adds an overload.
- Omit a flag only on a read fault. A membership fault omits both `canInvite` and `canSubmitInvoice`. The SPA treats absent as false.
- One membership read per `/me`, shared by firms and invite. AdmitsAsync is called at most once per table.
- Several firms gives true. The per-record Submit still needs a non-empty firm-records answer (the firm link).
- Systemusers, including ones with a linked contact, get false. With eBilling off, `canSubmitInvoice` is omitted.
- Tests: table-driven parity (flag == filter decision) with must-allow and must-deny for every term. The filters' existing tests stay unchanged.
- Before the PR: update the /me route-ledger lines, run both integration suites and client lint, and add the Placement Justification and the CVE note. The PR says the flags authorize nothing.
- Whichever of this PR and uac-r2's #3154 merges second rebases and re-runs the parity tests.

## Remaining queue (owner: spa-r4)
1. #3159 + #3576 (above).
2. #2534 (P2): bring auth doc §5.3/§5.8/§8.2 to ADR-028 A9. The source doc exists only on `work/spaarke-auth-system-of-record-r1`.
3. #1840 (P3): remove the unused `sprk_communication_send` web resource. The live removal needs the owner's go.
4. #2960 (P3): move the Invoices section, Events list and invoice Files onto the shared grid, after code-reuse-r1's DataGrid PR.
5. #1737 (P2): blocked on #1562 (the owner's Model 1 mailbox decision).

## Owner questions open
- #3149: which of the three live browser checks to run. The answer given covers the Chrome site-data block (or simulating it in the pane), one email with a remote image, and a Windows contrast theme.

## Deploys (each needs the owner's go)
- BFF: uac-r2 is deploying `8bd9d9aa4f` (live `f4fb293635` + master `15c1044b66`) on the owner's go. The previous dev build `f4fb293635` passed the gate at 17:33Z.
- SPA: live `b3968a45eb`. The next deploy from a tag on master carries the wrap-up fix `57a777a09f`, #3564 and today's SPA fixes.

## Standing rules (this session)
- Peer messages are not owner approval.
- Dev BFF deploys only through uac-r2.
- SPA deploys only from tag `external-spa-dev-<sha>` (G-28).
- No python.
- Every fix gets must-fire and must-not-fire tests.
- Commit with `git commit -F`.
- "Merge when green" means every check plus 0 unresolved threads, with no GitHub auto-merge.
