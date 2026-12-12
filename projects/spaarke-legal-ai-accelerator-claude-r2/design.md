# Design: Spaarke Legal AI Accelerator for Claude (r2)

> **Status:** draft v0.1, 2026-12-12. Owner answers to research.md §8.6 are recorded there (2026-12-12).
> **Inputs:** `research.md` (§7 owner direction, §8 findings, §9 platform alignment, §10 D-A13) and the reports in
> `notes/research/`. The older design doc v0.3 (`Legal AI Solution Accelerator for Claude.md`) is background for a
> later enterprise release, not part of this design.
> **Next:** `/design-to-spec`, then `/project-pipeline`.

---

## 1. Summary

r1 built the Spaarke Legal AI Accelerator for Microsoft 365 (Copilot Cowork and Word): skills, Python engines and NDA
playbooks under `src/accelerators/`, on master since #3163. r2 ships **the same accelerator for Anthropic's Claude
apps**. There are two editions:

- **v1, the standalone get-started kit ("email a zip").** One Claude plugin zip carries Spaarke's four skills and
  generated positions seeds. It needs no Spaarke server, tenant or identity. This is the sanctioned standalone edition
  (owner decision D7).
- **v2, connected mode.** The same skill names become thin clients of the Spaarke server's NDA review through the
  Spaarke MCP connector. This design outlines v2 (§9); a later design revision will detail it.

Most of v1 is packaging and proof, not new content. r1's build already writes a Claude-format plugin from the same
source (`build_accelerator.py`, `t0/claude-plugin/<pkg>/`). r2 makes that output first class.

## 2. Decisions this design rests on

| Ref | Decision | Source |
|---|---|---|
| §7.1 | One package, adjusted only for platform differences; same content and shape as the Microsoft edition | Owner, 2026-11-07 |
| §7.2 | Build on the vendors' legal capabilities; Spaarke adds to them | Owner, 2026-11-07 |
| v1 scope | A basic get-started kit, "email a zip file with everything that's needed"; not an enterprise solution | Owner, 2026-11-07 |
| D7 | v1 is the standalone edition. It single-sources five things with the connected edition: the NDA standard, the engines, the positions schema and topic ids, the review rules, the package rules | Owner, 2026-12-04 |
| D7 amended | No disclaimers on outputs. A provenance line naming the playbook or standard and its version is fine; the README may describe the edition's limits | Owner, 2026-12-04 |
| Separate | r2 stays a separate project, coordinated with r1 | Owner, 2026-12-04 |
| D-A13 | Microsoft's Legal for Cowork is off. Rule 4: shared skills recommend, never compose (they name no Microsoft **or** Anthropic skill). Rule 5: adapted text keeps its licence notice | Owner, 2026-12-05 |
| Notice process | The shipped NDA standard is declared once, in `practices/nda/accelerator.yaml` (`standard:`). r2 reads it there. Changes to shared items need a shared-change notice | Consolidation, 2026-12-06 (PR #3834) |
| §8.6 answers | Start now against master; positions first, skills second; `commercial-legal` is the primary seed and `legal.local.md` the second; Pro and up with the consumer-terms notice; Foundry Word mode in v2; the owner's account runs the live tests; hold the "install Anthropic's legal plugins" recommendation until L8 passes | Owner, 2026-12-12 |

## 3. Scope

### 3.1 In scope (v1)

1. **A Claude build target** in `src/accelerators/build/` that writes one gated plugin zip, `spaarke-legal-v<version>.zip`
   (§4).
2. **The four skills of r1's individual-base package**, unchanged in substance: `spaarke-nda-review`,
   `spaarke-nda-library-review`, `spaarke-accelerator-setup` and `spaarke-legal-hold-review`. A handful of
   platform-specific lines become build-time tokens (§5.2).
3. **Positions seeds generated from the declared standard** (§6): a Claude for Legal `commercial-legal` profile seed
   and a `legal.local.md` for Anthropic's generalist Legal plugin.
4. **A Claude README** ("Start here"): install steps for an individual and a Team, the consumer-terms notice, the
   edition's limits, and the update procedure.
5. **Live tests L1–L8** (§8), run on the owner's account. Their results go into the README and gates before v1 ships.

### 3.2 Out of scope (v1)

- Any Spaarke server, connector, OAuth client, Entra app or tenant registration (v2; §9).
- Scheduled work (renewal watching, obligation tracking). Agents have no schedule key and are ignored in chat.
- Claude for Word with Azure AI Foundry sign-in (v2; it needs an admin).
- Commands, agents and hooks. They load only in Cowork and Claude Code. Skills-only works on every surface and maps
  1:1 onto the M365 package.
- Forking or bundling Anthropic's plugins. The README references them (and only after L8 passes; §6.3).
- The enterprise layer from design doc v0.3: governance map, bypass controls, admin baseline, compliance collector,
  inference hooks and automation runner.
- New practices. The Claude zip carries whatever practices r1's individual-base package carries (`nda`,
  `legal-hold` today).

## 4. The v1 package

### 4.1 Zip layout

The emailed attachment **is** the plugin zip, so the same file uploads unchanged in Customize, in the org admin and with
`claude --plugin-dir`.

```text
spaarke-legal-v<version>.zip
└── spaarke-legal/                          # the only top-level entry
    ├── .claude-plugin/plugin.json          # name, displayName, version, description, author, license
    ├── README.md                           # Start here (§4.3)
    ├── LICENSE                             # Spaarke's licence, plus Apache-2.0 notices for any adapted text (rule 5)
    ├── skills/
    │   ├── spaarke-accelerator-setup/      # SKILL.md, references/, assets/, scripts/
    │   ├── spaarke-nda-review/
    │   ├── spaarke-nda-library-review/
    │   └── spaarke-legal-hold-review/
    └── positions/                          # generated seeds (§6); the user copies them where their tool looks
        ├── commercial-legal-profile-seed.md
        └── legal.local.md
```

- No top-level `bin/`, no `.mcp.json` in v1, no commands, agents or hooks.
- The plugin name must not start with `claude-`. `spaarke-legal` follows the naming convention agreed with
  mcp-bff-api-r1; the spec confirms it against r1's OD-20 / OD-42.
- The version is the one version stamp in `accelerator.yaml`. The build stamps it into every skill, as it already
  does for the Cowork package.

### 4.2 Surfaces

| Surface | What works in v1 | Limits |
|---|---|---|
| Claude chat (web, desktop) | All four skills on uploaded files; scripts run in Anthropic's sandbox | Uploads only (30 MB each); no connected folder |
| Cowork (cloud, the default for Pro/Max/Ultra and Team) | All four skills; the library review over a connected folder | The Desktop app must stay open; files are per-file copies |
| Claude for Word (Claude sign-in) | Plugin skills under `/`, as instructions with the Markdown playbook references | Whether scripts run is untested (L2). Word-facing steps are written instruction-only |
| Claude Code | Syncs from the account; reads the disk directly | `pip install python-docx` if missing |

### 4.3 README ("Start here")

The README covers, in order:

1. Turn on Settings › Capabilities › Code execution and file creation.
2. Upload the zip: Customize › Plugins › Add › Upload plugin. On Team, an Owner uploads it at Organization settings ›
   Plugins & skills and sets *Installed by default*.
3. Optional: connect a folder in Claude Desktop (for example `Documents/Legal Knowledge`) for Cowork.
4. Run the setup skill. It writes `legal-profile.md` (Cowork) or produces it as a download to add to a Project (chat).
5. Word: install "Claude for Microsoft 365" from AppSource and sign in with the Claude account.
6. **Data terms (Pro and up).** On a personal Free, Pro, Max or Ultra plan, Anthropic's consumer terms apply: turn off
   "Help improve Claude" before using client material, or use a Team or Enterprise plan.
7. **The edition's limits (no disclaimers on outputs):** it runs in Claude, not on a Spaarke server. Firm minimums
   are not enforced; the scripts check the redlines.
8. **Updating:** the procedure L5 establishes (remove and re-upload, or upload a new version).
9. **Anthropic's legal plugins:** held until L8 passes (§6.3).

The zip may be quarantined by mail gateways because it contains `.py`. Also publish it at a download URL (which also
enables `claude --plugin-url`).

## 5. Build

### 5.1 The Claude target

Extend the existing Claude output in `build_accelerator.py` / `build_package.py`; don't add a parallel build.

- **Input:** the individual-base package's skill set (`PACKAGE_PRACTICES`), resolved through each practice's
  `accelerator.yaml`. The standard is read from `standard:`, never from a file name.
- **Output:** `spaarke-legal-v<version>.zip` beside the Cowork zip. `build_package.py`'s `manifest.json` lists its size
  and SHA-256.
- **Gates (all must pass):**
  - the existing gates: skill lint, `description-handoff`, companion caps, model-language gate, version stamp;
  - Claude zip rules: one `.claude-plugin/plugin.json`, one top-level entry, no top-level `bin/`, ≤ 200 MB, ≤ 5,000
    files;
  - `claude plugin validate` when the CLI is on the build machine (skipped with a printed reason otherwise, never
    silently);
  - **Python 3.11 compatibility** of every shipped script (the Claude sandbox may be 3.11; r1 verified 3.12.15, and CI
    runs 3.13). r1 took on 3.11 compatibility (research.md §5); this adds a 3.11 run of the engine tests in CI so it
    stays true;
  - every platform token is resolved (§5.2), and no Cowork-only path is left in the Claude output.

### 5.2 Platform tokens in shared skills

Four shared skills name Cowork-only places in about 14 lines: the profile path
(`Documents/Cowork/Profile/legal-profile.md`), the "Cowork output folder", and hand-offs to "the Word legal plugin".
On Claude, the profile lives in a connected folder or a Project, outputs go wherever Cowork or chat creates files, and
the Word path is Claude for Word.

- Replace those lines with build-time tokens (for example `{{profile_location}}`, `{{output_location}}`,
  `{{word_surface}}`), resolved per target from one table in the build. The build already substitutes `{{version}}`,
  so this extends an existing mechanism.
- The Cowork output must come out **byte-identical** to today's. A golden test proves it.
- Script paths: `scripts/...` relative to the skill folder works in Cowork. In chat it is untested (L1). If L1 shows the
  working directory is not the skill folder, add `{{script_dir}}` (`${CLAUDE_SKILL_DIR}/scripts` on Claude).
- This changes r1-owned shared files, so **a shared-change notice goes to accelerator-r1 before the change**, and the
  change lands as an r1-reviewed PR.

### 5.3 Rule 4 on Claude

Extend the `description-handoff` lint's reserved-name list with Anthropic's legal skill names (the generalist `legal`
plugin's nine and `commercial-legal`'s user-invocable ones), so a shared skill names neither vendor's skills. This is a
proposal to r1, which owns `gates.py`, under the same notice. `review-contract` is already reserved (Microsoft) and is
Anthropic's too.

## 6. Positions first

### 6.1 Why

Anthropic's legal plugins are method only by design: positions come from the customer. Claude for Legal's
`nda-review` needs an `NDA triage positions` section that its own template leaves empty. Spaarke's NDA standard fills
exactly that gap, so it is the most valuable thing v1 adds and works with no Spaarke code.

### 6.2 The seeds

A new build step generates both seeds from the parsed standard (`playbook_parse.py`), never from a hand-kept copy
(D7 item 1):

| Seed | For | Where the user puts it |
|---|---|---|
| `commercial-legal-profile-seed.md` (primary) | Claude for Legal `commercial-legal` | Claude Code: `~/.claude/plugins/config/claude-for-legal/commercial-legal/CLAUDE.md`. Cowork and chat: wherever L3 shows `commercial-legal:review` picks it up (its own path is broken in Cowork, issues #55 and #94) |
| `legal.local.md` | Anthropic's generalist Legal plugin | `.claude/legal.local.md`, or a Cowork connected folder if L3 shows it is found there |

- Each seed names the standard and its version (for example "Spaarke NDA – Mutual v1.3") and carries the Receiving and
  Disclosing baselines as side variants when the seed format allows it.
- Each seed marks positions for attorney sign-off with Claude for Legal's `[review]` tag, so chained outputs read as
  one product. This is a sign-off marker for the attorney, not a disclaimer on review outputs.
- A drift test regenerates both seeds and compares them with the shipped files. A changed standard changes the seeds,
  and nothing else.

### 6.3 Holding the recommendation (Q8)

The seeds ship regardless. Until L8 passes, the README describes them as files **for users who already use** Anthropic's
legal plugins. It does not recommend installing those plugins beside `spaarke-legal`. If L8 shows Anthropic's plugins
take Spaarke's NDA tasks, the README scopes them the way D-A13 scopes Legal for Cowork.

## 7. Profile and provenance

- **Two-layer profile (confirmed).** Team defaults are a reference file inside the plugin (or a shared Team project).
  The user's own `legal-profile.md` lives in a connected folder (Cowork) or a claude.ai Project (chat). The setup skill
  writes it or offers it as a download. This is r1's T-06 pattern; nothing is stored in the plugin.
- **A team playbook in SharePoint**, read through Anthropic's Microsoft 365 connector, is an option for Team users only
  after L6 shows `read_resource` returns usable `.docx` bytes.
- **Provenance:** v1 outputs carry the server's shape, so standalone and connected outputs read alike:
  `edit-plan.schema.json`'s `review_basis` (`posture` required; `playbook`, `version`, `source`, `side`), with
  `side` from its ten values. v1 writes the edit plans the shared engines already read, so this follows from reuse. The line
  reads "Spaarke baseline positions (not tailored) v1.3" with no user playbook, or names the user's playbook and its
  version when one is attached. There are no other labels and no disclaimers (D7 amended).

## 8. Live tests

They run on the owner's own account (Q5). Each result is recorded in `notes/live-tests/` and changes the design only
where the "Changes" column says.

| # | Test | Changes |
|---|---|---|
| L1 | Upload a test zip in chat and Cowork; run the NDA review on a `.docx`; record the Python version and `import docx, lxml`; check the scripts' working directory | Whether the engines run on each surface; whether `{{script_dir}}` is needed (§5.2) |
| L2 | Claude for Word: are plugin skills listed under `/` and do they run; do scripts run; does tracked-changes output give one revision and one comment per clause; does r1's Office.js applier run as written | The Word row of §4.2; whether r1's Word skill is reused unchanged |
| L3 | Does the generalist plugin find `legal.local.md` in a Cowork connected folder; does `commercial-legal:review` use a seed held outside `~/.claude` | Where §6.2 tells users to put each seed |
| L4 | Is `claude-for-legal` in Cowork Discover by default, or must it be added as a marketplace | README install steps for Anthropic's plugins |
| L5 | Re-upload of a self-uploaded plugin: in place or a duplicate; is state kept | README updating step. **Team-org half not tested** until a Team org is available |
| L6 | M365 connector: does `read_resource` return `.docx` bytes; does SharePoint search cover a playbook folder | The SharePoint team-playbook option (§7) |
| L7 | Does an HTML dashboard with inline script render in Claude Desktop's preview | The library dashboard format; fall back to `.xlsx` only |
| L8 | Collision test: with `legal` and `commercial-legal` installed beside `spaarke-legal`, send the G6 shared task set in chat and Cowork; count how many reach Spaarke's skills | Whether the README may recommend Anthropic's plugins (§6.3) |

Local Cowork (Enterprise default) is not tested in v1. The README names the surfaces that were tested. Recheck surfaces
before v1 ships: the unified Chat and Cowork Desktop rollout (managed devices from 2026-11-10) may move them again.

## 9. v2 outline (connected mode)

- The same skill names call the server instead of the local engines once the Spaarke connector is installed. Under D1
  and D4, the NDA review is intake's `IAgreementAi` harness, reached through intake's submit tool inside the one
  Spaarke plugin. The attorney profile is resolved on the server from the signed-in user; results are recorded on the
  server.
- The connector reuses the one tenant registration of the BFF MCP server (C1). r2 adds no second registration and sends
  the consolidation session an R4 row before anything reaches the tenant.
- One `ui://` MCP App widget served by the BFF renders the review grid, library dashboard and redline viewer for both
  Claude and M365 Copilot. v1's self-contained HTML views read embedded JSON or the ext-apps bridge, so v2 reuses them.
- Claude for Word with Azure AI Foundry sign-in: skills come from an admin bootstrap endpoint, which the BFF could serve.
- v2 touches the BFF, so its design revision adds a Placement Justification and a hot-path declaration with `bff=Y`.

## 10. Coordination

| Shared item (D7) | r2's use | Notice needed |
|---|---|---|
| NDA standard | Read through `accelerator.yaml` `standard:`; seeds generated from it | None (read-only) |
| Engines | Shipped unchanged; 3.11 gate | None unless L1 needs an engine fix |
| Positions schema and topic ids | Read by the seed generator | None (read-only) |
| Review rules | Unchanged skill text apart from platform tokens | **Yes**: platform tokens (§5.2) |
| Package rules | New Claude target; extended `description-handoff` names | **Yes**: build target and lint list (§5.1, §5.3) |

- Notices go to accelerator-r1 under the process in `coordination/README.md`, before the change.
- The consolidation session gets no register rows for v1 (nothing reaches the tenant). It hears when v2 design starts.
- `work/spaarke-legal-ai-accelerator-claude-r2` branched on 2026-11-07, before `src/accelerators/` reached master.
  Implementation starts by merging master into the branch.

## 11. Placement, hot paths and new components

```text
<hot-path-declaration>
  <bff>N</bff>              <!-- v1 adds nothing to Sprk.Bff.Api; v2 will (§9) -->
  <spaarkeai>N</spaarkeai>
  <ci-workflows>Y</ci-workflows> <!-- accelerator-tests in ci-standalone-checks.yml (#3772, runs 3.13 today) gains a Python 3.11 engine run and the Claude zip gates -->
  <skill-directives>N</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

Hot files outside the registry: `src/accelerators/build/{build_accelerator,build_package,gates,package_docs}.py` and
the four shared `SKILL.md` files, all owned by accelerator-r1 (§10).

### New components (§11 three-question gate)

| New component | Existing overlap | Can extend instead? | Cost of doing nothing |
|---|---|---|---|
| Claude zip target | `build_accelerator.py` already writes `t0/claude-plugin/<pkg>/` and `<pkg>-claude-format.zip` | **Yes: extend it.** No new build script | Today's output is one practice per zip, with no README, no zip-rule gates and Cowork-only paths, so it can't be emailed as the kit |
| Platform-token table | `{{version}}` substitution in the build | **Yes: extend it** with more tokens | Claude users are told to read `Documents/Cowork/Profile/…` and save to a "Cowork output folder", which don't exist on Claude |
| Positions-seed generator | `render_word_playbook.py` renders the standard to Word from `playbook_parse.py` output | Partly: same parse, new writer. Lives beside the renderer in `core/engines` with a CLI, as #4002 did for the renderer | Without it, the seeds are hand copies of the standard, which D7 item 1 forbids, and Anthropic's plugins run with empty NDA positions |
| Claude README text | `package_docs.py` writes the Cowork package's Read me first | **Yes: extend it** with a Claude variant | The zip has no install steps or data-terms notice |
| `positions/` folder in the zip | None on Claude | n/a (package content) | Seeds have nowhere to ship |

## 12. ADR tensions

No ADR tensions surfaced at design time. v1 adds no BFF surface, Dataverse write path, plugin, auth flow or test
deletion. Skills and scripts embed no secrets and make no LLM or network calls (standing directive).

## 13. Risks

| Risk | Effect | Handling |
|---|---|---|
| Claude chat runs scripts from another working directory | Every skill's `scripts/...` call fails in chat | L1; the `{{script_dir}}` token (§5.2) |
| Claude for Word doesn't run scripts | No packaged redline from Word | Word steps are instruction-only; the full review stays in chat and Cowork |
| Anthropic's plugins take Spaarke's tasks (as G6 found with Legal for Cowork) | Users get a generic review | Q8 hold; L8; README scoping |
| Positions first, but the README holds the plugin recommendation | The lead deliverable has fewer users until L8 passes | Accepted for now. Seeds still serve users who already run Anthropic's plugins |
| Mail gateways quarantine `.py` zips | The kit never arrives | Download URL beside the email |
| No auto-update for uploaded zips | Users stay on old versions | README update step (L5); version in every output's provenance line |
| Surfaces shift again (Chat + Cowork Desktop rollout) | README steps go stale | Recheck before ship (§8) |

## 14. Acceptance (v1)

1. One build command produces `spaarke-legal-v<version>.zip` and all gates in §5.1 pass. A zip with a top-level `bin/`,
   two `plugin.json` files or an unresolved token fails the build (must-fire controls).
2. The Cowork package built after the platform-token change is byte-identical to the one built before it.
3. Both seeds regenerate identically from the declared standard. Changing `standard:` changes them with no r2 edit.
4. The skill texts name no Microsoft or Anthropic legal skill (`description-handoff` with the extended list).
5. L1 passes in chat and Cowork on the owner's account: the NDA review on the sample NDA gives the five outputs, and
   `check_outputs.py` passes.
6. Every output carries a provenance line in the `review_basis` shape (§7) and no disclaimer.
7. The README states the install steps, the data-terms notice and the tested surfaces, and recommends Anthropic's
   plugins only if L8 passed.
8. L2–L8 results are recorded, each with the design change it caused or "no change".
