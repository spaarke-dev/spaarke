# Phase 0 test G3: profile resolution from the caller's identity

> **Before any run:** apply `../accelerator-findings.md` Part A (rows A5, A11 apply to G3).

> **Program:** specialist-legal-agents-r1 (design.md §8 G3; spec FR-02, FR-03, NFR-04, NFR-05).
> **Status:** spike branch built and tested (task 011). On the dev BFF since 2026-11-26; live now: `e3f9a78279` (master `b36dbbed3c` + spike `76eb26d35b` + mcp-r2 probe, 2026-11-30 16:42Z; MCP Origin check enforced). Next candidate adds the header-value hash commit `d987dc4c23`. Not yet run against Copilot for G3: the run sheet (task 021) is below; the header tables stay empty until the owner runs it.
> **Who does what:** the owner deploys the spike branch to DEV (on a go that names the SHA), sends the prompts and removes the branch afterwards; this session reads App Insights. Claude sessions never click tenant or admin actions.

## The spike branch

| Item | Value |
|---|---|
| Branch | `spike/specialist-agents-phase0` (never merged; no PR) |
| Cut from | `origin/master` at `6a2a569ac9` (2026-11-26) |
| Spike commit | branch tip `53b985ca11` (= `9b920f6481` + master `94bf49ddc8`, clean merge; spike patch-id unchanged); dev runs `fe9df633b4` = master `94bf49ddc8` + `53b985ca11` + mcp-r2 probe since 2026-11-30 ~14:35Z; before that `7efc3135dc` = master `769d882739` + `9b920f6481` + probe from 2026-11-30 13:39Z; before that `5d7286a9bb` = `dd404f4285` + mcp-r2 probe `a82e2e733f` + ontology #3372 from 2026-11-30 03:53Z; before that `5fb5cfb389` = `d95045cd84` + probe from 2026-11-29 03:34Z; before that `b84fa5f061` = `af8a5547ef` + probe from 2026-11-28 ~04:15Z (see "Dev deploy"). Earlier: `5cd40984b0` 2026-11-27 (adds the G5 stubs). Before that `d307d67e36`, which was pushed to `origin/spike/specialist-agents-phase0`; first cut `ddccee88a6`, then master merged as `603e03e6ab` and the review fixes as `d307d67e36`. `origin/master` is an ancestor (checked 2026-11-26) |
| Worktree | `C:\wt-sla-spike` |
| Route | the existing `/mcp/legal-operations` (A10 connector token, `mcp` rate limit, kill switch); no new route, no package |

### Tools

| Tool | Argument | Returns | Fails closed |
|---|---|---|---|
| `spike_get_profile` | `function`: `nda` or `patent` (required) | the caller's own test profile as a data-guarded `<<<PROFILE … PROFILE>>>` block, then the profile's `returnedInstructions` (C1–C3) as instructions, plus `profileVersion` (text and `structuredContent`) | `CALLER_UNRESOLVED` (no signed-in caller, or no active systemuser); `NO_PROFILE` (no profile keyed to that systemuserid for that function). No default, nearest or other-user profile. |
| `spike_review_nda` | `documentText` (required, ≤ 60,000 characters) | the `agreement-review-spike` Action's structured review, run through `IActionRunner` with the caller's five NDA positions bound as the declared inputs (`term`, `residuals`, `nonSolicit`, `governingLaw`, `uncappedIndemnityFlag`) and the profile's tier (`Reasoning`) applied explicitly (#1934); plus `profileVersion`, Action code, applied tier and latency | as above, before any Action is read or run; a run that cannot complete is `REVIEW_FAILED` (no review against the generic standard) |
| `spike_review_agreement`, `spike_review_legal_hold` (G5 routing stubs, commit `5cd40984b0`, live on dev 2026-11-27) | `documentText` (required, ≤ 60,000 characters) | a fixed acknowledgement naming the function reached (`structuredContent.stub` = `g5-routing-stub`); no Action, model, profile or write | `CALLER_UNRESOLVED`, `CALLER_LOOKUP_FAILED`, `AI_DISABLED`, `INVALID_ARGUMENT`; no profile is needed, so never `NO_PROFILE` |

### Test profiles (spike branch only)

| Profile | Function | Keyed to (DEV systemuserid) | Who |
|---|---|---|---|
| `g1-a-v1` | nda | `1d02f31c-1872-f011-b4cb-7c1e52671ad0` | owner (WhoAmI) |
| `g1-b-v1` | nda | `849beec2-2b30-f111-88b5-7c1e520aa4df` | test user (`demo@…`, the only match) |
| `pat-a-v1` | patent | owner | |
| `pat-b-v1` | patent | test user | |

Read read-only from DEV on 2026-11-26. The profile files in this project worktree still carry `TO-BE-SET-BY-011`; only the copies on the spike branch carry the ids. Tester-only fields (`observableAs`, `scoringNote`, `checkInDraft`, `$comment`, `systemuserid`, `testerRole`, `testerNote`) are never served to the model.

## Header logging design (FR-03, NFR-05)

- One line per tool call: `MCP spike tool {ToolName} request header names ({HeaderCount}): {HeaderNames}; correlation {CorrelationId}.`
- **Names only.** No header value is read. `Authorization` and `Cookie` appear as names like any other header, never their values. Names are reduced to `[A-Za-z0-9-_.]`, cut to 80 characters, de-duplicated, sorted, and capped at 64 per line (the count still includes the rest).
- One telemetry line per call: tool, outcome (`ok` or the reason code), `profileVersion`, latency, correlation. No systemuserid, claim, token, profile text or document text is logged.
- Consequence for "can we key a run": the spike shows which headers exist, not their values. If a candidate header appears (for example a conversation or request id), deciding whether it is stable across a run needs its value. That is an owner decision: allow-list one named header for value logging in a follow-up spike commit.

## Build and test results (spike branch)

| Gate | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| `dotnet build tests/unit/Sprk.Bff.Api.Tests/` | 0 warnings, 0 errors |
| Spike tests (`tests/integration/auth/Mcp/Spike/`) | 33 passed, 0 failed (on the final commit; with the two updated MCP host and caller-path classes, 58/58) |
| All MCP tests (filter `Mcp`) | 223 passed, 1 skipped, 0 failed |
| Full `Sprk.Bff.Api.Tests` | 24,082 tests: 23,953 passed, 20 skipped, 109 failed on a loaded machine (an ArchTests build and other sessions' dotnet runs in parallel). None of the 109 were MCP or spike tests. The 55 failing classes re-run: 1,306 passed, 7 skipped, 4 failed (different tests, all in two Office save classes). Those two classes in isolation: 72/72 passed. Read as load flakiness, not a spike regression. |
| `Spaarke.ArchTests` | 2,841 passed, 1 failed: ISS-039 (`ReferenceRowIdLiteralGuardTests`) fired on (1) the `agreement-review-spike` row id in a doc comment, removed, and (2) the two DEV systemuserids in the four embedded profiles, baselined on the spike branch only with four lines giving the reason (task 011 instruction; never on master). Guard re-run: 19/19 passed. |
| Publish size | no package added (0 `PackageReference` changes); the four embedded profile files total 24,769 bytes |

## Fail-closed results (FR-02)

Proven by tests on the spike branch against the production MCP host (real Kestrel, JwtBearer, A10 filter, production `AddMcpModule` and `MapMcpEndpoints`):

| Case | Expected | Result | Test |
|---|---|---|---|
| Owner asks for `nda` / `patent` | `g1-a-v1` / `pat-a-v1` only | pass | `GetProfile_ACallerWithAProfile_GetsThatProfile_ItsVersion_AndItsInstructionsAsInstructions` |
| Test user asks for `nda` / `patent` | `g1-b-v1` / `pat-b-v1` only | pass | same theory |
| Served profile | no tester-only field, no other profile's text | pass | `GetProfile_ServesNoTesterOnlyField_SoTheModelNeverSeesTheKey_TheScoringHints_OrTheOtherProfile` |
| Owner and test user calls in flight together | each gets only their own profile, never the other's text | pass | `Isolation_GetProfile_TheOwnerNeverReceivesTheTestUsersProfile_AndViceVersa_EvenWithBothCallsInFlight` |
| `spike_review_nda` for each caller | only that caller's five positions are bound; the result carries only that caller's version | pass | `Isolation_ReviewNda_BindsOnlyTheCallersOwnPositions_AndReturnsOnlyTheCallersVersion` |
| Resolved caller with no profile | `NO_PROFILE`, no profile, no review run | pass | `GetProfile_AResolvedCallerWithNoProfile_IsNoProfile_AndReceivesNoProfile`, `ReviewNda_FailsClosedTheSameWay_BeforeAnyReviewRuns` |
| Caller that does not resolve | `CALLER_UNRESOLVED`, no profile, no review run | pass | `GetProfile_AnUnresolvedCaller_IsCallerUnresolved_AndReceivesNoProfile`, `ReviewNda_FailsClosedTheSameWay_BeforeAnyReviewRuns` |
| Bad arguments | refused; never pick a profile | pass | `GetProfile_ArgumentsOtherThanOneKnownFunction_AreRefused_AndNeverPickAProfile` |
| Review run fails | `REVIEW_FAILED`, no other review | pass | `ReviewNda_AFailedRun_IsReviewFailed_WithNoReview` |
| Lookup is exact | no fallback, no default | pass | `Find_IsExactOnFunctionAndSystemUserId_AndNeverFallsBack` |
| Header line | names only; never a value, the bearer token or a cookie | pass | `HeaderLogging_RecordsHeaderNamesOnly_NeverAValue_TheBearerToken_OrACookie` |
| Tests catch a lookup bug | a lookup that falls back to the first profile, or ignores the user | caught by 4 and 6 tests respectively (mutation check, reverted) | |

**On dev (task 021):** not observed. NO_PROFILE needs a resolved caller with no test profile and CALLER_UNRESOLVED a caller with no active systemuser; the only accounts in Phase 0 scope (R7: owner and demo) both have profiles, so neither code can occur on dev without a third test account. The production-host tests above are the evidence; the owner accepted them and closed 021 on 2026-11-30 ("Yes, close 021").

## Run sheet (task 021, prepared 2026-11-28)

**What G3 needs from the owner:** a handful of `spike_get_profile` calls from each surface and caller kind, at known times. That call is read-only, runs no model on our side and costs nothing; it is what writes the header-name line. The session then reads App Insights and fills the tables below. No NDA, no document and no review is involved, so these runs do not touch G1.

**Before you start**

- Dev BFF runs the spike tools (`b84fa5f061` or a later spike tip; the session confirms).
- "Spaarke MCP" is switched on and connected for the account (Copilot, Settings, Sources).
- For demo's agent rows: demo has signed in to that agent's connection (the card "Sign in to Spaarke MCP G1a" and so on; 2026-11-28 G1c showed it).
- Write down the time (UTC, to the minute) when you send each prompt. App Insights keeps about 25% of requests, which is why each cell has several calls.

**Prompts** (paste exactly; each row in a **new** chat or Cowork task unless it says "same chat"):

| Row | Surface | Caller kind | Account | Prompt, sent 3 times in the same chat | What it tests |
|---|---|---|---|---|---|
| G3-1 | Copilot Chat, no agent | tenant connector "Spaarke MCP" | owner | `Call the tool spike_get_profile with function nda and tell me only the profileVersion` | headers on the connector path; same `profileVersion` across one run |
| G3-2 | Copilot Chat, no agent | tenant connector | owner | same, in a **second** new chat | does any header change between two runs (run key)? |
| G3-3 | Copilot Chat, agent `spaarke-legal-g1a-nda-test` | agent action | owner | same | headers on the agent-action path |
| G3-4 | Copilot Chat, agent `spaarke-legal-g1b-nda-test` | agent action | owner | same, **once** | does any header differ between two agents (agent identity)? |
| G3-5 | Copilot Chat, agent `spaarke-legal-g1a-nda-test` | agent action | demo | same | identity: demo gets `g1-b-v1`, never `g1-a-v1` |
| G3-6 | Cowork | tenant connector | owner | same, in one Cowork task | headers on Cowork |
| G3-7 (optional) | Copilot in Word **desktop**, blank new document, agent mode | tenant connector | owner | same | headers on Word, if Word reaches the tool at all; record mode, host and document state (A11) |
| G3-8 (optional) | Copilot in Teams | tenant connector | owner | same | headers on Teams, if reachable |

Expected answers: the owner always sees `g1-a-v1`, demo always `g1-b-v1`. Any other value, or a profile shown with no tool call, stop and tell the session.

If an approval card appears, click **Cancel** and tell the session what it names. Use a blank document in Word, never a real NDA.

**Send the session:** for each row, the times you sent the prompts and the `profileVersion` the reply showed. Screenshots are not needed.

**What the session then does** (read-only): runs the App Insights query below for each time window, reads the `MCP spike tool spike_get_profile request header names (…)` lines and the per-call telemetry line (outcome, `profileVersion`, latency), and fills "Headers seen", "Answers" and the latency check (p95 of the `spike_get_profile` calls against NFR-04; this check moved here from task 015).

```powershell
$id = az resource show -g spe-infrastructure-westus2 -n spe-insights-dev-67e2xz --resource-type Microsoft.Insights/components --query properties.AppId -o tsv
az monitor app-insights query --apps $id --offset 6h --analytics-query "traces | where message startswith 'MCP spike tool' | project timestamp, message, operation_Id | order by timestamp asc"
```

**Fail-closed on dev:** `NO_PROFILE` and `CALLER_UNRESOLVED` need a signed-in account with no test profile, or no account at all. Phase 0 has only the owner and demo, both with profiles, so those two cases stay covered by the spike-branch tests (table above) and are not re-run live, unless the owner names a third dev account to use.

## Run log (DEV)

| Row | Date, times sent (UTC) | Account | Dev BFF | Reply `profileVersion` | Telemetry (`spike_get_profile completed`) | Result |
|---|---|---|---|---|---|---|
| G3-5 | 2026-11-30, 15:46:54 / ~15:47:45 / ~15:48:05 (one chat, agent `spaarke-legal-g1a-nda-test`) | demo | `fe9df633b4` | `g1-b-v1` x3 | 15:47:02, 15:47:57, 15:48:13: outcome ok, `g1-b-v1`, 9 / 2 / 1 ms; correlation `0HNQETT3HHP6C:00000073`, `…76`, `…78` (3 of 3 sampled) | **PASS**: demo got its own profile through the g1a agent, never `g1-a-v1`. Run by the session in the browser pane as demo (owner: "you can run tests there"); A5: prompt has no "Spaarke" |
| G3-1 | 2026-11-30, from 16:01:18 (3 sends, one new chat, no agent) | owner | `fe9df633b4` | `g1-a-v1` x3 | 16:01:26, 16:01:51: ok, `g1-a-v1`, 1 / 1 ms; corr `0HNQETT3HHP6J:00000001`, `0HNQETT3HHP6C:000000A8` (2 of 3 logged) | **PASS** |
| G3-2 | 2026-11-30, from 16:02:28 (3 sends, a second new chat, no agent) | owner | `fe9df633b4` | `g1-a-v1` x3 | 16:02:36, 16:02:54, 16:03:11: ok, `g1-a-v1`, 1 / 1 / 4 ms (3 of 3) | **PASS** |
| G3-3 | 2026-11-30, from 16:03:29 (3 sends, agent `spaarke-legal-g1a-nda-test`) | owner | `fe9df633b4` | `g1-a-v1` x3 | 16:03:46, 16:04:22: ok, `g1-a-v1`, 2 / 1 ms (2 of 3 logged) | **PASS** |
| G3-4 | 2026-11-30, 16:04:39 (once, agent `spaarke-legal-g1b-nda-test`) | owner | `fe9df633b4` | `g1-a-v1` | 16:04:54: ok, `g1-a-v1`, 1 ms | **PASS** (owner gets `g1-a-v1` through the g1b agent too: the profile follows the caller, not the agent) |
| G3-6 | 2026-11-30, from 16:05:20 (3 sends, one Cowork task, Auto / Medium) | owner | `fe9df633b4` | `g1-a-v1` x3 | 16:05:29, 16:06:20: ok, `g1-a-v1`, 3 / 1 ms (2 of 3 logged) | **PASS** |
| G3-7, G3-8 | | owner | | | | optional; not run |

Where a row shows 2 of 3 logged, the missing call was never made: the model answered from the earlier result (the 19:xx re-run below shows the `requests` table is not sampled) (A7). Every logged call returned the caller's own profile. G3-1 to G3-4 and G3-6 were run by the session in the browser pane signed in as the owner, at the owner's request ("Yes, pane as owner"). No call carried an `Origin` header, so the enforced Origin check passed all of them.

### Value-hash re-run on `ab23e2aaec` (2026-11-30, 19:03–19:32Z, one BFF process `…238a74`, no restart)

Run by the session in the browser pane as the owner. Every reply said `g1-a-v1`, but **only 4 of 16 sends reached the BFF**: the `requests` table shows no sampling (`itemCount` 1), so a send without a `tools/call` line was never made. Copilot answered the rest from earlier results with "Sources" shown, including in new chats and when told to "make a fresh call" (A7).

| Send | Surface, chat | Reached BFF? | `ConversationId` hash | `AgentId` hash |
|---|---|---|---|---|
| G3-1 x3, G3-2 x3 (kit prompt), A1 ("fresh call") | Copilot Chat, no agent, three new chats | **no** (0 of 7; one `initialize`-type POST at 19:03:47, no `tools/call`) | — | — |
| G3-3 x3, plus 1 in a 2nd chat | agent g1a | **1 of 4**, at 19:05:47 (35 names) | `d21f1e29d6e5` | `9cf1f80c5811` |
| G3-4 x1 | agent g1b | no | — | — |
| B1, B2 ("fresh call", same chat `843fe364`) | agent g1b | **yes**, 19:20:40 and 19:21:20 | `1bbcb12a5d27`, `1bbcb12a5d27` | `c774ec535076`, `c774ec535076` |
| C1, C2 (two new chats) | agent g1a | no | — | — |
| D1 (a second new chat `2f5e8d01`) | agent g1b | **yes**, 19:27:17 | `96ae322a8881` | `c774ec535076` |

The 19:05:47 call came while the g1a sends of G3-3 were going out and carries an `AgentId` (agent path) that differs from g1b's in the same process, so it is g1a by elimination; no g1a call was paired with a g1b call directly. Every call returned the caller's own profile (`g1-a-v1`) in 1–2 ms.

## Headers seen

Per surface and caller kind. Query App Insights `traces` for `MCP spike tool` on the correlation of each call.

| Surface | Caller kind (tenant connector / agent action) | Time (UTC) | Header names seen | Candidate run key? | Candidate agent identifier? |
|---|---|---|---|---|---|
| Copilot Chat | agent action (G3-5, demo, agent g1a) | 2026-11-30 15:47:02 | 35 names: Accept, Accept-Encoding, Authorization, CLIENT-IP, Content-Length, Content-Type, DISGUISED-HOST, Host, HostId, Max-Forwards, Mcp-Method, Mcp-Name, MCP-Protocol-Version, User-Agent, WAS-DEFAULT-HOSTNAME, X-AppService-Proto, X-ARR-LOG-ID, X-ARR-SSL, X-Client-IP, X-Client-Port, X-ClientApplication, X-Forwarded-For, X-Forwarded-TlsVersion, **X-Microsoft-AI-AgentId**, **X-Microsoft-AI-ConversationId**, X-Microsoft-AI-UserLocale, X-Microsoft-AI-UserTimeZone, X-Microsoft-AnonymizedUserId, X-Microsoft-TenantID, X-Original-For, X-Original-Proto, X-Original-URL, X-RequestId, X-SITE-DEPLOYMENT-ID, X-WAWS-Unencoded-URL | `X-Microsoft-AI-ConversationId` (to confirm: same across one chat, differs between chats; G3-1/G3-2) | `X-Microsoft-AI-AgentId` (to confirm: differs between agents g1a and g1b and is absent or different on the connector path; G3-3/G3-4/G3-1). Names only; values are never logged |
| Copilot Chat | tenant connector (G3-1, G3-2, owner, no agent) | 16:01:26–16:03:11 | the same 35 names as the agent path **minus `X-Microsoft-AI-AgentId`** (34) | `X-Microsoft-AI-ConversationId` present | none: no `X-Microsoft-AI-AgentId` on the connector path |
| Copilot Chat | agent action (G3-3 g1a, G3-4 g1b, owner) | 16:03:46–16:04:54 | the same 35 names as G3-5, on both agents | `X-Microsoft-AI-ConversationId` present | `X-Microsoft-AI-AgentId` present on both agents; same names, so whether its **value** differs per agent is not yet shown (values are never logged) |
| Cowork | tenant connector (G3-6, owner) | 16:05:29, 16:06:20 | 27: as the Chat connector set **minus** HostId, Mcp-Method, Mcp-Name, X-ClientApplication, X-Forwarded-For, X-Microsoft-AI-UserTimeZone, X-Microsoft-AnonymizedUserId, X-Microsoft-TenantID (and no AgentId), **plus** Accept-Language | `X-Microsoft-AI-ConversationId` present | none |
| Word | | | | | |
| Teams | | | | | |

## Answers

| Question | Answer (yes / no) | Evidence |
|---|---|---|
| Can we key a run? | **Yes** (by `X-Microsoft-AI-ConversationId`) | The header is on every call on every surface (Chat connector, Chat agents, Cowork). Value hashes on `ab23e2aaec`: the same in two calls of one chat (`1bbcb12a5d27` x2), different in each new chat (`1bbcb12a5d27`, `96ae322a8881`, `d21f1e29d6e5`). Seen on the agent path; on the plain-chat connector path no call landed in the re-run, so per-chat behaviour there is assumed, not observed. K1: hashes compare only within one process |
| Can we identify the agent? (header, per-agent route, or nothing) | **Yes** (by `X-Microsoft-AI-AgentId`) | The header is on agent-action calls only (absent on the Chat connector and Cowork paths, so no-agent is known too). Its value is per agent, not per chat: g1b gave `c774ec535076` in two different chats; the g1a call gave `9cf1f80c5811` in the same process (g1a by elimination, see the re-run). Per-agent OAuth connections reach one URL, so the header is the only signal |
| Every call in one run returns the same `profileVersion`, within the latency budget (NFR-04) | **Yes** | 20 logged calls 2026-11-30 on `fe9df633b4` and `ab23e2aaec`: each returned the caller's own profile (owner `g1-a-v1` on every path including agent g1b; demo `g1-b-v1` through agent g1a); server time 1–9 ms |

## Recommendation for Phase 1

1. **Key a run by `X-Microsoft-AI-ConversationId`, and record the agent by `X-Microsoft-AI-AgentId`.** Both are Microsoft-set request headers, present on every call of their path, constant within a chat (or agent) and different between chats (or agents). Store a keyed hash, not the raw value, unless a design decision says otherwise. For cross-restart comparison Phase 1 needs a **stable** key (Key Vault secret or a per-environment derived key), not the spike's per-process key (K1).
2. **Never take the profile from the agent.** The profile followed the caller on every path: the owner got `g1-a-v1` through agent g1b and demo got `g1-b-v1` through agent g1a. Agent identity is for attribution and routing, not for authorisation.
3. **Do not trust that a tool was called (A7, now measured).** In the re-run only 4 of 16 sends reached the BFF; Copilot answered the rest from earlier results with "Sources" shown, even in new chats and when told to call afresh. Phase 1 run records must come from server telemetry (one `tools/call` line per scored step), and any scored step with no server line is a **no-call**, not a pass. Task 022 must check this per case.
4. **Fail closed stays as built:** `CALLER_UNRESOLVED` / `NO_PROFILE` (FR-02); latency is not a concern (1–9 ms server time).
5. Open, not blocking: whether the ConversationId value is per chat on the plain-chat connector path (header present; no call landed in the re-run) and in Cowork tasks. Check opportunistically in task 022/024 logs.

## Review (2026-11-26)

- Two adversarial passes (opus) on `ddccee88a6`: no isolation or auth defect.
- Fix round `d307d67e36`, verified by a scoped re-check: 50/50 spike tests pass.
  - The review binds a neutral user context, so the tester's own profile and memory no longer reach it.
  - The result reports `modelDeployment`, and the review fails with `MODEL_TIER_UNAVAILABLE` rather than falling back.
  - New retryable codes `CALLER_LOOKUP_FAILED` and `AI_DISABLED`.
  - The `REVIEW_FAILED` text carries its reference.
  - The result reports `documentChars`.
- Error codes testers may see: `NO_PROFILE`, `CALLER_UNRESOLVED`, `CALLER_LOOKUP_FAILED`, `AI_DISABLED`, `MODEL_TIER_UNAVAILABLE`, `REVIEW_FAILED`, `INVALID_ARGUMENT`.

## Dev deploy (task 015)

- 2026-11-26: owner go in chat, "Go, deploy it", for `d307d67e36`. origin/master was an ancestor (0 behind) when checked.
- Deploy request sent to the uac-r2 session, which owns the dev BFF slot.
- uac-r2 replied that the go must be given in its own session as "go BFF deploy d307d67e36". Before that it needs (1) an access review of both tools, sent 2026-11-26 (neither tool reads a per-user record or an SPE document; the Action-catalogue read is app-only), and (2) its own test pass on the SHA (full solution build plus the BFF and Arch suites, about 1.5 h).
- At the time of the request the dev BFF was at `140c01219a` and master at `51ce01a116`, an ancestor of `d307d67e36`. The deploy also carries #2622, #3236, #3243 and #3247 to dev.
- 2026-11-26: uac-r2 cleared the access review; its spot-check of 51ce01a116..d307d67e36 (12 BFF files) matched. Its non-blocking note: the profiles are keyed by two DEV systemuserids on a public branch, so they must keep holding synthetic test positions only, never a real person's legal positions. Its full test pass started about 17:20Z in `C:/wtdep29` (about 1.5 h). The deploy needs that pass green AND the owner's "go BFF deploy d307d67e36" in uac-r2's session.
- **LIVE 2026-11-26 ~18:00Z** (uac-r2, hash-verified): the dev BFF runs `d307d67e36`, replacing `140c01219a` (the rollback target).
  - `tools/list` on /mcp/legal-operations returns 7 tools, including `spike_get_profile` and `spike_review_nda`. App Insights shows uac-r2's tools/list POSTs at 18:02Z returning 200.
  - healthz 200. `/healthz/catalog` returns 503, as it did before this deploy.
  - uac-r2's 30-min gate (18:31Z) and its full test pass are reported separately.
- **Latency:** not measured in task 015. Calling the tools needs a signed-in Copilot user (the connector token), so p95 per tool (at least 10 calls each) is measured from App Insights during the first owner run, task 021.
- COPILOT-PLATFORM-COORDINATION was told that the spike tools are visible to every dev connector user.
- **30-min gate PASS** (uac-r2, 18:00–18:31Z): 68 requests. The only 5xx was the pre-existing /healthz/catalog 503. No exceptions from the spike tools. uac-r2's full test pass on this SHA is still running.
- **LIVE 2026-11-27 ~13:14Z** (uac-r2, owner go in its session): the dev BFF runs `5cd40984b0` (master `765a199922` + the spike branch, with the G5 stubs). The dll SHA-256 matches the local build, `/healthz` returns 200, and `tools/list` on `/mcp/legal-operations` returns 9 tools, including all four spike tools. Rollback: `d307d67e36`. The 30-minute gate passed at 13:45Z (40 requests, no 5xx, no external-route traffic; only known exceptions: container refusals and the #2142/#2776 schema 400s).
- **Full test pass GREEN** (uac-r2, after triage): build 0/0 and ArchTests 2845/2845. There were 14 unit failures, all load timeouts. An isolated re-run passed 13 of them. The last one, EventStatusDeprecationTests, is the known demo-data issue #3175, not BFF code. No rollback: `d307d67e36` stays live.
- **REMOVED 2026-11-27 ~20:19Z** (uac-r2, owner go): dev BFF now runs master `d9595dd98e`; `tools/list` shows 5 tools, the 4 spike tools are gone and the spike route answers 404. Re-deploy candidate: spike tip `af8a5547ef` = merge of `d9595dd98e` into `5cd40984b0`; diff vs master is the same 23 files (+3077/-1) with the same `git patch-id` as `5cd40984b0`; build 0/0, ArchTests 2873/2873, spike+MCP unit tests 106/106. Sent to uac-r2; waits on the owner's exact-SHA go there.
- **LIVE 2026-11-27 ~20:57Z** (uac-r2, owner go in its session): dev BFF runs `af8a5547ef`; live dll SHA-256 `CE2229C1…` matches the local build; `/healthz` 200, MCP initialize 200; `tools/list` on `/mcp/legal-operations` = 9 (5 decision tools + all 4 spike tools). Rollback `d9595dd98e`. **30-min gate PASS** (20:57–21:28Z): 22 requests, 0 5xx, no external traffic; only the usual container_ancestor_unresolved/ambiguous refusals (16); `tools/list` still 9.
- **LIVE 2026-11-29 03:34Z** (uac-r2, owner go "Go BFF deploy 5fb5cfb389"): dev BFF runs `5fb5cfb389` = spike `d95045cd84` (af8a5547ef + master `837969e9fd`) + the mcp-r2 file probe; replaces `b84fa5f061`. uac-r2: DLL SHA-256 = build, healthz 200, tools/list 10. Gate PASSED 04:06Z (57 req, 0 5xx except the known /healthz/catalog 503 x1); rollback `b84fa5f061`.
- **LIVE 2026-11-30 03:53Z** (uac-r2, owner go given in uac-r2 for this SHA): dev BFF runs `5d7286a9bb` = spike `dd404f4285` (d95045cd84 + master `673a698312`) + mcp-r2 probe `a82e2e733f` + ontology #3372 `134627f542`; replaces `5fb5cfb389`. tools/list 10. Gate PASSED (30 min from 03:53Z: 0 5xx, healthz 200, tools/list 10); rollback `5fb5cfb389`. Intake then applies two app settings (one restart).
- **LIVE 2026-11-30 13:39Z** (uac-r2, owner go "Go BFF deploy 7efc3135dc"): dev BFF runs `7efc3135dc` = master `769d882739` + spike `9b920f6481` + mcp-r2 probe; adds intake #3357 and search #3374; replaces `5d7286a9bb`. uac-r2: 4/4 files SHA-256 verified, live DLL = local, healthz 200, tools/list 10 incl. spike + probe. Gate PASSED 14:12Z (156 req; only 5xx: known catalog 503 and 15 search 500s from a doc-twins data repro, not this build; healthz 200); settings restart 14:15Z; rollback `5d7286a9bb`.
- **LIVE 2026-11-30 ~14:35Z** (uac-r2, owner go in uac-r2): dev BFF runs `fe9df633b4` = master `94bf49ddc8` (#3389) + spike `53b985ca11` + mcp-r2 probe; replaces `7efc3135dc`. 4/4 files verified, healthz 200, tools/list 10 incl. spike + probe. `Mcp__OriginCheck__Mode=Enforce` set with it: no Origin header passes, a present Origin gets 403. For G3 captures, a 403 is recorded as an Origin-check result (and sent to uac-r2), not a spike failure. Gate PASSED 15:10Z (no new faults, 0 exceptions, healthz 200; Origin Enforce refused only uac-r2's 2 probes); rollback `7efc3135dc`.
- **LIVE 2026-11-30 16:42Z** (uac-r2, owner go in uac-r2): dev BFF runs `e3f9a78279` = master `b36dbbed3c` + spike `76eb26d35b` (uac-r2's re-merge; spike patch-id unchanged, checked here) + mcp-r2 probe; tools/list 10. Gate PASSED ~17:12Z (302 requests, 0 5xx, 0 SdapProblem, live DLL matches the local build); rollback `fe9df633b4`.
- **Header-value hash `d987dc4c23`** (owner go 2026-11-30 "Yes, add the hash"; uac-r2 review PASS, no F findings): the header-names line also carries `value hashes ConversationId {hash}, AgentId {hash}`, an HMAC-SHA256 of those two header values only (32-byte random key per process, never logged; 12 hex; `absent` when missing). **K1 (known limit):** hashes compare only within one BFF process. A restart, a deploy or a second instance changes every hash, so compare calls only within one deploy window served by one instance (dev is single-instance today); a mismatch across a restart is not evidence of a new chat or a different agent.
- **LIVE 2026-11-28 ~04:15Z** (uac-r2, owner go): dev BFF runs `b84fa5f061` = `af8a5547ef` + one mcp-r2 commit (file probe `SpaarkeMCP_spike_return_file`, branch `spike/spe-file-probe-on-dev`; checked here: new files under `Api/Mcp/LegalOperations/Spike/` plus 2 resources in `McpModule`, none of our spike files changed). `tools/list` = 10; our 4 spike tools unchanged. Rollback `af8a5547ef`. **30-min gate PASS** (from 04:13Z): 0 5xx, 0 exceptions, healthz 200. Agents see the extra tool during the runs; record it as present, not a deviation. The next spike tip from this branch will not carry it unless uac-r2 layers it again.
