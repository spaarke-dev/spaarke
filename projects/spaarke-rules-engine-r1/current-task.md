# Current task: spaarke-rules-engine-r1

> State, not history. Checkpoint 2026-12-19. Work runs in per-task worktrees cut from origin/master (the old main worktree `spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, is far behind master: do not build there). Owner direction: finish the project, run tasks in parallel where possible.

## Active task (2026-12-22)

| Task | State |
|---|---|
| 405a | Done. Fast-forwarded onto IP's branch `work/spaarke-ip-module-r1` at 2b74fa1f7b (owner go 2026-12-22). |
| 405b, renewal completion | Worktree `spaarke-wt-rre-t405`, branch `work/spaarke-rules-engine-r1-t405b`. Builder agent a7facee4110379170 (Opus). It STOPPED parts 1 and 2 before any code: nothing trusted links a close to its Task. Three rulings asked of uac-r2 on 2026-12-22 (below). Meanwhile it builds the default-off switch as its own commit. |
| 405c, planner scope and do-not-renew | Worktree `spaarke-wt-rre-t405c`, branch `work/spaarke-rules-engine-r1-t405c`. Builder agent a15e7d30b4739b016 (Opus), running. |
| 405e, 405f, 405g, 405d, 410 | Indexed. POMLs for 405e, 405f and 405g are not written. Order: 405b + 405c, then 405e and 405f, then 405g; 405d and 410 follow 405e. 405f lands in one window with IP 064c-4. 405g needs a design note to uac-r2 first. |
| 601 | PR #4424, head 36eb39c7b0, uac-r2 AGREE; auto-merge is on (owner told the 601 session). |

**Rulings asked for 405b (uac-r2):**
1. A closure record: an app-only run row, opened before the close and completed after it, is the trusted link for W5's Task confirmation. May a repeat close complete an open record after a crash?
2. ClosureService reads IP's trusted facts first, and skips W5 when the period is already paid.
3. A named background fact-read allowance for the completion intake and ClosureService (RulesBackgroundFactCallerTests).

**The switch:** `Rules:IpRenewals:Enabled`, default OFF, covers every engine renewal call into IP. uac-r2 turns it on, on the owner's go, only after IP 064c-1 to 064c-4 are reviewed, DEF-40 field security is live, and 405e, 405f and 405g have landed. IP was asked not to merge its branch to master before the switch commit is on it.

**Landing rule (owner 2026-12-22):** engine tasks merge into IP's branch after an internal Opus review and uac-r2's two Opus passes. Pull IP's branch first (it has a notes commit 5dc4b9741c) and message IP before each landing.

**Next action:** apply uac-r2's rulings, then start fresh Opus implementers for 405b part 1 (ClosureService, closure record, confirmation) and part 2 (intake), one after the other. Review 405c when it reports. Run one adversarial-reviewer (Opus) per task before uac-r2.

**Told to the owner, no objection so far:** until 410 exists, closing a renewal due or grace Task as Abandoned is refused.

**Owner decisions waiting:** 412 low-urgency reminder route (recommended: the Daily Briefing's due-soon list); 414 storage of preview results; 408b part B design question (with uac-r2).

**Open items:** correct 401's note (done in #4420). Event complete route closes a renewal Task with no completion Action (found by the 405b builder; file it). Shared inputs: `rules-engine-405-410-inputs.md` in the shared notes folder.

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
