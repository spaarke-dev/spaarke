# Current Task State - spaarke-legal-ai-accelerator-r1 (release candidate RC1)

> **Last Updated**: 2026-12-09 ~22:45Z (checkpoint; Claude Desktop session `acclerator-r1`)
> **Branch**: `work/spaarke-legal-ai-accelerator-r1` · **Worktree**: `C:\code_files\spaarke-wt-spaarke-legal-ai-accelerator-r1` · **PR**: #2528 (draft, unmerged)
> Earlier checkpoints verbatim: `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md` (the full previous file, incl. D-A13 task history, is appended there). Narrative: `git log`.
> Worktree memory (`~/.claude/projects/c--code-files-spaarke-wt-spaarke-legal-ai-accelerator-r1/memory/`) is NOT auto-loaded; read it at start.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Plan** | `notes/release-rc1-plan-2026-12-06.md`. Owner 2026-12-06: **no /design-to-spec or pipeline** (B4 replaced); finish the package, clean the code, install in our environment, UAT. GPT/Claude comparison deferred. Clause text + one-sided baselines researched and written at **Fable** level, no approval caveats in files (owner reviews during UAT). |
| **Lane 1: release PRs** | **D7-1 COMPLETE 2026-12-09.** All merged and synced into the work branch: #3839 (64404e02), #3855 (60a29206), intake #3857 (07807aec, key + BFF pin → Mutual v1.3), #3945 (7be95c68, edit-plan `review_basis.side` = ten playbook sides + equality release gate; BFF copy not on this branch), #3974 (93312271, Mutual v1.2 deleted). v1.3 live on dev (intake E1). Specialist, intake, consolidation told; specialist re-baselines its joined ratchet. All PR worktrees removed. **Notice 3 (C) DONE 2026-12-09:** #4002 MERGED (7c6dfc81, owner go, all checks green): `render_word_playbook.py` now in `core/engines` with a CLI (PLAYBOOK.json CATALOGUE.json --out OUT.docx [--topic-ids, default none] [--preface] [--check: deletes OUT.docx + exit 3 on problems]); synced into the work branch; engines 278, build 169; specialist (014-C may start; it adds pinned python-docx for intake's review), intake, consolidation told; worktree removed. **D7-2 guard** (consolidation 694deb33dd + cffe602870, agreed; scans git files so gitignored build/out never counts) ships after #3944. **Positions schema** `core/schemas/agent-positions.schema.json`: owner ruled "We add it (exception)" 2026-12-08: specialist owns it, we review its PRs. **Unscheduled, raise with owner:** FR-12 joined positions (ratchet: Mutual v1.3 11, Receiving 10, Disclosing 12; 66 in seeds) and doc-check engines (specialist task 024). Intake's "Build Intake Engine Image" SARIF failure FIXED by #3981 (merged 2026-12-09; passed on #4002). Was: fails on master at step 11 (Trivy SARIF upload, "Resource not accessible by integration", likely repo-private); theirs to fix. |
| **Lane 2: clause text** | DONE: research note `notes/nda-research/nda-clause-research-2026-12.md`; playbooks shipped in #3855. Research §7 new topics listed only, not added. |
| **Lane 3: environment** | OneDrive junk DELETED 2026-12-06 (archive folder, 15 Cowork task folders, test outputs, Copilot test files). 11 merged local branches deleted. Specialist asked (owner go) to run its task 031 now (G1/G2/G5/PAT test plugins+agents, spike tools) and turn Legal for Cowork off for demo@; awaiting its reply. Owner's own clicks: plan note §4.3. |
| **RC1 build** | **REBUILT 2026-12-09** from master 9e02a350 (includes #4012: Legal Hold model language on lh.subject-scope + lh.contact; test zip has the full 16-NDA batch + 2 one-way NDAs). Zips sent to owner; hashes in `notes/rc1-build-2026-12-09.md` ("Rebuild"). Outputs in detached worktree `C:\code_files\spaarke-wt-accelerator-rc1-build` (keep until P1 is done, then Remove-WorktreeSafe.ps1). #4012 merged on owner go and synced (0eda66dbf7); fix worktree + branches removed. Plugin zip NOT uploadable until the R4 register row (no tenant upload needed for P1). One-way NDA answer key: `notes/poc-e2e/answer-key/one-way-ndas.md`. Open: Legal Hold status line still says "POC test positions, not attorney-approved" (left; Legal Hold ships only with attorney approval). |
| **Then** | OneDrive `Documents/Cowork/Skills`, `Documents/Cowork/Playbooks` and `Documents/Spaarke Test Documents` DELETED 2026-12-09 (owner go; recycle bin). Profile, Projects, Tasks, AGENTS.md kept. **Next:** owner installs from the rebuilt zip (P1) and unzips the test documents into `Documents/`; R4 register row to consolidation BEFORE any tenant upload (plugin app id `622bf89e-…`); proof pass P2–P9 (plan §3) with Spaarke MCP OFF. |
| **Umbrella PR #2528** | Merge conflicts fixed 2026-12-09 on owner request: merged origin/master (68cd88429b, `--no-verify` master-merge commit). Conflicts: dpa/topics.yaml (took master; wrap-only diff), researcher MEMORY.md (master index + 23 branch-only entries). src/accelerators == master. The "no full master merge" rule otherwise still stands for routine syncs. |
| **check_quote parity (contracts-r2 task 022)** | **COMPLETE 2026-12-10.** #4051 MERGED (8a9ac50dee; accelerator-tests passed on the master push; the PR-side run was skipped by a draft/ready race). Synced into the work branch with the shared fixture from #4042 (engines 283 OK). PR worktree and branch removed. Note: the RC1 zips (built from 9e02a350) predate the acute-accent fix in `library_grid.py`; the next rebuild picks it up. |
| **Docs (owner "Yes, update docs" 2026-12-10)** | User guide draft brought to RC1 (v1.3 + one-way playbooks, no disclaimer, update deletes old files, new-user hand-out note). Read me first: **PR #4068 OPEN** (`fix/accelerator-readme-rc1`, worktree `C:\code_files\spaarke-wt-accelerator-readme`; build tests 174 OK). **Next:** owner merge go on #4068 → merge, sync package_docs.py + test_package.py into the work branch, remove worktree; then rebuild RC1 (picks up #4051 + #4068) before P1. |
| **Uncommitted** | None of ours. Never commit the owner's untracked `notes/copilot v claude nda comparison/`. |

## Open owner questions
1. Approving attorney name (OD-22) — owner: the review process runs during UAT; no caveats in files.
2. Tenant clicks in plan note §4.3 (D4 delete, D2/D3 re-paste + sharing, P1b Word probe, Word saved playbooks, Cowork custom instruction, Cowork project `NDA Review-cd425d15`).
3. WP-7 (Word probe) still open on PR #3266; Word edition deferred, so the probe may just be removed.
4. User guide draft `notes/user-guide-draft.md`: owner will review.
5. AcmeCompany `Legal Knowledge` library: left alone (may serve ACME demo) unless owner says.

## D7 — standalone edition single-sourcing (owner 2026-12-04)
- D7-1 (NDA standard): COMPLETE 2026-12-09 (steps 1–4 merged; declared standard `practices/nda/accelerator.yaml` `standard:` = Mutual v1.3 = BFF pin, guarded by consolidation's blocking D7-1 ArchTest). **Known difference:** server mutual-only for R1 (no "our side" input); the accelerator is side-aware. History: `notes/shared-change-notice-rc1-2026-12-06.md`.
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
