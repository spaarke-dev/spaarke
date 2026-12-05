# Current Task State - spaarke-legal-ai-accelerator-r1 (tiered package: individual base/advanced)

> **Last Updated**: 2026-12-04 (house-positions fix #3694 merged, synced, OneDrive swapped; Claude Desktop session `acclerator-r1`)
> **Branch**: `work/spaarke-legal-ai-accelerator-r1` · **Worktree**: `C:\code_files\spaarke-wt-spaarke-legal-ai-accelerator-r1` · **PR**: #2528 (draft, unmerged)
> Earlier checkpoints verbatim: `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md`. Narrative: `git log`.
> This worktree's memory (`~/.claude/projects/c--code-files-spaarke-wt-spaarke-legal-ai-accelerator-r1/memory/`) is NOT auto-loaded; read it at start.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Done 2026-12-04** | **House-positions fix, PR #3694 MERGED (`1792b1b18a`, owner "merge when green")**. The profile's `## House positions` section (`<topic id>: <position>`) now overrides the playbook's Preferred on its topic in NDA review and library review (the fallback no longer passes there; `review_visuals.cross_check` refuses a house-position topic rated `fallback`); `playbook_parse.py --profile`; setup writes and checks the section; package v0.3. One adversarial review, 10 findings, all fixed (`e503a2241b`). Synced here `02e1aabcbc` (also took `scripts/quality/check-copilot-packages.py` + baseline + tests from master: the #3592 sync had missed the guard, so 4 `test_copilot_guard` tests failed on this branch). Build 76, engines 135, guard 16 OK. OneDrive: 13 files replaced in place (LF) + new `spaarke-accelerator-setup/references/baseline-mutual.md` + Read me first.docx; legal-hold SKILL.md and both recipes unchanged (recipes differ only in docx timestamps). Old copies: `Spaarke test archive (not current)/2026-12-04 before house positions (PR 3694)` (4 skill folders + Start here). specialist-legal-agents-r1 and consolidation told. Note: a work-branch build marks the Copilot plugin zip NOT UPLOADABLE only because `tenant-inventory.md` (consolidation's register) is not on this branch; build from master for any upload |
| **ACTIVE (2026-12-05): D-A13 adoption** | Owner decided (relayed by specialist-legal-agents-r1, verified in issue #3737 + `projects/specialist-legal-agents-r1/notes/legal-for-cowork-off-protocol.md` on its branch): **Legal for Cowork OFF for Spaarke users (admin Block / group scope), Word legal plugin ON**. Our #3737 row: default setup changed; `notes/accelerator-components-by-surface.md` line 17 says "Word legal plugin"; onboarding "Recommended skills" row changed; "use X" hand-offs re-pointed. T-P2R is informative, no longer a gate. Phase 1 rows 23–25 split proposed by specialist (2026-12-05), NOT started (wait for its Phase 1 spec): **we** write content: per-type `practices/<type>/topics.yaml` + house-position seeds (MSA, services, licence, DPA; test positions), synthetic golden sets, the free-form column definition for key-term compare. **Specialist** builds BFF Actions (review, redline summary, compare). We asked that the row-24 markup-reading engine live in `src/accelerators/core/engines` (D7-2 single source via intake's engine image), not BFF-only. Specialist AGREED (D7-2 decides it) and recorded it in its `phase1-scope-draft.md` row 24; with the owner. **In progress**, worktree `C:\code_files\spaarke-wt-accelerator-d7`, branch `fix/accelerator-legal-for-cowork-off` (from master `325c8c8908`), commit `7dc65f531f`, **PR #3741** (CI running): 4 SKILL.md descriptions say "outside this skill" instead of naming Microsoft skills (versions: setup 0.1.3-mvp, legal hold 0.1.1, library 0.1.4-poc, nda-review 0.1.4-poc; nda accelerator.yaml 0.1.5-poc, legal-hold yaml 0.1.1); onboarding row; eval C3; new `gates.py` lint `description-handoff` with tests. Build 77, engines 135 OK. Done here: line 17 + T-P2R status. Next: owner merge go → merge → sync here → OneDrive (4 SKILL.md + setup `references/onboarding-nda.md`; archive first) → fix line 17 + design notes here → tick #3737 → tell specialist |
| **Next action (owner)** | Optional: in Cowork run `/spaarke-accelerator-setup --section positions` to add house positions, then an NDA review to see them applied (provenance line ends "+ N house positions (ids)"). Owner: in Cowork, turn off any old-name skills (nda-review etc.) if they still show, and re-paste the Agent Builder D2/D3 instructions from the new recipes (they now say `/spaarke-…`). When the owner says the old names are off, tell the AI coordination session, spaarke-ai-platform-consolidation-r1 (it adds that to register row X14; swap recorded in its PR #3607). Then the open lanes below (WP-7 first) |
| **Uncommitted** | None. Never commit the owner's untracked `notes/copilot v claude nda comparison/` |

## Active lanes

**Word probe / WP-7** — branch `test/accelerator-word-js-probe`, worktree `C:\code_files\spaarke-wt-accelerator-word-js-probe`, **PR #3266**. v0.8 uploaded by the owner 2026-11-29 as an update of P1b (app id `9248c601-…`). Owner runs 7a–7d (`tier-test-script.md` WP-7) once `spaarke-word-probe-office-error` shows; then record in `results.md` and send findings to specialist-legal-agents-r1. When that branch next merges master: call `copilot_guard` from `build_word_probe.py` (its zip already passes the guard). After #3266 merges: sync `build_word_probe.py`, `gates.py`, tests from master.

**Gap 1 file probe (#3257)** — `notes/poc-e2e/spe-file-probe/README.md`. Part A (Cowork script egress) can run now. Part B waits on owner's per-SHA deploy go for `spike_return_file` (`9e8f0ca8e0`, mcp-r2 / uac-r2).

**Backlog (not started):** `/spaarke-accelerator-setup` should record the installed playbook (a stale "Spaarke baseline" profile makes the review skills ask); three approval cards per library save (gap #24); D-2c `[file_N]` placeholders; loose `.review.json` files in the Output panel; card order. Legal Hold: next run is the first on the current skill.

**Intake fixtures:** #3592 changed `tests/fixtures/intake/nda-harness/generate_fixtures.py` to the new asset path but did not regenerate the fixtures (regeneration rewrote 45 files with noise); intake-pipeline-r1 owns that.

**Local branches left:** `fix/accelerator-library-review-engine`, `fix/accelerator-nda-fallback-rule` (both merged via #3263/#3536), `fix/accelerator-house-positions` (merged via #3694) and the empty `fix/accelerator-d7-single-source`; all safe to delete. Worktree `C:\code_files\spaarke-wt-accelerator-d7` (on `fix/accelerator-house-positions`, clean) can go: remove only with `scripts/worktree/Remove-WorktreeSafe.ps1`.

## D7 — sanctioned standalone edition (owner 2026-12-04, given in specialist-legal-agents-r1; supersedes the thin-client proposal)
Source: `docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md` §5.1 (PR #3665, still OPEN, branch `docs/ai-platform-model`). The accelerator keeps reviewing inside the skill; no Spaarke server. It may own orchestration, storage and packaging; it must single-source with the connected edition:
1. **Standard (Mutual v1.2):** byte-identical today, but the BFF embeds its own COPY (`Services/Ai/PublicContracts/Standards/spaarke-nda-mutual-v1.2.md`, guarded by a KEEP-path contract test; csproj line ~272). §5.1 says "one file both build from" → confirm copy+test is acceptable or make the csproj embed the `src/accelerators` file. Not started.
2. **Engines:** `src/accelerators` is the source; intake's engine job builds from it. In place.
3. **Positions schema:** profile file (`core/skills/spaarke-accelerator-setup/references/profile-template.md`) must use the server positions' schema and topic ids (import path). **Needs a task.**
4. **Review rules:** skill review instructions and the server Action `agreement-edit-plan` (`AgreementEditPlanAssembler.cs`) from one source, or a drift check. **Needs a task.**
5. **Package rules:** in place since #3592.
- **Output label: REJECTED by the owner (2026-12-04, here):** "we do not need/want to constantly provide disclaimers. the user knows they are using an AI tool". No "not verified by Spaarke" label; the existing provenance line (which playbook was applied) stays. specialist-legal-agents-r1 told, so §5.1 of PR #3665 drops it.
- Optional connected mode (call the server when the connector is present) may follow later.
- **Who does what (2026-12-04, #3686 + specialist b4534306ba):** spaarke-ai-platform-consolidation-r1 BUILDS the D7 checks 1–4 (owner "Yes, consolidation"). We are content owner for D7-2 (engines / intake image) and, with intake, D7-4 (skill review text vs `agreement-edit-plan` prompt). Positions schema content = specialist-legal-agents-r1 (Phase 1). accelerator-claude-r2 stays a separate project (owner "Keep it separate"), also D7 standalone, same rules. Do NOT build the drift checks here.
- **Reported 2026-12-04:** fallback-rule drift (server prompt lacks the #3536 rule) → intake-pipeline-r1 (owner approved the fix) + consolidation. House positions: FIXED (#3694, plain-text overrides, owner "Fix now"); consolidation told the server `agreement-edit-plan` has no house-position equivalent (D7-4 drift). When specialist's Phase 1 schema settles, align the profile section + parser by PR to master (specialist asked to say what differs).
- **D7 covers ALL four tiers (owner 2026-12-04, here: "Yes, all tiers"):** individual base/advanced AND team without IT / with IT (shared and admin-deployed agents) are the standalone edition: no Spaarke server, review inside the skill. specialist-legal-agents-r1 told so §5.1 (which describes one user with a zip) covers team installs too.

## Open owner questions
0. **T-P2 re-run (T-P2R, from G6, 2026-12-05), now INFORMATIVE, not a gate (D-A13):** specialist's G6 found that Legal for Cowork 1.0.10's `review-contract` captures Spaarke prompts in Cowork, even "Run the Spaarke NDA review…", against our single 2026-11-05 run where our skill won (`notes/poc-e2e/results.md`, Act 3 counter-finding). Its run used its `g1c2` skill, not `spaarke-nda-review`. Re-run T-P2 with the current skill and Legal 1.0.10 (owner run in Cowork; MCP off). If capture holds, the skill descriptions need to exclude neighbouring tasks, or the routing guidance must name the skill explicitly.
1. WP-7 runs (above).
2. Word edition DECIDED 2026-11-30, full Word review (`notes/word-edition-design.md` §4). Next after WP-7: WP-8, WP-9, WP-10, AD-1 (each needs a coordination row before upload), then build `nda-review-word`. Still open: the app-id scheme (§6/§7.3), needed before AD-1; does the admin center accept skills that ship Python on a fresh id.
3. Surfaces synthesis §6 decisions (`notes/research/office-surfaces-2026-11/00-synthesis.md`).
4. Gap 2 (#3257): matter email via `spaarke_compose_email` — not started.
5. User guide draft `notes/user-guide-draft.md` — owner review + open items; then wire into `package_docs.py` via its own PR to master.
6. Older: design.md body to four tiers; team/IT tier scripts; gaps #35, #27/#29; backlog X9, X12–X14.

## Related sessions
- **AI coordination = session "Spaarke AI platform consolidation project (r1)" (spaarke-ai-platform-consolidation-r1)** since 2026-12-04 (owner folded copilot-platform-coordination into it; PR #3670 `c0298b2a3f`). Register, rules R1–R8 and removal runbook: `projects/spaarke-ai-platform-consolidation-r1/coordination/` (`tenant-inventory.md`). Send it a row BEFORE any tenant upload, and every upload/removal report. **Owed to it:** WP-7 outcome and the P1b removal; rows before WP-8, WP-9, WP-10 and AD-1 (AD-1 also waits on the app-id scheme); rows for the four-tier team packages when planned. Rename swap reported 2026-12-03 (register row X14). Probe row P1: v0.8 = update of P1b.
- **specialist-legal-agents-r1** (standing request): send each finding on Copilot Chat agents, Cowork skills/plugins, Word, the Spaarke MCP connector or NDA review (one line + where written). Told about the renames.
  - 2026-12-04 FYI (owner platform decisions, its PR #3665, `docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md` §5): one AI platform; NDA review = one server service (intake's IAgreementAi harness, D1) with interactive and automated doors; one NDA standard, Mutual v1.2, attorney positions as overrides (D2). The thin-client proposal was WITHDRAWN the same day: superseded by D7 (section above).
- **intake-pipeline-r1**: messages us before changing the closed refusal code set; we message it before changing the engine CLI contract. Pending engine sync items: its `--comment-refused` flag (task 015b) and PR #3518 `check_outputs.py` anchor change, once on master.
- **mcp-r1 / mcp-r2**, **accelerator-claude-r2**, **ontology-r1**, **provisioning-r1**: read-only from here.
- `src/accelerators` changes go to master by their own PR, then sync into this branch.

## Standing directives (owner) — keep until revoked
- Never commit secrets. Keep the Corteva NDA and the real RPX/Helios NDA out of the repo. Never upload `answer-key/`.
- Never run python in Bash; use `C:\Python313\python.exe -B` from PowerShell. No bare `git stash`.
- Sub-agents can't write `.claude/`. Every Agent launch states a model. Reviewer agents never checkout in our worktree.
- Skills and scripts embed no secrets and make no LLM or network calls.
- Claude never types passwords and never sends email; choose "No email" on Cowork cards.
- Leave the owner's tabs alone. Prefer moving over deleting; no permanent deletes by Claude. Ask before T-04 (share).
- Run NDA, agreement and Legal Hold review tests with **Spaarke MCP off** unless the test is about the MCP; restore it ON afterwards.
- No Copilot Tuning in design.md yet. Declarative (Agent Builder) agents only in the advanced tiers; base tiers stay files only.
- Skills first in the Copilot app: Cowork skills do reviews and redlines; Agent Builder agents review in chat only, never redlines.
- The Office add-in for redlining is out of scope; don't raise it.
- **D-A13 (owner 2026-12-05, #3737):** Microsoft's Legal for Cowork is OFF for Spaarke users (admin Block / group scope); the Word legal plugin stays ON. No skill, doc or hand-off names a Legal for Cowork skill: say "outside this skill" or name the Spaarke function (enforced by the `description-handoff` lint in `gates.py`). Skills must still behave if a customer leaves it on.
- Two editions/components (Word vs Cowork) are wanted. Word edition = full Word review skill `<practice>-review-word` with our fixed applier; Microsoft Legal stays available (2026-11-30).
- Skill names: `spaarke-` prefix (Copilot rule R3, owner 2026-12-03; enforced by the `name-prefix` lint in `gates.py`).
- Current test files live only where the package puts them; earlier files go to `Spaarke test archive (not current)/`.
- Terminology changes originate in ontology §3. `--no-verify` only on master-merge commits.
- Run downloaded/untrusted files with `-I`. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.

## Tooling
- Build: `./src/accelerators/build/Build-Accelerator.ps1 -Practice nda [-ForUpload]`; package `Build-Package.ps1`; probe `C:\Python313\python.exe -B build_word_probe.py [--without-script]` in `src/accelerators/build`. Tests: `python -B -m unittest discover` from `src/accelerators/build/tests` and `core/engines/tests`.
- Guard: `scripts/quality/check-copilot-packages.py --package <zip> [--product] [--register FILE]`.
- `atk validate --package-file <zip> --telemetry false` runs Microsoft's validation rules (calls Microsoft's service). `wiqd` is not installed (installing = a download; ask first).
- OneDrive/SharePoint: M365 connector tools; driveId `b!doU18j_zUUuipR60_RrF-fXvUOXGbW1OlwiIkv-_T8mVMlP029gNR48sqbO5iayh`. `Documents/` is a folder inside the drive root. Live Start-here folder id `01EW6B5JUQFKEODPD665HYTHNFCWDSTZCI` (not in the folder-search index; list `Documents/Cowork/Playbooks` by path). Upload text files with LF endings. 423 = file open somewhere.
