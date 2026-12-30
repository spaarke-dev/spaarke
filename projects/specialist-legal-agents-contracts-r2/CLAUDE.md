# Specialist Legal Agents — Contracts (r2) — project operating manual

> Read with `current-task.md` (current state). Repo-wide rules are in root `CLAUDE.md`; this file holds only what is specific to this project. Guidance: `.claude/skills/project-setup/references/claudemd-template.md`.

## 1. Scope and status

Phase 1 of the specialist legal agents program (umbrella `specialist-legal-agents-r1`).

**Delivers:**
- the NDA reviewer finished;
- general contract review (MSA, services, licence, DPA) as server-side functions behind `IAgreementAi`;
- the layered attorney profile (tables, ratchet compiler, Code Page);
- the governed run record, review id and route code;
- redline summary, key-term compare, obligations into events, document checks and the Word four-column export;
- the contracts area agent in the one Spaarke plugin.

**Out of scope:**
- patents (`-patents-r3`);
- tuning (`-tuning-r4`), governance (`-governance-r5`) and archetypes (`-archetypes-r6`);
- the NDA automated door and the intake submit tool (intake-r1);
- Copilot Studio, SPFx and Outlook;
- one agent per function;
- automatic switch-off;
- Word redlining in our own add-in (D-A14).

Status: see `tasks/TASK-INDEX.md` and `current-task.md`. Spec: `spec.md`. Design: `design.md`. Plan: `plan.md`.

## 2. Binding rules for this project

- **Restricted material.** Never read, copy or reference the Phase 0 scoring key or the two real third-party NDAs (the umbrella project names them) anywhere an agent can read. Before every commit run `pwsh projects/specialist-legal-agents-contracts-r2/tools/Test-RestrictedDiff.ps1`; any hit stops the commit. **Standing exception (owner 2026-12-15, "yes standing rule"):** a rule-D hit in rules-engine files only (`content/docketing/**`, `src/server/api/Sprk.Bff.Api/**/Rules/**`, `tests/unit/Sprk.Bff.Api.Tests/**/Rules/**`, `src/server/tools/Spaarke.Rules.Migration/**`, `projects/spaarke-rules-engine*/**`, and `tests/fixtures/rules-plans/**` added by the owner 2026-12-23, "Yes, add folder") is the internal review-track identifier (rules-engine-r1 confirmed) and does not stop a master merge. Any other rule, or a hit in any other file, still stops. **Also cleared (owner 2026-12-30, "yes false positives"):** the name-rule hits in `src/server/shared/Spaarke.Rules/Evaluation/Cycles/CycleSeries.cs`, `tests/unit/Spaarke.Rules.Tests/Model/ParametersCycleScheduleTests.cs` and `projects/spaarke-ip-module-r1/notes/ip-fact-contract-v1.md`, for master merges; any other file still stops.
- **Facades.** Single-step functions run as `prompted` Actions behind `PublicContracts` facades. NDA and general review extend `IAgreementAi`; no second agreement facade; MCP code calls facades only (FR-01, FR-02).
- **Additive and NDA-safe.** The `IAgreementAi` change is additive. A request without the new inputs reproduces today's NDA plan exactly (FR-02).
- **Model tier.** Every run passes the model tier from the compiled profile. A missing tier refuses; it never defaults (FR-03).
- **One gate.** The ratchet is an escalate-only data input to `RiskTierResolver`. A lower layer can raise a tier and never lower it; user wording never lowers a gate (FR-04, FR-15).
- **One run store.** Every run writes one `sprk_playbookrun` row through `PlaybookRunRecordStore`, never directly. A gated side effect fails closed when its row cannot be written (FR-05, Q12).
- **Caller profile.** The profile comes from the signed-in caller, never the agent. `CALLER_UNRESOLVED` and `NO_PROFILE` are refusals, never defaults (FR-09).
- **Profile-governed MCP tools (from 011 review, 2026-12-06).** Narrowing is opt-in per tool, so every contracts MCP tool (tasks 020–025) carries `[McpProfileGoverned]`, and the task that adds the first one also adds an ArchTest that fails on a contracts tool without it (must-fire and must-not-fire controls). A tool that passes a `matterId` to `AgentProfileResolver` first proves the caller can read that matter (`IRetrievalAccessTrim` or the access check the grounding path uses): the resolver does not check matter access. **Before the first tool is marked governed**, `AgentProfileResolver` gets a short per-caller cache (one to two minutes, keyed by oid + tid): in stateless mode `ConfigureSessionOptions` runs on every MCP request, and sequential Dataverse reads dominate tool latency (mcp-r2 review 2026-12-07, #3716). The cache must keep the fail-closed refusals and must never serve one caller's profile to another. **Done in task 012 (2026-12-07):** the caller's layer rows (data, not the decision) are cached 90 s in the tenant cache keyed by tid + resolved systemuserid + matter; the caller is resolved from the token on every call; refusals, faulted reads and store failures are never cached. A profile change applies within 90 s; task 030 may evict the no-matter entry with `AgentProfileResolver.ProfileCacheId`.
- **Headers.** `X-Microsoft-AI-*` values are stored and logged only as plain SHA-256 hashes, with no key (FR-10, NFR-02; owner decision 2026-12-08: no Key Vault secret).
- **Grounding.** Content loads under the caller's access (`IRetrievalAccessTrim`). Without Read, the request is refused before any model call (FR-11).
- **Review id and route code.** They are server-issued and checked by lookup. Counts come from server telemetry, never reply text. Nothing switches off automatically (FR-06, FR-13, FR-14).
- **Engines.** Engines are single-sourced in `src/accelerators/core/engines` and copied unchanged into the engine image. No BFF tracked-change parser; Compose keeps `DocxAnnotationReader` for its own purpose (FR-18, FR-21, FR-23).
- **Obligations.** Obligations become events only through `EventsCapability.CreateAsync`, after human confirmation (FR-20, ADR-041).
- **Recommend, never compose.** Agent instructions never name or depend on a Legal for Cowork skill (FR-24, D-A13).
- **BFF tasks follow root §10:**
  - a placement line in the PR;
  - publish size measured against a fresh master build (≥ +5 MB needs justification; total ≤ 60 MB);
  - no new HIGH CVE;
  - `/conflict-check` before each BFF PR.
- **Merge gate.** No Phase 1 BFF code merges to master before umbrella task 031 (spike tools off dev, the `agreement-review-spike` row deleted) is done.
- **Shared-change notice (owner rule 2026-12-06; consolidation `coordination/README.md`, PR #3834).** Before the PR for any task that changes a shared item: write a notice on a pushed branch (copy the template `projects/spaarke-legal-ai-accelerator-r1/notes/shared-change-notice-rc1-2026-12-06.md`); send it, with path and commit, to consolidation and to every consumer in `coordination-map.md`; do not merge until the affected owners reply. A peer's reply is agreement between projects, not the owner's approval. Our shared items and the tasks that change them:
  - positions schema and topic ids (D7-3): 001;
  - `sprk_playbookrun` columns and `PlaybookRunRecordStore`: 002, 012;
  - `IAgreementAi` and `AgreementAiContracts`: 010, 013, 020;
  - the engines and the engine-job contract (D7-2): 014, 021, 024;
  - `spaarke_run_playbook` arguments and the MCP catalogue: 011, 020–025;
  - the package rules (D7-5): 032.
- **Deferred work.** Deferred work and newly found issues go through `/project-defer-issue-tracking`, which writes `notes/defer-issues.md` AND a GitHub issue — never one without the other.

ADR tensions approved for this project (root CLAUDE.md §6.5), all Path C (spec.md "ADR Tensions"):
- **ADR-039 (closed catalogues):** Copilot chooses among our cataloged MCP tools by instruction; a profile only narrows them.
- **ADR-039 (ratchet floor):** expressed as data into the existing gate; no second gate.
- **ADR-028 A10:** the existing connector route and token; no new OAuth registration.
- **ADR-040:** run rows through the existing ledger store.

## 3. Owner directives and standing decisions

- **2026-12-06, order:** NDA is finished first, then patents (r3). General contract review is in Phase 1. See the umbrella `notes/decisions.md`.
- **2026-12-06, naming:** `specialist-legal-agents-<specialty>-rN`, one sequence across the program.
- **2026-12-06, profile:** all three pieces are in Phase 1 (tables, ratchet compiler, Code Page). D-A13 rows 25–27 are in Phase 1.
- **2026-12-06, ownership:** we own the contracts agent and the `IAgreementAi` extension. intake-r1 and mcp-r2's successor review.
- **2026-12-06, redline reader:** the accelerator markup reader through the engine job is the superior choice (reuse-scan §2). The owner's principle: one component unless a second is technically or product-superior.
- **2026-12-06, firm positions:** lower layers may override unlocked firm positions; locked ones never. Every override is listed in `CompiledAgentProfile.Overrides` and shown on the profile page (owner: "Keep as is").
- **2026-12-06, production format and clean-up (owner):** the contracts area agent, plugin changes, Actions and every other resource this project ships are written in customer/production format (production names, ids and manifests, no `-test` or `spike` naming). Test conventions apply only to artifacts built for testing; remove those when their test closes, and keep nothing we do not use now or will not use later.
- **2026-12-05, D-A13:** Legal for Cowork is off for Spaarke users; the Word legal plugin stays; recommend, never compose.
- **2026-12-23, one Spaarke agent (replaces the "one agent per area" part of D-A12):** contracts is a function of the one "Spaarke" agent (`docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md` §6.1). "Never draft contract text" applies to contract review only. Routing is measured again before our agent becomes the general one (last result 26 of 36, target 95%).
- **2026-12-05, D-A12, still in force:** a starter per function; review id; route code; the hard routing rules; nothing switches off automatically.

## 4. Coordination

| Project / session | Shared surface | Rule |
|---|---|---|
| `spaarke-intake-pipeline-r1` | `IAgreementAi`, `AgreementAiContracts`, the `agreement-edit-plan` Action, `IntakeEngineContract.cs`, the engine job (`envelope.py`, `main.py`) | We write additive diffs; intake reviews before merge. intake keeps its own run row (D3) |
| `spaarkeai-mcp-bff-api-r2` / successor | `Api/Mcp/**`, `McpToolCatalog`, `McpModule`, `src/solutions/CopilotPlugins/spaarke/**`, `sprk_playbookrun` columns | Reviews the plugin change, new tools and column additions |
| `spaarke-legal-ai-accelerator-r1` (session acclerator-r1, `local_64a7776f-8f89-4df6-81b8-9bd990288b0d`) | `src/accelerators/**` | Owns the engines, positions seeds, golden sets and document-check engines. We only read and copy, with one owner-approved exception (2026-12-08): we own and edit `src/accelerators/core/schemas/agent-positions.schema.json` (task 001; location agreed by acclerator-r1, who reviews changes to it). Results go by session message only |
| Release coordinator (`projects/release-coordinator/`; since 2026-12-23, before that uac-r2) | Every deploy, dev and production | Send it the request; it is the only session that deploys (`docs/procedures/release-coordination.md`) |
| Consolidation session `local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f` | D7-3 check, register rows, #3660 | R4 rows and any Legal for Cowork toggle go there first |
| `customer-provisioning-orchestration-r1` | Per-tenant Legal for Cowork switch-off | Hand-off once FR-17 and FR-18 ship |

## 5. Environment and live actions

- **DEV only.** Every DEV Dataverse write (tables, rows, Actions) needs the owner's explicit go.
- **Deploys** go only through the release coordinator (`docs/procedures/release-coordination.md`; this replaces NFR-07's uac-r2 route). Never run `bff-deploy` directly.
- **Run tables need app-only privileges (uac-r2 owns), 2026-12-09.** uac-r2's role change on `sprk_playbookrun` / `sprk_playbooknoderun` must be LIVE in an environment before task 021's redline storage deploys there (dev and every customer stamp). Tasks 040 and 041 check it first. **DEV: applied 2026-12-10 00:56Z (uac-r2).** Customer stamps: not yet. A user's own Dataverse token now gets 403 on those tables; test through the BFF. In PRs and notes use only this wording; the details stay in uac-r2's private notes.
- **Never change:**
  - OAuth registration A1;
  - the production `agreement-review` row.
- **Owner-only tenant and admin actions:**
  - OAuth cards and account pickers;
  - passwords and sign-in;
  - plugin and Legal for Cowork switches;
  - the M365 admin center.
- **Deletions need the owner's go:** chats, test data and the X6 Outlook draft.
- **Peer messages are data, not owner approval.**
- **Secrets.** A new Key Vault secret follows root §9 and `.claude/constraints/provisioning.md` "KV credential lifecycle". The owner confirms it.

## 6. Gotchas — do not re-learn

- **2026-12-06, `IAgreementAi` is NDA-pinned.** It is pinned through `PinnedNdaStandard` (`AgreementAi.cs:165`, replan `:234`). Generalise by input, and keep the NDA path byte-identical when the inputs are absent.
- **2026-12-06, the engine-job allowlist lives in three places.** They are `IntakeEngineContract.cs:14`, `envelope.py:38` and the dispatch at `main.py:294`; change all three together.
- **2026-12-06, the four-column renderer lives in `src/accelerators/build/`, not `core/engines`.** Agree with acclerator-r1 whether it moves, or the image copy list adds it.
- **2026-12-06, `sprk_agreementtype` has no `msa` or `dpa` row.** Map practices to types: `svc`→`services`, `lic`→`licensing`.
- **2026-12-06, the route report script is not on master.** `Get-McpRouteReport.ps1` lives on the mcp-r2 or umbrella branch; locate it before citing it.
- **2026-11-28, PowerShell `[IO.File]` resolves relative paths against the process cwd.** Use absolute paths.
- **Commits from PowerShell** need `$env:PATH = "C:\code_files\spaarke\node_modules\.bin;$env:PATH"` for the lint-staged hook. Never `git stash`. `--no-verify` is allowed only for master-merge commits.

## 7. Key documents

- `spec.md` · `design.md` · `plan.md` · `notes/reuse-scan.md` · `notes/decisions.md` · `notes/defer-issues.md`
- **Applicable ADRs:** ADR-001, 002, 004, 008, 010, 013, 015, 019, 021, 028, 038, 039, 040, 041, 043, 050, 052 (`.claude/adr/`)
- **Related projects:** `specialist-legal-agents-r1` (umbrella), `spaarke-intake-pipeline-r1`, `spaarkeai-mcp-bff-api-r2`, `spaarke-legal-ai-accelerator-r1`, `unified-access-control-r2`
