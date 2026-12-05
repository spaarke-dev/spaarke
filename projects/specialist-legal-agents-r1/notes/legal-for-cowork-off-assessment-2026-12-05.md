# Should Spaarke users run without Microsoft's Legal for Cowork? (assessment, 2026-12-05)

> **Status:** **adopted by the owner 2026-12-05** as D-A13; the binding text is `legal-for-cowork-off-protocol.md`. This note is the analysis behind it. It answers the owner's questions of 2026-12-05: are we getting anything from Microsoft's legal plugin, what must Spaarke cover if it is off, what do Harvey and Legora document, should it be the accelerator's setup, and what can we do in Word.
> **Sources:**
> - G6: `../phase0/g6/README.md` "Verdict".
> - Design §3.10 and §3.11.
> - accelerator-r1's answers (session message 2026-12-05), which cite `notes/poc-e2e/results.md` on `work/spaarke-legal-ai-accelerator-r1`.
> - Web research (2026-12-05; URLs at the end).

## 1. "AI for Legal" is two plugins, and they answer differently

| | **Legal for Cowork** | **Word legal plugin** |
|---|---|---|
| Where | Copilot Cowork (and Chat, when an admin deploys it) | Word for Windows desktop only |
| What | 20 skills: instruction texts (`review-contract`, `summarize-redlines`, `compare-key-terms`, …) | Review contract against a four-column playbook, Edit contract, Draft new contract, Legal reasoning; writes **native tracked changes** |
| Default | Off. The user adds it (Customize › Legal for Cowork), or an admin deploys it | **On** by default (tenant policy "Legal Skills in M365 Copilot in Word") |
| Licence | **MIT**, "an example implementation provided as-is" (Microsoft CAT Agent Skills page, v1.0.10) | Built into Word |
| What G6 found | **Captures Spaarke tasks in Cowork**: 0 of 8 Spaarke-owned prompts reached Spaarke with it on, 2 of 2 with it off | Not tested for collision. In Chat no Legal skill appeared at all |
| Can we replace it? | Yes. It is prompt procedure, and the licence lets us adapt it | **Not today** (§4) |

**Answer to "are we getting anything?"**
- **From the Word plugin: yes.** It is the only end-to-end tracked-change review in Word today, and it runs on *our* exported playbook. That is the "piggy-back" working as designed.
- **From Legal for Cowork: little that we cannot replicate, at a real cost.**
  - What it adds:
    - breadth (20 procedures);
    - Microsoft maintaining and upgrading them.
  - What it costs:
    - It takes Spaarke's tasks in Cowork.
    - Microsoft documents no priority and no tie-break: Cowork picks a skill "based on your conversation context", and on a name collision "the agent determines which skill to use".
    - Every function we add in Phase 1 is a new collision surface.
  - Without it, Cowork still answered every Microsoft-owned G6 prompt itself (MSA review, redline summary, version compare); output quality was not scored.

## 2. If Legal for Cowork is off, what must Spaarke cover?

accelerator-r1 ranks what a Spaarke legal user would miss, most to least.

| Rank | Microsoft skill | Covered today? | Proposal |
|---|---|---|---|
| 1 | `review-contract` (non-NDA) | No (accelerator and spike are NDA-only) | **Must build:** a general playbook review. It is the same server-side review (D-A7) with a contract-type profile. G6 raised the open ownership question; this answers it: Spaarke owns it |
| 2 | `summarize-redlines` | No (our engine writes redlines; it does not read them) | **Must build** (small: read tracked changes, summarise against positions) |
| 3 | `edit-contract` outside Word | NDA only (`spaarke-nda-review`) | Generalise with rank 1 |
| 4 | `compare-key-terms` (general fields) | NDA only (`spaarke-nda-library-review`) | Should build (generalise) |
| 5 | `extract-obligations-and-deadlines` | No | Should build. It also feeds Spaarke matter and event data, which is a differentiator |
| 6 | `check-defined-terms`, `check-cross-references`, `check-execution-readiness` | No | Should build. These are deterministic engines in the BFF, which is better than prompt-only |
| 7 | `legal-reasoning` (fallback) | General Copilot partly covers it | Optional |
| — | drafting, memo, chronology, minutes, matters, jurisdictions, regulatory gaps, explain, improve-prompt | No | Leave to general Copilot; revisit on user feedback |

**Source texts:**
- **Microsoft's** texts are MIT, **confirmed** by accelerator-r1 in the repo: `microsoft/cat-agent-skills` `submissions/legal-for-cowork/LICENSE.txt`, "Copyright (c) Microsoft Corporation". There is no mention of Anthropic. Its copies carry the notice (accelerator commit 4b7f75e7d5). Any adaptation must keep the notice.
- **Anthropic's** `claude-for-legal` is Apache 2.0. Keep its notices.

Either source gives a starting point. Our versions add what Microsoft's lack: the attorney's profile and positions, server-side gates, Spaarke data and the route tracking code.

**Size:** ranks 1–2 are needed before "off" is safe; 3–6 can follow. Ranks 1, 3 and 4 are mostly generalising work that Phase 1 does anyway (an NDA review on the generic review path).

## 3. Harvey and Legora

- **No documentation found** from Harvey, Legora or Microsoft on conflicts with Legal for Cowork or other plugins. The only mention is trade commentary that the vendors may be "anxious" about the overlap (Artificial Lawyer, 2026-10-15).
- How they avoid the problem, which is inference from their documentation:
  - They are invoked by **@-mention** ("@Harvey", "@Legora"), so they do not compete in description routing.
  - In Word they run **their own add-ins**, with their own redlining and playbooks: Harvey "Agentic Word" (Feb 2026), Legora's Word add-in. They do not depend on Microsoft's Word plugin.
- This matches D-A12: an agent front door, invoked by name, not a skill that competes in routing.

## 4. Word: what works today (accelerator evidence, `notes/poc-e2e/results.md`)

| Capability in Word desktop | Status | Evidence |
|---|---|---|
| **Run Review with our exported four-column playbook** (Microsoft Word plugin) | ✅ End to end, tracked changes and comments | W-1 2026-11-11: 24 topics, 16 insertions / 16 deletions / 15 comments; round 2 passed |
| Our **instructions-only** plugin skill | ✅ Loads (with the Spaarke MCP) | WP-2, 2026-11-26 |
| Our **Python** skill | ❌ Does not load | WP-1 |
| Our own **Office.js** carried in a skill, applying an edit list as tracked changes + comments | ✅ 5 of 5 exact, **but undocumented by Microsoft**; WP-7 (error handling) pending | WP-5, WP-6 |
| A **declarative agent** (our front door) | ⚠️ Reviews in chat; **cannot edit** the open document (it made a revised copy) | DA-1, 2026-11-09 |
| Spaarke MCP widgets in Word | ✅ through the G8-P2 agent | design §3.11, 2026-11-24 |
| Word for the web | ❌ Our skill is listed but does not load; no Microsoft legal plugin | WP-2b |
| **Spaarke Word add-in** (`spaarkeai-word-add-in-r1`) | Save, Find, Profile, To Do; **redlining is out of its scope** | its README "Out of scope" |

**Net:** today the only supported redline in Word is Microsoft's Word plugin running our playbook. Our own redline path in Word (Office.js through a skill) works in tests but rests on undocumented behaviour. The supported alternative is the Harvey/Legora pattern: redlining in **our own Word add-in**, which today excludes it by scope.

## 5. Recommendation

1. **Keep the Word legal plugin on.** It is the piggy-back that works.
2. **Make "Legal for Cowork off for Spaarke users" the target setup**, and treat it as an admin setting, not a user toggle:
   - Admins can **Block** a plugin for the tenant or scope it to groups (Learn "Manage plugins for Cowork"; MC1509799 names an admin toggle).
   - It can be enforced per customer through the deployment guide. accelerator-r1 withdrew its "can't enforce" point (2026-12-05).
3. **Switch it off only once ranks 1–2 exist in the Spaarke plugin**, so a user loses nothing they use. Until then, keep the G6 mitigations:
   - the agent front door;
   - descriptions that name their neighbours;
   - the collision gate.
4. **Spaarke must still behave if a customer leaves it on.** The collision gate (Phase 1 input 18) stays, and the agent invoked by name stays the primary entry.
5. **Run accelerator T-P2R first** (owner): `spaarke-nda-review` v0.3 with Legal 1.0.10 on. It shows whether a narrow, dedicated skill can win.
   - If it loses, the case for "off" is settled.
   - If it wins, "off" is still recommended, because every Phase 1 function adds a collision surface and Microsoft documents no routing rules.
6. **Word redlining needs its own decision** (D-A14, proposed): stay on Microsoft's Word plugin plus our playbook (supported today), or bring redlining into our Word add-in (the Harvey/Legora pattern). The add-in project currently excludes it.

## 6. Who must be told, once the owner decides

| Project / session | What changes for it |
|---|---|
| accelerator-r1 (`local_64a7776f-…`) | Default setup becomes "Legal for Cowork off, Word legal plugin on". Fix `notes/accelerator-components-by-surface.md` line 17 (say "Word legal plugin"). Change the `onboarding.md` "Recommended skills" row. Accelerator skills' "use review-contract" lines point to the Spaarke equivalents once built |
| Consolidation session (`local_eb6b8a72-…`) | Tenant/plugin inventory: Legal for Cowork blocked or scoped; R4 row if a tenant setting changes |
| customer-provisioning-orchestration-r1 | Deployment guide step: block or scope Legal for Cowork; keep the Word legal plugin |
| spaarkeai-word-add-in-r1 / spaarkeai-word-native-r1 | Input to D-A14 (redlining in our add-in or not) |
| mcp-r2 | New BFF review functions (general review, redline summary, obligations, document checks) land behind the MCP tools |
| intake-r1 | General contract review extends the `IAgreementAi` shape already planned |

## Sources (web, read 2026-12-05)

- Microsoft CAT Agent Skills, Legal for Cowork (v1.0.10, MIT): https://microsoft.github.io/cat-agent-skills/skills/legal-for-cowork
- Use plugins with Copilot Cowork (2026-11-26): https://learn.microsoft.com/en-us/microsoft-365/copilot/cowork/cowork-plugins
- Manage plugins for Cowork (2026-11-25): https://learn.microsoft.com/en-us/microsoft-365/copilot/cowork/cowork-manage-plugins
- Get started with Copilot for legal: https://support.microsoft.com/en-us/word/get-started-with-copilot-for-legal
- MC1509799 (2026-10-15, updated 2026-11-09): https://mc.merill.net/message/MC1509799
- Harvey Cowork launch: https://www.harvey.ai/en-US/blog/harvey-copilot-cowork-launch ; Agentic Word: https://help.harvey.ai/release-notes/agentic-word
- Legora across Microsoft 365: https://legora.com/blog/bringing-the-power-of-legora-across-microsoft-365 ; Word add-in: https://www.legora.com/product/word-add-in
- Artificial Lawyer, 2026-10-15: https://www.artificiallawyer.com/2026/10/15/microsoft-launches-copilot-for-legal-brace-for-impact/
