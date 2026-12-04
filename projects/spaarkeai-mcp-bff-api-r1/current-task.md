# Current Task State - spaarkeai-mcp-bff-api-r1

> **Last Updated**: 2026-12-02 (ARCHIVED; task 090 done)
> **History**: The verbatim pre-rewrite copy is `notes/handoff-history/2026-11-30-pre-rewrite.md` (deploy chain, ISS-010 parts C/D1/E, waves 6–8, the 2026-11-26 checklist). Older history is in `notes/handoff-history/2026-11-24-pre-042.md`, commit messages and `notes/wave{6,7,8}-review.md`.

---

## Quick Recovery (READ THIS FIRST)

**Session:** `mcp-r1` (Claude Desktop). **Worktree:** `C:\code_files\spaarke-wt-spaarkeai-mcp-bff-api-r1`. **Branch:** `work/spaarkeai-mcp-bff-api-r1` (clean, pushed; master merged in at `a19d24ae44`). There are no other worktrees of ours.

**Dev BFF now:** `f796f0f763` (master 2e81b4f844 = #3490, #3493 + spike + mcp-r2 probe; nothing of ours) LIVE 13:28Z 2026-12-01 (uac-r2); gate PASSED (13:22–14:01Z: 0 5xx, 0 external errors). **Before that:** `95a90cd362` (master 569cfe88f8 + spike + mcp-r2 probe) LIVE 10:17:34Z 2026-12-01 (uac-r2; DLL hash matched, /healthz 200, MCP initialize 200, tools/list 10); gate PASSED (uac-r2, window to 10:54Z): 156 requests, only 5xx the known catalog 503. **Before that:** `a2ae130777` (master 66ffa8f3ef + spike + probe; contains 2aa4d01cc4 = #3448) LIVE 02:09:27Z 2026-12-01 (uac-r2; widget served sha = dist); gate PASSED (0 5xx since t0). uac-r2 filed #3483: requests at 02:10:49–56Z (deploy window) may have failed; our Run 6 checks were after that. **Copilot check of #3448 PASSED** (browser pane, owner's account, read-only): the Decide lane shows only the cards (no Show items toggle), so no tall frame; selecting Invoice decisions + Start review shows "Reviewing 1 of 9" (13 items on 9 invoices) and asks the host to open the dev Invoice Review page (the pane blocks that pop-up, as it isn't a user click; Run 4 already verified the link). Review stopped; nothing saved. After it: verify the Copilot lane shows cards only. Console side of #3448 is ALREADY on dev: `deploy-spaarke-ai` auto-deploys on push to master (runs for 2aa4d01cc4 00:26Z and 9340a84008 01:02Z succeeded; verified via gh). No redeploy needed. Console check PASSED 2026-12-01 in Claude in Chrome (owner's go; the in-app pane can't get a BFF token): both lanes load collapsed although the old `spaarke.worklist.laneOpen` = Decide:true is still in localStorage; selecting Invoice decisions keeps the Assistant summary shown and the list collapsed. GOTCHA: first load ran the OLD bundle — UCI's cached web-resource stamp `{639315755350000135}` (= last publish 2026-11-29 18:58Z) served the old file until a hard reload gave `{639316858300000135}`. Users may need a hard reload after a Console deploy. **Before that:** `f4b5cfdc04` = 78c2de884c + #3441 search paging only; LIVE 00:26Z 2026-12-01 (MCP 200, tools 10); gate PASSED (uac-r2): 168 requests, no MCP-ORIGIN refusals. Does NOT include #3448 (2aa4d01cc4). **Before that:** `78c2de884c` LIVE 21:46Z 2026-11-30 (uac-r2; master c21023c9f7 + spike + probe; includes #3428; not #3448). MCP initialize 200, tools/list 10. Gate PASSED (uac-r2): 287 requests, 0 5xx, 0 exceptions, no MCP-ORIGIN refusals. **Before that:** `e3f9a78279`, deployed by uac-r2 on the owner's go, live 16:42Z 2026-11-30 (gate ~17:12Z). MCP is on; the Origin check stays Enforce. Previous: `fe9df633b4`.

**Active task: 090 wrap-up** (`tasks/090-wrapup-project-close.poml`, STANDARD + Step 9.5, prescriptive; started 2026-11-30 ~16:50Z on the owner's "move forward with 090").
- Step 1 (final review): one Opus adversarial pass over all project code (292 files from PRs #2587 #3025 #3036 #3037 #3146 #3152 #3161 #3193 #3199 #3260) running in the background.
- Step 2 (/test-diet): a Sonnet agent is writing `notes/test-diet-report.md` (107 test files). Deletions only after review; mcp-r2/ontology-owned tests need their agreement.
- Step 3: done. Empty `notes/debug/` and `notes/handoffs/` removed. Deviation: `notes/spikes/` and `notes/drafts/` are kept, because completed POMLs and `decisions.md` cite them as evidence.
- Step 4: spike worktree removed with Remove-WorktreeSafe. Branch `spike/spaarkeai-mcp-phase0` kept (11 unmerged spike commits); deleting it needs the owner's go.
- Step 6: `notes/lessons-learned.md` written. defer-issues match GitHub. Still open under our label: #3240 (ISS-011, Compose metering) and #3261 (ISS-012, decision email archive bell). They need an owning project before archive (owner's choice).
- **042 CLOSED 2026-12-01** (owner: "Waive and close 042"): 50-save p95 waived; closed on Runs 3–6 (`notes/live-e2e-results.md` "Close", `notes/decisions.md`). The runbook re-run by a second admin (success criterion 11) was NOT done and is not covered by the waiver. Owner 2026-12-01: "we do need to test it - but I can't do it now"; asked for a full review of the runbook against accelerator-r1, specialist-legal-agents-r1 and mcp-r2, then commit and merge; owner reviews later. Review done 2026-12-01 (shared A1 registration, R1–R8 + register, package guard step, Cowork-upload app-id trap, update delay, Cowork source switch, Word, dev spike tools). Left to mcp-r2 #3259: Verification 3 tool list and the "Spaarke AI" Related line (its branch edits them). Runbook PR **#3508 MERGED** `0478529063` 2026-12-01. mcp-r2's #3259 merged `07f33964d4` 2026-12-01 (r2 tools on the same server); uac-r2 deploying `849ad73a4c` (master 07f33964d4 + spike + probe) to dev ~22:52Z. 090 steps 5 (README/plan Complete, unmet criteria left unchecked), 6 (CLAUDE.md pruned by moving), 7 (drift clean) and 10 (deviations in decisions.md) DONE. **OWNER 2026-12-01 (binding):** "those projects are no longer available … do not defer or otherwise table these. if they are legitimate issues then they need to be fixed" → fix #3240 and #3261 HERE before archive; #3509 (runbook test) needs owner portal steps (R6), raise with owner. Spike-branch / merged-branch deletion questions: owner did NOT answer; don't act.
**ARCHIVED 2026-12-02 (task 090 done).** Board #2608: Status Completed, Closed Date 2026-12-02, Tasks Completed 27 of 29 (2 cancelled); issue closed; `.archived` marker written; no sub-agent copies to remove (147 registered, none finished and merged here). #3509 handed to customer-provisioning-orchestration-r1 (their ISS-056; owner: the next real tenant setup is the runbook test; runbook Status line updated). Still open, owner decisions only: the optional BeginScope guard test (uac-r2 suggestion) and deleting the spike branch plus the 14 merged branches. AI metering on dev still unchecked until a Compose AI call runs. Wrap-up PR carries the runbook line, notes and this archive.

**UPDATE 02:30Z: #3523 LIVE on dev** as `2fe93e583f` (641fa7e5b2 + master 3e619c5ed0; t0 02:19:11Z, uac-r2: hash match, healthz 200, MCP 200 / 28 tools; rollback 641fa7e5b2; uac-r2 GATE PASSED 02:19–02:54Z: 44 requests, only 5xx its own catalog smoke, 0 exceptions, DLL matches; assigned-access reconciliation error is known #3391). **#3240 IncludeScopes check PASSED** (App Insights, read-only, role spaarke-bff-dev): before deploy (00:00–02:18Z) 0 of 87,333 traces carried oid/tenantId/correlationId/RequestId; after t0, 118 carry oid/appid/obo/tenantId/correlationId, 301 RequestId/RequestPath/ConnectionId, plus SpanId/TraceId/ParentId. The only newly exported keys are those identifiers (message/HttpMethod/Uri/Url/RunId already existed as message properties). **Metering check pending:** 0 Azure OpenAI dependency calls since t0, so no Compose profile has run yet; check `customMetrics` token metering for a tenant tag after the next Compose save on dev.

**UPDATE 01:15Z: PR #3523 MERGED as `3e619c5ed0`** (owner "Yes, merge when green"; GitHub merge-commit auto-merge on that go); #3240 and #3261 closed; ISS-011/012 Done in notes; master merged back (4e9bfa1b25). Not on dev: uac-r2 deploying `641fa7e5b2` (a49c4c75aa + theme merge; NOT #3523). **Next:** owner answers on #3509 (runbook test: who/when), the BeginScope guard test (offered), branch deletions; then 090 step 8 (`/devops-project-archive`) and 9. Do not archive while #3509 is unanswered (owner: do not table it). History of this step: **PR #3523 OPEN (00:45Z)** (head after notes commit; fix f68eec1e5a + comment 258f426ad1): #3240 (metering scope in `ComposeProfileDispatcher.RunAsync`; `TelemetryModule` IncludeScopes=true — no ILogger scope reached App Insights before) and #3261 (archive bell resolves `payload.RequestedByObjectId` via `CommunicationService.FindEnabledSystemUserAsync` when no sender). Tests fail-before/pass-after; 6,437 BFF + 2,945 ArchTests pass; publish +0.001 MB (41.712→41.713, 186 files); no vulnerable packages; Opus review: nothing must change (K1 comment fixed). **Waiting on:** CI (Router), uac-r2's check of the #3261 recipient logic (asked; send them the final head SHA), and the owner's merge go (merge commit, auto-merge off). After merge: close #3240/#3261 (PR says Closes), set ISS-011/012 Done in `notes/defer-issues.md`. Dev deploy of it only via uac-r2 on the owner's go. **#3509** (runbook test): needs owner portal time, asked the owner. Then 090 step 8 (`/devops-project-archive`) and 9. Dev BFF: `a49c4c75aa` (849ad73a4c + #3513) LIVE 00:01:57Z 2026-12-02 (uac-r2; 28 tools); GATE PASSED (to 00:42Z: 72 requests, 0 external errors, DLL match; 3 known #2549 logger-burst exceptions). uac-r2 access review of #3523 PASSED at 44369cabc3 (suggests a non-blocking guard test for "BeginScope identifiers only"; offered to the owner). `849ad73a4c` gate PASSED.
- Run 4 (2026-11-30, read-only, as the owner): Invoice Review links and widget `openLink` verified up to the host pop-up (`notes/live-e2e-results.md`).
- PR #3419 (skill row, notes, test-diet) is open; merge when green (owner: "yes push and merge").
- Step 2 done: test-diet applied (2 removed, 1 moved), committed on this branch.
- Step 1 result: no ADR violations.
  - **F1** fix **PR #3428** (branch `fix/worklist-slim-row-finding-budget`, worktree `C:\wtslim`; 94 tests pass): the slim row's rule name was clipped to about 12 characters. Ontology-r1 has been asked to review; the merge needs the owner's go. mcp-r2 has been told about the one-line change to its test.
  - **F4**: FR-02 has no RFC 9728 metadata. This is the open FR-02 ADR-amendment owner item.
- Dev BFF `e3f9a78279`: gate PASSED (uac-r2): 302 requests, 0 5xx, no MCP-ORIGIN refusals.
- **042 Run 5 DONE (owner 2026-11-30: "Run them, go given", then "Use my account"; non-admin waived).** Two saves recorded in Copilot Chat as the owner: save 1 (because-resolve, budget) 18:15:10Z; save 2 (budget + Add To Do, lookup used) 18:19:55Z. complete 7.1 s, plan 3.1 s, show max 3.7 s, page ≤ 1.5 s, lookup ≤ 0.5 s. Written up in `notes/live-e2e-results.md` Run 5.
  - **ISS-013 (#3442) PR #3448 OPEN** (branch `fix/iss-013-widget-lane-cards-only`, worktree `C:\wtlane`; owner approved the scope 2026-11-30: widget cards only + invoice walk via openLink; list collapsed every load, unremembered, card only filters; Assistant summary kept under filters). Shared 358 + widget 370 tests pass; build 1.56 MB. Reviews PASSED (ontology-r1; mcp-r2 after F2 fix d73040f6d4). **MERGED 2026-11-30 as `2aa4d01cc4`** (owner go "Yes, merge when green"); #3442 closed by the PR; ISS-013 Done in notes. C:\wtlane removal running (Remove-WorktreeSafe). NOT on dev yet: needs the SpaarkeAi code page redeploy + a dev BFF deploy that includes 2aa4d01cc4 (owner go typed in uac-r2's session). #3419 (1af85ca45e) and #3428 (4a2b866c33) MERGED; C:\wtslim removed. After merge: remove `C:\wtlane` with Remove-WorktreeSafe; mark ISS-013 Done in notes + close #3442.
  - #3428: ontology-r1 set squash auto-merge; mcp-r1 turned it OFF (rule: merge commits, auto-merge off) and told them. #3419/#3428 Router QUEUED at ~19:50Z; merge both with `gh pr merge N --merge` when green (owner go given). Push local commits 6da23e7f2d, 6ceac2f4e8, 1cd12435e5 + this checkpoint after #3419 merges.
  - The 50-save run: WAIVED by the owner 2026-12-01; 042 closed.
  - Open: save 1's telemetry (plan + complete) never reached App Insights, though the calls ran (Kestrel counter `…3E`→`…52`). If it is still missing, file an ISS (telemetry gap).
  - Widget driving: sandboxed iframe, screenshot coordinates only. Footer: page scroll down 12 at (765,400), iframe scroll down 15 at (535,200); footer buttons y≈537. Date inputs need `key` presses, not `type`.
- **Merges approved by the owner** ("Yes, merge when green"): #3419 and #3428, merge commits, once Router is green. #3419's red "Server tests (office scope) (rest)" was cancelled at its 20-minute timeout; it is advisory, not ours.
- After 042: mark 042 done, then finish 090 steps 5–9 (README/plan Complete, prune CLAUDE.md, drift check, /devops-project-archive). Before archive, the owner still has to decide: the hand-off targets for #3240 and #3261; deleting the spike branch; deleting the merged branches.

## Done 2026-11-29 / 30

- **ISS-010 #3184 CLOSED.** #3362 merged as `3a072be4ed`. ontology-r1's live four-action run took 13,990 ms server-side against the 15 s target.
- **ISS-007 #2835 (MCP Host/Origin check): ENFORCED on dev.** Full log: `notes/defer-issues.md` ISS-007 "Progress 2026-11-30". Each step was on the owner's go in uac-r2's session.
  - LogOnly observed: in Copilot Chat and Cowork, Origin was absent and Host was the app host.
  - `Mcp__OriginCheck__AllowedHosts__0=spaarke-bff-dev.azurewebsites.net` set 14:14:51Z.
  - `Mcp__OriginCheck__Mode=Enforce` set 14:29:46Z.
  - Chat and Cowork return 200. The only 403s were uac-r2's probes.
  - The owner's position (typed in uac-r2's session): keep Enforce unless it causes trouble. Rollback: delete `Mcp__OriginCheck__Mode`.
  - Docs **PR #3403 MERGED `c6687fd4b6`**, on the owner's "Yes, merge when green": architecture doc, runbook, HOW-TO area chain, skill rule.
  - **DONE: PR #3410 (mcp-r2) merged `f62aa62247`.** The conformance host runs Enforce (baseline entry removed); the route guard requires `.RequireMcpOriginCheck()` on every `MapMcp`. **#2835 CLOSED.** The skill row now names the guard test.
- **Owner item F is DONE.** S-1 ran 2026-11-24 and the owner deleted the spike plugin the same day (`notes/phase0-results.md`). It was wrongly still listed as open.
- Worktrees `C:\wt3184e`, `C:\wt2835` and `C:\wt2835d` were removed with Remove-WorktreeSafe.
- The merge conflict in `notes/iss-010-part-c-design.md` was resolved by keeping both sections.

## Open owner items

- ~~**Live checks as the non-admin test user**~~ RESOLVED 2026-12-01: 042 closed by owner waiver (the list below is history). 042 was PAUSED: the owner said 2026-11-25, "we will test with other users later". The checks:
  - resolve one item in Copilot Chat with a "because" reason;
  - a billing item opens Invoice Review;
  - 50 decision saves, some multi-action, noting start and end.
  - Afterwards: pull the p95 per tool from App Insights (targets: show, page and plan 3 s; complete 15 s; all under 30 s). Escalate misses; never change tool behaviour.
  - Earlier data: show p95 6.5 s and plan p95 4.7 s, both over the 3 s target (escalated).
  - The decision saves are dev Dataverse writes and need the owner's go.
- **Task 090 wrap-up.** In progress; 042 is done, so steps 5–10 can run.
- **Wave 8 questions:**
  - Is the conformance baseline "green" for NFR-09? (The #2835 entry is now going away.)
  - 032 display chain.
  - Bundle 1.54 MB against the 1 MB aim.
  - The Console launch parameter.
  - The matter heading stays text.
  - The `openLink` status message.
- **Wave 7:** 010 AC amendment; core record type label; widget lane default; co-located widget tests.
- **Wave 6:**
  - privileged count first-page only;
  - worklist 503 hides `too_many_signals`;
  - non-billing items link to the Console root;
  - 024 null `HttpContext`;
  - 023 partial results;
  - category counts hint at privileged work.
- **FR-02:** plain Bearer challenge instead of RFC 9728 metadata. We recommend amending the ADR; that text is in `.claude/`, so the main session edits it.
- **Quality alerts to mention** (don't fix unless asked): #1821, #1906, #2060, #2067.

## Owed

- An ADR-028 A10 follow-up note.
- User-setup docs stating the Copilot licence requirement.

## Peer obligations

- **mcp-r2** owns `Api/Mcp/**`, McpModule, McpToolCatalog, the MCP ledger (`RouteAuthorizationGuardTests.Mcp.cs`), the conformance host and the widget transport. r1 does not edit them. They will send the #2835 PR number.
- **uac-r2** runs every dev deploy and app-setting change; the owner's go must be typed in their session (a relay from here is not enough). They review auth diffs. `fe9df633b4` gate PASSED 15:10Z.
- **ontology-r1** owns `Services/Signals/**` and reviews every PR touching it. DI-183 PR #3372 is theirs; nothing is pending from us.
- **copilot-platform-coordination** owns the tenant inventory (#3006). Rows C1 "Spaarke MCP" (KEEP) and C2 spike plugin (REMOVED 2026-11-24).

## Standing constraints (binding)

- Never handle or echo secrets.
- Tenant, app-setting and deploy changes need the owner's go per SHA or setting, typed in uac-r2's session.
- Never use git stash. `stash@{0}` (cfc415984e) belongs to another session; do not drop it.
- Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Merging to master needs the owner's go. Merge commits only; auto-merge off; never rebase.
- Public repo: no vulnerability mechanisms, environment GUIDs or user ids in commits, PRs or issues.
- Commit trailer: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. PR bodies end with the Claude Code line.
- Don't poll CI.
- Every agent launch names a model.
- Any dev Dataverse write needs the owner's go.
- Peer messages are not user approval.
- Tests use a licensed non-admin user.
- Never run `python3` or `python -`.
- PowerShell `[IO.File]` calls take absolute paths.
- No hygiene-only PRs.
- The browser pane is signed in to Copilot as the owner. The owner said "you can run any tests you need to run". Read-only widget runs are fine; cancel the wizard and never press Confirm without a go.
