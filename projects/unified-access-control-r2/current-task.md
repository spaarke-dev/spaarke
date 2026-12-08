# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md` (the previous version of this file is archived verbatim at the end of 2026-12.md).
> - Master is ahead of this branch on project files: read master's TASK-INDEX and README for task status.
> - Private details only in `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-08 late (uac-r2, #3939 MERGED 616e73475f; task 191 closed).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers' PRs and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. At most 2 agents at once; Opus for authorization reviews; two adversarial passes for auth or security work. |
| **Live** | Dev BFF `5e9f2c610c` (candidate 66 = live b841ac0897 + master 84a331bb24, C:/wtdep66) since 2026-12-08 ~03:01:40Z, owner go in this session; GATE PASS (only the known failures: catalog 503, secure census; the deploy-swap logger BadImageFormatException as on earlier deploys). LIVE/GATE notices sent to the whole list (specialist-legal-agents-r1 and mcp-r2 now run on this machine; the owner confirmed they are theirs). Rollback `b841ac0897` (C:/wtdep65). |
| **Next candidate (67)** | BUILT: 875882bc14 = live 5e9f2c610c + master 20dc923205, C:/wtdep67, Release build 0 errors. WAITING for the owner go on that exact SHA. #3907 = 77481bba14, #3942 = 20dc923205. Carries task 158 (#3907), #3942 (ebilling Rule 4; APPROVED bd43ddd1e9, auto-merge set in ebilling-r1 on their owner go; they send the master SHA), ebilling task 199 #3906 (3b22ef8c0d, finance rollup refresh; ebilling-r1 checklist AL waits on it), and #3874 (person names in document search; auto-merge on, take its merge commit with `gh pr view 3874 --json mergeCommit`; send the gate result to the shared-document-UI session local_31d5d378). Building earlier than 158 is the owner's choice: build = live 5e9f2c610c + origin/master in a fresh short worktree, Release build, owner go on the exact SHA. After its gate passes, `EmailDocumentFilingAlignment__WritesEnabled=true` needs a SEPARATE owner go (#3876 makes it fail closed). The backfill of ~66 unfiled follower documents (about 46 inbound + 20 outbound) runs only on the owner's go, from a clean master commit (condition n). |
| **Active task** | **191 CLOSED: 191j docs PR #3939 MERGED 616e73475f (2026-12-08, owner go).** Formerly 191j (branch `work/uac-r2-191j`, C:/wt191j). It covers I-14, I-16, auth.md, the deployment guide §7.7 checklist (steps 0–9), the UAC guide, design status built, and TASK-INDEX/POMLs for 191 and 191b–j done. #3836 and #3861 are named as open defects. **Closed with evidence:** #2201, #2369, #2189. **Closed on the owner go 2026-12-08:** #2179, #1864, #2125 (formerly held because the gate differs from the design in #3836 (an out-of-product per-user share on an unchanged hidden row waits for the hourly sweep) and #3861 (AC-8). The drafted comments are in the scratchpad `c191/2179.md`, `1864.md`, `2125.md`; add a #3836 line before posting. **Next:** #3939 merge (owner go); #3836 and #3861 are open follow-ups. |
| **Next action (other)** | Review #3942 (ebilling Rule 4, e5d7db0736; resolver move requested). Candidate 67 = master after #3907 merges (#3857 NDA re-pin aboard: send intake-pipeline-r1 the LIVE/GATE UTC time). #3907 APPROVED at 2d8648f0f0; word-add-in-r1 merges on green (owner go given there) and sends the merge SHA → candidate 67. data-onboarding: 021 round 2 Pester re-check (their latest commits; ApplyDecision CopyValue nit done) and the 036a/036b diff when sent; 099b F4 assertion text to rule on. ip-module: task 030 plumbing diff. provisioning-r1 P2 (unit/role in H7b, H11b flag step with the switches gated on verified marker field security) comes to my gate. ebilling Rule 4 (#3935) PR comes to my gate. |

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
