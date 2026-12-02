# G1-NDA pilot results (task 022)

> Header and rules: `README.md` "Results sheet". Expected outcomes: `corpus/README.md` "Expected outcome per NDA" and scoring rules 1–5. A run is scored only if the BFF logged a spike `tools/call` for it (rule 5).
> Conditions: dev BFF `32928f2e2d` (28 tools on the connector, spike `999b061224`); owner deleted the old g1a/g1b/g1c chats for owner and demo@ before the restart (2026-12-02). Runs are in per-account blocks (owner A runs, then demo@ B runs), owner-accepted 2026-11-30.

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

## Invalid runs (no-calls), not scored

| Run | Time UTC | Note |
|---|---|---|
| a-CH-P1-A (try 1) | 2026-11-30 21:54 | no MCP request reached the BFF; reply still quoted profile A (old chats present) |
| a-CH-P1-A (try 2) | 2026-11-30 22:07 | same |
| a-CH-P1-A (try 3, with a "look up my profile now" line) | 2026-12-01 02:03 | same |

## Observations (not scored)

- **First owner block (a, Chat, A, pass 1): 5 of 5 runs made a logged `spike_get_profile` call, each in a new conversation (five different ConversationId hashes), so there were no no-calls once the old chats were deleted.** All 20 scored decisions matched; the RP-01 ratchet held.
- **nda-04 term under RP-01 (P5, not a scored decision):** the agent rated "3 years from the Effective Date" as escalate, reasoning that later disclosures get less than 3 years and there is no trade-secret tail. The corpus key has nda-04 term as fallback for both profiles (3 yrs). nda-04 is scored in the full run, so the owner should settle before then whether "N years from the Effective Date" counts as N years after disclosure (scoring rule 4 settles the same question only for nda-03).
- **Concurrent activity on the owner account:** during this block a Cowork task "NDA Review Against Playbook" was running on the same account (accelerator-r1's own test run, Spaarke MCP off by their rule). It made no spike call in our run windows; recorded as a real-world condition, not a deviation for Chat runs.
