# Spaarke Legal AI Accelerator for Claude (r2) - AI Implementation Specification

> **Status**: Ready for Implementation
> **Created**: 2026-12-12
> **Source**: design.md (v0.1, commit dfc1257faf); research.md §7–§10

## Executive Summary

r2 delivers the Claude edition of the Spaarke Legal AI Accelerator. v1 is a standalone "email a zip" kit: one Claude
plugin, `spaarke-legal`, carrying r1's four skills, positions seeds generated from Spaarke's NDA standard, and a
README. It needs no Spaarke server, tenant or identity (owner decision D7). v1 is built by extending r1's existing
build in `src/accelerators/`, not by forking it. v2 (connected mode through the Spaarke MCP connector) is outlined in
design §9 and gets its own design revision.

## Scope

### In Scope
- **Phase 0 spike:** hand-build a test zip from today's Claude output and run live tests L1–L3 on the owner's account
  before the build work.
- **Claude build target:** `spaarke-legal-v<version>.zip`, extending `build_accelerator.py` / `build_package.py`,
  with Claude zip gates.
- **Platform tokens in the four shared skills**, resolved per target. The Cowork output stays byte-identical.
- **Rule 4 for both vendors:** extend the `description-handoff` lint with Anthropic's legal skill names.
- **Generated positions seeds:** a `commercial-legal` "NDA triage positions" section and a `legal.local.md`, both
  generated from the declared standard.
- **Claude README:** install steps, the data-terms notice, the edition's limits, the update procedure and the tested
  surfaces.
- **Python 3.11 CI run** of the accelerator engine tests.
- **Live tests L4–L8** on the real zip, with results recorded.
- **Shared-change notice** to accelerator-r1 before any shared-file change; the shared changes go in a PR that r1
  reviews.

### Out of Scope
- v2 connected mode: any Spaarke server, MCP connector, OAuth client, Entra app, tenant registration or BFF change.
- Scheduled work (renewal watching, obligation tracking).
- Claude for Word with Azure AI Foundry sign-in (v2).
- Commands, agents and hooks in the plugin; `.mcp.json`.
- Bundling, forking or copying Anthropic's plugins or their profile templates.
- The enterprise layer from design doc v0.3 (governance map, bypass controls, admin baseline, compliance collector,
  inference hooks, automation runner).
- New practices or new skills. The zip carries what r1's individual-base package carries.
- Recommending Anthropic's legal plugins in the README before L8 passes.
- Testing local Cowork and the Team-org half of L5 (no Team org available).

### Affected Areas
- `src/accelerators/build/build_accelerator.py`: the Claude output (plugin name, layout, README, seeds folder).
- `src/accelerators/build/build_package.py`: puts the Claude zip in the package, the manifest entry and the single
  version.
- `src/accelerators/build/gates.py`: Claude zip-rule gates; the extended `description-handoff` reserved names; a
  check that every token is resolved.
- `src/accelerators/build/package_docs.py`: the Claude README variant.
- `src/accelerators/build/tests/`: tests for the gates, package, tokens and README.
- `src/accelerators/core/engines/`: a new positions-seed writer with a CLI, beside `render_word_playbook.py`, and its
  tests in `core/engines/tests/`.
- Four shared skills (r1-owned): `core/skills/spaarke-accelerator-setup/SKILL.md`,
  `practices/nda/skills/spaarke-nda-review/SKILL.md`, `practices/nda/skills/spaarke-nda-library-review/SKILL.md`,
  `practices/legal-hold/skills/spaarke-legal-hold-review/SKILL.md`.
- `.github/workflows/ci-standalone-checks.yml`: `accelerator-tests` gains a Python 3.11 engine run.
- `projects/spaarke-legal-ai-accelerator-claude-r2/notes/live-tests/`: live-test records.

## Requirements

### Functional Requirements
1. **FR-01**: Phase 0 spike. Hand-build a test zip (named with `test`) from the current Claude output, merged with
   the four skills. Run L1 (engines in chat and Cowork: Python version, `import docx, lxml`, the scripts' working
   directory), L2 (Claude for Word: skills under `/`, whether scripts run, tracked changes) and L3 (where Anthropic's
   plugins find `legal.local.md` and the NDA positions) on the owner's account. - Acceptance: each result is recorded
   in `notes/live-tests/` with date, plan, surface and evidence; the record states whether `{{script_dir}}` is needed
   and where each seed goes.
2. **FR-02**: Shared-change notice. Before any change under `src/accelerators/` (FR-04 to FR-07), r2 sends
   accelerator-r1 a notice under the consolidation process naming each shared file and the change. - Acceptance: the
   notice is sent and recorded in research.md (or the project notes) before the first shared-file commit; the PR
   names accelerator-r1 as reviewer.
3. **FR-03**: Branch baseline. Merge master into `work/spaarke-legal-ai-accelerator-claude-r2` before any build work.
   - Acceptance: `src/accelerators/` on the branch matches master, and the accelerator suites pass on the branch.
4. **FR-04**: Platform tokens. Replace the Cowork-only lines in the four shared skills (profile location, output
   location, Word surface, and `script_dir` if FR-01 requires it) with build-time tokens, resolved per target from
   one table in the build, extending the existing `{{version}}` substitution. - Acceptance: the Cowork package built
   after the change is byte-identical to the one built before it (golden test); the Claude output contains no
   `Documents/Cowork`, "Cowork output folder" or "Word legal plugin" text; an unresolved `{{…}}` token fails the
   build (must-fire control), and a skill with no tokens passes (must-not-fire).
5. **FR-05**: Claude build target. One build command writes `spaarke-legal-v<version>.zip` beside the Cowork
   package. Its only top-level entry is `spaarke-legal/`, which holds `.claude-plugin/plugin.json` (name
   `spaarke-legal`), `README.md`, `LICENSE`, `skills/` (the individual-base skills) and `positions/` (FR-07). There
   is no top-level `bin/`, `.mcp.json`, `commands/`, `agents/` or `hooks/`. - Acceptance: the package
   `manifest.json` lists the zip with size and SHA-256; the plugin version equals the package version; every skill's
   stamped version matches.
6. **FR-06**: Claude zip gates. The build fails when the zip breaks a Claude rule: exactly one
   `.claude-plugin/plugin.json`; one top-level entry; no top-level `bin/`; ≤ 200 MB; ≤ 5,000 files; plugin name not
   starting with `claude-`. It runs `claude plugin validate` when the CLI is present, and prints a reason when it
   skips it. The existing gates (skill lint, `description-handoff`, companion caps, model-language gate, version
   stamp) run on the Claude output too. - Acceptance: one must-fire test per rule (a zip with `bin/`, two
   `plugin.json` files, two top-level entries, a `claude-` name) and one must-not-fire test (the real output passes).
7. **FR-07**: Positions seeds. A seed writer in `core/engines` (with a CLI) generates two files from the standard
   that `accelerator.yaml` declares (`standard:`), parsed by `playbook_parse.py`:
   `positions/commercial-legal-nda-triage-positions.md` (the "NDA triage positions" section only, to paste into the
   user's own Claude for Legal profile) and `positions/legal.local.md` (for Anthropic's generalist Legal plugin).
   Both name the standard and its version, carry the Receiving and Disclosing baselines as side variants, and mark
   positions for attorney sign-off with `[review]`. They copy no Anthropic template text. - Acceptance: a drift test
   regenerates both and compares them with the shipped files; changing `standard:` to another valid playbook changes
   the seeds with no r2 edit; no seed contains text from Anthropic's templates.
8. **FR-08**: Rule 4 for both vendors. Add Anthropic's legal skill names (the generalist `legal` plugin's nine
   skills and `commercial-legal`'s user-invocable skills) to `gates.py`'s `RESERVED_NAMES`. - Acceptance: a skill
   description naming `triage-nda` or `commercial-legal:review` fails `description-handoff` (must-fire); the four
   shared skills pass (must-not-fire).
9. **FR-09**: Claude README. `package_docs.py` writes the Claude README with: enabling code execution; upload steps
   for an individual and a Team Owner; the optional connected folder; running the setup skill; Claude for Word install
   and sign-in; the consumer-terms notice for Free, Pro, Max and Ultra; the edition's limits (runs in Claude, firm
   minimums not enforced, scripts check the redlines); the update procedure from L5; the tested surfaces; where each
   seed goes (from L3); the download-URL note. - Acceptance: a README test checks each item, and a must-not-fire
   control checks that the README doesn't recommend installing Anthropic's legal plugins while L8 is not recorded as
   passed.
10. **FR-10**: Provenance. Outputs on Claude carry the edit plan's `review_basis` (`posture` required; `playbook`,
    `version`, `source`, `side`) and the provenance line from `standards-protocol.md` ("Spaarke baseline positions
    (not tailored) v<version>", or the user's playbook and its version). There are no other labels and no
    disclaimers. - Acceptance: the L1 run's edit plan validates against `edit-plan.schema.json`, and the internal
    redline's page 1 shows the provenance line.
11. **FR-11**: Live tests L4–L8 on the real zip (L4 Discover listing, L5 re-upload, L6 M365 connector `.docx` bytes,
    L7 HTML dashboard preview, L8 collision test with the G6 task set). - Acceptance: each is recorded with its
    result and the design change it caused or "no change"; the README reflects L5, L7 and L8; the Team-org half of
    L5 is recorded as not tested.
12. **FR-12**: Python 3.11 in CI. `accelerator-tests` in `ci-standalone-checks.yml` also runs the engine tests on
    Python 3.11. - Acceptance: CI shows a 3.11 run passing on the PR.

### Non-Functional Requirements
- **NFR-01**: Every shipped script runs on Python 3.11 and 3.12+, using only the stdlib, lxml and python-docx.
- **NFR-02**: Skills and scripts embed no secrets and make no network or LLM calls; no real client documents go in the
  repo or the zip.
- **NFR-03**: Single source. The standard, engines, schemas and topic ids, review rules and package rules (the D7
  five) come from `src/accelerators/` unchanged in substance. The Claude target adds no second copy of any of them.
- **NFR-04**: The Cowork package's bytes do not change because of r2's work, except where a shared change is
  explicitly agreed with accelerator-r1.

## Technical Constraints

### Applicable ADRs
- **ADR-038** (testing strategy): new tests are behaviour tests with must-fire and must-not-fire controls; nothing is
  deleted under KEEP paths without a same-PR replacement.
- **ADR-013, ADR-028, ADR-052**: apply to v2 only (BFF, auth, connector). Not applicable to v1.

### MUST Rules (from ADRs)
- ✅ MUST ship each new gate with must-fire and must-not-fire controls (ADR-038; root CLAUDE.md §16).
- ✅ MUST read the NDA standard through `accelerator.yaml` `standard:`, never through a file name (notice process).
- ✅ MUST send a shared-change notice before changing any D7 shared item (consolidation process).
- ✅ MUST keep shared skill names `^spaarke(-[a-z0-9]+)+$`, ≤ 64 characters (`.claude/constraints/copilot-tenant.md`
  R3). Test zips have `test` in their name; product zips don't.
- ✅ MUST keep licence notices on any adapted text (D-A13 rule 5).
- ❌ MUST NOT name a Microsoft or Anthropic legal skill in a shared skill (D-A13 rule 4).
- ❌ MUST NOT add disclaimers to outputs (D7 amended).
- ❌ MUST NOT fork `src/accelerators/` or keep a second copy of the standard.
- ❌ MUST NOT commit secrets or real client NDAs.

### Existing Patterns to Follow
- `src/accelerators/build/build_accelerator.py`: the existing Claude output (`t0/claude-plugin/<pkg>/`).
- `src/accelerators/build/gates.py` `VERSION_TOKEN` and the version-stamping function: the `{{version}}`
  substitution that the platform tokens extend.
- `src/accelerators/build/build_package.py`: package assembly, gates and the `manifest.json` with SHA-256.
- `src/accelerators/core/engines/render_word_playbook.py`: a CLI writer over `playbook_parse.py` output (moved into
  `core/engines` by #4002). The seed writer follows it.
- `src/accelerators/build/gates.py` `lint_skill` / `RESERVED_NAMES`: the `description-handoff` lint.
- `src/accelerators/build/package_docs.py` and `ReadMeTests`: README text checked step by step (#4068).

## Placement & New Components (per CLAUDE.md §10 / §11)

### Hot-Path Declaration

```xml
<hot-path-declaration>
  <bff>N</bff>
  <spaarkeai>N</spaarkeai>
  <ci-workflows>Y</ci-workflows>
  <skill-directives>N</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

Copied from design.md §11. `ci-workflows`: `accelerator-tests` in `ci-standalone-checks.yml` gains a Python 3.11 run.
Hot files outside the registry, all owned by accelerator-r1: `src/accelerators/build/{build_accelerator,build_package,gates,package_docs}.py`
and the four shared `SKILL.md` files. BFF = N, so no Placement Justification is needed.

### New Components (§11 three-question gate)

| New component | Existing overlap (grep) | Can extend instead? | Cost-of-doing-nothing (concrete failure) |
|---|---|---|---|
| Claude zip target | `build_accelerator.py:350-360` writes `t0/claude-plugin/<pkg>/` and `<pkg>-claude-format.zip` | Yes → extend it; no new build script | Today's output is one practice per zip, named `spaarke-nda`, with no README, no zip-rule gates and Cowork-only paths, so it can't be emailed as the kit |
| Platform-token table | `{{version}}` substitution (`gates.py:59` `VERSION_TOKEN` and the stamping function at `gates.py:96`) | Yes → extend it with more tokens | Claude users are told to read `Documents/Cowork/Profile/…` and save to a "Cowork output folder", which don't exist on Claude |
| Positions-seed writer (`core/engines`) | `render_word_playbook.py` renders the standard to Word from `playbook_parse.py` | Partly → same parse, new writer and CLI beside it; the Word renderer's output format doesn't fit | Without it, the seeds are hand copies of the standard (forbidden by D7 item 1), and Anthropic's plugins run with empty NDA positions |
| Claude README variant | `package_docs.py` writes the Cowork Read me first | Yes → extend it with a Claude variant | The zip has no install steps, data-terms notice or update procedure |
| Claude zip-rule gates | `gates.py` `lint_plugin` (M365 manifest), `lint_package` | Yes → add them to `gates.py` | A zip with `bin/` or two `plugin.json` files is refused at upload, after it has been emailed |

## ADR Tensions (per CLAUDE.md §6.5)

> No ADR tensions surfaced at design time. All listed ADRs (above) apply
> without exception. This section may be updated if tensions emerge during
> implementation.

## Success Criteria

1. [ ] One build command produces `spaarke-legal-v<version>.zip` with every gate passing - Verify by: build run plus
   the gate tests (FR-05, FR-06)
2. [ ] The Cowork package is byte-identical before and after the token change - Verify by: golden test (FR-04)
3. [ ] Both seeds regenerate identically from the declared standard and follow a `standard:` change - Verify by:
   drift test (FR-07)
4. [ ] No shared skill names a Microsoft or Anthropic legal skill - Verify by: `description-handoff` with the
   extended list (FR-08)
5. [ ] L1 passes in chat and Cowork: the NDA review on the sample NDA gives the five outputs and
   `check_outputs.py` passes - Verify by: live-test record (FR-01, FR-11)
6. [ ] Outputs carry a `review_basis`-shaped provenance line and no disclaimer - Verify by: schema validation of the
   L1 edit plan; page 1 of the internal redline (FR-10)
7. [ ] The README states install steps, the data-terms notice and the tested surfaces, and recommends Anthropic's
   plugins only if L8 passed - Verify by: README tests (FR-09)
8. [ ] L1–L8 results are recorded, each with its design change or "no change" - Verify by: `notes/live-tests/`
   (FR-01, FR-11)
9. [ ] Engine tests pass on Python 3.11 in CI - Verify by: the PR's CI run (FR-12)

## Dependencies

### Prerequisites
- Merge master into the r2 branch (FR-03). The branch dates from 2026-11-07, before `src/accelerators/` reached
  master (#3163).
- Send the shared-change notice to accelerator-r1 (FR-02) before the first shared-file commit.
- Finish the Phase 0 spike (FR-01) before FR-04, since L1 decides the `script_dir` token.

### External Dependencies
- The owner's Claude account for the live tests (code execution on; Claude Desktop for Cowork; Claude for Microsoft
  365 for L2; the Microsoft 365 connector for L6; Anthropic's `legal` and `commercial-legal` plugins for L3 and L8).
  Sessions never type passwords or sign in for the owner.
- accelerator-r1 reviews the shared-file PR (r1 owns `src/accelerators/`).
- The G6 shared task set from specialist-legal-agents-r1 for L8.
- The `claude` CLI on the build machine for `claude plugin validate` (optional; skipped with a printed reason).

## Owner Clarifications

| Topic | Question | Answer | Impact |
|-------|----------|--------|--------|
| Timing | Start now or after r1's RC1 (#2528)? | Start now, against master (2026-12-12) | FR-03 merges master; #2528 is not a gate |
| Profile | Confirm the two-layer profile? | Confirmed; the SharePoint team playbook waits for L6 | FR-09 README; L6 in FR-11 |
| Lead deliverable | Positions or skills first? | Positions first, skills second | FR-07 |
| Anthropic plugin | Which plugin to build on? | `commercial-legal` primary; `legal.local.md` second, from the same source | FR-07 |
| Minimum plan | Pro and up, or Team and up? | Pro and up, with the consumer-terms notice | FR-09 |
| Foundry Word | v1 or v2? | v2 | Out of Scope |
| Live-test plans | Which accounts? | The owner's own account; Team-only tests are recorded as not tested | FR-01, FR-11 |
| Anthropic recommendation | Hold until L8? | Hold | FR-09 must-not-fire control |
| Plugin name | `spaarke-legal` or r1's `spaarke-nda`? | `spaarke-legal`, permanent | FR-05 |
| Shared edits | Who builds the r1-owned changes? | r2 builds after the notice; accelerator-r1 reviews the PR | FR-02, FR-04–FR-08 |
| Live-test timing | L1 before or after the build? | Phase 0 spike first (L1–L3) | FR-01 runs first; FR-04 depends on it |
| Seed shape | Section only or full profile? | Section only, generated from the standard; no Anthropic template copied | FR-07; no Apache-2.0 notice needed for the seeds |

## Assumptions

- **Practices in the zip**: assuming the individual-base set (`PACKAGE_PRACTICES` = nda, legal-hold) and its four
  skills - affects FR-05.
- **Version**: assuming `build_package.py`'s single package version stamps the plugin - affects FR-05.
- **Tenant rules**: assuming an upload to the owner's Claude account is not a Microsoft dev-tenant action, so
  copilot-tenant R1, R2 and R4–R8 don't apply. R3 naming still applies - affects FR-01 and FR-11 (no register row).
- **Team defaults layer**: assuming v1 ships no pre-filled team-defaults file. Teams use the setup skill's profile and,
  after L6, a SharePoint folder - affects FR-09.
- **Word path**: assuming Word-facing steps stay instruction-only. r1's Office.js Word skill is reused only if it is
  on master and L2 passes - affects FR-01 and FR-11.

## Unresolved Questions

- [ ] Where is the download URL hosted (Spaarke website, a GitHub release, other)? - Blocks: the README's download
  line (FR-09), not the build.
- [ ] If L1 shows the engines can't run in Claude chat, is chat dropped as a v1 surface, or is a chat-only
  instruction path added? - Blocks: FR-04 and FR-09 scope after Phase 0.
- [ ] If L8 shows Anthropic's plugins take Spaarke's NDA tasks, what scoping does the README give (D-A13 style)? -
  Blocks: the final README wording (FR-09).

---

*AI-optimized specification. Original design: design.md*
