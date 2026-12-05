# Protocol: Microsoft Legal for Cowork is off for Spaarke users

> **Decided by the owner, 2026-12-05:** "Let's proceed with the 'off' protocol and ensure all projects and surfaces are aware and adopt." Recorded as **D-A13** in `../design.md` §12.
> **Basis:** G6 (`../phase0/g6/README.md` "Verdict") and `legal-for-cowork-off-assessment-2026-12-05.md`.
> **Owner of this protocol:** specialist-legal-agents-r1. Questions or proposed changes go to that project, not to individual copies.

## The rules

1. **Legal for Cowork (Microsoft's Cowork plugin, 20 skills) is off for Spaarke users.**
   - **How:** a tenant admin Blocks it in the Microsoft 365 admin center (Agents › Tools), or scopes it to groups that exclude Spaarke users. A user toggle is not the control.
   - **Why:** with it on, Cowork sent 0 of 8 Spaarke tasks to Spaarke (G6). Microsoft documents no priority between plugins, and every new Spaarke function adds a collision.
2. **The Word legal plugin stays on** (Word desktop, tenant policy "Legal Skills in M365 Copilot in Word"). Today it is the only supported redline with tracked changes in Word, and it runs the attorney's **exported Spaarke playbook** (four-column format). Spaarke keeps that export working.
3. **Spaarke covers what users would otherwise miss.** Switch-off happens in a tenant only once items 1–2 below are live there. Until then, the G6 mitigations apply (the agent front door, descriptions that name their neighbours, the collision gate).

   | # | Replaces Microsoft skill | Spaarke function | Required before switch-off? |
   |---|---|---|---|
   | 1 | `review-contract` + `edit-contract` (non-NDA) | General contract review against the attorney's playbook (server-side, D-A7) | **Yes** |
   | 2 | `summarize-redlines` | Redline summary against positions | **Yes** |
   | 3 | `compare-key-terms` | Key-term compare (generalised NDA library review) | No |
   | 4 | `extract-obligations-and-deadlines` | Obligations and deadlines into matter/event data | No |
   | 5 | `check-defined-terms`, `check-cross-references`, `check-execution-readiness` | Deterministic document-check engines | No |
   | — | drafting, memo, chronology, minutes, matters, jurisdictions, regulatory gaps, explain, improve-prompt, legal-reasoning | Left to general Copilot | Revisit on user feedback |
4. **Recommend, never compose.** No Spaarke skill, agent or function calls or depends on a Legal for Cowork skill (G6 P1: an agent cannot).
   - Remove "use `review-contract` / `summarize-redlines` / `compare-key-terms` / `create-playbook`" hand-offs once the Spaarke equivalent exists. Point to the Spaarke function instead.
   - Until it exists, a hand-off may say "outside this function" without naming a skill the user may not have.
5. **Adapting Microsoft's or Anthropic's skill texts is allowed with the notice kept.**
   - Legal for Cowork is MIT, Copyright (c) Microsoft Corporation (`microsoft/cat-agent-skills`, `submissions/legal-for-cowork/LICENSE.txt`).
   - Anthropic `claude-for-legal` is Apache 2.0.
   - Never reuse Microsoft's skill **names** or primary triggers. The collision gate still runs, because customers may leave the plugin on.
6. **Spaarke still behaves if a customer leaves Legal for Cowork on.** The primary entry stays the Spaarke agent called by name (Chat, Word) and the direct paths (Console, Word add-in). The G6 shared set is the collision gate after any description or instruction change and before release.
7. **Open, not part of this protocol:** D-A14, Word redlining in our own add-in (the Harvey/Legora pattern) versus Microsoft's Word plugin plus our playbook.

## What each project adopts

| Project | Adopt |
|---|---|
| **specialist-legal-agents-r1** | Phase 1 scope rows 23–28 (`phase1-scope-draft.md`); D-A13 in design.md; collision gate (Phase 1 input 18) |
| **spaarke-legal-ai-accelerator-r1** | Default setup = Legal for Cowork off, Word legal plugin on. Fix `notes/accelerator-components-by-surface.md` line 17 (say "Word legal plugin"). Change the `practices/nda/onboarding.md` "Recommended skills" row. Re-point the "use X" lines (rule 4) as Spaarke equivalents land. T-P2R becomes informative, not a gate. Content for items 1–3 |
| **spaarke-legal-ai-accelerator-claude-r2** | Check for any reliance on Microsoft's Legal for Cowork skills or names. Same rules 4–5 for skills shared with the Copilot edition |
| **customer-provisioning-orchestration-r1** | Deployment guide and provisioning checklist: block or group-scope Legal for Cowork (after items 1–2 ship for that customer); keep the Word legal plugin policy on; record the setting in the customer's tenant inventory |
| **Consolidation session (platform register)** | Tenant/plugin inventory row for the dev and demo tenants. R4 rows for any tenant setting change, which stays an owner click |
| **spaarkeai-mcp-bff-api-r2** | The new functions (items 1–5) arrive as MCP tools on the BFF. Coordinate the tool names and the `spaarke_run_playbook` arguments before they change |
| **spaarke-intake-pipeline-r1** | Item 1 extends the planned `IAgreementAi` shape from NDA to contract type. We write it, intake reviews it |
| **spaarkeai-word-add-in-r1** / **spaarkeai-word-native-r1** | No change today (the Word legal plugin stays). Input to D-A14 |
| **ms-legal-enablement-program** (strategy, no session) | `solution-strategy.md` and `Spaarke Cowork for Legal.md` assume "with Microsoft, inside Copilot for Legal" and hand-offs to `create-playbook` / `review-contract`. The Word half still holds. The Cowork half changes: Spaarke replaces Legal for Cowork for its users. **The owner decides how the sales story is told** |
| **Website** (legal AI setup series) | Any public setup guidance that says to add Legal for Cowork should be reviewed by the owner before the next publish |

## Dev and demo tenants

demo@ currently has Legal for Cowork **on** (switched on for G6). It stays on until the owner switches it off or Blocks it, which is the owner's click. Keep it on while the G6 collision gate and T-P2R still need it.
