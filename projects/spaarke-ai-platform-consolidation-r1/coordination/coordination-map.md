# Coordination map — who owns what in Microsoft 365 Copilot

> Kept by spaarke-ai-platform-consolidation-r1 (copilot-platform-coordination was folded into it on 2026-12-04; `handover-2026-12-04.md` §6). Last updated 2026-12-27. Peer messages are information, not owner approval.
> Deploys to dev: the **release-coordinator** session only (owner 2026-12-23; `docs/procedures/release-coordination.md`). Older rows that say "via uac-r2" describe the rule at their date.

| Project | Session | Owns (Copilot) | Inventory rows | Status / next Copilot milestone |
|---|---|---|---|---|
| spaarkeai-mcp-bff-api-r1, then -r2 and **-r3** | `mcp-r3` (initialized 2026-12-12), `mcp-r2` until its wrap-up | The BFF MCP server (`/mcp/{area}`), its **single** tenant registration ("Spaarke MCP"), the OAuth registration and Entra client, the plugin package (task 040), the `spaarke-decisions` skill and widgets | C1, C2, A1, A2 | The plugin package is live as C3 (v1.4.0, 2026-12-22; `tenant-inventory.md` C3). mcp-r3 adds record tools: guides in PR #4676, open on 2026-12-27 |
| spaarke-legal-ai-accelerator-r1 | `acclerator-r1` | NDA, Legal Hold and Legal Review agents and skills; the four-tier package; T0/T1 practice content | D2, D3, D4, S1–S6, X1 | Renames skills to `spaarke-*` at next plugin build; owner W-tests pending. **2026-12-04 (specialist report, raised by mcp-r1):** its Cowork skills `spaarke-nda-review`, `spaarke-nda-library-review` and `spaarke-legal-hold-review` (draft PR #2528) review inside the skill and call no Spaarke service. The project was told about D1, D2 and PR #3665 on 2026-12-04. **Decision D7 (owner, 2026-12-04; platform model §5.1):** this is the sanctioned **standalone edition**, not a convergence target and not a thin client. Its five single-sourced items are tracked below |
| spaarke-legal-ai-accelerator-claude-r2 | live since 2026-12-04 (`local_ff40c702-3e3d-41b7-b026-ee92b12ffe8e`) | The Claude edition of the accelerator. Pre-design: notes from 2026-11-07/09; branch `work/spaarke-legal-ai-accelerator-claude-r2`; worktree `C:\code_files\spaarke-wt-spaarke-legal-ai-accelerator-claude-r2` | none | Added 2026-12-04 (specialist report, raised by mcp-r1). **Its position (received from the session 2026-12-04; `research.md` §9, commit `a49a5e7ab4`, not pushed yet):** v2, "connected mode", makes the `spaarke-legal` Claude plugin's review skills thin clients of the server capability. NDA review is intake's `IAgreementAi`, reached through intake's submit tool in the one Spaarke plugin (D1/D4). Skill names match the M365 manifest. The connector uses OAuth with the signed-in user's identity, never an AgentId header, and the server writes `sprk_playbookrun` (D3). v1, "email a zip", is the owner-scoped get-started kit with no Spaarke server, tenant or identity. It reviews in Claude's sandbox with r1's deterministic engines and the user's own profile file, and writes no Spaarke record. It is claimed as the offline variant under PR #3665 §5. There is no firm-floor claim (its "not verified by Spaarke" output label is superseded: D7 as amended puts no disclaimer on outputs), and the positions seed comes from the one NDA standard (D2, Mutual v1.2). specialist-legal-agents-r1 sees no conflict. **D7 (owner, 2026-12-04)** sanctions v1 as part of the standalone edition (recorded by r2 in `research.md` §9; latest commit `f79ca34080`, local, not pushed). **Owner 2026-12-04, "Keep it separate"** (relayed by specialist-legal-agents-r1; its `decisions.md`, `b4534306ba`): it stays a separate project, not folded into accelerator-r1. Its v1 kit stays under D7's single-source rules and checks D7-1 to D7-4. No tenant artifact, Dataverse row or BFF change. Any future one goes through R4, including any OAuth client or Entra registration that v2's connector needs |
| specialist-legal-agents-r1 (#3002) and specialist-legal-agents-contracts-r2 | `specialist-legal-agents-r1` | Persona (archetype) agents per practice area, T2/T3 runtime | the **Spaarke Contracts** agent inside C3 | contracts-r2 is on master (#4397, 2026-12-24). It added six optional `sprk_playbookrun` columns: `sprk_profileversion`, `sprk_gatedecision`, `sprk_routecode`, `sprk_reviewref`, `sprk_conversationhash`, `sprk_agenthash` (confirmed by mcp-r2 2026-12-07, spec FR-24a). **Superseded direction:** one Spaarke agent, specialists as server workflow steps (owner 2026-12-23, `docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md` §0) |
| spaarke-rules-engine-r1 | `rules-engine-r1`, branch `work/spaarke-rules-engine-r1` | nothing in Copilot | none | It uses the shared run contract (task 061). It was first named owner of the Durable Task host (spec, 2026-12-06); since 2026-12-23 the host is its own project, next row |
| spaarke-durable-workflow-host-r1 (#4582) | none of its own; files on `work/spaarke-ai-platform-consolidation-r1` | nothing in Copilot | none | Owns the Durable Task host (owner 2026-12-23, "Its own project"). First workflow: bulk document review. Trial Step A passed; Step B and the build are not approved |
| ai-m365-copilot-integration | none live | The April "Spaarke AI" declarative agent and bot | D1, A3 | Owner decision on D1 |
| customer-provisioning-orchestration-r1 | `provisioning-r1` | Per-customer "Spaarke AI" Copilot agent template and render (task 257, `publish-copilot-agent-template.yml`); customer IT uploads it in customer tenants | none in dev (confirmed 2026-11-23: neither D1 row is theirs) | Added 2026-11-23: a Copilot publisher for customer tenants only (customer IT uploads; test upload planned in the Dewey tenant). Agreed to send an R4 row before any dev-tenant upload |
| unknown | — | "Spaarke Dataverse MCP" Copilot Studio agent (one copy); "Copilot in Power Apps" drafts | D5, D6, D7 | Owner to name an owner |
| spaarke-ai-platform-consolidation-r1 (was copilot-platform-coordination) | this session | The inventory, the registration rules, the removal list, telling projects when a removal trigger passes | all (register only) | Owner approval of rules + removal list |

## Cross-project decisions this project tracks

| Decision | Owner of the decision | Depends on |
|---|---|---|
| ~~Package shape: skills only vs package carries the one connector (R2)~~ Settled by what shipped: one plugin with no `agentConnectors`; v1.4.0 adds one agent with a private action (R1′). Register C3 | mcp-r1 task 040, owner | — |
| ~~D-A7: specialist NDA review client-side or server-side~~ Decided 2026-12-04, server-side (G1 variant c), extending intake's `IAgreementAi`; runs write `sprk_playbookrun` through `PlaybookRunRecordStore` | owner (specialist `phase0/G1-decision.md`) | consolidation #3660 writer |
| ~~D-A13: Microsoft Legal for Cowork for Spaarke users~~ Decided 2026-12-05: off (admin Block or group scope); the Word legal plugin stays on. Register §6 M1/M2; #3737 | owner (specialist `notes/legal-for-cowork-off-protocol.md`) | Spaarke general contract review and redline summary live in the tenant |
| Who owns the NDA agent in the tenant (one Spaarke NDA agent per tenant?) | owner (specialist-legal-agents-r1 D-A11) | accelerator R1 close |
| Whether "Spaarke AI" (D1) stays | owner | — |
| ~~Park accelerator-claude-r2, or fold it into accelerator-r1~~ Decided 2026-12-04: kept separate | owner | — |

## D7: what the standalone edition single-sources (owner, 2026-12-04)

The Legal AI Accelerator (accelerator-r1, and accelerator-claude-r2's v1 kit) is a sanctioned standalone edition covering **all four accelerator tiers** (owner "Yes, all tiers", 2026-12-04, relayed by acclerator-r1; §5.1 commit `b8d35d3b55`):
- an individual's base and advanced tiers: a zip and instructions, with a Cowork or Claude licence;
- a team without IT: shared Agent Builder agents;
- a team with IT: packaged agents an admin deploys.

None of the tiers uses a Spaarke server, and the review runs inside the skill. Uploads to the dev tenant still follow R1–R8 and need a register row first. It may own its orchestration, storage and packaging. It must not own a copy of these five things; source: `docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md` §5.1, PR #3665, commit `ca14c5af89`. Firm floors are not enforced in this edition. That describes the edition; its outputs carry **no disclaimer**, only the accelerator's existing provenance line naming the playbook applied (owner amendment 2026-12-04, as relayed by acclerator-r1; §5.1 commit `64914bb264`).

| # | Single-sourced item | Status (2026-12-04) | In flight (2026-12-06; **state on 2026-12-27** first) |
|---|---|---|---|
| 1 | The NDA standard (D2, Mutual v1.2), one file both editions build from | Check to build: consolidation-r1, Phase 2b (D7-1). Content: intake-r1 | **Done 2026-12-09.** Check on master: `D7SharedNdaStandardGuardTests` (#3851 `55819dfa64`). All four steps merged: #3839 (`64404e02b0`), #3855 (`60a29206d5`), #3857 (`07807aec50`, 2026-12-08), #3974 (`9331227165`, v1.2 deleted). Both editions use Mutual v1.3. *History:* Accelerator RC1 (notice 2026-12-06): Mutual **v1.3** (24 topics, 20 with model language, 4 `n/a`) and new one-sided baselines **Receiving v1.0** and **Disclosing v1.0**. Proposed order: (1) accelerator cleanup PR; (2) content PR adds the new files and keeps v1.2; (3) BFF PR moves its pin to v1.3; (4) accelerator deletes v1.2. Waiting on intake and specialist. **Gap:** the existing test (`AgreementEditPlanPinnedStandardContractTests`) compares the BFF pin with the v1.2 file *by name*, so from step 2 to step 3 the accelerator ships v1.3 while the server reviews against v1.2 and nothing fails. **Closed by** (acclerator-r1, 2026-12-06): steps 2 and 3 merge back to back (intake builds step 3 from the content PR's branch), with no UAT build from master between them. The content PR adds one declaration of the shipped NDA standard in `src/accelerators/practices/nda/accelerator.yaml`, read by the package build, the skills' baseline copy and the parser's provenance line; D7-1 compares the BFF pin's content and version with the file that declaration names (key name to follow). Owner (intake session, 2026-12-06, "yes ensure all resources are aligned"): the server moves to Mutual v1.3, **mutual-only for R1**, so the Receiving and Disclosing baselines are a known difference between the editions for R1 |
| 2 | The deterministic engines: `src/accelerators` is the one source, and intake's engine job is built from it | Check to build: consolidation-r1, Phase 2b (D7-2). Content: accelerator-r1; intake-r1 agrees its image build | **Check on master:** `D7EngineImageSourceGuardTests` (task 025, #4019 `ede929d09a`). Since then: #3945 (`7be95c68f4`) widened `edit-plan.schema.json` `review_basis.side` to ten sides in the accelerator copy and the BFF copy, held equal by a test; #4002 (`7c6dfc81f9`) moved the Word playbook renderer into `core/engines`. The quote check has one shared case file for its Python and C# versions: `tests/fixtures/check-quote-parity/cases.json`. *History:* RC1: additive only. `playbook_parse.py` reads `Model language: n/a` as "no clause by design" (optional `model_language_na`); new `--check-plan` mode. `ooxml_redline.py`, `check_outputs.py` and `edit-plan.schema.json` unchanged. Intake's image picks them up at its next build |
| 3 | The positions schema and topic ids, so a profile file imports into Spaarke (the upgrade path) | Check to build: consolidation-r1, Phase 2b (D7-3), **after** the positions schema from specialist Phase 1. Content: specialist-legal-agents-r1 | **Not built.** Task 027 waits for the positions schema. *History:* RC1: topic ids unchanged; optional `model_language_na` only. Receiving covers 20 of 24 topics by design |
| 4 | The review rules: skill review text and the `agreement-edit-plan` Action prompt come from one source, or a drift check fails | Check to build: consolidation-r1, Phase 2b (D7-4). Content: intake-r1 (the prompt), accelerator-r1 (the skill text) | **Written, not merged.** Task 026: a list of 21 rules and `D7ReviewRuleListGuardTests`, on `work/spaarke-ai-platform-consolidation-r1`. intake-r1 agreed 2026-12-24; accelerator-r1 was asked again 2026-12-27. Owner decisions 2026-12-25: a clause at the Fallback is accepted; the governing-law state is a party's home state only. Open differences: `../notes/026-d7-4-rule-inventory.md`. *History:* Known server gaps: (a) the #3536 fallback rule; (b) house positions (accelerator PR #3694). RC1 adds four skill rules the Action prompt should match: model language inserted word for word, with only party role names changed to the agreement's defined terms; `n/a` means no clause; no disclaimers; the parser, not prose, writes the shipped baseline's provenance line |
| 5 | The package rules: same skill names, `scripts/quality/check-copilot-packages.py` on every build | **Enforced** since #3592 | RC1 renames the plugin `spaarke-nda-mvp` → `spaarke-nda`, new app id `622bf89e-afd3-5a07-bc95-c3dbb235a77c`. The build marks it NOT UPLOADABLE until it has a register row. No tenant upload planned (UAT uses skill folders); a row comes first |

**Checks 1–4: built by spaarke-ai-platform-consolidation-r1** (owner, "Yes, consolidation", 2026-12-04, relayed by specialist-legal-agents-r1). Each ships with must-fire and must-not-fire controls. The content stays with its owners. This project reports drift it sees to the owning sessions and the owner. Changes to any of the five go through the shared-change notice (`README.md`).

### Shared-change notices received

| Date | From | Notice | Items | Status |
|---|---|---|---|---|
| 2026-12-06 | acclerator-r1 | `projects/spaarke-legal-ai-accelerator-r1/notes/shared-change-notice-rc1-2026-12-06.md` (`d7c7984e50`, branch `work/spaarke-legal-ai-accelerator-r1`) | D7-1 to D7-5 | Done: all four steps merged by 2026-12-09 (D7 row 1) |
| 2026-12-08 | acclerator-r1 | Same file, notice 2 | v1.2 delete; ten sides in `edit-plan.schema.json` | No objection. Merged: #3974, #3945 |
| 2026-12-08 | contracts-r2 | `projects/specialist-legal-agents-contracts-r2/notes/shared-change-notice-014-engine-operations-2026-12-08.md` | New engine-job operations on `sprk_playbookrun` runs | Agreed with conditions (one operation map, no second dispatcher, rows only through `PlaybookRunRecordStore`). On master with #4397 |
| 2026-12-09 | acclerator-r1 | Session message (notice 3) | Renderer moves to `core/engines` | No objection. Merged: #4002 |
| 2026-12-10 | acclerator-r1 | Session message | `check_quote` ported to C#, one shared case file | Recorded in D7 row 2 |
| 2026-12-10 | mcp-r2 | #4026, #4027, #4033, #4035 | Plugin v1.2.0 | Register C3 |
| 2026-12-10 | uac-r2 | #4013 | Run and chat tables are app-only for end users | Task 031's read rule stays in the BFF read path |

### Shared-change notices sent

| Date | To | Items | Status |
|---|---|---|---|
| 2026-12-08 | mcp-r2 | Tasks 030, 031, 061, 062: run rows, read rule, typed run arguments, "on behalf of" | Agreed with conditions. Merged: #4074, #4086, #4096 |
| 2026-12-08 | mcp-r2 | Task 013: cancel through `IPlaybookRunAi` | Agreed. Merged: #3944 (`7ec565ee5d`) |
| 2026-12-08 | mcp-r2, intake-r1 | Tasks 020, 021: node-engine and facades ratchets | No objection. Merged: #4019 |
| 2026-12-08 | intake-r1, acclerator-r1 | Task 025: D7-2 guard | Agreed. Merged: #4019 |
| 2026-12-08 | intake-r1, contracts-r2 | Task 022: no third durable host | Agreed. Merged: #4019; one false positive fixed in #4050 |
| 2026-12-08, 2026-12-24 | intake-r1 | Task 026: D7-4 rule list | Agreed for the prompt side, two corrections applied |
| 2026-12-27 | acclerator-r1 | Task 026: list, path and skill side | Waiting for the answer |
| 2026-12-24 to 2026-12-27 | intake-r1 | Task 063c: intake's run writes move to the shared runner | Diff agreed at `aa4d832c3d`. Merges only after intake closes its Phase 1 |

Source of the session-message rows: `../notes/drafts/pending-coordination-log.md`, except the last three (`../notes/026-d7-4-rule-inventory.md`, `../current-task.md`).

## Notified (2026-11-23)

| Session | Sent | Reply |
|---|---|---|
| mcp-r1 | 2026-11-23 | **Ack 2026-11-23:** rows C1/C2/A1/A2 correct. Order: #2587 → master; uac-r2 dev deploy from master without the spike, `Mcp:Enabled` on (task 041, owner per-SHA go); 040 builds the skills-only package (slug `spaarke`, skill `spaarke-decisions`, no `agentConnectors`, owner + test user, KEEP); T10 runs on it. Inventory row comes before upload |
| acclerator-r1 | 2026-11-23 | **Reply 2026-11-23:** skills are OneDrive per-user folders, not tenant uploads; no plugin upload since X1. D2–D4 are the owner's Copilot Studio agents (instruction version unconfirmed); the D4 zip was never uploaded. S4 still needed. S5 remove agreed. Skill renaming is an open owner decision on their side (OD-20/OD-42). First R4 row: P1 "Spaarke Word Probe" plugin. Agrees to R4/R5/R7 as working practice |
| specialist-legal-agents-r1 setup session | 2026-11-23 | **Ack 2026-11-23:** adopts R1–R5 (design.md §10, commit `c88ef768e5`; standing directive in its current-task.md). No tenant artifacts yet. First will be a Phase 0 G1 test agent, which waits on gate A0 and D-A11; its row comes before creation. Will report when the owner decides D-A11 (drives D2–D4) |

## Changes 2026-12-12 to 2026-12-27

| What changed | Source |
|---|---|
| **Contracts-r2 is on master.** Its `ContractReviewJobHandler` is the one allowed exception to the "no third runner" guard until task 063l moves it onto the core. | #4397; `NoThirdDurableHostGuardTests` |
| **Assistant and Copilot search:** the Assistant's document search uses the shared as-caller search (task 050). Record lookup and briefing stay separate because they answer different questions (051 and 052 closed). | #4148 (`83557829bd`); owner 2026-12-12, `../notes/decisions.md` |
| **Architecture text:** one Spaarke agent, specialists as server workflow steps, the server writes the first full draft, patents second. | Owner 2026-12-23; `docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md` §0, §6.1 |
| **Intake:** the email door is on master, off by default, and so is "Submit as request". Its Phase 1 is still open, so 063c to 063g wait. | #4746 (`bc95e5efb4`), #4778 (`5dec955e46`) |
| **Deploys and merges:** one release coordinator session deploys dev. This project merges its own PRs when the merge rule holds. | Owner 2026-12-23; `docs/procedures/release-coordination.md`, `../notes/decisions.md` |

## Changes 2026-12-06 to 2026-12-11

Kept as written on 2026-12-11; the section above is newer.

| What changed | Source |
|---|---|
| **Copilot plugin package (C3), review role:** consolidation-r1 now reviews changes to the Spaarke plugin package, after mcp-r2 (FR-24). The owner's words: "if that is helpful and you're available then that's fine". | #4101 (`7cf068f11c`), `tenant-inventory.md` C3 |
| **Plugin v1.4.0 (live 2026-12-22; first planned as v1.3.0, which shipped as the `spaarke-search` skill on 2026-12-15):** specialist-legal-agents-contracts-r2 adds one declarative agent, **Spaarke Contracts**. It has one private MCP action on `/mcp/legal-operations` allowing a closed list of five tools (R1′), and still no `agentConnectors`. The package was approved after re-check: 8 findings fixed, 93/93 tests pass. The owner uploaded it 2026-12-22; the agent check in the tenant is contracts-r2 task 042. | `work/specialist-legal-agents-contracts-r2` `d41ab90f22`; #4101 |
| **One shared runner (owner priority).** The runner core is on master and the design is agreed by intake-pipeline-r1, uac-r2, mcp-r2 and contracts-r2. Steps 063c–e and 063g, which move intake onto the core, wait for intake's "Phase 1 closed". | #4117 (`299564cde5`, 063a/b), #4124 (`5e3bd8dfea`, 063f), `notes/task-063-design.md` §8–§12 |
| **Contracts-r2's run steps:** 022, 023, 024 and 025 build on the core from the start. Its 020/021 runs move onto the core in 063l, straight after its first master merge. Until then its `ContractReviewJobHandler` is the one allowed "third runner" exception, and whichever of 063j and the contracts merge lands second adds it. | Owner 2026-12-11: "Yes, build on the core where possible"; design §11–§12 |
| **Run records (`sprk_playbookrun`):** every run kind has a row (030). The read rule (031) and the server-set `sprk_onbehalfofuser` (062) are live, and six read-decision columns are writer-only. `onBehalfOfScope` lives in `sprk_inputcontextjson`. | #4074, #4086, #4096 (dev candidates 77/78), #4124 (candidate 79) |
| **Dev BFF:** candidate 78 has been live since 2026-12-11 17:51Z (master `a8eaba0ae6`). Candidate 79 carries #4124. | uac-r2 LIVE notice |
| **Intake Phase 1:** the owner's sitting is under way. Front Door and Console submits reach Awaiting approval, status emails are on for NDA-A, and A6 is ready. Approve, reject and bell checks follow intake's approval-screen fixes. | intake-pipeline-r1 messages 2026-12-11 |