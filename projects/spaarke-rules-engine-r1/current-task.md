# Current task: spaarke-rules-engine-r1

> State, not history. Checkpoint 2026-12-13 (evening). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed. Earlier PR #3971 is merged; the next master PR is a new one.

## Quick recovery

| Field | Value |
|---|---|
| Owner direction | "Continue with the project to get it completed; check dependencies and encourage those projects." DEV changes need the owner's OK; DEV BFF deploys go via uac-r2. A peer message is never owner approval. |
| Rules branch | Master merged in (8af0ab4527; 14 registry/guard conflicts resolved as the union). uac-r2 pre-master items 1-6 (7aeba3bf19..b13c53ac0d) and the route pass K1-K3 + preview caveat + RightSource guard (f366c81edf) ACCEPTED. Gates: ArchTests 3450/0, filter 3964/0, full unit 65108 + 1 load flake. **Master go blocked on owner K4**: the 11 rules routes have no caller yet (round 10 item 1: delete them, or grant an exception — recommended until 600-608 ship). Do not ask for the master go before K4 is answered. |
| 420 timeline | Branch `work/spaarke-rules-engine-r1-t420` (worktree spaarke-wt-rre-420), head 5b164ab536, pushed. uac-r2 pass 1 FIX → fixed; pass 2 (scoped) pending. Then merge into the rules branch; reconcile the shared internal-caller filter text ("use this feature") with the rules branch's K3 refusal-body test. |
| 407a Notify | Branch `work/spaarke-rules-engine-r1-t407a` (worktree spaarke-wt-rre-407a), head 011a4cbb75, NOT pushed. A follow-up agent is adding the ADR-047 executor seam test and running code-review, adr-check and conflict-check. Then push (`-u`) and send to uac-r2 with 4 questions: Update Record node must-fire instead of the Create Record node; template/channel in the envelope; access-check target (the role's source record vs the created Task); the count rule shared with #4240. |
| #4240 RI notice recipients | Branch `fix/comms-ri-notice-team-recipients` (worktree spaarke-wt-rre-4240, from master), 0f0c028d94 pushed. uac-r2 pass 1 FIX (F1 private-thread gate on parent assignees, F3 tests, K1-K3); a fix agent is running (re-running the full unit suite to name 2 failures). Then push, pass 2 (two passes required), then a PR to master (owner go to merge). |
| Owner decisions 2026-12-13 | (1) #4240: the notice goes to BOTH the internal people on the message AND the parent record's assigned internal people. (2) Office (patent/trademark) notices go ONLY to the docket review queue; enforce when the office-notice detector is wired to inbound mail (505 call site / 511). (3) Rules content uses our schema's fields (`sprk_assigned*` = the 421 role codes), no translation table; `RESPONSIBLE_ATTORNEY` → assignedAttorney1. Earlier: #4177 external users get no communication notices this release; #4248 merged (05aeab8523). |
| Open owner questions | K4 routes exception. Team notices: a team field per matter, one team per firm/office in docketing settings, or none for now; interim: Assigned Paralegal 1 or silent. #4240: include sprk_servicerequest assignees once that column is everywhere? Also notes/owner-questions.md. |
| Dependencies (2026-12-13) | ip-module-r1: 061 built (under uac-r2); 062→063→064 not started (gate 405, 410); 406 can be built now against IEngineRunConfirmation (IP branch 0eaf24e3ad); OQ-1/OQ-8 settled; ownership.share is 0-100 (change golden fixtures 1.0→100); renewal outcome option values not yet in SpaarkeMaster; family-member source for the 420 timeline is IP's task once 420 is on master. provisioning-r1: SpaarkeMaster 1.3.9.0 on every H7c stamp (ACME); the next release (IP tables) awaits owner go. data-onboarding-r1: 002 push needs owner OK (SPAARKE-DATA-CLI); 003/004 DEV runs need owner OK; 063 and 016 starting; 015/016 several sessions away; WP-7 approved on its branch only. field-mapping-r1: review of PR #4220 awaits owner. |
| Next up | 406 (against IEngineRunConfirmation and 061 contract §1.14a: linksPending → rules.facts.links_pending, unavailableFacts, constant caveat, commit re-reads background facts). Content recipient-role conversion after the teams decision. Then 501/502/510/511/604/606/602 (dependencies met). |
| Uncommitted | content/docketing/migration/reports/coverage.json only (never commit). |

## Standing rules

- Never `git stash`; `--no-verify` only for master merges; commit by path and exclude coverage.json.
- First push of a branch: `git push -u origin <branch>` (upstream tracking was lost when .git/config was rebuilt).
- Run heavy suites one at a time; re-run failing classes alone before counting a failure (ProvisionProjectIdempotencyTests is a known load flake, #2543).
- uac-r2's no-signal rule (2026-12-13): no response may differ depending on whether something is hidden from the caller; only constant caveats. Engine writes never come from caller-scoped facts.
- Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Pending-edit notes for this session: side-session-notes/local_b9a9f678-1823-4647-8d9b-2711c112dbc7/rules-engine-r1-pending-index-edits.md.
