# Knowledge Base Refresh Log

> Chronological log of refresh activity, curation events, gaps encountered, and interim updates between scheduled refreshes.

Format per entry: `## YYYY-MM-DD — <type>` where type is `Initial setup`, `Monthly refresh`, `Interim update`, or `Gap`.

---

## 2026-12-11 — Monthly refresh

**Refresh duration**: ~3h (automated session; start/end clock times not recorded)
**Refresher**: Claude Code (quality-alert triage, #4116)
**Topics refreshed**: 17 of 17 (agent-framework, azure-ai-search, azure-functions-isv, cosmos-gremlin, dataverse-mcp, dataverse-sync, declarative-agents, defender-for-storage-malware-scan, fluent-ui-v9, foundry-agent-service, foundry-iq, foundry-memory-patterns, github-mcp, m365-copilot, mcp-apps, sharepoint-embedded, work-iq)
**Gaps logged**: GAP closed: Foundry agent memory docs now published (`foundry-agent-service/docs/GAP-memory.md` RESOLVED; `memory-concepts.md` added). GAP closed: no Work IQ MCP sample (copilot-camp now has a Work IQ lab series, curated to `work-iq/copilot-camp-work-iq/`). New GAPs: `Azure/ai-foundry-isv-mcp-agent` sample removed upstream (curated `mcp-approval-gate/` is now the only copy); `SharePoint-Embedded-Samples` `AI/mcp-server` renamed `mcp-server-deprecated`, embedded-chat provider files and `AI/prompts/` gone from HEAD (curated copies are historical); copilot-camp Path E curated labs partly diverged (prerequisites lab removed, index rewritten into bundles); the SharePoint Embedded create-role documentation conflict is still unresolved; `work-iq/tool-catalog.md` was not regenerated.
**Interim updates incorporated**: 2026-11-05 `defender-for-storage-malware-scan` (re-verified, no change).

**Method note**: repos re-cloned shallow/blobless into the session scratchpad (not `c:/tmp`) and deleted afterwards; six repos whose `git ls-remote` HEAD matched the recorded SHA were not re-cloned (Dataverse-MCP, dataverse-business-skills, ai-foundry-agents-samples, sharepoint-foundryIQ-secure-sync, FoundryIQ-kb-Sample1, AgenticAI.FoundryIQ). Learn pages were re-fetched over HTTP and converted to Markdown with a throwaway script (not the docs MCP tool), so formatting differs slightly from the 2026-05 snapshots (tab/zone content now all present, images replaced with the Step 2.6 placeholder line). Per-topic detail is in each topic's `SOURCE.md` under "Refresh 2026-12-11".

### Per-topic outcome

| Topic | Outcome | Key points |
|---|---|---|
| agent-framework | **substantive** | Samples re-copied (02_add_tools is now single-file; Observability on Foundry `AIProjectClient`; Handoff needs stable agent Ids + `TurnToken`); docs moved to `/concepts/agents/` and `/concepts/workflows/`; NOTES flagged |
| azure-ai-search | **substantive** (docs) | 4 Learn docs re-fetched; SharePoint indexer URL renamed; samples identical |
| azure-functions-isv | no change | 8 pages 200; Flex Consumption claims re-verified |
| cosmos-gremlin | no change | Overview banners unchanged; 6 pages 200 |
| dataverse-mcp | **substantive** (docs) | 6 docs re-fetched (Dataverse intelligence page 2026-12-07); Dataverse-skills plugin re-laid out (nothing copied) |
| dataverse-sync | cosmetic | Copilot connectors page moved; federated connectors noted |
| declarative-agents | **substantive** (docs) | Manifest page now schema 1.9 (`agent_skills`, `Fabric`); 2 pages under `/plugins/`; NOTES flagged |
| defender-for-storage-malware-scan | no change | 13 pages re-verified against the 2026-12-05 updates; slug-only redirects |
| fluent-ui-v9 | **substantive** | FluentThemingAPIControl sample now shows display-density-aware spacing; theming.md gained serialization-escape note; 4 Learn docs re-fetched; fluent2 pages verified equivalent |
| foundry-agent-service | **substantive** | `ai-foundry/` -> `foundry/` URLs; 3 docs re-fetched; memory GAP resolved; ISV sample removed upstream |
| foundry-iq | **substantive** | iq-series notebooks/READMEs re-copied (`azure-search-documents` 12.1.0b1, gpt-5.4-mini); 3 docs re-fetched; NOTES flagged |
| foundry-memory-patterns | **substantive** | Procedural memory, item CRUD, default TTL, remember/forget commands; "no TTL" statement superseded |
| github-mcp | **substantive** | server-configuration and scope-filtering re-copied; tool catalog regenerated (+~300 lines); `fields` param on three tools |
| m365-copilot | **substantive** (docs) | 3 docs re-fetched (2 under `/plugins/`); Path E labs partly diverged upstream; NOTES flagged |
| mcp-apps | **substantive** (docs) | 2 docs re-fetched (now `/plugins/`); announcement date bump; samples identical |
| sharepoint-embedded | **substantive** (docs) | 5 docs re-fetched incl. 3 hybrid docs (R2 sections preserved); upstream Microsoft fixed delegated-only wording; v1.0 reference page for Create containerType now exists; create-role conflict still open; upstream samples restructured |
| work-iq | **substantive** | New copilot-camp Work IQ lab series curated; 6 docs re-fetched; CLI page and Copilot reference moved |

### URL changes

- agent-framework: `/agents/` -> `/concepts/agents/`; `/workflows/` -> `/concepts/workflows/`
- azure-ai-search: `search-howto-index-sharepoint-online` -> `search-how-to-index-sharepoint-online`
- declarative-agents: `agent-builder-add-knowledge`, `declarative-agent-architecture` -> `learn.microsoft.com/en-us/plugins/...`; `declarative-agent-manifest` -> `declarative-agent-manifest-1.9`
- m365-copilot: `overview-declarative-agent`, `optimize-content-retrieval` -> `/plugins/...`; mcp-apps: `plugin-mcp-apps`, `plugin-mcp-apps-ui-guidelines` -> `/plugins/...`
- foundry-agent-service / foundry-iq: `azure/ai-foundry/agents/...` -> `azure/foundry/agents/...`; `durable-orchestration` (404) -> `concepts/hosted-agents`; `workflows` (404) -> `concepts/workflow`
- sharepoint-embedded: `getting-started/containertypes` -> `build/create-container-type`; stand-in `development/app-architecture` -> `plan/app-tenant-architecture`; `development/declarative-agent/sharepoint-embedded-knowledge-source` -> `build/sharepoint-embedded-knowledge-source`
- work-iq: `work-iq-cli` -> `work-iq/cli`; `microsoft-agent-365/mcp-server-reference/searchtools` -> `microsoft-copilot-studio/mcp-copilot-tools`
- dataverse-sync: `microsoftsearch/connectors-overview` -> `microsoft-365/copilot/connectors/overview`

### NOTES.md invalidations flagged (`> ⚠️ REVIEW`)

agent-framework (Handoff sample changes), declarative-agents and m365-copilot (schema now 1.9), foundry-iq (SDK pin 12.1.0b1), foundry-agent-service (memory docs now exist).

### Skill paths (Step 4)

Checked every repo path in the six `.claude/skills/{mcp-tool-handler,declarative-agent,foundry-agent,dataverse-mcp-usage,spe-integration,widget-design}/SKILL.md` files. One broken path, caused by this refresh (upstream `02_add_tools` became a single file): `.claude/skills/foundry-agent/SKILL.md` line 59 references `knowledge/agent-framework/dotnet/samples/01-get-started/02_add_tools/`; it must become `knowledge/agent-framework/dotnet/samples/01-get-started/02_add_tools.cs`. Not applied here (sub-agents cannot write under `.claude/`); the main session must apply it. All other referenced paths exist (remaining non-resolving tokens are build outputs, protocol strings, repo names or the planned `agents/workflows/` folder).

### Step 3 observations

- Copilot connectors now include federated (MCP) connectors; Work IQ now has CLI, A2A, MCP and REST lab coverage; Foundry memory gained procedural memory and TTL. No new topic scoped; none of the topics needs a rewrite project, but `m365-copilot` and `declarative-agents` NOTES schema-pin questions should be answered by the owner.

---

## 2026-11-05 — Interim update: new reference topic `defender-for-storage-malware-scan/` (ebilling-r1)

Added `knowledge/defender-for-storage-malware-scan/{README.md,SOURCE.md}` from Microsoft Learn (13 pages, fetched
2026-11-05). Covers overwrite/rescan triggers (Put Blob / Put Block List raise `BlobCreated`; Set Metadata / Set Tags
do not), index-tag behaviour, caps/throughput/size limits, not-scanned results, and the on-demand single-blob scan as a
documented rescan alternative. Gaps recorded: overwrite-vs-existing-tags, Defender tag replace/merge, scan-time tag key,
numeric latency, hash dedup, cap-hit result - all undocumented, need a live probe.

---

## 2026-08-26 — Interim update: `sharepoint-embedded/` platform-currency refresh (task 061, `sdap-SPE-admin-app-r2`, FR-X01)

Narrow, task-driven refresh of `knowledge/sharepoint-embedded/docs/` — not the full monthly cycle (still
due; last full refresh of this topic was the 2026-05-14 initial curation, Batch 3). Driven by
`sdap-SPE-admin-app-r2` (R2), which found the corpus predated every platform finding the project
uncovered while diagnosing and fixing a live production defect in Spaarke's own SPE admin tool.

**Refresh duration**: ~2h · **Refresher**: Claude Code (sub-agent), task 061, reviewed against project
notes rather than a fresh Learn re-fetch (see Scope note below).

**Files updated**: `docs/learn-containertypes.md`, `docs/learn-containers.md`, `docs/learn-overview.md`.
Each file's original 2026-05-14 Learn snapshot was retained (none of it was found to be materially
stale in its own right — see per-file notes below) and refreshed content was added as clearly marked,
dated, sourced sections plus inline correction callouts at the two points the original content is now
known to be actively misleading.

### What was stale / added

- **`learn-containertypes.md`**: added (1) the app-only-permission limitation for `containerTypes` —
  Application permission is **Not supported** for this API on either version, confirmed both in Microsoft's
  own permissions table and empirically (403 `accessDenied`, live Spaarke Dev tenant, 2026-08-21); (2) the
  correct v1.0 settings shape — **nine** properties, Graph-`$metadata`-verified 2026-08-24, including two
  common naming defects (`majorVersionLimit`→`itemMajorVersionLimit`,
  `storageUsedInBytes`→`maxStoragePerContainerInBytes`, the latter a *different concept on a different
  resource*, not just a rename) and one property (`agent.chatEmbedAllowedHosts`) that a prior R2
  requirement doc asserted existed and does not, on either API version; (3) four container-type creation
  paths, including the July-2026 admin-center path this corpus had no record of; (4) the create-role
  documentation conflict (Graph reference page vs. conceptual doc) — **recorded as unresolved**, per
  binding constraint, rather than silently picked; R2's own attempt to resolve it empirically
  (task 010, 2026-08-21) could not, and it was still open as of task 027 (2026-08-24). One inline
  correction: the original snapshot's "application permission" wording for CREATE is misleading given the
  above.
- **`learn-containers.md`** (an app-architecture concept page substituted in 2026-05-14 for a 404'd
  containers/ URL — concept content found accurate, not stale): added net-new coverage this corpus
  previously had none of — container **archival** (GA Feb 2026, documentation-only, not yet implemented
  or live-verified by R2 as of this refresh — flagged explicitly, do not assume it shipped); the
  per-container **item recycle bin** (GA v1.0), explicitly distinguished from the deleted-*containers*
  collection this corpus already covered (two different Graph resources, same casual name); the
  container **URL field** — Graph documents it as reachable via the `drive` navigation property, but R2
  found empirically (task 028, 2026-08-24) that the collection-level `$expand=drive` is accepted, returns
  `200`, and silently omits the data on both API versions — GET-single is required; and what R2 verified
  about **storage-consumption reporting** (`storageUsedInBytes`) — available on beta LIST only, absent
  from v1.0 entirely (`400`, not merely omitted) and absent from GET-single even on beta — live-verified
  2026-08-24 against a real 861 MB / 5-container tenant.
- **`learn-overview.md`**: added the SharePoint admin-center **Apps** experience (GA early July 2026,
  MC1290827) — entirely new since curation, and directly overlaps container-type management screens a
  custom admin app would otherwise build; and the **Purview compliance boundary** — SPE compliance is
  delivered through Purview, not container-level app APIs, which is why R2 explicitly declined to build
  hold/retention/eDiscovery management and instead surfaces only the container URL Purview's own scoping
  UI needs.

### Doc-vs-empirical conflicts recorded (both sides, not silently chosen)

1. **Create-role requirement for `POST .../containerTypes`** — the Graph API reference page's boilerplate
   permissions note ("Either the SharePoint Embedded admin role or the Global admin role is required")
   contradicts the conceptual doc ("delegated-only... the caller doesn't need an administrator role").
   R2 tried and failed to resolve this empirically (live-tenant safety rules forbid testing CREATE
   destructively; testing LIST as a non-admin delegated user needs an interactive sign-in unavailable in
   that session). **Recorded as open in `learn-containertypes.md`, both quotes cited verbatim with
   source URLs** — this is the instance the task's binding constraint named explicitly.

### Scope note — why this is not a full re-fetch

Per `sdap-SPE-admin-app-r2` project CLAUDE.md and the task's own scope, this refresh drew on the
project's own dated, cited, and in several cases stronger-than-documentation empirical evidence (live
Graph calls and `$metadata` CSDL reads against Spaarke Dev, task-by-task through 2026-08-21–08-24) rather
than re-fetching every Learn URL live. Every claim added carries an explicit citation — either a Learn
URL or a project notes file with its task number and verification date. `SOURCE.md` and `NOTES.md` for
this topic were **not** touched (out of this task's explicit scope) — their next full monthly refresh
should reconcile provenance metadata (commit SHAs, fetch dates) against what changed here.

**Gaps carried forward** (from the 2026-05-14 curation, still open): the `learn-knowledge-source.md` and
`learn-semantic-index.md` docs were not touched by this refresh (out of task 061's scope — see
`spec.md` FR-X01). `SOURCE.md`'s gap list (item 2, remote-SharePoint-parameters manifest) is unaffected.

**Interim updates incorporated**: none pending for this topic.

---

## 2026-07-14 — Interim update: `work-iq/` GA refresh (task 076, `email-communication-solution-r4`, DEC-7)

Narrow, task-driven refresh of `knowledge/work-iq/` — not the full monthly cycle (still due; last full refresh was the 2026-05-14 initial curation). Driven by `email-communication-solution-r4` project's DEC-7 decision to exclude Work IQ as R4's app-only classifier.

- **Confirmed Work IQ GA 2026-06-16** (was public preview at the 2026-05-14 curation); docs remain mixed GA/preview across sub-pages.
- **Confirmed billing moved to usage-based/Copilot Credits**, decoupled from per-user M365 Copilot licensing for custom/agent callers — dropped the stale "per-user license required" assertion from `NOTES.md` and `tool-catalog.md`.
- **Confirmed app-only/application auth is NOT supported** (delegated-only, `WorkIQAgent.Ask` scope) — the actual technical basis for DEC-7's classifier exclusion (not licensing cost).
- **Corrected a design-doc mischaracterization**: `email-communication-solution-r4/design.md` §4.2 described the "Context API" as a future user-facing augmentation. It is actually a real, GA, **agent/server-facing** Work IQ API component today — not future, not user-facing. Still delegated-only, so R4's DEC-7 scope decision is unchanged; only the characterization was wrong. Documented in `work-iq/NOTES.md` and `work-iq/SOURCE.md`; flagged to the project so `design.md` can be corrected if desired (out of scope for this knowledge-only task).
- Updated files: `work-iq/NOTES.md`, `work-iq/SOURCE.md`, `work-iq/tool-catalog.md`. Did NOT touch the 6 `docs/*.md` page snapshots (per-server tool tables remain unconfirmed-for-GA — flagged, deferred to next full monthly refresh) or re-clone source repos.
- **Gap carried forward**: the 5 missing `mcp-server-reference/*` pages (SharePoint, OneDrive, User, Word, Dataverse) from the 2026-05-14 GAP list remain unfetched.

## 2026-05-26 — New topic: `fluent-ui-v9/` (Microsoft Fluent UI v9 + Fluent 2)

Added a new top-level topic for **Microsoft Fluent UI React v9** + the broader **Fluent 2 design system**. Driver: Spaarke ships Fluent v9 across 10+ PCFs, 4+ Code Pages, the external SPA, and the Office add-ins; `Spaarke.UI.Components` is on `@fluentui/react-components ^9.73.2` while several PCFs are still on `^9.46.2` (drift candidate). Curation matches existing topic conventions (`SOURCE.md` + stub `NOTES.md` + `docs/` snapshots + `samples/`).

**Source repos cloned**:
- `microsoft/fluentui` @ `0aa62de59fe5845eeba40c9028d527fd93d88f27` (2026-05-26)
- `microsoft/PowerApps-Samples` @ `a6d30c10d17938fbeb85245e57a4a2cb435c71c8` (2026-04-02)

**Curated samples** (~120 KB total):
- `PowerApps-Samples_FluentThemingAPIControl/` — the canonical PCF + Fluent v9 + modern theming sample (four theming approaches).
- `fluentui_react-v9/Provider/{Default, Nested, ApplyStylesToPortals}.stories.tsx` — `FluentProvider` patterns including the critical Portal styling gotcha.
- `fluentui_react-v9/Button/{Appearance, Icon}.stories.tsx` — slot composition examples.
- `fluentui_react-v9/Theme/{Colors, Spacing}.stories.tsx` — token reference.

**Docs snapshotted (Microsoft official)**: `overview.md`, `quickstart.md`, `theming.md`, `styling-griffel.md`, `slots-architecture.md`, `react-version-support.md`, `accessibility.md`, `pcf-modern-theming.md`, `pcf-virtual-controls.md`, `modern-theming-api-control-sample.md`, `fluent2-overview.md`, `fluent2-develop.md`, `fluent2-design-principles.md`, `fluent2-whats-new.md`.

**Docs snapshotted (community / MVPs)**: Diana Birkelbach × 3 (style PCFs / virtual after GA / standard-vs-custom theming), David Rivard × 2 (develop PCF with v9 / adapting PCFs for the new look), Aric Levin × 1 (virtual PCF init walkthrough), Paul Gildea × 2 (what's new in v9 / custom variants).

**GAPs logged**:
- `react.fluentui.dev/` is JS-rendered Storybook — WebFetch can't extract. Substituted with the upstream MDX files in `microsoft/fluentui/apps/public-docsite-v9/src/Concepts/` (which are the Storybook source). URLs retained in frontmatter for human reference.
- `microsoft.com/en-us/power-platform/blog/.../virtual-code-components-...` — JS-heavy; WebFetch returned semi-summarized content. Captured as orientation; marked verification caveat in frontmatter.
- Clavin Fernandes 2025-01-21 PCF virtual control post — coverage overlaps Birkelbach + Levin + Rivard. Skipped to avoid redundancy. Add at next refresh if it grows distinctive content.
- Fluent 2 cross-platform design-token reference (`fluent2.microsoft.design/design-tokens/...`) — not curated; React-side covered in `theming.md`. Add at next refresh if cross-platform consumers emerge.

**Phase 4 follow-ups** (senior engineer annotation):
- `NOTES.md` is intentionally a stub with structured TODOs spanning §1 architecture map + §2 build conventions. The code review checklist starter in §2 is the most immediately-useful section once filled in.

**Skills not yet wired** to this topic — opportunities surfaced for future work: a `fluent-v9-component` skill (when authoring a new component in `Spaarke.UI.Components`), and additions to `pcf-deploy` referencing the platform-libraries + modern-theming setup. Tracked as a separate task.

## 2026-05-19 — Insights Engine pre-design research (researcher subagent)

Added four new reference-only topics + one supplement, ahead of `projects/ai-spaarke-insights-engine-r1/` design work:

- **NEW** [`cosmos-gremlin/`](./cosmos-gremlin/) — current state of Cosmos DB Gremlin (2026), partitioning, RU sizing for 1M-10M vertices, and a comparison vs. Cosmos NoSQL + adjacency / Postgres+AGE / Neo4j Aura. Note: Microsoft's product investment is visibly moving away from Gremlin; documented migration triggers.
- **NEW** [`azure-functions-isv/`](./azure-functions-isv/) — Flex Consumption hosting, per-tenant Bicep + UAMI + Service Bus topic pattern, Application Insights correlation across BFF + Functions, cold-start mitigations.
- **NEW** [`dataverse-sync/`](./dataverse-sync/) — webhook vs. Service Bus vs. change-tracking trigger comparison, idempotent indexing patterns, schema evolution, backfill strategies. Why Microsoft 365 Copilot connectors are NOT the right answer for application-side AI Search.
- **NEW** [`foundry-memory-patterns/`](./foundry-memory-patterns/) — Foundry memory primitive now publicly documented (2026-04 docs); two-tier memory pattern (user_profile / chat_summary), scope-based partitioning, decision rubric for Foundry-hosted vs. custom BFF agent. Supersedes the `foundry-agent-service/docs/GAP-memory.md` entry.
- **SUPPLEMENT** [`azure-ai-search/insights-engine-supplement.md`](./azure-ai-search/insights-engine-supplement.md) — Insights Engine-specific Q&A on integrated vectorization, ACL trimming via `vectorFilterMode=preFilter`, index schema for Observations, tier pricing for 1M-10M artifacts.

All five documents are reference-only (no curated sample code). Future refreshes should:
1. Curate runnable samples for `azure-functions-isv` (per-tenant Bicep + Flex Consumption Function App).
2. Curate Dataverse change-tracking + Service Bus integration samples for `dataverse-sync`.
3. Re-fetch Foundry memory docs to track GA pricing model.
4. Re-evaluate Cosmos Gremlin product direction (deprecation watch).

The `foundry-agent-service/docs/GAP-memory.md` entry should be updated next refresh to point at `foundry-memory-patterns/README.md`.

## 2026-05-14 — Project complete (Phases 0-3, 5, 6)

All AI-executable phases of `coding-knowledge-base-setup-r1` complete:
- **Phase 0**: env verified (gh authed, network reachable, no existing `knowledge/`)
- **Phase 1**: skeleton created (11 topic dirs, README, REFRESH-LOG)
- **Phase 2**: all 11 topics curated · 2.5 MB · 226 files · 4 parallel batches
- **Phase 3**: 6 trigger-loadable skills wired (107-139 lines each); INDEX.md + root CLAUDE.md registered
- **Phase 5**: 6 verification sub-agents (1 representative prompt each) — 3 defects found and fixed in commit `bd87e019`
- **Phase 6**: `REFRESH-PROCEDURE.md` established; monthly cadence on first business day; owner Ralph

**Phase 4** (senior-engineer annotation pass on stub NOTES.md files) remains — owned by Ralph. See `projects/coding-knowledge-base-setup-r1/PHASE-4-ANNOTATION-HANDOFF.md` for recommended annotation order, quality bar, and per-topic guidance.

The knowledge base is **functional now** — skills load on triggers and read curated samples + provenance. Annotation pass converts honest stubs into substantive Spaarke commentary, dramatically improving agent output on Microsoft platform tasks.

## 2026-05-14 — Initial setup

- Created `knowledge/` directory skeleton with 11 topic subdirectories.
- Authored `knowledge/README.md` documenting conventions, topics, and refresh cadence.
- Refresh owner: Ralph Schroeder.
- Curation of topic folders proceeds in Phase 2 of the [`coding-knowledge-base-setup-r1`](../projects/coding-knowledge-base-setup-r1/) project.

## 2026-05-14 — Initial curation (Batch 4: work-iq, azure-ai-search) — Phase 2 complete

Final batch gaps and platform changes:

- **Work IQ MCP — naming clarification.** The directive's framing "Work IQ MCP was rebranded from Agent 365 MCP" is partially correct but more nuanced. After research: **Agent 365 = control plane** (admin/governance), **Work IQ = intelligence layer / MCP catalog**. They're distinct products now. Remote server URL pattern: `https://agent365.svc.cloud.microsoft/agents/tenants/{tenantId}/servers/{serverId}`. 9 Work IQ MCP servers + MCP Management Server documented.
- **Work IQ Learn coverage richer than feared.** Directive expected sparse public docs; in fact Microsoft Learn has full catalog (Mail = 10 tools, Calendar = 11 tools, Teams = 24 tools) plus `.mcp.json` config examples for Claude Code / GitHub Copilot CLI / VS Code. 5 server reference pages (SharePoint, OneDrive, User, Word, Dataverse) remain unfetched — **next-refresh action item**.
- **No public agent manifest** wires Work IQ MCP in (yet). No Microsoft Mechanics transcript page is curatable.
- **Original directive Learn URL `work-iq-mcp` 404'd.** Real page is `agent-365/tooling/servers-overview`.
- **Azure AI Search C# samples** — preferred over Python per Spaarke .NET 8 stack. `azure-search-openai-demo-csharp` curated; Python sibling referenced only.
- **No first-party C# sample** for Document Intelligence layout-skill chunking — used Python custom-skill sample (platform-side, language-agnostic).
- **No SPE-specific AI Search indexer** exists (SharePoint Online indexer is the closest; left as `NOTES.md` TODO).

## 2026-05-14 — Initial curation (Batch 3: declarative-agents, foundry-iq, sharepoint-embedded)

Additional gaps and platform changes discovered:

- **`microsoft/teams-toolkit` 404.** Renamed to "M365 Agents Toolkit" VS Code extension — no canonical GitHub repo at the directive's name. No samples lost.
- **MVP declarative-agent repos** — `gh search` did not surface `declarative-agent`-named repos under bobgerman/garrytrinder/waldekmastykarz at this snapshot. Try again next refresh.
- **EmbeddedKnowledge capability** flagged "not yet available" on Microsoft Learn — no sample exists yet.
- **All 3 Foundry IQ Learn URLs 404'd.** Knowledge layer pages have moved partly under `/azure/foundry/agents/concepts/` and surprisingly partly under `/azure/search/` (`agentic-retrieval-how-to-create-knowledge-base`, `agentic-knowledge-source-overview`).
- **SPE Learn URL** `concepts/app-concepts/containers` 404'd — replaced with `development/app-architecture` + `getting-started/containertypes`.
- **No runnable SPE embedded-chat sample** — boilerplate's `ChatSidebar.tsx` body commented out upstream (out-of-registry .tgz). Annotated prompt snippet captured as next-best reference.

## 2026-05-14 — Initial curation (Batch 2: mcp-apps, foundry-agent-service, dataverse-mcp)

Additional gaps and platform changes discovered:

- **`Azure-Samples/azure-ai-foundry` retired.** No 30x redirect. Replaced with `Azure-Samples/ai-foundry-agents-samples` (canonical Python samples) and `Azure/ai-foundry-isv-mcp-agent` (HITL approval patterns). Affects topics: `foundry-agent-service`, pending `foundry-iq`.
- **`microsoft/Dataverse-Web-API-Samples` does not exist** in any current `microsoft/*` namespace. Directive had incorrect repo name. Substituted `microsoft/Dataverse-MCP` (Build 2025 labs) + `microsoft/dataverse-business-skills` (canonical authoring format).
- **Azure AI Foundry Learn URL rebrand.** `/azure/ai-foundry/...` → `/azure/foundry/...`. Affects all upcoming Foundry-topic doc snapshots.
- **Power Platform Dataverse MCP Learn URLs moved** to `/power-apps/maker/data-platform/`. All 4 directive URLs 404'd; canonical replacements captured.
- **`declarative-agent-ui-widgets` Learn doc consolidated** byte-identical into `plugin-mcp-apps` upstream — single source going forward.
- **`wait_for_external_event` HITL primitive** absent from public SDK samples. Partial coverage via `McpTool.set_approval_mode("prompt")` + `SubmitToolApprovalAction`.
- **A2A protocol composition + graph-based workflow DSL** — no public Python/.NET samples yet. Workflow runtime is UI-first (YAML export only); A2A may be preview-only.
- **No Microsoft Learn page** for Business Skill authoring format or "App MCP" as distinct concept — example library in `microsoft/dataverse-business-skills` is the only normative source.

## 2026-05-14 — Initial curation (Batch 1: m365-copilot, agent-framework, github-mcp)

Gaps and platform changes discovered during curation:

- **`OfficeDev/microsoft-365-copilot-samples` retired.** Microsoft migrated this repo to `pnp/copilot-pro-dev-samples` on 2026-01-02; original retiring 2026-01-30. Now-canonical primary source for declarative agent samples. Affects topics: `m365-copilot`, `declarative-agents`.
- **Agent Framework Learn doc restructure.** `/concepts/agents` → `/agents/`, `/concepts/workflows` → `/workflows/`. Snapshots in `knowledge/agent-framework/docs/` reference the current locations.
- **GitHub Copilot "skillsets" doc retired.** No direct replacement located in current docs TOC — appears folded into Custom agents / Skills. Recorded in `knowledge/github-mcp/SOURCE.md` for next refresh to hunt.
