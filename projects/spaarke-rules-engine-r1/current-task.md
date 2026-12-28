# Current task: spaarke-rules-engine-r1

> State, not history. Checkpoint 2026-12-19. Work runs in per-task worktrees cut from origin/master (the old main worktree `spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, is far behind master: do not build there). Owner direction: finish the project, run tasks in parallel where possible.

## Active task (2026-12-22, evening)

**The repository is PUBLIC.** Notes in git say what is required, nothing else. Detail goes in the shared session notes folder (`side-session-notes/local_b9a9f678-...`). **Never push** t405, t405c, t405j, t405j-land or t405k as they are.

| Task | State |
|---|---|
| 409c, PR #4437 | **Merged to master 16f9b560a2 on the owner's go; the Console deploy to DEV succeeded.** The server part still needs a BFF deploy (uac-r2). When master is merged into the 405b branch: set 409c to completed in its POML and its index row (both arrive with master). Check the next nightly client-tests run for DocketClosing. |
| 405b part 1 | Reviewed once (Opus). Fixes with uac-r2's four rulings being built: agent acb2b428722fea97a, worktree `spaarke-wt-rre-t405` (uncommitted code there is its own). Then full ArchTests, size, uac-r2 for two passes, merge into IP's branch. Merge notes: `405b-merge-with-409c.md` (shared folder). |
| 405b part 2 | Not started: completion intake and paid elsewhere; a fresh Opus implementer. |
| 405c | Final fix built (code head e0da9beed5, docs after it), read and accepted by me. **Review held:** uac-r2 wants IP's 064c-1 fix in first. IP sends one merged sha of `ip-r1/period-standing-final`; then merge it once into 405c (three small conflicts: IpRenewalPeriodWriter.cs, IpRenewalDecisionWriterTests.Standing.cs, RaiseRenewalHandlerTests.cs), run full ArchTests, unit and seam tests and size, and send that version to uac-r2 for two passes. It touches the MCP preview text: tell mcp-r2 before it merges. No Failed renewal run is re-driven on DEV before 405n and 405o. |
| 405h, seal | Shape AGREED by uac-r2. POML rewritten in seven slices. Starts after 405b and 405c land. |
| 405j | Accepted. Local `t405j-land` (9f4797404c), lands with 405c. |
| 405k to 405q, daily renewal check | Shape AGREED; briefs committed with all of uac-r2's rulings of 2026-12-22. **405k is being built:** agent a13cea2faaab5b128, worktree `spaarke-wt-rre-arch`, branch t405k. 405n waits for 405c, 405k and IP's W3 row state (`IpRenewalRowState`), and is built in two parts that land together. 405f waits for IP's shared test table (`tests/fixtures/ip-renewal-instruction-levels/cases.json`) and goes live with IP 064c-1. |
| 405r, checked date correction | New; required before the switch; waits for the owner's answer, then a short shape to uac-r2. |
| 408b part B1 (rre-408b) | Brief ready. Starts from IP's branch once #4437 and 405b are on it: **send rre-408b that sha.** Its two index rows are in its own notes folder (`local_4d54f7e0-.../408b-index-rows.md`); apply them together with the B1/B2 POMLs. |
| 405d, 405e, 405f, 405g, 405i, 410 | Not started. 405g moves after the switch only if the owner agrees (IP asks, OQ-12). |

**Switch-on list:** `notes/renewal-period-standing.md` on the 405c branch (requirements only).

**Next actions, in order:**
1. When 405b reports: full ArchTests with `$TEMP/archshards3.sh <worktree> <label>` (8 parts; the parts must add up to the listed count), size with `/c/tmp/pubsize/measure.sh <label> <sha>`, adr-check, then uac-r2.
2. When 405c reports: the same, then uac-r2 with IP's shas; tell mcp-r2.
3. When 405k reports: full ArchTests, size, one uac-r2 pass; then 405n and 405l.
4. The owner's answers below; then 405r's shape, 405b part 2, 405e, 405f, 405h, 405i.
5. 405h before hand-out: add its hand-off to 405l and 405m (the check verifies the seal and lists native completions); B1's comparison is not yet in its brief.

**Owner answers waiting:** (1) correct wrong engine dates through a checked step, not on the form (recommended; changes FR-17, record it there); (2) who is told when the daily check fails, and when a right has no paralegal (suggested: the rules administrator; also who that is). In 412's session: may a person with only Read on a Task snooze their own reminder (recommended yes). **Answered in 412's session:** the digest is the Daily Briefing's due-soon list; a snooze is per person. 414's DEV load test was approved there and has run. In other sessions: OQ-12 and the reinstatement record (IP); build 96's DEV deploy (uac-r2).

**Issues filed today:** #4454 to #4459, #4468 (a plan near the size limit), #4469 (release after a rollback; task 413e, before 413b).

**Test tips:** `-p:NuGetAudit=false` on this lineage. The PC times out tests when several suites run at once; rerun timeouts alone. At most four agents run at once.

## Quick recovery

| Field | Value |
|---|---|
| Rules | DEV changes and merges need the owner's go IN THE rules-engine-r1 SESSION; a peer message is never owner approval. DEV BFF deploys and DEV setting changes go through uac-r2 (local_94feedd9-4df1-43b0-b64b-8f530ca3626a), on the owner's go there. Message mcp-r2 before any Api/Mcp merge. Merge pinned: `gh pr merge N --merge --match-head-commit <full sha>`. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`. |
| Merged 2026-12-17/19 | #4387 412-ip IpActionEntry; #4392 IP base-date check; #4400 #4352 assemble stops on RV057; #4401 small fixes (#4386 #4365 #4364 #4360, stale comments; K-27); #4403 #4382 one execution per run; #4404 H-4 completion Actions get their regarding. |
| DEV | BFF build 92 LIVE + GATE PASS (includes #4381 #4387 #4392). #4401 #4403 #4404 queued for build 93 (owner's go in uac-r2's session). |
| Miss sweep | OFF on DEV by owner decision (2026-12-18) until tasks 700/702 bring real docketing. DEV has 0 engine rows and no DK-SETTINGS. Turn-on steps (send to uac-r2 when 700/702 are ready): a docketing administrator POSTs `/api/rules/settings/proposals` with `content/docketing/settings/default-settings.json` (first proposal seeds DK-SETTINGS v1, killSwitches engine+missSweep true); then `Rules__MissSweep__Enabled` + `Rules__MissSweep__RecordTaskMissed` together. Each live step needs the owner's go in uac-r2's session. DEV still labels sprk_completionoutcome 100000004 "Missed" (relabel on owner's go). |
| In flight | PR #4406, branch `work/spaarke-rules-engine-r1-ip064` (worktree `spaarke-wt-rre-ip064`), notes only: `notes/ip-064-answers.md` (answers to IP 064 R1-R9, owner decisions 2026-12-19, and the agreements with IP after them) + this checkpoint. NEXT ACTION: merge #4406 pinned to its head once CI is green, on the owner's go (asked, not yet answered). Agreed with IP: Will Lapse = IP stage written by W5; the automatic lapse = the IP job IpWillLapseSweep (design note to uac-r2 before build); outcome LAPSED; GraceEnd is already on RaiseRenewalIntent; the planner plans nothing after DO_NOT_RENEW/ABANDON (405). New engine work to add as a task: the BaseDateChanged(rightId, actionEventId) gateway signal giving an anchor-change recalculation change set (ties to H-3; uac-r2 reviews). |
| Owner decisions 2026-12-19 | (1) 410 = engine decision route on a keyed DecisionRecordWriter entry, then W5 (exception to spec line 343; record under ADR tensions in design.md at 410 start). (2) Do not renew: one record Task for that period (created closed), later periods and their Tasks removed (cancel, not hard delete — confirm with owner if hard delete is wanted). (3) Do not pay / abandon: right status "Will Lapse" until due + grace passes, then the system auto-creates the Decision Record (no wizard) and lapses the right (no office confirmation; contract §3.4 step 7 MINOR). (4) HOLD keeps the instruction Task open. |
| Owner questions open | The 6 drafts excluded since draft2 need a legal reading before the next full cut: SA123 on CN-DES-L3753, CN-PAT-L1400, CN-PAT-L1402, CN-UM-L3754 (which member t4 anchors on); SA231 on IL-DES-D3743/D3744 (conflicting expiry dates). Also: #4297 Copilot spot check; #4312 (ADR-002 WP-7) go; Q-510-1..3. |
| Blocked | 405/406/410/603 on IP 062/063/064 merges (IP 062/063 W3 shape settled; 064 W5 shape in progress). 500b/501 on IP lineage. 415/416/417 on onboarding 056/063/014-016 and #4312. 702/703/705 on 700/701 and owner OK. |
| Startable | #4361 (open-block reader >5,000 rows: needs a design read first); #4340 (ipmember runs, after IP 037b on master); #4402 (refuse job pass key `interactive`); 601 timeline UI (host placement with IP 041); H-3 only when recalculation re-evaluates engine Actions. |
| For 405 (when it starts) | Correct the POML: map RaiseRenewal to W3 for the period row only (Tasks stay engine CreateTask intents); scope lines :25/:61/:135 per contract 1.5.0 renewalScope; drop the stale `POST /api/ip/engine/renewals` route and the contract 1.2.0 escalation trigger. Fix ClosureService.cs:428 (pass the Period, else a Task close + IP raise records two completion Actions). CompletionActionKey and RaiseRenewal intent id lack the design item (fix before per-design renewals). Fix PlanIntent.cs:257/:270 comments. H-5: periodic completion keys do not encode the Task. Join the FromIntent and WriteAsync caller pins under uac-r2 review; retry on Unavailable. |
| Gating items | K-26: CloseTask handler (Q-404-1) must skip the forced-open member and re-check open at write. K-27: undo must also check the TaskMissed intent key before Q-404-2 gives undo a caller. |
| Index drift | TASK-INDEX is stale (407, 409, 411 a–e, 510, 602, 604, 606, 606a/b done; drift script flags 407/413/418/420/421/500). Fix with a dedicated index pass. |
| Worktrees to remove (merged) | rre-407a, -4177, -4240, -t421, -tcontent, -t407b, -t407c, -fix4285, -fixseam, -t604, -ttz, -sm-cols, -t411b, -t411, -t501, -t411e, -relcut, -t602, -t409c, -t606, -t606b, -t606ui, -t4333, -t411c, -t411c1, -t411c2 (check each exists first). |

## Standing rules
- Never `git stash`; commit by path; never commit content/docketing/migration/reports/coverage.json.
- One heavy suite at a time on this machine; known flakes ProvisionProjectIdempotencyTests, ChatMessageStreamingContractTests. Implementer agents run filtered tests only (`FullyQualifiedName~Services.Rules`, ArchTests); CI runs the full suite.
- Publish size per BFF branch: `C:\tmp\pubsize\measure.sh <label> <commit>` (git archive → `dotnet publish` Release linux-x64 → Compress-Archive Optimal). Master 9b1ac1975b = 44,475,554 bytes.
- K3 trust rule for engine rows: engine-stamped AND IsAppCreated; fail toward alerting; no fallback to sprk_regardingipright for engine rows.
- No "Missed" in user-visible text ("Date passed").
- Editing CRLF files with `sed -i` in Git Bash converts them to LF: re-run `dotnet format whitespace` (C#) or restore CRLF before committing.
- contracts-r2's restricted-material scan flags the internal review-track identifier in rules content; owner has ruled it a false positive (answer in categories, never quote).
