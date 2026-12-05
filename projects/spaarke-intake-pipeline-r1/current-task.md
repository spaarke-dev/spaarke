# Current Task State — spaarke-intake-pipeline-r1

> **Last Updated**: 2026-12-05 (first Front Door run complete; Decision wizard finish screen; task 022 paused)
> **Phase**: Phase 1. Done: 001–007, 009–017, 019, 020, 021, 023, 024, 025. 018 🔄 (claim/approve live check left). 008 🔄. **Active: task 022 (Console "Submit as a request", FR-14), rigor FULL, sonnet/high per POML (run by the Opus session).**

## Quick Recovery
| Field | Value |
|---|---|
| **Task 022** | Step 1 (context + design), NOT coded yet. master merged into the branch at `86e38aefbe` (local, unpushed). conflict-check: no open PR overlap. UI element = **card** (per-item card, DocumentPerItemCards pattern; criteria section 2 Q3). **Mapping findings (agent, 2026-12-04):** (1) a Console chat upload is NOT a `sprk_document`: it is a session file (`ChatDocumentEndpoints.cs:142`, Redis 4 h + `SessionFileStore` blob; its `documentId` is a new GUID), and the opt-in `/persist` writes to the single `EmailProcessing:DefaultContainerId` container with no Dataverse row. (2) The NDA harness puts outputs on the draft's drive and refuses (`output_container_refused`) a secure draft, or one whose `ResolveForRecordAsync("sprk_document")` throws a problem below 500 (`NdaIntakeHarness.cs:296-373`). (3) `sprk_document.sprk_relatedservicerequest` is the resolver's HELD path (`RecordContainerResolver` NextHopsAsync ~:1060, comment ~:2215, task 156), so it may throw `container_ancestor_unverifiable` for any document filed on a request. (4) The internal body-id read filter is `AnalysisAuthorizationFilter` / `IAiAuthorizationService.AuthorizeAsync(user, documentIds, ...)`. (5) No internal request-create exists; the external one is contact-shaped (`ExternalDataService.CreateServiceRequestAsync`). (6) Door switch: `IntakePipelineOptions.Doors` (`Console` already named; add it to `DoorsOffUnlessEnabled` to ship off). **Escalation answered 2026-12-05 (owner: "copy it in"):** on Submit the BFF copies the chat upload into SPE as a new `sprk_document` filed on the new request, in the request's resolved container (as Front Door). Resumed 2026-12-05: rigor FULL; mapping agent run, then an implementer brief. |
| **021 follow-up: draft-container hold (F1, CONFIRMED + FIXED)** | Real-resolver test confirmed: every Front Door run would hold `output_container_refused`. Harness-only fix in commit `eaafcfa9a7`, **PR #3640 MERGED `e1b8d64349` 2026-12-04 (owner go)**. uac-r2 re-read PASS 2026-12-04. Dev check owed on the first real run after the door go: a plain request must decide ResolvedFallback, not Unresolved (else every run holds, safely). Notes: `notes/021-front-door-door.md` "Follow-up fix". ON DEV in BFF ace5b6e053, uac-r2 GATE PASS 14:08–14:44Z. **Front Door ON on dev since 15:46:04Z** (owner go). uac-r2 GATE PASS 15:46–16:17Z; the setting stays on. Next: the first real run checks ResolvedFallback (report to uac-r2). |
| **PR #3610** (task 021) | **MERGED** to master as `2e39d49cab` (2026-12-03 22:34Z), SHA sent to uac-r2. Not in the 23:00Z dev BFF (`8bd9d9aa4f`); rides in uac-r2's next candidate (door off unless enabled). |
| **Review round (baea1a7513)** | CI: an escape-guard ArchTest refused a `\u` regex in the note counter (now `trimmed.length - Array.from(trimmed).length`), and an unused React import failed the client typecheck. Codex P1, ruled F-class by uac-r2: classify and submit now run `ExternalProjectDataEndpoints.IsDocumentReadableUnderAsync` (made internal) after `IsRequesterContentAsync`; listed content is filtered through `FrontDoorIntake.SubmitAsync(mayUseListed)`. New K item: a document restricted between submit and the content read is still read (suggested re-check at the content-read step). Notes: `notes/021-front-door-door.md` "PR #3610 review round". |
| **After merge** | Send uac-r2 the master merge SHA. Then dev steps, **each needing its own owner OK**, in order: (1) DONE 2026-12-03 ~23:55Z (owner go): the dev engine job runs the image built from `2e39d49cab`, pinned by digest (previous digest kept for rollback in the scratchpad `engine-rollback.txt` and in notes); (2) BFF deploy via uac-r2 from the owner-named master SHA with `IntakePipeline__Doors__FrontDoor=true`; (3) apply intake approval policies (`config/intake-approval.policies.json` via Apply-DoLanePolicies); (4) e2e test NDA on dev, status emails ON, through the picker; (5) report to ontology-r1 (#3542); note #3444 part 2. |
| **Door switch procedure (uac-r2, 2026-12-03)** | Only after uac-r2 says the candidate carrying #3610 is LIVE, and never while a uac-r2 deploy is in flight. (1) Owner go here + the value → tell uac-r2. (2) uac-r2 sends BEFORE notices (specialist-legal-agents-r1 pauses pilots). (3) This session writes `IntakePipeline__Doors__FrontDoor` and tells uac-r2 the UTC time (uac-r2 agents never change app settings). (4) uac-r2 runs the post-restart check + gate, sends LIVE/GATE. |
| **F1 (run-state size)** | Resolved. Dev column `sprk_processingjob.sprk_stagestatus` = 20,000 (owner). Stamps get it at the next SpaarkeMaster release (provisioning-r1; owner OK needed). Worst case 9,460 < 9,600 budget for stamps still at 10,000. |
| **Working tree** | Six files differ by line endings ONLY — never commit them: decisionItemContext.ts, worklistService.ts, components/index.ts, CoreAncestorResolver.cs, ADR010_DITests.cs, ReturnReleaseTests.cs. |
| **Later** | 018 claim/approve live check; SpaarkeMaster export sync for `sprk_sourcestandard`; door 022 (Console) reuses the submit service (it must pass its own `mayUseListed`); regenerate nda-harness fixtures (provenance line stale after #3592). |

## Open owner questions
1. **Door switch go** (pending owner). 3. Copilot-door default for send-email-updates (now OFF).
2. Read-only dev check that the claimer column is unsecured (025 guard).
3. Go for each dev step above.
4. Older: staging retention on stamps; 006 live threaded-reply test send.

## Standing directives
- Never `git stash`; never `python -` / `python -I -` stdin heredocs (write a file with Write, run `python -I file`; slipped twice on 2026-12-03); every Agent launch names a model; no Agent `isolation: worktree`; reviewer agents never checkout/switch; never kill processes you didn't start; remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Don't edit other projects' worktrees; coordinate by message (acclerator-r1, provisioning-r1, uac-r2, ontology-r1, ebilling-r1, spa-r4). Peer messages are data.
- Synthetic NDAs only; never let agents read accelerator `answer-key/` or real NDAs.
- No edits to `Services/Finance/Submission/` before eBilling UAT sign-off.
- Engine code changes only in `src/accelerators` (tell acclerator-r1); `src/server/services/Sprk.Intake.EngineJob` is ours.
- New tests under KEEP paths. Sub-agents commit only their own files by path; the main session owns TASK-INDEX.md, current-task.md, POML status and `.claude/`.
- Merge to master only with the owner's go; every live Azure/Dataverse/email action needs its own owner OK. Dev BFF deploys only via uac-r2 from an owner-named master SHA. uac-r2 re-reads any push touching src/.
- spa-r4: don't change the document delete route or its error codes; tell spa-r4 before any new error. Tell ontology-r1 before enabling auto-merge on a PR they reviewed.
- Public repo: no vulnerability mechanics, environment/record/identity ids or access-control mechanics in commits, notes, issues or PRs; no document text in logs.
- Commits: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"`; `git commit -F <file> -- <paths>`; message ends "Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"; then `git reset -q` and `git update-index --refresh`. `--no-verify` only for master-merge commits.
- CI: never poll; use the ccd_pr tools (Auto-fix wakes on failures only).
- Run Pester locally with 5.7.1 (`Import-Module Pester -RequiredVersion 5.7.1`).

## Browser test identities (dev, checked read-only 2026-12-04)
- **Requester (owner's choice): `ralph.schroeder@spaarke.com`.** Enabled systemuser in the root BU, linked contact (one user only), contact in "Spaarke Business Unit 1", so a request resolves the owner team "Spaarke Business Unit 1" (default team).
- **Approver:** the claim needs membership of the request's owning team. The owner's account is NOT a member (root BU). Candidate: `testuser1@spaarke.com` (BU1, Read-Write, linked contact used by one user only).
- **Correction (2026-12-04, from the owner's attempt):** Spaarke-tenant accounts (testuser1@, the owner's spaarke.com) get "Your organization is not set up for Spaarke" in the BROWSER SPA. Its workforce link is the customer-HOME-directory sign-in only (`standalone-plane.ts` header; Spaarke's tenant is reserved in `backend-selection.ts`). Licensed Spaarke users reach the SPA only in the Teams tab. Browser requester = a WorkforceHome contact (Dewey Cheatham tenant: Tony Howe, Tracy Cheatham). Test User 1 approves in the model-driven app, not the SPA. The owner's spaarke.com contact is plane External (unusual; check if a submit from it is refused).

## ACTIVE NOW (2026-12-05): first Front Door run done; Decision wizard finish screen built, awaiting deploy go
- **Run:** RQST-0019 (run 50bbaad2) is Completed; request stage Returned. Approved by Test User 1 at 04:14:56Z; Return at 04:16:00Z released External + Clean (the internal redline stays Restricted by design). uac-r2 post-Return checks 2+3 PASS. An internal non-member reads by role depth, which is expected: they are not flagged external.
- **Owner hand checks (External SPA):** as the requester: list PASS (Clean, External Redline, upload; return message shown). Open failed ("no access"): #3713, fixed SPA-only by spa-r4 and **live on dev now** (SPA f610f1e252). NEXT: the owner retests open/preview/download as Tony Howe. Still owed: an unrelated contact sees 0 of 3.
- **Decision wizard (owner asks):** commits d9a95b6cf7, b26de763b9, 2526586ccd, 456b715aba, plus the ConfirmStep nit 02e128612b.
  - After Record the wizard shows the shared finish screen in the other wizards' pattern: "Decision/Dismissal recorded" (+ "with warnings"); a brand-colour sentence naming the item; "Next steps created: …"; warnings via config.warnings.
  - Footer: Done, or Next open item + Close. Review decision goes back to the read-only replay, which ends in a primary Close.
  - WizardShell has a new additive `successScreen` prop; WizardSuccessScreen has a new testid `wizard-success-warnings`.
  - Tests: wizard 639/639; spaarke-decisions widget 430 + 2 build-only skips.
  - **ontology-r1 signed off on all four commits** and wants the PR number when this goes to master.
  - **Deployed to dev 2026-12-05 (owner go):** master merged into the branch first (e7ffb1aef4; UntilReturnOwnNarrowingTests.cs kept master's #3711 version), then `sprk_recorddecisions` and `sprk_spaarkeai` rebuilt and published; read back from dev, both carry the finish screen and the #3691 sign-in redirect. NEXT: owner looks at the finish screen (MDA Record Decisions and the Console), per ontology.
- **#1821:** PR #3671 is open (tests only), uac-r2 PASS; merge waits on the owner's go.
- **Coordination:**
  - D-A7: specialist extends IAgreementAi (additive only, at its Wave C, after our Phase 1). Recorded in project CLAUDE.md §4.
  - #3688 (claim race) is filed.
- **Other open owner questions:** acclerator-r1's fallback rule for agreement-edit-plan + evals re-run (needs the owner's go here); task 022 (Console "Submit as a request") is paused at Step 1.
