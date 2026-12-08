# Current Task State - spaarke-legal-ai-accelerator-r1 (release candidate RC1)

> **Last Updated**: 2026-12-08 ~13:40Z (checkpoint; Claude Desktop session `acclerator-r1`)
> **Branch**: `work/spaarke-legal-ai-accelerator-r1` · **Worktree**: `C:\code_files\spaarke-wt-spaarke-legal-ai-accelerator-r1` · **PR**: #2528 (draft, unmerged)
> Earlier checkpoints verbatim: `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md` (the full previous file, incl. D-A13 task history, is appended there). Narrative: `git log`.
> Worktree memory (`~/.claude/projects/c--code-files-spaarke-wt-spaarke-legal-ai-accelerator-r1/memory/`) is NOT auto-loaded; read it at start.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Plan** | `notes/release-rc1-plan-2026-12-06.md`. Owner 2026-12-06: **no /design-to-spec or pipeline** (B4 replaced); finish the package, clean the code, install in our environment, UAT. GPT/Claude comparison deferred. Clause text + one-sided baselines researched and written at **Fable** level, no approval caveats in files (owner reviews during UAT). |
| **Lane 1: release PRs (D7-1 order)** | Steps 1–3 MERGED: #3839 (64404e02), #3855 (60a29206), intake #3857 (07807aec, 2026-12-08: key + BFF pin → Mutual v1.3). All synced into the work branch (eccd9e4235, 41dbc82eae, e6db6e98fa); engines 260, build 181 OK. **Notice 2 sent 2026-12-08** (intake, consolidation, claude-r2; specialist asked for B) — see `notes/shared-change-notice-rc1-2026-12-06.md` "Notice 2". **Waiting on owner go for:** (A) step 4 PR deleting `positions/Spaarke NDA – Mutual v1.2.md` + `StandardKeyFormTests.PATH` → v1.3 + drop v1.2 entries in `test_release_gates.py:559` and `test_playbook_model_language.py:338` + `sources.md` → v1.3; (A) waits until intake says v1.3 is live on dev (intake E1); (B) can go first: a PR widening `core/schemas/edit-plan.schema.json` AND the BFF copy `src/server/api/Sprk.Bff.Api/Services/Ai/PublicContracts/Standards/edit-plan.schema.json` in ONE commit (contract test `EmbeddedEditPlanSchema_IsTheAcceleratorsSchema` compares them; run it + ArchTests on the branch; intake reviews; specialist agreed), `review_basis.side` to the 10 sides of `legal-playbook.schema.json` + a release-gate test keeping the two enums equal (specialist contracts-r2 task 010 omits `side` until then; tell specialist when the PR opens). Each: own worktree off master, PR, owner merge go, then sync into the work branch. **(B) PR #3945 OPEN 2026-12-08** (branch `feat/accelerator-edit-plan-sides`, worktree `C:\code_files\spaarke-wt-accelerator-edit-plan-sides`, head 47fad2fb1e; contract 19/19, ArchTests 3093, engines 260, build 182); intake APPROVED (both schema files byte-identical, blob 7f1585316e); owner said "Yes, merge when green" 2026-12-08, squash auto-merge QUEUED; after merge sync into work branch + tell specialist. **(C) next, agreed with specialist + intake:** move `build/render_word_playbook.py` → `core/engines/` (stdlib + python-docx only) with `main()`: `PLAYBOOK.json CATALOGUE.json --out OUT.docx [--topic-ids none|instructions|topic] [--preface PREFACE.json] [--check]`, exit 0/2/3; build imports follow; its tests move to core/engines/tests; lands alone before specialist's export-playbook op (which adds pinned python-docx to the image); notice + owner go first. Positions schema `core/schemas/agent-positions.schema.json`: location agreed; owner ruled 2026-12-08 "We add it (exception)": specialist owns that one file (their af3ec513b2); we review its PRs. Specialist's joined-position ratchet counts our NDA playbooks: Mutual v1.3 11, Receiving 10, Disclosing 12 (FR-12 content fix would be ours, unscheduled; they re-baseline when v1.2 is deleted). Not scheduled: specialist asks us to fix 66 joined seed positions (FR-12) and doc-check engines (024) — raise with owner. Remove worktrees `spaarke-wt-accelerator-release-cleanup` and `spaarke-wt-accelerator-edit-plan-sides` (after #3945 merges) and `spaarke-wt-accelerator-nda-v13` with `scripts/worktree/Remove-WorktreeSafe.ps1`. |
| **Lane 2: clause text** | DONE: research note `notes/nda-research/nda-clause-research-2026-12.md`; playbooks shipped in #3855. Research §7 new topics listed only, not added. |
| **Lane 3: environment** | OneDrive junk DELETED 2026-12-06 (archive folder, 15 Cowork task folders, test outputs, Copilot test files). 11 merged local branches deleted. Specialist asked (owner go) to run its task 031 now (G1/G2/G5/PAT test plugins+agents, spike tools) and turn Legal for Cowork off for demo@; awaiting its reply. Owner's own clicks: plan note §4.3. |
| **Then** | After step 4: build RC1 from master; R4 register row to consolidation BEFORE any tenant upload (plugin app id `622bf89e-…`); delete current OneDrive `Documents/Cowork/Skills` + `Playbooks` + test kit; owner installs from the zip (P1); proof pass P2–P9 (plan §3) with Spaarke MCP OFF. |
| **Uncommitted** | None of ours. Never commit the owner's untracked `notes/copilot v claude nda comparison/`. |

## Open owner questions
1. Approving attorney name (OD-22) — owner: the review process runs during UAT; no caveats in files.
2. Tenant clicks in plan note §4.3 (D4 delete, D2/D3 re-paste + sharing, P1b Word probe, Word saved playbooks, Cowork custom instruction, Cowork project `NDA Review-cd425d15`).
3. WP-7 (Word probe) still open on PR #3266; Word edition deferred, so the probe may just be removed.
4. User guide draft `notes/user-guide-draft.md`: owner will review.
5. AcmeCompany `Legal Knowledge` library: left alone (may serve ACME demo) unless owner says.

## D7 — standalone edition single-sourcing (owner 2026-12-04)
- D7-1: the BFF embeds a byte-identical COPY of `Spaarke NDA – Mutual v1.2.md` (KEEP-path contract test). **v1.3 move agreed with intake (2026-12-06):** 1 cleanup PR → 2 content PR keeping v1.2 → 3 intake's BFF PR (owner decided 2026-12-06 in intake's session: "yes ensure all resources are aligned"; tell intake when step 2 merges) → 4 we delete v1.2. **Refined (consolidation D7-1 guard PR #3851, blocking):** content PR declares `standard: { source: … }` in `practices/nda/accelerator.yaml` pointing at **v1.2** and makes every accelerator reference (skill baselines, playbooks, build tests) follow the key; intake's step-3 PR flips the key to v1.3 + BFF pin in ONE commit (**intake agreed**). **Guard condition for step 2:** `accelerator.yaml` must NOT mention the v1.3 file anywhere (not in `playbooks:`, not in a comment with its path); Receiving/Disclosing may be referenced. Whichever of #3839/#3851 merges second clears #3851's 4 KnownDrift lines. Steps 2+3 merge **back to back** (intake prepares step 3 off our content branch); the content PR adds ONE declaration of the shipped standard in `practices/nda/accelerator.yaml` (replacing the hard-coded path in `build_package.py:82,95`) that the build and the provenance line read, and consolidation's D7-1 check compares against it; no UAT build from master between the two merges. When the content PR opens, send intake the topic-id diff (Mutual v1.3: same 24 ids; Receiving omits 4). **Known difference:** server mutual-only for R1 (no "our side" input), the accelerator is side-aware. Details: `notes/shared-change-notice-rc1-2026-12-06.md`.
- D7-2 engines: `src/accelerators` is the source; intake builds from it. Message intake-pipeline-r1 before changing the engine CLI contract (RC1 cleanup changed none; `playbook_parse.py --check-plan` is additive).
- D7-3/D7-4 (positions schema, review rules vs server `agreement-edit-plan`): consolidation BUILDS the drift checks, not us.
- Disclaimers REJECTED by owner (2026-12-04): "we do not need/want to constantly provide disclaimers. the user knows they are using an AI tool".

## Related sessions
- **Spaarke AI platform consolidation (r1)** `local_eb6b8a72-956c-4807-9ba2-543f707c39e9`: register `projects/spaarke-ai-platform-consolidation-r1/coordination/tenant-inventory.md` (on master). Send a row BEFORE any tenant upload; report uploads/removals.
- **specialist-legal-agents-r1** `local_a9bd8869-8fbe-4021-83c7-34a6b6c46123`: findings on Copilot/Cowork/Word/NDA; task 031 clean-up requested 2026-12-06.
- **intake-pipeline-r1**: engine CLI contract. **accelerator-claude-r2**: separate project, same D7 rules.

## Standing directives (owner) — keep until revoked
- **Cross-project alignment** (owner 2026-12-06): "it is important that there is coordination between the AI related projects so that any shared files OR shared processes are aligned and consistent." Before any PR changes a shared file or process (D7 items: NDA standard, engines, positions schema/topic ids, review rules, package rules), send a shared-change notice to every consumer + consolidation and land in an agreed order. Current notice: `notes/shared-change-notice-rc1-2026-12-06.md`.
- Never commit secrets. Keep the Corteva NDA and the real RPX/Helios NDA out of the repo. Never upload `answer-key/`.
- Never run python in Bash; use `C:\Python313\python.exe -B` from PowerShell. No bare `git stash`.
- Sub-agents can't write `.claude/`. Every Agent launch states a model. Reviewer agents never checkout in our worktree.
- Skills and scripts embed no secrets and make no LLM or network calls.
- Claude never types passwords and never sends email; choose "No email" on Cowork cards.
- Leave the owner's tabs alone. Ask before T-04 (share). Tenant items are the owner's clicks.
- **Obsolete test material is DELETED, not archived** (owner 2026-12-06; OneDrive deletes go to the recycle bin). Current test files live only where the package puts them.
- Run NDA, agreement and Legal Hold review tests with **Spaarke MCP off** unless the test is about the MCP; restore it ON afterwards.
- No Copilot Tuning. Declarative (Agent Builder) agents only in the advanced tier; base tier is files only. Skills first: agents review in chat only, never redlines.
- The Office add-in for redlining is out of scope; don't raise it.
- D-A13: Legal for Cowork OFF for Spaarke users; no skill/doc names a Legal for Cowork skill (`description-handoff` lint).
- Skill names: `spaarke-` prefix (`name-prefix` lint). Terminology changes originate in ontology §3.
- `src/accelerators` changes go to master by their own PR, then sync here by copying the PR's files from the merge commit (copy only if the branch copy equals master's pre-PR copy); NO full master merge. `--no-verify` only on master-merge commits.
- Commit hook needs prettier: prepend `C:\code_files\spaarke-wt-spaarke-legal-ai-accelerator-r1\node_modules\.bin` to PATH. Owner's merge go per PR. Never poll CI.
- Golden sets: synthetic or public only, source note per file. Upload OneDrive text files with LF.
- Run downloaded/untrusted files with `-I`. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.

## Tooling
- Build: `./src/accelerators/build/Build-Accelerator.ps1 -Practice nda [-ForUpload]`; package `Build-Package.ps1`. Tests: `C:\Python313\python.exe -B -m unittest discover` from `src/accelerators/build/tests` and `core/engines/tests`.
- Guard: `scripts/quality/check-copilot-packages.py --package <zip> [--product] [--register FILE]`.
- OneDrive: M365 connector; driveId `b!doU18j_zUUuipR60_RrF-fXvUOXGbW1OlwiIkv-_T8mVMlP029gNR48sqbO5iayh`; `Documents/` is a folder in the drive root. `Documents/Cowork/{Skills,Playbooks,Profile,Tasks,Projects}`; test kit `Documents/Spaarke Test Documents`. Upload text with LF. 423 = file open somewhere.
