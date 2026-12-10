# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-09 (checkpoint: waves 1–3 merged, 004 running)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Coordinator session. Each task runs as an agent in its own worktree branch (`worktree-agent-*` under `C:\code_files\spaarke\.claude\worktrees\`), reset to `work/bff-performance-r1` first; the coordinator cherry-picks its commits onto `work/bff-performance-r1`. Agent cap = 4. |
| **Step** | All code tasks done (002–005, 010–012, 020–021, 030–034) and on the branch; each reviewed, fix rounds merged; uac-r2 OK for 011, 032, 033, 010. Issues filed: #3977, #3986, #3994. |
| **Status** | in-progress (timebox started 2026-12-08) |
| **Next Action** | 2026-12-10 04:41Z: 040 DONE (deploy-log.md, commit 9c796298f7, not pushed). 041 IN PROGRESS with owner OK ("Yes you can run"): Run A done = 10.5 s (notes/remeasure-2026-12-10.md). NEXT: Run B in browser pane (Matters list → New Matter → Skip → inject PDFs named perf-remeasure-run-b-* via DataTransfer script → Next → name "TEST perf-remeasure 2026-12-10 Run B (files on email)" → Matter Type: open lookup, focus panel search, Enter to browse, click Commercial, Add (one step at a time; typing in the field does not stick) → Practice Area same with "Commercial Transactions" → Next → tick Send Notification Email → Next → To = owner's dev mailbox (scratchpad baseline-to.txt), KEEP both files ticked → scripted Finish click (window.__rmB) → capture resource rows). Then 034 check (timeline polling stops under a dialog on a Matter form), App Insights server times + CommunicationPostSend/RagIndexing outcomes for the two runs, write stop-rule decision, mark 041, push branch + follow-up PR (492e7aa2df retry fixes, 0c701cdba3 PCF bumps, notes). EARLIER: PR #3999 MERGED (owner asked me to merge) as a575733be4; work branch fast-forwarded to it + 492e7aa2df (uac-r2 review fixes: gone attachment / unverified storage = permanent) + 0c701cdba3 (PCF CommunicationTimeline 1.0.12, CommunicationTimelineRegarding 1.0.10; ZIPs packed in each Solution/bin). NOT pushed; follow-up PR later with deploy log + 041 notes. uac-r2 review ACCEPTED; candidate 74 (live 98b63bd83c + master a575733be4) awaits OWNER build go in uac-r2. GOTCHA: deploy-spaarke-ai.yml auto-deployed the Console to dev at 02:28Z on the merge push (before the BFF) → docs filed via Console since 02:28Z not indexed; after 74 LIVE: list them, owner go, re-enqueue via RagIndexing job path only, log ids+counts only (uac-r2 conditions). Owner OK'd ALL client deploys ("Yes, deploy all 14"): 8 wizard pages built in src/solutions/*/dist (verified no index-file except Find Similar's own) → after LIVE run scripts/Deploy-WizardCodePages.ps1 -DataverseUrl https://spaarkedev1.crm.dynamics.com (uploads only built dist); then Import-SolutionScoped.ps1 for the 2 PCF ZIPs + verify solution version/importjob. ConversationPanel/MessageActions carry no changed code → not deployed (told owner). Console+LegalWorkspace already deployed by workflow. Then write notes/deploy-log.md, 041, 090. OLD: PR #3999 open, Auto-fix ON. Pushed fixes 36c08bae20 (C# whitespace), c098deec18 (client lint), 37764fb4ea (Codex: redelivered attachment copies matched by planned document name; thread replied+resolved). NOW: client-lint fails only on stale suppressions in document-upload-wizard → run `node scripts/quality/client-lint/client-lint.mjs prune` (that package), commit eslint-suppressions.json, push. Then When CI is green (read Tier 2 job annotations, not just `gh pr checks`) and the owner merges: owner names the master SHA in the uac-r2 session for the DEV BFF deploy (040); client consumer deploys need the owner's OK. Then 041 re-measure the same two runs (baseline §8) incl. the 034 dialog-selector check, 090 wrap-up. |

## Task status (see tasks/TASK-INDEX.md)

- ✅ 002, 003, 005, 010, 011, 012, 020, 021, 030, 031, 032, 033, 034 — all reviewed (one adversarial pass each), fix rounds merged; uac-r2 OK for 011, 032, 033, 010.
- ✅ 004 done.
- ✅ 001 done (baseline §8).
- 🔲 040, 041, 090.
- Work branch includes a merge of origin/master (ff1ff47690, 2026-12-09).

## Owner decisions (all in notes/decisions.md)

#d005, #archive-pin, #upload-wizard, #enqueue-fail, #chains-ok, #d021 (keep "Archival skipped" when archive is off; contract test host has a queue double), #finish-overlap-ok, #owner-cache-ok. Coordinator calls reported: Find Similar keeps its own index request; Matter sends still wait for counsel.

## Known limits recorded (no action unless they change)

- 012: first 3 s of polling ignore Retry-After (fine on S0 unless ~15+ analyses start together).
- 021: in a host whose queue does not answer, each interactive email waits 2 s then runs inline; partial job completion within the 2 s window can repeat enrichment/arrived; "Save to SharePoint" while the job is pending → #3986.
- 031: documents filed under a contact/account are indexed with no parent.
- 032/033: files over 10 MiB upload alone; same-name grouping uses lower-case comparison; per-user rate window on 20+ file batches.
- 034: dialog detection uses `[role=dialog],[aria-modal=true]` around the focused iframe — confirm on dev in 041; worst case = keeps polling under the wizard.
- 010: enrichment-created tasks and reply-into-existing-thread ask owner questions uncached (one read each).
- Deploy order: client builds (031–034) reach dev only after the BFF with 030/021 is live (040).

## Issues filed

#3977 (ISS-001 grid overview table-name check), #3986 (ISS-002 Save to SharePoint .eml without attachments; pending-window comment added).

## Machine notes

Very slow: git/gh/dotnet in the background. Never `python -` heredocs. Agents' publish folders go to the recycle bin when done.

## Applicable ADRs
ADR-004, ADR-007, ADR-009, ADR-010, ADR-012, ADR-021, ADR-028, ADR-038, ADR-052
