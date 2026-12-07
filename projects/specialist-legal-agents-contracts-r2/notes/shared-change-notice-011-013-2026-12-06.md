# Shared-change notice: contracts-r2 tasks 011 and 013 (2026-12-06)

The owner's rule (2026-12-06): "it is important that there is coordination between the AI related projects so that any shared files OR shared processes are aligned and consistent." Process: `projects/spaarke-ai-platform-consolidation-r1/coordination/README.md`.

This note lists every change in commit `4921ab74c4` (branch `work/specialist-legal-agents-contracts-r2`) that touches something another AI project uses.

Sent to:
- spaarke-ai-platform-consolidation-r1 (coordination point; please forward to the owner of the BFF MCP server after mcp-r1, which you are naming)
- intake-pipeline-r1 (`IAgreementAi`, the gate)

**Nothing here is on master.** It merges only after umbrella task 031 is done (our merge gate) and after the affected owners have replied.

## Shared item: the BFF MCP catalogue and host (`McpToolCatalog`, `McpModule`)

| Change | Status | Who else must change |
|---|---|---|
| New opt-in attribute `[McpProfileGoverned]` on a tool class. `McpToolCatalog.IsProfileGoverned(tool)` reports it. The catalogue never narrows by itself | Committed, tested | Nobody. No existing tool carries the attribute |
| `McpModule.ConfigureSessionOptions` is now async and passes the area's tools through `McpProfileNarrowing.NarrowAsync` before adding them. Governed tools appear (in `tools/list`) and can be called (`tools/call`) only when the caller's compiled agent profile names them. On any failure (no Dataverse user, no profile, a store error) governed tools are hidden; other tools are unchanged | Committed, tested (11 host tests, including two callers at once) | Nobody. With no governed tool on a route, the list is returned unchanged and nothing is resolved (no Dataverse read, no added latency) |
| The narrowing only removes tools, never adds one (ADR-039) | Tested: a profile naming a tool from another area, or a tool that does not exist, adds nothing | — |

What it means for the MCP owner: the per-request hook now awaits a profile lookup on routes that carry governed tools. Our wave 3 tasks (020–025) will mark the contracts tools governed and add an ArchTest that fails on a contracts tool without the attribute.

## Shared item: the public facades (`Services/Ai/PublicContracts`)

| Change | Status | Who else must change |
|---|---|---|
| New facade `IAgentProfileToolAccess` (ADR-013), used only by the MCP host to ask which governed tools a caller may see. Forwards to the scoped `AgentProfileResolver` | Committed | Nobody. ADR-010 one-to-one ceiling 176 → 177 (`tests/Spaarke.ArchTests/ADR010_DITests.cs`): a project adding a registration at the same time will see a merge conflict on that number |
| `IAgreementAi` | **Not changed.** Task 013 steps 3–5 and task 010 edit `AgreementAi.cs` only after intake's D7-1 re-pin merges, as agreed | — |

## Shared item: the one confirmation gate (`RiskTierResolver`, `ConfirmationPolicyEngine`)

| Change | Status | Who else must change |
|---|---|---|
| `RiskTierResolver.Resolve(profile, gateFloor = null)`: an optional escalate-only floor. It can raise the tier, never lower it. An undefined floor value resolves to Tier 4 | Committed; `RiskTierResolverFloorTests`, incl. ratchet probes with must-fire and must-not-fire controls | Nobody. Existing callers pass no floor |
| `PolicyEvaluationContext.GateFloor` (optional, default null) carries the floor into `ConfirmationPolicyEngine.Evaluate`. Null gives exactly the old decision | Committed; a test checks the null path against the pre-floor rule | Nobody. The chat path (`SideEffectGateAIFunction.EvaluatePolicy`) does not set it; whether chat should is decided in task 013 step 3 and will come with its own notice |

## Not shared (for the record)

- `sprk_agentprofile` / `sprk_agentprofileversion` are ours and undeployed. Column `sprk_currentversion` renamed `sprk_activeversion` so ArchTest 082d (ebilling/ontology's `CurrentVersionReaderRatchetTests`) no longer reads it as a `sprk_policy` reader. Their guard is untouched.
- No `sprk_playbookrun` column, no `PlaybookRunRecordStore` change, no `spaarke_run_playbook` argument change in this commit (those are tasks 002 and 012, with their own notice).

## Proposed merge order

1. Umbrella task 031 done (spike tools off dev).
2. Replies from the MCP server owner and intake-r1 to this notice.
3. Our PR, after `/conflict-check` and the publish-size measurement.

## Differences between editions

None. The standalone accelerator has no MCP server and no gate.
