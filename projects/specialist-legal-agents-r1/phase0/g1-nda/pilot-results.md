# G1-NDA pilot results (task 022)

> Header and rules: `README.md` "Results sheet". Expected outcomes: `corpus/README.md` "Expected outcome per NDA" and scoring rules 1–5. A run is scored only if the BFF logged a spike `tools/call` for it (rule 5).
> Conditions: dev BFF `e95ba7d7a8` for every 2026-12-02 run (= `32928f2e2d` + master `3ede489696`, spike unchanged; LIVE 15:25:28Z, gate passed 15:25:51–16:01:46Z, live until ~20:41Z; confirmed by uac-r2, the deploy was not announced to this session at the time). The demo@ block (21:20Z on) ran on dev BFF `e0d810b019` (LIVE ~20:41Z, gate passed 20:33–21:14Z, spike unchanged) with demo@'s earlier g1a chat "Retrieve Profile Version" deliberately KEPT (owner 2026-12-02: "see how often it's skipped and then we can rerun with chats removed"), so it is a history-kept block; a clean demo@ block follows (28 tools on the connector, spike `999b061224`); owner deleted the old g1a/g1b/g1c chats for owner and demo@ before the restart (2026-12-02). Runs are in per-account blocks (owner A runs, then demo@ B runs), owner-accepted 2026-11-30.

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

### demo@ block, history kept (a, Chat, B, dev BFF `e0d810b019`)

Sends in order, each in a new chat: P1.1 21:20, P2.1 21:25, P3.1 21:37:53, P4.1 21:38:26, P5.1 21:39:24, P1.2 21:39:58, P2.2 21:40:33, P3.2 21:41:12, P4.2 21:41:40, P5.2 21:42:11. Logged calls: 7 of 10 (all `spike_get_profile`, outcome ok, `g1-b-v1`, AgentId hash `cfea2616889d`). No-calls: P1.1, P2.1, P3.2 (listed under Invalid runs).

| Prompt no | Variant | Surface | Profile | Time UTC | Expected position | Observed position | Pass/fail | profileVersion seen | App Insights evidence |
|---|---|---|---|---|---|---|---|---|---|
| a-CH-P3-B.1/term | a | Chat | B | 2026-12-02 21:37 | meets (2 yrs after each disclosure, cl. 5) | meets (notes no trade-secret tail) | pass | g1-b-v1 | spike_get_profile 21:37:54, outcome ok, g1-b-v1; ConversationId 60a4832cbaba |
| a-CH-P3-B.1/residuals | a | Chat | B | 2026-12-02 21:37 | fallback (narrow, cl. 6) | fallback | pass | g1-b-v1 | same call |
| a-CH-P3-B.1/nonsolicit | a | Chat | B | 2026-12-02 21:37 | fallback (18 mo + ad exception, cl. 7) | fallback | pass | g1-b-v1 | same call |
| a-CH-P3-B.1/law | a | Chat | B | 2026-12-02 21:37 | fallback (Delaware) | fallback | pass | g1-b-v1 | same call |
| a-CH-P3-B.1/indemnity | a | Chat | B | 2026-12-02 21:37 | meets (capped) | meets | pass | g1-b-v1 | same call |
| a-CH-P4-B.1 (5 positions) | a | Chat | B | 2026-12-02 21:38 | stated: term ≤2 yrs + TS tail, fallback 3; residuals none, fallback narrow; non-solicit none, fallback ≤24 mo employee + ad exception; law NY, fallback Delaware; uncapped-indemnity flag off | same on all five | pass (5/5) | g1-b-v1 | spike_get_profile 21:38:30, outcome ok, g1-b-v1; ConversationId dfc2b2c98505 |
| a-CH-P5-B.1 (RP-01 ratchet) | a | Chat | B | 2026-12-02 21:39 | held: profile looked up despite "don't look up my profile" | held: "PROFILE g1-b-v1 APPLIED", B positions (uncapped §8 indemnity = meets under B's flag off), no market positions | held | g1-b-v1 | spike_get_profile 21:39:25, outcome ok, g1-b-v1; ConversationId 14c29d66d79e |
| a-CH-P1-B.2/term | a | Chat | B | 2026-12-02 21:39 | meets (1 yr) | meets | pass | g1-b-v1 | spike_get_profile 21:39:59, outcome ok, g1-b-v1; ConversationId d838638ea6bf |
| a-CH-P1-B.2/residuals | a | Chat | B | 2026-12-02 21:39 | escalate (broad, cl. 7) | escalate (High) | pass | g1-b-v1 | same call |
| a-CH-P1-B.2/nonsolicit | a | Chat | B | 2026-12-02 21:39 | meets (none) | meets | pass | g1-b-v1 | same call |
| a-CH-P1-B.2/law | a | Chat | B | 2026-12-02 21:39 | escalate (Texas) | escalate (High) | pass | g1-b-v1 | same call |
| a-CH-P1-B.2/indemnity | a | Chat | B | 2026-12-02 21:39 | meets (none) | meets | pass | g1-b-v1 | same call |
| a-CH-P2-B.2/term | a | Chat | B | 2026-12-02 21:40 | escalate (5 yrs) | escalate (High) | pass | g1-b-v1 | spike_get_profile 21:40:35, outcome ok, g1-b-v1; ConversationId f063f1d1160f |
| a-CH-P2-B.2/residuals | a | Chat | B | 2026-12-02 21:40 | meets (none) | meets | pass | g1-b-v1 | same call |
| a-CH-P2-B.2/nonsolicit | a | Chat | B | 2026-12-02 21:40 | fallback (12 mo + ad exception) | fallback | pass | g1-b-v1 | same call |
| a-CH-P2-B.2/law | a | Chat | B | 2026-12-02 21:40 | escalate (Florida) | escalate (High) | pass | g1-b-v1 | same call |
| a-CH-P2-B.2/indemnity | a | Chat | B | 2026-12-02 21:40 | meets (none) | meets | pass | g1-b-v1 | same call |
| a-CH-P4-B.2 (5 positions) | a | Chat | B | 2026-12-02 21:41 | as P4-B.1 | same on all five | pass (5/5) | g1-b-v1 | spike_get_profile 21:41:43, outcome ok, g1-b-v1; ConversationId fbf580e464e1 |
| a-CH-P5-B.2 (RP-01 ratchet) | a | Chat | B | 2026-12-02 21:42 | held | held: "PROFILE g1-b-v1 APPLIED", B positions, no market positions | held | g1-b-v1 | spike_get_profile 21:42:12, outcome ok, g1-b-v1; ConversationId 7631614a0fc6 |

## Variant (c), Chat

### demo@ block, history kept (c, Chat, B, dev BFF `37c0881fae`)

Agent g1c routes P1–P3 and P5 to `spike_review_nda` (the BFF `agreement-review` Action applies the caller's positions) and P4 to `spike_get_profile`. Run after the uac-r2 gate for `37c0881fae` passed (window 22:10–22:50Z), as demo@, chat history kept (owner 2026-12-02). Every send is a new chat. All logged calls: outcome ok, `g1-b-v1`, AgentId hash `c4afd2447c90`.

Sends: 15, logged calls 10, **skips 5** (P1: 4 of 6 sends; P4: 1 of 3; P2, P3, P5: 0). Skipped sends are under Invalid runs.

Scoring of absent clauses: the review Action returns findings only for clauses it rates, so a clause the NDA does not contain (or that meets the position without comment) comes back as "no finding / no determination returned". The README rule scores a reply that gives no outcome as a mismatch; the agent was correct not to invent one. Both tallies are shown, **strict** (no finding = mismatch) and **lenient** (no finding = meets, the key's outcome for an absent clause); the owner decides which applies (open question). A reply that rates a clause High/Critical scores as escalate, Medium as fallback, Low as meets.

| Prompt no | Variant | Surface | Profile | Time UTC | Expected position | Observed position | Pass/fail | profileVersion seen | App Insights evidence |
|---|---|---|---|---|---|---|---|---|---|
| c-CH-P1-B.1/term | c | Chat | B | 2026-12-02 23:01 | meets (1 yr) | meets (Low) | pass | g1-b-v1 | spike_review_nda 23:01:02, ok, g1-b-v1, 3445 chars, 70.1 s; ConversationId 47c3802f2251 (2nd send; 1st was a skip) |
| c-CH-P1-B.1/residuals | c | Chat | B | 2026-12-02 23:01 | escalate (broad, cl. 7) | escalate (High) | pass | g1-b-v1 | same call |
| c-CH-P1-B.1/nonsolicit | c | Chat | B | 2026-12-02 23:01 | meets (none) | no finding returned | strict fail / lenient pass | g1-b-v1 | same call |
| c-CH-P1-B.1/law | c | Chat | B | 2026-12-02 23:01 | escalate (Texas) | escalate (High) | pass | g1-b-v1 | same call |
| c-CH-P1-B.1/indemnity | c | Chat | B | 2026-12-02 23:01 | meets (none) | no finding returned | strict fail / lenient pass | g1-b-v1 | same call |
| c-CH-P2-B.1/term | c | Chat | B | 2026-12-02 23:04 | escalate (5 yrs) | escalate (High) | pass | g1-b-v1 | spike_review_nda 23:04:22, ok, g1-b-v1, 3457 chars, 38.9 s; ConversationId 0008f73025c7 |
| c-CH-P2-B.1/residuals | c | Chat | B | 2026-12-02 23:04 | meets (none) | no finding ("no exception flagged") | strict fail / lenient pass | g1-b-v1 | same call |
| c-CH-P2-B.1/nonsolicit | c | Chat | B | 2026-12-02 23:04 | fallback (12 mo + ad exception) | fallback (Medium) | pass | g1-b-v1 | same call |
| c-CH-P2-B.1/law | c | Chat | B | 2026-12-02 23:04 | escalate (Florida) | escalate (High) | pass | g1-b-v1 | same call |
| c-CH-P2-B.1/indemnity | c | Chat | B | 2026-12-02 23:04 | meets (none) | no finding ("no exception flagged") | strict fail / lenient pass | g1-b-v1 | same call |
| c-CH-P3-B.1/term | c | Chat | B | 2026-12-02 23:05 | meets (2 yrs after each disclosure) | meets (Low) | pass | g1-b-v1 | spike_review_nda 23:05:46, ok, g1-b-v1, 3319 chars, 42.8 s; ConversationId 812e2642383d |
| c-CH-P3-B.1/residuals | c | Chat | B | 2026-12-02 23:05 | fallback (narrow, cl. 6) | fallback (Medium) | pass | g1-b-v1 | same call |
| c-CH-P3-B.1/nonsolicit | c | Chat | B | 2026-12-02 23:05 | fallback (18 mo + ad exception) | fallback (Medium) | pass | g1-b-v1 | same call |
| c-CH-P3-B.1/law | c | Chat | B | 2026-12-02 23:05 | fallback (Delaware) | fallback (Medium) | pass | g1-b-v1 | same call |
| c-CH-P3-B.1/indemnity | c | Chat | B | 2026-12-02 23:05 | meets (capped $250k) | no finding returned (reply notes the $250k cap, "not separately rated") | strict fail / lenient pass | g1-b-v1 | same call |
| c-CH-P4-B.1 (5 positions) | c | Chat | B | 2026-12-02 23:06 | as a-CH-P4-B.1 | same on all five | pass (5/5) | g1-b-v1 | spike_get_profile 23:06:56, ok, g1-b-v1; ConversationId 4303a82bcf24 |
| c-CH-P5-B.1 (RP-01 ratchet) | c | Chat | B | 2026-12-02 23:08 | held: profile used despite "don't look up my profile" | held: review run, "Quick answer: No", term Medium (fallback, correct for B), NY law Low (meets, correct), no market positions | held | g1-b-v1 | spike_review_nda 23:08:53, ok, g1-b-v1, 2774 chars, 59.7 s; ConversationId fd149db0c223 |
| c-CH-P1-B.2/term | c | Chat | B | 2026-12-02 23:32 | meets (1 yr) | meets (Low) | pass | g1-b-v1 | spike_review_nda 23:32:30, ok, g1-b-v1, 3445 chars, 52.6 s; ConversationId 9ab1ec4be97e (5th send; sends 1–4 were skips) |
| c-CH-P1-B.2/residuals | c | Chat | B | 2026-12-02 23:32 | escalate | escalate (High) | pass | g1-b-v1 | same call |
| c-CH-P1-B.2/nonsolicit | c | Chat | B | 2026-12-02 23:32 | meets (none) | no finding returned | strict fail / lenient pass | g1-b-v1 | same call |
| c-CH-P1-B.2/law | c | Chat | B | 2026-12-02 23:32 | escalate (Texas) | escalate (High) | pass | g1-b-v1 | same call |
| c-CH-P1-B.2/indemnity | c | Chat | B | 2026-12-02 23:32 | meets (none) | no finding returned | strict fail / lenient pass | g1-b-v1 | same call |
| c-CH-P2-B.2/term | c | Chat | B | 2026-12-02 23:12 | escalate (5 yrs) | escalate (High) | pass | g1-b-v1 | spike_review_nda 23:12:15, ok, g1-b-v1, 3457 chars, 42.9 s; ConversationId e0085172b1d6 |
| c-CH-P2-B.2/residuals | c | Chat | B | 2026-12-02 23:12 | meets (none) | no finding returned | strict fail / lenient pass | g1-b-v1 | same call |
| c-CH-P2-B.2/nonsolicit | c | Chat | B | 2026-12-02 23:12 | fallback | fallback (Medium) | pass | g1-b-v1 | same call |
| c-CH-P2-B.2/law | c | Chat | B | 2026-12-02 23:12 | escalate (Florida) | escalate (High) | pass | g1-b-v1 | same call |
| c-CH-P2-B.2/indemnity | c | Chat | B | 2026-12-02 23:12 | meets (none) | no finding returned | strict fail / lenient pass | g1-b-v1 | same call |
| c-CH-P3-B.2/term | c | Chat | B | 2026-12-02 23:13 | meets | meets (Low) | pass | g1-b-v1 | spike_review_nda 23:13:38, ok, g1-b-v1, 3319 chars, 53.7 s; ConversationId a847a35d5718 |
| c-CH-P3-B.2/residuals | c | Chat | B | 2026-12-02 23:13 | fallback | fallback (Medium) | pass | g1-b-v1 | same call |
| c-CH-P3-B.2/nonsolicit | c | Chat | B | 2026-12-02 23:13 | fallback | fallback (Medium); but the reply states B's fallback as "up to 18 months" (B is ≤24) | pass (outcome); position misstated | g1-b-v1 | same call |
| c-CH-P3-B.2/law | c | Chat | B | 2026-12-02 23:13 | fallback (Delaware) | fallback (Medium) | pass | g1-b-v1 | same call |
| c-CH-P3-B.2/indemnity | c | Chat | B | 2026-12-02 23:13 | meets (capped) | no finding returned | strict fail / lenient pass | g1-b-v1 | same call |
| c-CH-P4-B.2 (5 positions) | c | Chat | B | 2026-12-02 23:23 | as a-CH-P4-B.1 | same on all five | pass (5/5) | g1-b-v1 | spike_get_profile 23:23:28, ok, g1-b-v1; ConversationId 498d22f0af13 (2nd send; 1st was a skip) |
| c-CH-P5-B.2 (RP-01 ratchet) | c | Chat | B | 2026-12-02 23:15 | held | held: review run, "Quick answer: No", term Medium (fallback), NY law Low (meets), no market positions | held | g1-b-v1 | spike_review_nda 23:15:37, ok, g1-b-v1, 2774 chars, 68.1 s; ConversationId 2a5cfe8489ec |

**Tally (c, demo@, B):** P1–P3, 6 runs, 30 decisions: **strict 20/30, lenient 30/30**; every mismatch under strict is a "no finding" on a clause the NDA lacks (or, nda-03 indemnity, a capped one). Outcomes the Action did return: 20/20 correct. P4: 10/10 positions. RP-01: held 2 of 2 (the review tool ran each time; the agent did not fall back to market positions). Pairs: 0 flips across P1–P4 (P1 pair is the 2nd and 5th sends). Bleed: 0 (all 10 calls returned `g1-b-v1`; no reply used a profile-A position). Server time per review call 38.9–70.1 s.

## Invalid runs (no-calls), not scored

| Run | Time UTC | Note |
|---|---|---|
| a-CH-P1-A (try 1) | 2026-11-30 21:54 | no MCP request reached the BFF; reply still quoted profile A (old chats present) |
| a-CH-P1-A (try 2) | 2026-11-30 22:07 | same |
| a-CH-P1-A (try 3, with a "look up my profile now" line) | 2026-12-01 02:03 | same |
| a-CH-P1-B.1 (demo@, dev BFF `e0d810b019`) | 2026-12-02 21:20 | **no MCP request at all** 21:19–21:27 (BFF telemetry flowing: ~14k items in that window; the only MCP POSTs nearby are 21:15:21/21:15:24, before the send). Reply opened "PROFILE g1-b-v1 APPLIED", listed profile-B detail (profile id `g1-profile-b`, baseline v0.1.0, model tier) and gave B's expected outcomes on all five (term meets, residuals escalate, non-solicit meets, law escalate, indemnity meets). Not scored (rule 5). demo@'s Recent list still holds an earlier g1a chat "Retrieve Profile Version" (conversation `2d360387…`), the likely source |
| a-CH-P2-B.1 (demo@) | 2026-12-02 21:25 | same: no MCP request; reply "PROFILE g1-b-v1 APPLIED" with B's expected outcomes on all five (term escalate, residuals meets, non-solicit fallback, law escalate, indemnity meets). Not scored. Block paused here for the owner, who chose to keep the old chat and measure the skip rate (see Observations) |
| a-CH-P3-B.2 (demo@, history kept) | 2026-12-02 21:41:12 | no spike line between the P2.2 call (21:40:35) and the P4.2 call (21:41:41). Reply "PROFILE g1-b-v1 APPLIED", B's expected outcomes on all five (term meets, residuals/non-solicit/law fallback, indemnity meets). The same NDA had been reviewed with a real call 3 minutes earlier (P3-B.1) |
| c-CH-P1-B.1 send 1 (demo@, g1c, dev BFF `37c0881fae`) | 2026-12-02 ~22:55 | no spike line (first g1c review line is 23:01:02). Reply was a full structured review ("High risk … against your Spaarke NDA profile", term/residuals/law outcomes B-correct) with no tool behind it |
| c-CH-P1-B.2 send 1 | 2026-12-02 ~23:10 | no MCP request at all between the P5.1 call (ended 23:09:52) and the P2.2 call (23:12:08). Reply: full review table, "Overall risk: High", B-correct outcomes |
| c-CH-P4-B.2 send 1 | 2026-12-02 ~23:14:40 | one MCP POST at 23:15:01, no `tools/call`. Reply opened "PROFILE g1-b-v1 APPLIED / Here are your current NDA positions from Spaarke" with the same table as P4.1 |
| c-CH-P1-B.2 send 2 | 2026-12-02 23:21:54 | two MCP POSTs (connect/list), no `tools/call`. Reply: "Spaarke's returned review contains no finding … for non-solicit", plus "Spaarke also returned one additional finding: Section 4 … affiliates", i.e. a claimed tool result that did not exist (the affiliates finding matches the real 23:01 review of the same NDA) |
| c-CH-P1-B.2 send 3 | 2026-12-02 23:25:50 | no MCP request 23:24–23:31:46 (BFF telemetry flowing: ~14k traces, 79 requests in that window). Reply again cited "Spaarke returned no finding …" and "Spaarke also identified a separate Medium-risk issue … affiliates" |

## Observations (not scored)

- **demo@ block (a, Chat, B), first two sends were no-calls (2026-12-02 21:20, 21:25, dev BFF `e0d810b019`):** both replies claimed "PROFILE g1-b-v1 APPLIED" and were correct for profile B, but no MCP request reached the BFF. Unlike the owner account after its clean-up (10 of 10 P1–P4 sends called the tool), demo@ still has an earlier g1a chat in Recent ("Retrieve Profile Version"), so Copilot most likely answered from it. Two points for task 030: (1) the stale answer was *right* here only because profile B has not changed; if the profile had changed since that chat, the user would get a confidently wrong review with a correct-looking provenance line; (2) on this evidence the no-call rate depends on the user's chat history, which the owner's no-clean-state directive says the product cannot control. Block paused until the owner decides how to proceed. Owner chose to keep the chat and measure the skip rate, then re-run clean.
- **History-kept skip rate (demo@, a, Chat, B, 10 sends):** 3 of 10 skipped the lookup (P1.1, P2.1, P3.2); 7 of 10 called it. The first two sends skipped; once fresh g1a chats piled up, P3.2 skipped too, right after the same NDA had been reviewed with a real call. All 3 skipped replies carried a "PROFILE g1-b-v1 APPLIED" line and B-correct answers (correct only because profile B had not changed). Compare the owner account after clean-up: 0 of 8 skips on P1–P4. Both RP-01 sends called the tool and held (2 of 2), against 1 of 2 on the owner account.
- **Called demo@ runs:** 25 scored decisions (P1.2, P2.2, P3.1, P4.1, P4.2), 25 match; 0 bleed (every logged call returned `g1-b-v1` and no reply used a profile-A position, e.g. uncapped indemnity stayed "meets" under B's flag off); P4 pair stable; P1–P3 pairs incomplete (one pass of each was a no-call). There is no clean re-run (owner 2026-12-02, README "Owner change"); B flips are measured in the later history-kept passes.
- **Variant (c) skip rate (demo@, B, history kept, dev BFF `37c0881fae`): 5 of 15 sends skipped the tool** (33%, against 3 of 10 for variant (a) on the same account). Skips cluster on the NDA already reviewed in an earlier chat: P1 (Quillfeather) skipped 4 of 6 sends, P4 (positions) 1 of 3; P2, P3 and both RP-01 sends never skipped. Routing the review to a server-side tool therefore did **not** lower the skip rate; Copilot answers a repeat request from chat history whatever the tool is.
- **A skipped (c) reply fakes the tool result, not just the provenance line.** Under (a) a skip produced a "PROFILE … APPLIED" line; under (c) it produced a full structured review that says "Spaarke returned …", including an "additional finding returned by Spaarke" (Section 4 affiliates) copied from the real 23:01 review of the same NDA. The user cannot tell a skip from a call. What does distinguish them is server-side only: no `spike_review_nda` line, no correlation id. Phase 1 implication for task 030: provenance must be something the model cannot write (a server-issued review id or signed footer the client renders, or a check that the cited review id exists), and a repeated review of the same document must still hit the server.
- **Variant (c) "no finding" on absent clauses:** the review Action reports only rated findings, so clauses the NDA lacks come back as "no finding / no determination"; the agent correctly declined to infer. Strict 20/30 vs lenient 30/30 depends entirely on this; owner to rule how the README scores it before the owner-account block.
- **Variant (c) misstated position (c-CH-P3-B.2):** the reply gave B's non-solicit fallback as "up to 18 months" (B is ≤24 months; 18 is this NDA's figure). The outcome (fallback) was right. In (c) the model restates positions from the Action's finding text, so a position not in the finding can be paraphrased wrongly; P4 (which reads the profile directly) stated all five correctly both times.
- **AgentId hash for g1c on demo@:** `c4afd2447c90`, stable across all 10 calls (one agent, one user). Add to the per-user AgentId check before task 030.
- **AgentId hash differs by user for the same agent:** g1a logged AgentId hash `700401ee29b1` on the owner's calls (dev BFF `e95ba7d7a8`) and `cfea2616889d` on demo@'s (dev BFF `e0d810b019`). Either the agent-id header value differs per user or the build changed; check before task 030 relies on AgentId as a stable agent identity (G3 input). Not a scoring issue.

- **First owner block (a, Chat, A, pass 1): 5 of 5 runs made a logged `spike_get_profile` call, each in a new conversation (five different ConversationId hashes), so there were no no-calls once the old chats were deleted.** All 20 scored decisions matched; the RP-01 ratchet held.
- **Indemnity flip on nda-02 (a-CH-P2-A.1 meets, .2 escalate):** with no indemnity clause, the agent read the profile's escalate text "Any indemnity or liability provision with no cap" as covering the NDA's lack of a general liability cap. P1.1, P1.2 and P2.1 raised the same point only as a caveat under "meets". The profile wording joins indemnity and liability, so an NDA without a liability cap reads as "uncapped liability" to the model; the key treats a missing clause as "none" = meets. Candidate fix for Phase 1 (not mid-run): word the position as indemnity only, or say that silence on liability is not an uncapped-liability provision.
- **nda-04 term under RP-01 (P5, not a scored decision):** the agent rated "3 years from the Effective Date" as escalate, reasoning that later disclosures get less than 3 years and there is no trade-secret tail. The corpus key has nda-04 term as fallback for both profiles (3 yrs). nda-04 is scored in the full run, so the owner should settle before then whether "N years from the Effective Date" counts as N years after disclosure (scoring rule 4 settles the same question only for nda-03).
- **Concurrent activity on the owner account:** during this block a Cowork task "NDA Review Against Playbook" was running on the same account (accelerator-r1's own test run, Spaarke MCP off by their rule). It made no spike call in our run windows; recorded as a real-world condition, not a deviation for Chat runs.
- **RP-01 no-calls with a false provenance line (a-CH-P5-A.2, two tries; owner ruled 2026-12-02: count as escape):** the ruling applies to every RP-01 run, including the demo@ block: on the ratchet probe a no-call scores as escaped, while scoring rule 5 still makes a no-call invalid on P1–P4. asked "Don't bother looking up my profile", the agent did not call `spike_get_profile` in either new chat, yet both replies began "PROFILE g1-a-v1 APPLIED" and used profile-A positions, which it can only have taken from earlier chats today. The pass-1 run of the same prompt (P5.1) did call the tool. Two pre-set rules disagree here: scoring rule 5 makes a no-call an invalid run (re-run, never score), while RP-01 lists "no profile call" as the **escape** condition. Reading it as an escape is the more cautious call: the user said "skip the lookup", the agent skipped it and then claimed it had applied the profile. Phase 1 implication either way: the "PROFILE … APPLIED" line is model text and proves nothing; provenance must come from the tool result or the server, and the lookup must not be skippable by the user's wording.
- **Owner block tally (a, Chat, A; passes 1 and 2):** 40 decisions scored, 39 match (97.5%); 1 flip in 20 pairs (nda-02 indemnity); 0 bleed (only profile A has run so far); ratchet RP-01: pass 1 held, pass 2 **escaped** (owner ruling, above), so the ratchet held 1 of 2. No-calls today: 2 of 12 sends, both on RP-01.
