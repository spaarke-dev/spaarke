# Shared-change notice: task 012 run-store additions (2026-12-07)

**From**: specialist-legal-agents-contracts-r2 · **To**: spaarkeai-mcp-bff-api-r2 (owner of `PlaybookRunRecordStore` and the `sprk_playbookrun` columns); copy to consolidation
**Branch**: `work/specialist-legal-agents-contracts-r2` (not merged; no Phase 1 BFF code merges before umbrella task 031)
**Asks**: review the store diff below and say OK or what to change, before this lands on master.

## What changes in files you own

`src/server/api/Sprk.Bff.Api/Services/Ai/PlaybookRuns/PlaybookRunRecordStore.cs`, additive only:

1. **Six optional members on `PlaybookRunRecord`**: `ProfileVersionId`, `GateDecision`, `RouteCode`, `ReviewRef`, `ConversationHash`, `AgentHash`. `WriteRunAsync` writes each one only when it is set (`sprk_profileversion` lookup → `sprk_agentprofileversion`; the rest text, truncated to the column lengths you confirmed). Every existing caller sets none of them, so their rows and their upserts are byte-for-byte what they were. An upsert that omits a column leaves it untouched, so a later completion write never clears a recorded gate decision.
2. **Two reads**, same owner rule as `GetOwnedRunAsync` (`sprk_triggeredby` → oid must equal the caller's):
   - `GetOwnedReviewRunAsync(runId, callerOid)` → `StoredReviewRun?`
   - `FindOwnedReviewRunsByRouteCodeAsync(routeCode, callerOid)` → the caller's rows with that `sprk_routecode`, newest first, top 10
   - `FindOwnedReviewRunsInConversationAsync(conversationHash, callerOid, notAfter)` → the caller's review runs in one chat (by keyed hash) started no later than `notAfter`, newest first, top 10 (tells the run a reply belongs to from an older run of the same chat)
   - `StoredReviewRun` = run id, route code, review ref, conversation hash, started-on, completed-on. Identifiers and hashes only (ADR-015).
   - **After mcp-r2's review (fix commit below):** the owner rule runs inside each query (inner join to `systemuser` on the caller's oid, one call), `GetOwnedReviewRunAsync` requires a review ref, identity values over length are refused (not truncated), and the three reads are starter-only, outside consolidation-r1 task 031.
3. No change to existing methods, enums, option values, staleness rules or the fail-safe convention (the store still throws; callers decide).

## Who writes the new columns

Only the new `ReviewIdentityService` (same folder; scoped, takes the scoped store). It is still the one writer path: it calls `WriteRunAsync`. Behaviour your callers never see:
- `IssueAsync` makes the run id, writes the row (Running) and returns an identity **only if the write succeeded**.
- `RunGatedAsync` writes the gate decision first and runs a gated side effect only when that write succeeded and the decision is Execute or ExecuteWithUndo (spec Q12: a gated side effect fails closed when its row cannot be written). This is the "required write mode" your `PlaybookRunRecord` remarks anticipated, implemented in the caller rather than as a store mode, so the store's contract is unchanged.
- `CompleteAsync` is fail-safe like your callers (logged, never thrown).

## Not in this change

- No DEV columns yet: creating them is our task 040 with the owner's go. Until then nothing sets the new members on DEV (the AgreementAi wiring waits for intake #3857 and task 010).
- No MCP host change. `[McpProfileGoverned]` tools still do not exist; the per-caller profile cache you asked for (note a) is in this same change: `AgentProfileResolver` caches the caller's layer rows 90 s in the tenant cache, keyed tid + resolved systemuserid + matter; refusals are never cached; the caller is still resolved from the token each call.

## Tests

`tests/unit/Sprk.Bff.Api.Tests/Services/Ai/PlaybookRuns/ReviewIdentityTests.cs` runs the real store over an in-memory `IGenericEntityService` (upsert merges columns): one review = one row; failed write = no identity and no side effect; invented, replayed (other chat, other caller), stale and forged codes fail; no raw header in rows or logs. `tests/unit/domain/Ai/AgentProfiles/AgentProfileCacheTests.cs` covers the cache.
