# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md` (the previous version of this file is archived verbatim at the end of 2026-12.md).
> - Master is ahead of this branch on project files: read master's TASK-INDEX and README for task status.
> - Private details only in `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-09 ~04:00Z (uac-r2, checkpoint before the machine restart).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers' PRs and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. At most 2 agents at once; Opus for authorization reviews; two adversarial passes for auth or security work. |
| **Live** | Dev BFF `87838be08e` (candidate 69 = live 4db44d0870 + master e5c2fe84e9, C:/wtdep69). Carries #3958 and #3915. Owner go in this session ("Yes, deploy 87838be08e"). Deploy started at T0 01:14Z; done and GATE PASS at ~01:45Z. 4 critical files hash-verified. 0 5xx; known failures only: the secure census, #3391 assigned-access, and #3955 on sprk_ipfamily/sprk_ipright. No logger errors in the swap window. LIVE and GATE notices sent to the list, plus bff-performance-r1 (new) and provisioning-r1. Rollback `4db44d0870` (C:/wtdep68). |
| **Next candidate (70)** | Not built. It will be live 87838be08e + master. Build only on the owner's go; deploying is a separate go on the exact SHA. Edge precondition: every new lineage, family or regarding column is live on dev; an onboarding build also waits for their "DEV schema live" message. The ACME hold on onboarding's import-batch edge stands. `EmailDocumentFilingAlignment__WritesEnabled=true` needs a SEPARATE owner go; the ~66-document backfill runs only on the owner's go. |
| **Active task** | **191 CLOSED: 191j docs PR #3939 MERGED 616e73475f (2026-12-08, owner go).** Formerly 191j (branch `work/uac-r2-191j`, C:/wt191j). It covers I-14, I-16, auth.md, the deployment guide §7.7 checklist (steps 0–9), the UAC guide, design status built, and TASK-INDEX/POMLs for 191 and 191b–j done. #3836 and #3861 are named as open defects. **Closed with evidence:** #2201, #2369, #2189. **Closed on the owner go 2026-12-08:** #2179, #1864, #2125 (formerly held because the gate differs from the design in #3836 (an out-of-product per-user share on an unchanged hidden row waits for the hourly sweep) and #3861 (AC-8). The drafted comments are in the scratchpad `c191/2179.md`, `1864.md`, `2125.md`; add a #3836 line before posting. **Next:** #3939 merge (owner go); #3836 and #3861 are open follow-ups. |
| **Next action (other)** | **Resume here after the machine restart (2026-12-09 ~04:00Z).** No agents or background commands are running. All code is committed and pushed.<br>1. **bff-performance task 032 review (OPEN, not yet answered).** Up to 3 wizard document chains run at once under one parent; commit 5a8391c808 on branch worktree-agent-ad8fe574cead7c11e; notes `projects/bff-performance-r1/notes/task-032-notes.md`. Questions: (a) do concurrent post-create steps (owner decision, sharee mirror, membership event) under one secure parent need serialising? (b) is a cap of 3 OK? Findings so far: the membership event is a fire-and-forget Service Bus publish, off by default (no race). The grep found no lazy get-or-create container on the upload path (only the admin CreateContainerForConfigAsync). STILL CHECK: whether the sharee mirror or I-1/I-16 write anything on the PARENT or its container (read-modify-write), and whether the upload resolves an existing container only. Then reply to bff-performance-r1.<br>2. **#3979 (#3955 fix)**, head 3248d9af26: one Opus pass says ship; its finding 2 is fixed (empty metadata = failure, +test, 143/0). CI pending (Actions billing may block it). Merge needs the owner's go; dev only via candidate 70.<br>3. **File a NEW issue** (from the #3979 review, finding 1): RecordContainerResolver.cs ~2719-2739 / ~2801-2842 queries `sprk_containerid` on every secure table, so it faults on sprk_ipfamily/sprk_ipright. On dev: 255 faults in 2 days since 2026-12-08 17:05Z, mostly background jobs, plus 1 inside `POST /api/communications/send` (still 200). Risk: Office edit-open gets no grant; the container document filter returns 500 (it catches only SdapProblemException). Fix: one "secure tables that own a container" answer in SecurableEntityRegistry, used by the resolver and the sync. Ask the owner whether to fix it here.<br>4. **Peers:**<br>• #3973 APPROVED (conditions verified at 4223aeb01a); merge is the owner's go in provisioning-r1. ISS-082 #3978 filed.<br>• data-onboarding 036a/b APPROVED (A–E pass). 036c must also check the approval Decision Record's decision type (a rejection record must not approve). ACME hold stands.<br>• provisioning ACME: (b), (c) and (d) passed (0 unknown access; no IP tables; both settings unset). (a) the edge-column probe runs after the 1.3.8.0 import, before the BFF move.<br>• Also waiting on: messaging task 005 diff; word-add-in 155 PR; bff-performance 010/033; specialist 030; provisioning ISS-080.<br>5. **Owner to delete** the empty folder `C:/wtrv036` (a safety check blocked my rmdir). |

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
- The SpaarkeMaster DEV hold is LIFTED (#3864 merged). Import PCFs only through `scripts/Import-SolutionScoped.ps1`.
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
