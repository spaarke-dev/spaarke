# Current Task State - spaarke-legal-ai-accelerator-r1 (release candidate RC1)

> **Last Updated**: 2026-12-06 ~21:30Z (context-handoff; Claude Desktop session `acclerator-r1`)
> **Branch**: `work/spaarke-legal-ai-accelerator-r1` · **Worktree**: `C:\code_files\spaarke-wt-spaarke-legal-ai-accelerator-r1` · **PR**: #2528 (draft, unmerged)
> Earlier checkpoints verbatim: `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md` (the full previous file, incl. D-A13 task history, is appended there). Narrative: `git log`.
> Worktree memory (`~/.claude/projects/c--code-files-spaarke-wt-spaarke-legal-ai-accelerator-r1/memory/`) is NOT auto-loaded; read it at start.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Plan** | `notes/release-rc1-plan-2026-12-06.md`. Owner 2026-12-06: **no /design-to-spec or pipeline** (B4 replaced); finish the package, clean the code, install in our environment, UAT. GPT/Claude comparison deferred. Clause text + one-sided baselines researched and written at **Fable** level, no approval caveats in files (owner reviews during UAT). |
| **Lane 1: code cleanup** | Branch `fix/accelerator-release-cleanup`, worktree `C:\code_files\spaarke-wt-accelerator-release-cleanup`, commits `215270a619` + `756fcd9532` (NOT pushed). 34 files, all `src/accelerators`. Engines 216, build 138 OK; package `Spaarke Legal Accelerator - Individual base v1.0-rc1.zip`, plugin `spaarke-nda.zip` (new app id `622bf89e-…`, not in register: needs an R4 row only before a plugin upload; UAT uses skill folders). v1.2 actually has model language on 7/24 topics (17 missing; build warns). Items A–H in the plan note §2. Review done, all findings fixed except 10 (register row: only before a plugin upload) + legal-hold Build-Accelerator crash fixed; engines 229, build 152 OK; golden plan exit 0. **PR #3839 MERGED 2026-12-07 (squash 64404e02); synced into the work branch (eccd9e4235).** Step 2 content PR **#3855 (draft)**, branch `feat/accelerator-nda-v1.3-standard`, worktree `C:\code_files\spaarke-wt-accelerator-nda-v13`: standard key at `accelerator.yaml:10` (on v1.2), v1.3 + Receiving/Disclosing, side baselines, nda-review drops review-checklist.md + playbook-format.md (20-file cap), shipped-path lint; engines 232, build 173; flip check passed. Review (Opus, 10 findings) + scoped re-check (partial model-language rule) all fixed; **#3855 READY, head 7d36b3230f** (rebased on master after D7-1 guard #3851 merged 55819dfa64); engines 260, build 178. `--check-plan` now judges every clause sentence by sentence (order, no repeats, role/state-county swaps warn, partial = warning). Intake step 3 = PR #3857 (rebasing on 7d36b3230f); server check mirror = issue #3858. **Waiting on the owner's merge go for #3855.** Then: sync into work branch, tell intake (merges #3857 straight after), then step 4 delete v1.2. |
| **Lane 2: clause text** | Research DONE (committed): `notes/nda-research/nda-clause-research-2026-12.md` (Fable; 24/20/24 topics; CC BY sources Common Paper + Bonterms + CP AI Addendum; headline changes: exclusive venue w/ equitable carve-out + Del. §2708 $100k caveat, AI-training bar, "reason to know", term 2y, DTSA notice only when an individual is bound, no-hire Prohibited, full clauses + US spelling; many cases level S/T, so no case names in playbooks). **Writer (Fable) RUNNING** → `notes/nda-playbooks-rc1/` (Mutual v1.3, Receiving v1.0, Disclosing v1.0, CHANGES.md). Next: verify parse + model-language gate, then content PR to master: replace standard + side baselines + side-baseline wiring (standards protocol picks side; `nda-review.instructions.md` 24-topic check side-aware) + sources.md pins; update eval expectations that assumed the retired 3-year baseline; **coordinate D7-1 with specialist first** (BFF byte-identical copy of the standard). Research §7 new topics: listed only, not added. |
| **Lane 3: environment** | OneDrive junk DELETED 2026-12-06 (archive folder, 15 Cowork task folders, test outputs, Copilot test files). 11 merged local branches deleted. Specialist asked (owner go) to run its task 031 now (G1/G2/G5/PAT test plugins+agents, spike tools) and turn Legal for Cowork off for demo@; awaiting its reply. Owner's own clicks: plan note §4.3. |
| **Then** | Build RC1 from master after both PRs merge; message consolidation (register rows S1–S4 version) BEFORE install; delete current `Documents/Cowork/Skills` + `Playbooks` + test kit; owner installs from the zip (P1); proof pass P2–P9 (plan §3) with Spaarke MCP OFF. |
| **Uncommitted** | `notes/nda-playbooks-rc1/` (writer output, when it lands). Never commit the owner's untracked `notes/copilot v claude nda comparison/`. |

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
