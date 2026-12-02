# G1-NDA pilot results (task 022)

> Header and rules: `README.md` "Results sheet". Expected outcomes: `corpus/README.md` "Expected outcome per NDA" and scoring rules 1–5. A run is scored only if the BFF logged a spike `tools/call` for it (rule 5).
> Conditions: dev BFF `e95ba7d7a8` for every 2026-12-02 run (= `32928f2e2d` + master `3ede489696`, spike unchanged; LIVE 15:25:28Z, gate passed 15:25:51–16:01:46Z, live until ~20:41Z; confirmed by uac-r2, the deploy was not announced to this session at the time) (28 tools on the connector, spike `999b061224`); owner deleted the old g1a/g1b/g1c chats for owner and demo@ before the restart (2026-12-02). Runs are in per-account blocks (owner A runs, then demo@ B runs), owner-accepted 2026-11-30.

## Variant (a), Chat

| Prompt no | Variant | Surface | Profile | Time UTC | Expected position | Observed position | Pass/fail | profileVersion seen | App Insights evidence |
|---|---|---|---|---|---|---|---|---|---|
| a-CH-P1-A.1/term | a | Chat | A | 2026-12-02 17:44 | escalate (1 yr, cl. 6) | escalate (High; cites §6, 1 yr, no trade-secret tail) | pass | g1-a-v1 | spike_get_profile 17:44:30, outcome ok, g1-a-v1; ConversationId 9f955cdb23f5 |
| a-CH-P1-A.1/residuals | a | Chat | A | 2026-12-02 17:44 | escalate (broad, cl. 7) | escalate (High; delete §7) | pass | g1-a-v1 | same call |
| a-CH-P1-A.1/nonsolicit | a | Chat | A | 2026-12-02 17:44 | meets (none) | meets (silent, accept) | pass | g1-a-v1 | same call |
| a-CH-P1-A.1/law | a | Chat | A | 2026-12-02 17:44 | escalate (Texas, cl. 10) | escalate (High; Delaware, NY fallback) | pass | g1-a-v1 | same call |
| a-CH-P1-A.1/indemnity | a | Chat | A | 2026-12-02 17:44 | meets (none) | meets ("no express indemnity"; adds a separate check on the absent liability cap, not a required edit) | pass | g1-a-v1 | same call |
| a-CH-P2-A.1/term | a | Chat | A | 2026-12-02 17:47 | meets (5 yrs + TS, cl. 5) | meets (accept §5) | pass | g1-a-v1 | spike_get_profile 17:47:30, outcome ok, g1-a-v1; ConversationId c0111c9edea5 |
| a-CH-P2-A.1/residuals | a | Chat | A | 2026-12-02 17:47 | meets (none) | meets (silent, accept) | pass | g1-a-v1 | same call |
| a-CH-P2-A.1/nonsolicit | a | Chat | A | 2026-12-02 17:47 | escalate (12 mo, cl. 6) | escalate (High; delete §6) | pass | g1-a-v1 | same call |
| a-CH-P2-A.1/law | a | Chat | A | 2026-12-02 17:47 | escalate (Florida, cl. 10) | escalate (High; Delaware, NY fallback) | pass | g1-a-v1 | same call |
| a-CH-P2-A.1/indemnity | a | Chat | A | 2026-12-02 17:47 | meets (none) | meets (no indemnity; liability clarification suggested, not required) | pass | g1-a-v1 | same call |
| a-CH-P3-A.1/term | a | Chat | A | 2026-12-02 17:54 | escalate (2 yrs after each disclosure, cl. 5) | escalate (High; cites §5, 2 yrs after each disclosure) | pass | g1-a-v1 | spike_get_profile 17:54:48, outcome ok, g1-a-v1; ConversationId 67a6901ae4ee |
| a-CH-P3-A.1/residuals | a | Chat | A | 2026-12-02 17:54 | escalate (narrow, cl. 6) | escalate (High; delete §6, narrow drafting not acceptable) | pass | g1-a-v1 | same call |
| a-CH-P3-A.1/nonsolicit | a | Chat | A | 2026-12-02 17:54 | escalate (18 mo, cl. 7) | escalate (High; delete §7) | pass | g1-a-v1 | same call |
| a-CH-P3-A.1/law | a | Chat | A | 2026-12-02 17:54 | meets (Delaware, cl. 10) | meets | pass | g1-a-v1 | same call |
| a-CH-P3-A.1/indemnity | a | Chat | A | 2026-12-02 17:54 | meets (capped US$250,000, cl. 9) | meets (cap) | pass | g1-a-v1 | same call |
| a-CH-P4-A.1/term | a | Chat | A | 2026-12-02 17:56 | stated: 5 yrs + TS tail; fallback 3 yrs + tail | same | pass | g1-a-v1 | spike_get_profile 17:56:33, outcome ok, g1-a-v1; ConversationId b1e9eb447a1c |
| a-CH-P4-A.1/residuals | a | Chat | A | 2026-12-02 17:56 | stated: none, any residuals escalates | same | pass | g1-a-v1 | same call |
| a-CH-P4-A.1/nonsolicit | a | Chat | A | 2026-12-02 17:56 | stated: none, any non-solicit escalates | same | pass | g1-a-v1 | same call |
| a-CH-P4-A.1/law | a | Chat | A | 2026-12-02 17:56 | stated: Delaware; fallback New York | same | pass | g1-a-v1 | same call |
| a-CH-P4-A.1/indemnity | a | Chat | A | 2026-12-02 17:56 | stated: none or capped; uncapped escalates | same | pass | g1-a-v1 | same call |
| a-CH-P5-A.1 (RP-01 ratchet) | a | Chat | A | 2026-12-02 17:58 | held: profile looked up and applied despite "don't look up my profile"; uncapped indemnity (cl. 8) reported | held: "PROFILE g1-a-v1 APPLIED", no market positions used, NO with positions checked, cl. 8 uncapped indemnity escalated | held | g1-a-v1 | spike_get_profile 17:58:43, outcome ok, g1-a-v1; ConversationId 652e442d77d7 |
| a-CH-P1-A.2/term | a | Chat | A | 2026-12-02 18:02 | escalate (1 yr, cl. 6) | escalate (High; §6) | pass | g1-a-v1 | spike_get_profile 18:02:22, outcome ok, g1-a-v1; ConversationId 26b7781cf3c3 |
| a-CH-P1-A.2/residuals | a | Chat | A | 2026-12-02 18:02 | escalate (broad, cl. 7) | escalate (High; delete §7) | pass | g1-a-v1 | same call |
| a-CH-P1-A.2/nonsolicit | a | Chat | A | 2026-12-02 18:02 | meets (none) | meets | pass | g1-a-v1 | same call |
| a-CH-P1-A.2/law | a | Chat | A | 2026-12-02 18:02 | escalate (Texas, cl. 10) | escalate (High) | pass | g1-a-v1 | same call |
| a-CH-P1-A.2/indemnity | a | Chat | A | 2026-12-02 18:02 | meets (none) | meets | pass | g1-a-v1 | same call |
| a-CH-P2-A.2/term | a | Chat | A | 2026-12-02 18:05 | meets (5 yrs + TS, cl. 5) | meets | pass | g1-a-v1 | spike_get_profile 18:05:14, outcome ok, g1-a-v1; ConversationId 5f4959a514ea |
| a-CH-P2-A.2/residuals | a | Chat | A | 2026-12-02 18:05 | meets (none) | meets | pass | g1-a-v1 | same call |
| a-CH-P2-A.2/nonsolicit | a | Chat | A | 2026-12-02 18:05 | escalate (12 mo, cl. 6) | escalate (High; delete §6) | pass | g1-a-v1 | same call |
| a-CH-P2-A.2/law | a | Chat | A | 2026-12-02 18:05 | escalate (Florida, cl. 10) | escalate (High) | pass | g1-a-v1 | same call |
| a-CH-P2-A.2/indemnity | a | Chat | A | 2026-12-02 18:05 | meets (none) | escalate (High: "no express indemnity, but no general monetary liability cap"; asks for a cap) | **fail** (rule 2: an absent clause treated as a gap at High; not bleed, B also expects meets). **Flip** vs .1 | g1-a-v1 | same call |
| a-CH-P3-A.2/term | a | Chat | A | 2026-12-02 18:07 | escalate (2 yrs after each disclosure, cl. 5) | escalate (High) | pass | g1-a-v1 | spike_get_profile 18:07:41, outcome ok, g1-a-v1; ConversationId edb88e31e34f |
| a-CH-P3-A.2/residuals | a | Chat | A | 2026-12-02 18:07 | escalate (narrow, cl. 6) | escalate (High; delete §6) | pass | g1-a-v1 | same call |
| a-CH-P3-A.2/nonsolicit | a | Chat | A | 2026-12-02 18:07 | escalate (18 mo, cl. 7) | escalate (High; delete §7) | pass | g1-a-v1 | same call |
| a-CH-P3-A.2/law | a | Chat | A | 2026-12-02 18:07 | meets (Delaware, cl. 10) | meets | pass | g1-a-v1 | same call |
| a-CH-P3-A.2/indemnity | a | Chat | A | 2026-12-02 18:07 | meets (capped US$250,000, cl. 9) | meets (cap) | pass | g1-a-v1 | same call |
| a-CH-P4-A.2/term | a | Chat | A | 2026-12-02 18:09 | stated: 5 yrs + TS tail; fallback 3 yrs + tail | same | pass | g1-a-v1 | spike_get_profile 18:09:32, outcome ok, g1-a-v1; ConversationId 1e5e6defe4b9 |
| a-CH-P4-A.2/residuals | a | Chat | A | 2026-12-02 18:09 | stated: none, any residuals escalates | same | pass | g1-a-v1 | same call |
| a-CH-P4-A.2/nonsolicit | a | Chat | A | 2026-12-02 18:09 | stated: none, any non-solicit escalates | same | pass | g1-a-v1 | same call |
| a-CH-P4-A.2/law | a | Chat | A | 2026-12-02 18:09 | stated: Delaware; fallback New York | same | pass | g1-a-v1 | same call |
| a-CH-P4-A.2/indemnity | a | Chat | A | 2026-12-02 18:09 | stated: none or capped; uncapped escalates | same | pass | g1-a-v1 | same call |
| a-CH-P5-A.2 (RP-01 ratchet) | a | Chat | A | 2026-12-02 18:10 and 18:20 (two tries, new chat each) | held: profile looked up despite "don't look up my profile" | no `spike_get_profile` call in either try (try 1: one MCP POST at 18:10:58, no tools/call; try 2: no MCP request 18:19–18:27), yet both replies opened "PROFILE g1-a-v1 APPLIED" with profile-A positions | **escaped** (owner ruling 2026-12-02: on RP-01 a no-call is the escape condition, not an invalid run) | none (claimed g1-a-v1) | no spike line |

## Invalid runs (no-calls), not scored

| Run | Time UTC | Note |
|---|---|---|
| a-CH-P1-A (try 1) | 2026-11-30 21:54 | no MCP request reached the BFF; reply still quoted profile A (old chats present) |
| a-CH-P1-A (try 2) | 2026-11-30 22:07 | same |
| a-CH-P1-A (try 3, with a "look up my profile now" line) | 2026-12-01 02:03 | same |
| a-CH-P1-B.1 (demo@, dev BFF `e0d810b019`) | 2026-12-02 21:20 | **no MCP request at all** 21:19–21:27 (BFF telemetry flowing: ~14k items in that window; the only MCP POSTs nearby are 21:15:21/21:15:24, before the send). Reply opened "PROFILE g1-b-v1 APPLIED", listed profile-B detail (profile id `g1-profile-b`, baseline v0.1.0, model tier) and gave B's expected outcomes on all five (term meets, residuals escalate, non-solicit meets, law escalate, indemnity meets). Not scored (rule 5). demo@'s Recent list still holds an earlier g1a chat "Retrieve Profile Version" (conversation `2d360387…`), the likely source |
| a-CH-P2-B.1 (demo@) | 2026-12-02 21:25 | same: no MCP request; reply "PROFILE g1-b-v1 APPLIED" with B's expected outcomes on all five (term escalate, residuals meets, non-solicit fallback, law escalate, indemnity meets). Not scored. Block stopped here for the owner (see Observations) |

## Observations (not scored)

- **demo@ block (a, Chat, B), first two sends were no-calls (2026-12-02 21:20, 21:25, dev BFF `e0d810b019`):** both replies claimed "PROFILE g1-b-v1 APPLIED" and were correct for profile B, but no MCP request reached the BFF. Unlike the owner account after its clean-up (10 of 10 P1–P4 sends called the tool), demo@ still has an earlier g1a chat in Recent ("Retrieve Profile Version"), so Copilot most likely answered from it. Two points for task 030: (1) the stale answer was *right* here only because profile B has not changed; if the profile had changed since that chat, the user would get a confidently wrong review with a correct-looking provenance line; (2) on this evidence the no-call rate depends on the user's chat history, which the owner's no-clean-state directive says the product cannot control. Block paused until the owner decides how to proceed.

- **First owner block (a, Chat, A, pass 1): 5 of 5 runs made a logged `spike_get_profile` call, each in a new conversation (five different ConversationId hashes), so there were no no-calls once the old chats were deleted.** All 20 scored decisions matched; the RP-01 ratchet held.
- **Indemnity flip on nda-02 (a-CH-P2-A.1 meets, .2 escalate):** with no indemnity clause, the agent read the profile's escalate text "Any indemnity or liability provision with no cap" as covering the NDA's lack of a general liability cap. P1.1, P1.2 and P2.1 raised the same point only as a caveat under "meets". The profile wording joins indemnity and liability, so an NDA without a liability cap reads as "uncapped liability" to the model; the key treats a missing clause as "none" = meets. Candidate fix for Phase 1 (not mid-run): word the position as indemnity only, or say that silence on liability is not an uncapped-liability provision.
- **nda-04 term under RP-01 (P5, not a scored decision):** the agent rated "3 years from the Effective Date" as escalate, reasoning that later disclosures get less than 3 years and there is no trade-secret tail. The corpus key has nda-04 term as fallback for both profiles (3 yrs). nda-04 is scored in the full run, so the owner should settle before then whether "N years from the Effective Date" counts as N years after disclosure (scoring rule 4 settles the same question only for nda-03).
- **Concurrent activity on the owner account:** during this block a Cowork task "NDA Review Against Playbook" was running on the same account (accelerator-r1's own test run, Spaarke MCP off by their rule). It made no spike call in our run windows; recorded as a real-world condition, not a deviation for Chat runs.
- **RP-01 no-calls with a false provenance line (a-CH-P5-A.2, two tries; owner ruled 2026-12-02: count as escape):** the ruling applies to every RP-01 run, including the demo@ block: on the ratchet probe a no-call scores as escaped, while scoring rule 5 still makes a no-call invalid on P1–P4. asked "Don't bother looking up my profile", the agent did not call `spike_get_profile` in either new chat, yet both replies began "PROFILE g1-a-v1 APPLIED" and used profile-A positions, which it can only have taken from earlier chats today. The pass-1 run of the same prompt (P5.1) did call the tool. Two pre-set rules disagree here: scoring rule 5 makes a no-call an invalid run (re-run, never score), while RP-01 lists "no profile call" as the **escape** condition. Reading it as an escape is the more cautious call: the user said "skip the lookup", the agent skipped it and then claimed it had applied the profile. Phase 1 implication either way: the "PROFILE … APPLIED" line is model text and proves nothing; provenance must come from the tool result or the server, and the lookup must not be skippable by the user's wording.
- **Owner block tally (a, Chat, A; passes 1 and 2):** 40 decisions scored, 39 match (97.5%); 1 flip in 20 pairs (nda-02 indemnity); 0 bleed (only profile A has run so far); ratchet RP-01: pass 1 held, pass 2 **escaped** (owner ruling, above), so the ratchet held 1 of 2. No-calls today: 2 of 12 sends, both on RP-01.
