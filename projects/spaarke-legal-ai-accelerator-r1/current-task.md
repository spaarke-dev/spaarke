# Current Task State - spaarke-legal-ai-accelerator-r1 (tiered package: individual base/advanced)

> **Last Updated**: 2026-12-02 (L-1 library review passed; guide re-checked; C-2 re-run passed; #3263 + #3536 merged; Claude Desktop session `acclerator-r1`)
> **Branch**: `work/spaarke-legal-ai-accelerator-r1` · **Worktree**: `C:\code_files\spaarke-wt-spaarke-legal-ai-accelerator-r1` · **PR**: #2528 (draft, unmerged)
> Earlier checkpoints verbatim: `notes/handoff-history/2026-11.md` (the pre-rewrite file of 2026-11-27 is appended there). Narrative: `git log`.
> This worktree's memory (`~/.claude/projects/c--code-files-spaarke-wt-spaarke-legal-ai-accelerator-r1/memory/`) is NOT auto-loaded; read it at start.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | WP-6 DONE 2026-11-27: all five runs passed, hash-exact (`results.md`, "WP-6 runs"). New finding: Word's Copilot has two code runners (Office.js via sub-agent; HTML `(doc) => {}` with a Copilot-written shim); error channel proven on the HTML runner only. Probe still installed (P1b, app id `9248c601-…`) |
| **Next action** | WP-7: owner uploaded v0.8 on 2026-11-29 as an **update of P1b** (same id `9248c601-…`; admin-test-2 not used, no P1c; coordination told). Owner runs 7a–7d about 45 min after upload, once `spaarke-word-probe-office-error` shows (checklist in `tier-test-script.md` WP-7). Then: record results in `results.md`; send findings to specialist-legal-agents-r1 |
| **Done 2026-12-02** | C-2 re-run PASSED (`results.md`, "C-2 re-run with the fallback rule"): 7 required fixes + 1 comment, fallbacks §2.1/§7.1/§10.1/§14.3 untouched. PRs #3263 and #3536 merged and synced; OneDrive `nda-review` replaced (old copy archived). Found: OneDrive `Spaarke Test Documents/Brightwater Mutual NDA.docx` now has the owner's round-1 tracked changes (2026-12-01): use the package zip's clean copy for comparisons. **L-1 library review PASSED** (`results.md`, "L-1"): 5 kit NDAs, 116/120 vs the v1.0 key, 120/120 vs v1.2 (the 4 misses are the term change), 108/108 quotes checked; OneDrive `nda-library-review` replaced (old copy archived). User guide draft re-checked (`notes/user-guide-draft.md`, "Accuracy check 2026-12-02"; new open items 7–8: agent recipes in the base zip, shipped Read me first still old) |
| **Uncommitted** | None. Never commit the owner's untracked `notes/copilot v claude nda comparison/` |

### Admin-upload finding (2026-11-27, settled)
- The admin center refuses an app id already uploaded through Cowork › Customize › Plugins, even after removal ("We couldn't validate this manifest file", no detail). New id = accepted. Size and 0.x version were not the cause. Recorded in `results.md` (WP-6 setup, Correction 2) and `copilot-app-components.md`.
- Open: does the admin center accept skills that ship Python, on a fresh id? (accepted zip had none). Accelerator packages use a fixed uuid5 id per package (`build_accelerator.py`), so an id scheme for Cowork-tested vs admin-deployed packages is needed before org deployment.

## Active lanes

**Word probe / WP-6** — branch `test/accelerator-word-js-probe`, worktree `C:\code_files\spaarke-wt-accelerator-word-js-probe`, **PR #3266**. v0.7 = 8 skills (instructions, Python script, JS v0.4 form, + WP-6: `-edits`, `-error`, `-size-5k/10k/17k`), manifest 1.7.0. `--without-script` build flag. New gate `gates.py` `skill-md-size` (≤ 20,000 chars, precaution; unconfirmed as an upload rule). 71 build tests pass. Expected values: `EXPECTED.txt` beside the zip and `tier-test-script.md` WP-6. After WP-6: record in `results.md`; owner removes the probe → tell coordination. After #3266 merges: sync `build_word_probe.py`, `gates.py`, tests from master.

**WP-5 result (done 2026-11-27):** Word desktop runs fixed Office.js an instructions-only skill carries, as written (hash-proven, owner checked by eye). Runner form `async function main(context) {…}`, return value not passed back, refuses `toString` and top-level `await`. Cowork control: no Office.js runner, safe "code not run" fallback; Cowork has its own fixed Word editing commands (edit in place).

**Surfaces research spike (done 2026-11-27)** — `notes/research/office-surfaces-2026-11/` (start `00-synthesis.md`). Microsoft owns open-document editing; third parties add skills + MCP; federated MCP connector is the only route documented across Word/Excel/PowerPoint/Outlook; add-in agent actions cancelled 2026-06-17; Copilot Chat Premium runs skills with Python. Owner decisions open (synthesis §6): Chat as second host; Word-edition design now or after WP-6; federated connector (MCP projects); store/certification vs zero-secret auth; Excel/PowerPoint later; move synthesis to `docs/architecture/`. Proposed skill guard: never edit the source file in place (CC-14 risk).

**PRs #3263 and #3536** MERGED 2026-12-02 (owner go); `src/accelerators` here = master. Their worktrees were removed 2026-12-02 (Remove-WorktreeSafe, owner OK).

**Backlog from L-1 (not started):** `/accelerator-setup` should record the installed playbook (a stale "Spaarke baseline" profile makes the review skills ask); three approval cards per library save (gap #24).

**D-1 delivery UX (2026-12-02):** `results.md` "D-1". The Cowork output folder gives file cards, the Output panel, a one-click right-pane preview (dashboard rendered; redline in Word for the web with tracked changes) and no approval card. **PR #3547 MERGED** (`97d3db3390`), synced here, worktree removed. OneDrive `SKILL.md` for both skills replaced (old copies archived).
- **D-2 re-test PASSED** (`results.md`, "D-2"): single NDA, library and straight-to-redline. Each saves to the output folder with no save card; same scores as C-2 and L-1.
- **IN FLIGHT (owner said "Yes, fix it", 2026-12-02): doubled version fix.**
  - Where: worktree `C:\code_files\spaarke-wt-accelerator-standards-line`, branch `fix/accelerator-standards-line`, from master. Uncommitted.
  - Done: `core/engines/playbook_parse.py` has `standards_line(title, version)`, `collapse_repeated_version(text)` and a `standards_line` key in the `parse()` output.
  - Next:
    1. `review_visuals.py`: apply `collapse_repeated_version` at lines ~222 and ~280.
    2. `library_grid.py`: apply it at ~115 and ~217.
    3. `summary_table.py`: apply it at ~294. It needs a `sys.path` insert plus `import playbook_parse`. Legal-hold and nda-review both ship `playbook_parse`.
    4. `core/shared-references/standards-protocol.md` line 37: tell the skills to copy `standards_line` from the parse output.
    5. Tests: must-fire and must-not-fire for both functions, plus render tests.
    6. Run build tests (63) and engine tests (107); `Build-Package.ps1`.
    7. Open the PR. Merging needs the owner's go.
    8. Sync here, update the OneDrive scripts and the `standards-protocol` reference, and record in `results.md`.
- Watch: D-2c `[file_N]` placeholders.
- User guide draft §7/§9/§10 matches. Workspaces: Frontier, no API, so no chat button.

**Gap 1 file probe (#3257)** — `notes/poc-e2e/spe-file-probe/README.md`. Part A (Cowork script egress) can run now. Part B waits on owner's per-SHA deploy go for `spike_return_file` (`9e8f0ca8e0`, mcp-r2 / uac-r2).

## Open owner questions
1. WP-7 upload route + runs (above).
2. **Word edition: DECIDED 2026-11-30, full Word review** (`notes/word-edition-design.md` §4; protocol rule 4.2 withdrawn for Word; §8 check-and-apply not chosen). Next after WP-7: WP-8 (real-document fidelity), WP-9 (full pass with playbook attached), WP-10 (both editions in one plugin + Microsoft Legal on/off routing), AD-1. Each needs a coordination row before upload. Then build `nda-review-word`. Still open: the app-id scheme (§6/§7.3), needed before AD-1. Then WP-8–WP-10 + AD-1 (admin center with a Python skill on a new id), app-id scheme (Cowork id kept, admin id derived). design.md §2.4.7/§2.4.8, protocol and synthesis now carry the WP facts, decisions marked "under review".
3. Surfaces synthesis §6 decisions (decision 2 now = adopt the proposal).
3. Gap 2 (#3257): matter email via `spaarke_compose_email` — not started.
4. User guide draft `notes/user-guide-draft.md` — owner review + 6 open items; then wire into `package_docs.py` via its own PR to master.
5. Older: design.md body to four tiers; team/IT tier scripts; gaps #35, #27/#29; backlog X9, X12–X14.

## Related sessions
- **copilot-platform-coordination**: send a row BEFORE any tenant upload (the guard below checks the id is in the register); tell it on every probe upload/removal (row P1: v0.4 removed, v0.5/v0.6 refused, v0.7 = P1b, v0.8 = update of P1b 2026-11-29).
  - **Registration guard (owner-approved 2026-11-30, dev tenant):** PR #3453 to master adds `scripts/quality/check-copilot-packages.py` (open 2026-11-30, waiting on the owner's OK for its CLAUDE.md line; coordination pings us on merge). After it merges: `build_accelerator.py` and `build_word_probe.py` run it with `--package <zip>` on every package they build; add `--product` only for a production package (without it, the zip name must contain test/probe/spike). `src/accelerators` change → its own PR to master.
- **specialist-legal-agents-r1** (standing request, 2026-11-28): send it each finding on Copilot Chat agents, Cowork skills/plugins, Word, the Spaarke MCP connector or NDA review as we record it (one line + where written). It sends us its results in our area (G6 coexistence, task 024). Its D-A13 (Microsoft-first markup) pairs with our Word edition decision.
- **intake-pipeline-r1**: messages us before changing the closed refusal code set; we message it before changing the engine CLI contract.
  - 2026-12-01 FYI: its task 015b adds an opt-in `--comment-refused` flag (needs `--skip-unplaceable`) and a `notes` plan key to `ooxml_redline.py`, plus the matching `check_outputs.py` flag. Defaults are unchanged, and it isn't on master yet (their branch, merge `17cfb77e58`). No conflict with us: we have no local edits to either file. Our `ooxml_redline.py` is one master fix behind (`06b3e9f767`), so take both at the next engine sync (the PR #3263 step).
  - 2026-12-01: PR #3518 (`c844397b16`) changes the `check_outputs.py` by-hand comment check to also accept an anchor matching the paragraph's text before this run's own insertions, so it no longer fails when one of our edits rewrote that text. No conflict with us. Take it at the same sync.
- **mcp-r1 / mcp-r2** (`spaarkeai-mcp-bff-api-*`), **specialist-legal-agents-r1**, **accelerator-claude-r2**, **ontology-r1**, **provisioning-r1**: read-only from here.
- `src/accelerators` changes go to master by their own PR, then sync into this branch.

## Standing directives (owner) — keep until revoked
- Never commit secrets. Keep the Corteva NDA and the real RPX/Helios NDA out of the repo. Never upload `answer-key/`.
- Never run python in Bash; use `C:\Python313\python.exe -B` from PowerShell. No bare `git stash`.
- Sub-agents can't write `.claude/`. Every Agent launch states a model. Reviewer agents never checkout in our worktree.
- Skills and scripts embed no secrets and make no LLM or network calls.
- Claude never types passwords and never sends email; choose "No email" on Cowork cards.
- Leave the owner's tabs alone. Prefer moving over deleting; no permanent deletes by Claude. Ask before T-04 (share).
- Run NDA, agreement and Legal Hold review tests with **Spaarke MCP off** unless the test is about the MCP (dev connector spike tools `spike_review_nda`, `spike_get_profile`, `spike_review_agreement`, `spike_review_legal_hold`, row T1, until the next master deploy of the dev BFF).
- No Copilot Tuning in design.md yet. Declarative (Agent Builder) agents only in the advanced tiers; base tiers stay files only.
- Skills first in the Copilot app: Cowork skills do reviews and redlines; Agent Builder agents review in chat only, never redlines.
- The Office add-in for redlining is out of scope; don't raise it.
- Two editions/components (Word vs Cowork) are wanted. Mechanics first; scoring and quality later.
- Word edition = full Word review skill `<practice>-review-word` with our fixed applier; Microsoft Legal stays available (2026-11-30).
- Current test files live only where the package puts them; earlier files go to `Spaarke test archive (not current)/`.
- Terminology changes originate in ontology §3. `--no-verify` only on master-merge commits.
- Run downloaded/untrusted files with `-I`. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.

## Tooling
- Build: `./src/accelerators/build/Build-Accelerator.ps1 -Practice nda`; package `Build-Package.ps1`; probe `C:\Python313\python.exe -B build_word_probe.py [--without-script]` in `src/accelerators/build`. Tests: `python -B -m unittest discover` from `src/accelerators/build/tests` (71) and `core/engines/tests`.
- `atk validate --package-file <zip> --telemetry false` (Agents Toolkit 1.1.18 installed) runs Microsoft's validation rules (calls Microsoft's service). `wiqd` is not installed (installing = a download; ask first).
- OneDrive/SharePoint: M365 connector tools; OneDrive driveId `b!doU18j_zUUuipR60_RrF-fXvUOXGbW1OlwiIkv-_T8mVMlP029gNR48sqbO5iayh`. `Documents/` is a folder inside the drive root. 423 = file open somewhere.
