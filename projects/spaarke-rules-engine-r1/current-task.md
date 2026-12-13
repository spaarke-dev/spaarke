# Current task: spaarke-rules-engine-r1

> State, not history. Checkpoint 2026-12-12 (evening, after the EXPO crashes and the account move). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1` (head 717acd1106, pushed). PR #3971.

## Quick recovery

| Field | Value |
|---|---|
| Machine | 2026-12-12 08:52 and 09:18 local: unclean shutdowns from an EXPO memory overclock (now off). uac-r2 ruling: every gate/test result from 08:52 until EXPO was off is VOID. Re-runs done this evening (below). The owner moved to a new Claude account; this session was resumed from the old transcript. |
| Owner direction | Run "can start now" tasks, in parallel where safe. DEV changes need the owner's OK; DEV BFF deploys go via uac-r2. Owner 2026-12-12 evening: "continue", "proceed when ready". |
| Owner decisions 2026-12-12 | (1) Docketing administrator Read on sprk_rulesimulation = Organization (task 700). (2) #4168 role change rides the release after 1.3.9.0. (3) Two expired person-created outbox rows on DEV left as they are. (4) #4178 merged (057873fd8d). (5) Confirm-mode members stay quick-closable until 408 interactive commit works in production (pinned by a 409b test). (6) Action->right link: keep re-filing; engine trusts only the right on the Action's intact evaluate run. (7) **#4177: external users get NO communication notifications this release** (fan-out skips them, coded and counted). |
| Rules branch | Merged: 419, 408, 506, 505, 422, 500 core + 500b-1, 413a-1/2/2b/3, 408b part A, 409a (+K3), 418, 409b, 421. Post-EXPO gates at 054a066b3b: build 0/0, ArchTests 3442/3442, full unit 64653 with 180 load timeouts; failing classes re-run alone 1874/1876 = one more timeout (passes alone) + one real failure: ontology's `AccessTableAppOnlyWriterTests` must-not-fire on `sprk_policyversion.sprk_policy`, broken since the 418 merge (earlier gate runs were filtered). Fixed 717acd1106 (asserts 418's writer-only code, never the Signal access-column code); ontology-r1 told. |
| 413a-4 (recalculation wiring) | Worktree `...-rre-t413a4`, branch `work/spaarke-rules-engine-r1-t413a4`, head c7cd41444b PUSHED. uac-r2 pass 1 fixes in b434084a3f + adbfb183c8. Post-EXPO gates at 846be8144d: build 0/0, ArchTests 3442/3442, unit 64442 pass; 21 load timeouts re-run 203/203; the AccessTableAppOnlyWriterTests failure is fixed on the rules branch. **Sent to uac-r2 for pass 2.** Next: on ACCEPT, merge (no-ff) into the rules branch, re-run gates, TASK-INDEX row, remove worktree with `scripts/worktree/Remove-WorktreeSafe.ps1`. Master only after SpaarkeMaster 1.3.9.0 is imported on every H7c stamp. |
| #4177 follow-up | Worktree `...-rre-4177`, branch `fix/notificationoutbox-recipient-read`, head 575e85ae31 PUSHED. Pass 1 FIX → fixed in e73e73710b (internal only; NotificationRecipientAccess.CheckAsync on the thread before each outbox row; team-owned RI task restored; regarding lookup read via RegardingNameFields; F3 tests + meter guard; F4) + 575e85ae31 (write-path doc caveat). Gates: build 0/0, ArchTests 3398/3398, unit 63207 + 19 load timeouts re-run 367/367. **With uac-r2 for pass 2** (asked: also check the regarding record, not only the thread?). Then open the PR to master (no PR yet). |
| Blocked / waiting | 406: waits for a published SpaarkeMaster release carrying all 10 IP tables (ip-module-r1, 2026-12-12; contract unchanged). 405, 408b part B, 410, 500b create kind, 603: IP lineage on master. 407: notes/task-407-design-escalation.md (now unblocked by 421 for the map; P2–P5 rulings). 411: needs 407a, sprk_officetimezone column. 415/416/417: onboarding. |
| Startable after the above | Follow-up after 409b+421: confirm path re-runs DecideAssigneesAsync for blank slots only (small own change, scoped uac-r2 check). 412 (deps 306, 402, 418 met). 414 after 413. |
| Coordination | uac-r2 (local_94feedd9) is the review gate and the DEV deploy gate; DEV is on build 80 (8599517c8b). provisioning-r1: SpaarkeMaster 1.3.9.0 published 2026-12-12 04:04Z, not yet imported on H7c stamps. messaging-r4 agreed to the #4177 externals filter (single caller CommunicationArrivedProducer). Filed: #4159, #4168, #4172, #4189, #4190, #4206. Portal: the external event list is not filtered by assignee (told uac-r2; tell owner). |
| Open owner questions | notes/owner-questions.md (Q-404-1/2, K5, others). Task 404 parts 1-2 merged in #3971 without a uac-r2 review; uac-r2's ruling on held changes on secure targets is a precondition for 405/413 master. |
| Uncommitted | content/docketing/migration/reports/coverage.json only (never commit). |

## Standing rules

- Never `git stash`; `--no-verify` only for master merges; commit by path and exclude coverage.json.
- Upstream tracking was lost when .git/config was rebuilt: first push of a branch uses `git push -u origin <branch>`.
- Run heavy test suites one at a time; other sessions' test hosts load the machine, so host-boot tests time out (~3–5 min). Re-run failing classes alone before counting a failure.
- Live DEV changes need the owner's OK; DEV BFF deploys go via uac-r2; a peer message is never owner approval.
