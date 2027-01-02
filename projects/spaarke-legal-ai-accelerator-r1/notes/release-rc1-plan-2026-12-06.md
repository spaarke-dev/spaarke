# Release candidate 1: plan, answers and environment cleanup (2026-12-06)

> Replaces action B4 (`/design-to-spec` + `/project-pipeline`). Owner, 2026-12-06: no full pipeline; finish the
> package, clean up the code now, install it in our environment and start testing; GPT/Claude comparison deferred.
> Status report: `status-report-2026-12-06.md`. Decisions: `decision-sheet-2026-12-06.md`.

## 1. What the "drafts" are

A Spaarke NDA playbook has one entry per topic (24 topics for a mutual NDA: definition of confidential
information, term, residuals, remedies, and so on). Each entry holds the **positions**: what we want
(Preferred), what we can live with (Fallback), what we reject (Prohibited), when to escalate. Many entries
also hold **model language**: the actual clause text the review inserts when the NDA is missing that
clause or has an unacceptable one.

- **The 19 drafts:** the current standard (`Spaarke NDA – Mutual v1.2`) has model language for only 5 of
  its 24 topics. For the other 19 the review has to write the clause itself, so the wording differs from
  run to run. On 2026-12-06 Claude wrote model language for those 19 (`nda-attorney-review/Spaarke NDA –
  Mutual v1.3 (draft).md`). The positions are unchanged; only the clause text was added.
- **The two one-sided baselines:** the package has one baseline, for **mutual** NDAs, and applies it to
  every NDA. A **one-way** NDA is reviewed differently depending on whether our client receives the
  information (Receiving) or gives it (Disclosing): for example, the receiving side wants a short term and
  a residuals clause; the disclosing side wants neither. The drafts `Spaarke NDA – Receiving v1.0 (draft)`
  (20 topics) and `Spaarke NDA – Disclosing v1.0 (draft)` (24 topics) fill that gap.
- **Why "draft":** the positions and wording are written by Claude from public sources, not by a lawyer.
  A user's redline will contain this text. Before the package goes to a customer, someone with legal
  authority reads the three files (about an hour or two; nine specific questions are in the README) and
  approves or edits them. Approval changes one status line per file.
- **The positions in the package today are also unapproved:** `Mutual v1.2` says "POC test positions, not
  attorney-approved". So testing can go ahead now with v1.2, but "not test" for a customer needs that one
  sign-off on v1.3 and the side baselines, whoever gives it.

**Owner decision (2026-12-06, after reading this):** the clause text must be a full set grounded in
researched legal best practice, not text the AI picks. Same for the one-sided baselines. Done in two
steps on the top model tier (Fable):
1. **Research** (`notes/nda-research/nda-clause-research-2026-12.md`): per topic and side, market
   practice and its legal basis, recommended positions, the elements each clause must contain, sources
   with licences, and answers to the nine open questions.
2. **Writing**: Mutual v1.3, Receiving v1.0 and Disclosing v1.0 written strictly from that research,
   every clause traced to it; sources recorded in `practices/nda/sources.md`.

No approval caveats or warnings in the files; the owner's review process runs once they are in the
package for testing. The earlier drafts in `notes/nda-attorney-review/` are superseded by this.

## 2. Code cleanup now (release-candidate PR to master)

On branch `fix/accelerator-release-cleanup` (from master), one PR:

| # | Change | Why |
|---|---|---|
| A | `Model language: n/a` parses as empty (#3812) | Otherwise "n/a" could be inserted as clause text |
| B | Release gate: every baseline topic needs model language; fails only when the accelerator's status is `release`, a warning before that | Stops a release with clause text missing |
| C | "Use approved wording verbatim" rule in the NDA skills, plus a check on the edit plan before documents are built | Same wording every run; design §5.7-14 |
| D | One version stamp: `1.0.0-rc.1` everywhere; package `v1.0-rc1` | Versions disagreed (0.1.5, 0.1.4, 0.1.3, 0.1.2) |
| E | Product labels without "MVP", "POC", "test build" and without disclaimer sentences | "Not test"; owner's no-disclaimer ruling |
| F | Drop the transitional `(headings)` Word copy | Decided (OD-39) |
| G | Library review inside the plugin | Decided (OD-20) |
| H | The skills' built-in fallback baseline becomes the v1.2 standard (it was an older v0.1.0 file with a 3-year term, while the library playbook says 2 years) | One NDA standard everywhere |

Not in this PR: wiring the one-sided baselines (needs the approved files) and replacing v1.2 by v1.3 (the
BFF keeps a byte-identical copy of the standard, D7-1, so that change is coordinated with the specialist
session in the same PR).

## 3. What has and has not been tested

Tested a lot, on earlier builds: the review end to end (Acts 3–5, C-2), the 16-NDA library review (Act 6,
L-1), the Word playbook import and review (Act 2, Word rounds 1–2), outputs and file cards (D-1 to D-3), the
agents (DA-1, round 2). The last Cowork run was **2026-12-02**.

Changed since and **never run in Cowork** (unit tests only):
1. The `spaarke-` skill names (12-03).
2. House positions in the profile (12-04): setup writes them, reviews apply them.
3. Skill descriptions without Legal for Cowork hand-offs (12-05).
4. One-sided contract sides in the parser (12-05).
5. This PR: version stamp, verbatim rule and check, new fallback baseline, library review in the plugin.

**Never tested at all:**
6. **Unattended automation** (SC-11): a recipe that runs a review on a new file with no questions.
7. **The two MVP traps** (SC-20): a stale `edit-plan.json` from another task and a stray playbook present
   together.
8. **Legal Hold on the current skill** (no run since its rename).
9. **Setup from scratch on the current skill**, including house positions (last full run: Act 0, November).
10. **A second user** installing from the package and running a review (SC-4).

GPT/Claude comparison: deferred (owner, 2026-12-06). Runs use Cowork's default model.

### Final proof pass (on the installed release candidate)

| # | Run | Covers |
|---|---|---|
| P1 | Install from the zip into a clean `Documents/Cowork` (owner, as a user would) | 1, SC-4 |
| P2 | `/spaarke-accelerator-setup` Quick path, then add one house position | 2, 9 |
| P3 | NDA review on Brightwater (mutual) | 1, 2, 3, 5 |
| P4 | NDA review on a one-way NDA from the test kit | 4, 5 |
| P5 | Library review on the 16 NDAs | 1, 5 |
| P6 | Legal Hold review on Harbor Point draft A | 8 |
| P7 | Trap run: stale plan + stray playbook present | 7 |
| P8 | Automation recipe on a dropped file | 6 |
| P9 | Agent Builder agents (D2, D3) with the new recipes: one chat review each | advanced tier |
| P10 | (later) a second account installs and runs P3 | 10 |

Claude can drive P2–P9 in Cowork through Chrome, with Spaarke MCP off; P1 and P10 are the owner's.

## 4. Environment cleanup: what is junk, what stays

Rule (owner, 2026-12-06, replaces the archive rule): **obsolete test material is deleted, not archived.**
Old copies only confuse people and risk Copilot or Cowork finding and using them. OneDrive deletions go to
the OneDrive recycle bin (93 days). Tenant items (agents, plugins, settings) are the owner's clicks,
recorded in the consolidation session's register (`tenant-inventory.md`) first.

**Done 2026-12-06 (Claude, OneDrive):** deleted `Spaarke test archive (not current)/` (all earlier
archived versions), the 15 test task folders in `Documents/Cowork/Tasks/`, `Spaarke Test
Documents/Test Outputs/`, the three output files beside the test inputs, the two Copilot `Created/` test
outputs and `Documents/Copilot/playbook-document-review.md` (a DA-1 spike protocol file, PBR-1109-A).
Also deleted the 11 merged local git branches. Not touched: `Documents/Copilot/Created/Spaarke_ExecSummary_UPDATED.docx`,
`Copilot/Memory`, `Microsoft Copilot Chat Files/` (chat uploads; may hold test NDAs: yours to check).

### 4.1 Keep (the product)
- `Documents/Cowork/Skills/`: the four `spaarke-*` skill folders (replaced by the RC1 install).
- `Documents/Cowork/Playbooks/`: NDA, Legal Hold Notice, Review method, Start here (replaced by RC1).
- `Documents/Cowork/Profile/legal-profile.md` (yours; setup rewrites it) and `Documents/Cowork/AGENTS.md`
  (Cowork's own system file).
- Tenant: Spaarke MCP connector (C1) and the `Spaarke` plugin (C3): other projects', not test junk.

### 4.2 OneDrive test leftovers (deleted 2026-12-06, except the Cowork project)
| Where | What | Action |
|---|---|---|
| `Documents/Cowork/Tasks/` | 16 task folders from test runs, 2026-10-30 to 12-02 (Cowork writes one per task) | Deleted |
| `Documents/Spaarke Test Documents/Test Outputs/` | Outputs of the C-2, L-1 and Word-probe runs | Deleted |
| `Documents/Spaarke Test Documents/` | `Brightwater Mutual NDA - redline2.docx`, `- Revised.docx`, `Harbor Point … - Spaarke redline.docx` (outputs saved beside the inputs) | Deleted; the rest of the folder is replaced by the RC1 test kit |
| `Documents/Copilot/Created/` | `Brightwater Mutual NDA - Redline with Comments.docx`, `_before-Act2/` (Word and Copilot test outputs) | Deleted; `Spaarke_ExecSummary_UPDATED.docx` looks unrelated: left for you |
| `Documents/Copilot/playbook-document-review.md` | A protocol file from the DA-1 spike | Deleted |
| `Documents/Cowork/Projects/NDA Review-cd425d15` | A Cowork project from testing | You delete the project in Cowork (deleting only the folder may leave a broken project) |
| Drive root `Spaarke test archive (not current)/` | Everything archived so far | Deleted |

### 4.3 Tenant and app items (your clicks)
**Ours (spaarke-legal-ai-accelerator-r1):**
| Item | Where | Action |
|---|---|---|
| D4 **Spaarke Legal Review** (front-door test agent) | Agent Builder, shared with All users | Delete: not part of the package |
| D2 **Spaarke NDA Review**, D3 **Spaarke Legal Hold Review** | Agent Builder, shared with All users | Keep for P9 but re-paste the RC1 recipe instructions and knowledge; limit sharing to you and demo@ |
| P1b **Spaarke Word Probe** v0.8 (5 probe skills in Word) | Admin center › Agents › Tools | Remove after WP-7, or now if we drop WP-7 (Word edition is deferred) |
| X1 old **Spaarke NDA (MVP)** plugin | Cowork › Plugins | Confirm it is gone (register still has a ❓) |
| Old skill names `nda-review` etc. | Cowork › Skills list | Turn off if they still show (their folders were deleted with the archive) |
| Saved playbooks in Word's legal plugin from the Word tests | Word › Copilot › Legal › Playbooks | Delete the test ones; import the RC1 Word playbook when testing Word |
| Cowork custom instruction (Preferences) | Cowork › Settings | Replace with the RC1 `Spaarke – Custom instruction.txt` |

**Other projects' test items that will interfere with our NDA tests** (owner: specialist-legal-agents-r1,
removal at its task 031):
- Cowork plugins `spaarke-legal-g1a/g1b/g1c/g1c2-cowork-test` (skills `spaarke-test-g1-nda-review-*`):
  they compete with `spaarke-nda-review` for "review this NDA". Switch them off during our runs, or ask
  the specialist to run task 031 now.
- Chat agents `spaarke-legal-g1a/g1b/g1c/g1c2-nda-test`, `g2-q1-test`, `g5-area-test`, and the planned
  `pat-cowork-test`.
- Spike tools `spike_review_nda` etc. on the Spaarke MCP connector: our runs keep Spaarke MCP off.
- **Legal for Cowork** is still ON for demo@ (kept for the G6 test); D-A13 says off for Spaarke users.
- Copilot Studio drafts D6, D7 ("Copilot in Power Apps …"): removal already approved, not done.

**Leave alone unless you say otherwise:**
- `AcmeCompany` SharePoint site › `Legal Knowledge` library: the POC's team library (Acts 1–6). The team
  tiers are deferred; the site may also serve the ACME demo, so it is not touched without your word.
- Personal files in `Documents/` unrelated to Spaarke.

### 4.4 Repository and machine
- Worktree `spaarke-wt-accelerator-d7` (already gone) and 11 merged local branches: deleted 2026-12-06.
- Worktree `spaarke-wt-accelerator-word-js-probe` (PR #3266): stays while WP-7 is open.

## 5. Order

1. Code cleanup PR merged (your go).
2. Done: OneDrive leftovers deleted (4.2). At install, the current package folders are deleted and replaced.
3. You do the tenant clicks in 4.3 (or the subset you choose).
4. Package RC1 is built from master; you install it from the zip (P1).
5. Proof pass P2–P9; results in `poc-e2e/results.md`; fixes by PR.
6. Sign-off on v1.3 and the side baselines; content PR (with the specialist for the BFF copy); release.
