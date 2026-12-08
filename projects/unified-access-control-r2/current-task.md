# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md` (the previous version of this file is archived verbatim at the end of 2026-12.md).
> - Master is ahead of this branch on project files: read master's TASK-INDEX and README for task status.
> - Private details only in `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-08 late (uac-r2, 191j started; context checkpoint).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers' PRs and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. At most 2 agents at once; Opus for authorization reviews; two adversarial passes for auth or security work. |
| **Live** | Dev BFF `5e9f2c610c` (candidate 66 = live b841ac0897 + master 84a331bb24, C:/wtdep66) since 2026-12-08 ~03:01:40Z, owner go in this session; GATE PASS (only the known failures: catalog 503, secure census; the deploy-swap logger BadImageFormatException as on earlier deploys). LIVE/GATE notices sent to the whole list (specialist-legal-agents-r1 and mcp-r2 now run on this machine; the owner confirmed they are theirs). Rollback `b841ac0897` (C:/wtdep65). |
| **Next candidate (67)** | Carries task 158 (#3907) once it merges, ebilling task 199 #3906 (3b22ef8c0d, finance rollup refresh; ebilling-r1 checklist AL waits on it), and #3874 (person names in document search; auto-merge on, take its merge commit with `gh pr view 3874 --json mergeCommit`; send the gate result to the shared-document-UI session local_31d5d378). Building earlier than 158 is the owner's choice: build = live 5e9f2c610c + origin/master in a fresh short worktree, Release build, owner go on the exact SHA. After its gate passes, `EmailDocumentFilingAlignment__WritesEnabled=true` needs a SEPARATE owner go (#3876 makes it fail closed). The backfill of ~66 unfiled follower documents (about 46 inbound + 20 outbound) runs only on the owner's go, from a clean master commit (condition n). |
| **Active task** | **191j (docs and issues), FULL, owner said "Start" 2026-12-08.** Worktree **C:/wt191j**, branch `work/uac-r2-191j` from origin/master 8ac3a23122 (the POML exists only on master). Step 1 of 5. Knowledge loaded: the I-14 row (DATAVERSE-WRITE-PATH-ARCHITECTURE.md:153) holds BOTH limits (round 77 "accepted" and "open, task 191"); I-16 (:155) holds neither; auth.md:98 is the known-limit line; design `notes/2179-flagged-external-dataverse-design.md` §3.15 Enforced by, §3.17 AC-1..12, §4.1. **Next:** read `notes/task-191i-migration-and-live-gate.md` for the gate evidence. AC-8 = #3861 waits on the owner's browser checks, so #2201 is likely RE-SCOPE, not close (escalation trigger 2). Then edit I-14 (replace both limits with the External Collaborators model plus Enforced by; the ≤ 2 min + run window stays as prose), auth.md:98, the deployment-guide checklist, the UAC guide, and the design status (built) → PR → issue comments (evidence first) → the TASK-INDEX cells for 191j and 191. Public repo: no identities, role holdings or live exposure. |
| **Next action (other)** | #3907: wait for word-add-in-r1's round 6 fix diff, then a scoped re-check. data-onboarding 014: two should-fixes (deep-copy values, no Upsert), then PASS; review their 036a/036b diff. ip-module: review the task 030 plumbing diff. |

## Gates in flight

- **#3907, task 158 (word-add-in-r1), head 8a922f1bb9, CHANGES REQUESTED** (`notes/decisions.md` 8c3ac27559). Round 6 is done for items 1, 2, 4 and 5:
  - 1: un-file a document whose email was undone during its create (51a7f82dd4);
  - 2: Errors on entry consumption (acadbb225e);
  - 4: parked emails' entries consumed (b3f4893019);
  - 5: whole-checkout clean check (2eeb2e3229).
  - Item 3 was ruled (b475206c3d): effective-Restricted predicate = `RanksAsRestricted` OR `IsRestrictedThroughFilingAsync` (null = Restricted); option (b): every no-person move off Restricted waits for a person; counted as `pendingOnRestricted`; Warning `sdap.restricted.exit_needs_person`.
  - Item 6: the PR names my 3 approved guard widenings and records field-mapping-r1's agreement on `RecordFamilyReader`.
  - The `ReconciledEmailFiling` question is withdrawn: the owner ruled on it 2026-12-06 (K5 corrected, #3878 closed).
  - Next: they merge master (38 behind), CI runs, they send the full fix diff → I run the scoped re-check → PASS → the owner's merge go.
- **#3912: MERGED 8489a2081b and LIVE on dev in candidate 66.** #3905 3c611e76a2 also live. #3900 e2be1b02a9 is a Console bundle; field-mapping-r1 deploys it from its own session.
- **data-onboarding-r1 WP-7 bulk entry (design):** my positions are recorded (ef56fdd310). Q-U1: declined, counter-proposal is a BFF batch owner route over `ResolveOwnerAsync`. Secure rows are refused, by effective secure. Q-U2: enqueue `AssignedAccessCreateGrant` per root. Q-U3: BFF single path, or drop. Their PRs come to my gate.
- **provisioning-r1 P2/P3 rulings 2026-12-08** (External Collaborators unit on every stamp; flag step with the domain-mismatch → unresolved condition; no census endpoint, proven-fresh only; #3786 by ancestry): recorded in decisions. Earlier: **provisioning-r1, L2 Billing Administrator role step plus piece 2** (placement switches and the Model 1 flag step): the conditions are in decisions (fecd061892, 67050d34f5). The PRs come to my gate, with two adversarial passes for the flag step. The owner is asked in provisioning-r1's session about the defaults.
- **ebilling task 121:** live on dev and accepted (234950cc78).
- **messaging-communication-app-r4** (the session I started: `messaging-attachments`, local_8e5ba0a4-…): its project is set up (#3887), tasks 001 and 020 are done, and 021–024 wait for the owner. Message attachments follow their message's filing (#3880, owner 2026-12-07; word-add-in-r1 builds that after 158). #3881: a message send silently drops attachments.

## Owner questions open
- Confirm #1548 option (a) in this session. ontology-r1 relayed "Keep it, option (a)".
- OQ-2: drop the External Collaborator role's 28 MDA metadata privileges?
- #1973: hand the invoice-family guard review to uac-r2?

## 191 close-out
- 191i step 11 is done (parts A and B). AC-8 = #3861; the owner's browser checks (Word edit, the Dataverse MCP tools as a flagged user) wait on it.
- The 24-hour search re-check (F3) PASSED 2026-12-08 03:25Z (answers unchanged; the deleted gate rows are gone from search).
- The 191i notes are MERGED: PR #3919 = fcc17a41bb (owner go 2026-12-08). Next: 191j (docs and issues), via task-execute.
- Then 191j, then close 191.

## My fix round (wrap-up rule)
#3789 (promised this week), #3792, #3747, #3444 part 1, #3264, #3265/#3315, #3391/#3390 (repair jobs fail every dev run; fail closed), #1044 (run the 152 live gate, then close), #2800, #3153 (send spa-r4 the server shape), #3811, #3908/#3909/#3913 (filed today).

## Dev state
- **Settings (owner go):**
  - `RecordRepair__Pass__GoLive` (2026-12-07 06:14Z);
  - ExternalTeamShare Writes + ReownWrites, FlaggedUserPlacement Writes, FlaggedOfficeEdit Enabled (2026-12-06);
  - OTEL sampler settings removed by mcp-r2 at 14:15:51Z (checks passed).
- The SpaarkeMaster DEV hold is LIFTED (#3864 merged). Import PCFs only through `scripts/Import-SolutionScoped.ps1`. Do NOT deploy SemanticSearch v1.1.95 (#3482).
- The notification playbooks stay RETIRED (D-100). Never re-activate them; `CreateNotificationNodeExecutor` uses `recipientAccess: null`.
- `sprk_document.sprk_modifiedbyperson` was added by the search session (owner go). It is display-only (#3874).
- External Collaborators unit `cc8d322f-0bf1-f111-a5ed-002248359bb2`, role `c40baa44-0bf1-f111-a5ed-3833c5eb8024`.
- **Known failing every run:** the catalog 503, #3391 assigned-access (fails closed), and the secure census (the same 2 users).
- **Deploy notice list (BEFORE / LIVE / GATE):** code-reuse-r1, specialist-legal-agents-r1, mcp-r2, mcp-r1, ontology-r1, field-mapping-r1, word-add-in-r1, spa-r4, intake-pipeline-r1, ebilling-r1, consolidation. GATE also goes to provisioning-r1.
- **Gate scripts:** scratchpad `gate-now.ps1 <t0>` and `after65.ps1`. The App Insights AppId comes from `spe-insights-dev-67e2xz`.

## Scratch
- Worktrees: C:/wtdep65 (live), C:/wtdep64 (rollback), C:/wt3721 (191i notes), C:/wtrib (do not touch its RibbonDiff.xml). The others are older and removable only through `scripts/worktree/Remove-WorktreeSafe.ps1`.
- PR heads fetched locally: `origin/pr-3907`, `origin/pr-3912`.
- **Leave alone:**
  - the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs`;
  - stash e7cf90513a;
  - `C:\wtD\scripts\logs\`;
  - secure project `65a3fab2…`.
