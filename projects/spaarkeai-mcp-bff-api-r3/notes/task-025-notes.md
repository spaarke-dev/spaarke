# Task 025 notes — spaarke_search_record_lookup (FR-05)

(Written by the task-execute run; the main session records completion in the POML and TASK-INDEX.)

## What was added
- `Api/Mcp/LegalOperations/Records/SearchRecordLookupTool.cs` — app-only, read-only; `(recordType, field, query)`; static `SearchAsync` reusable by task 042. FR-05c decision and reasons: `decisions.md` "Task 025".
- `RouteAuthorizationGuardTests.Mcp.RecordsLookup.cs` (ledger partial, r3's four-partial split) + one line in the area list of `RouteAuthorizationGuardTests.Mcp.cs`.
- One line each in: `McpToolAuthorization.AppOnlyTools` (startup refuses the tool unless visibility is exactly `["app"]`), `McpHostContractTests` tools/list pin, `McpCallerPathTests` static-schema pin (`field, query, recordType`).
- Tests (all KEEP paths, no Mock<HttpMessageHandler>/IServiceClient): `tests/integration/contract/Api/Mcp/Records/{RecordLookupHost,SearchRecordLookupToolTests}.cs`, `tests/integration/auth/Mcp/Records/SearchRecordLookupMustNotLeakTests.cs`. The host is the production MCP module with only `IDataverseUserClient` substituted; it registers no app-only Dataverse seam. (`RecordToolsHost` of task 012 was not changed; its stub answers record reads only.)

## Test scope justification (beyond the stated contract)
- Lowercase-id case: ADR-044. Dataverse-failure cases (403/500/no row list/exception): "never a partial list". Field-set coverage case: a lookup added to `RecordFieldSets` without a target fails a test. Key/synonym acceptance theory: the widget may send the field's key or its label.

## Verification
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter SearchRecordLookup`: 50 passed. `--filter "Mcp|DecisionLookup|PlanAndLookup"`: 1,121 passed, 6 skipped (pre-existing), 0 failed — includes `PlanAndLookupToolTests` and the decision lookup tests unchanged, `McpHostContractTests`, `McpCallerPathTests`.
- `dotnet test tests/Spaarke.ArchTests --filter "RouteAuthorization|Mcp"`: 136 passed.
- Fail-before (the tool and tests are new, so by mutation of the finished code; restored, 50 pass): no active filter -> 8 fail; no `Literal` escaping -> 5 fail (escaping theory, injection test); no cap -> 1 fails; no caller guard -> 2 fail. Ledger line removed from the area list -> 9 ArchTests fail (`task 021: every MCP route and tool is in its ledger`, `Task 167 Rule A`, the task 020 must-fire/must-not-fire controls); restored -> 136 pass.
- `dotnet format whitespace . --folder --include <changed .cs>`: no diff.
- CVE (root §10 bullet 5): `dotnet list package --vulnerable --include-transitive` on `Sprk.Bff.Api`: no vulnerable packages. No package added.
- Publish size (§10 bullet 4): NOT measured per task: parallel task 013 has uncommitted csproj/widget embed changes in this worktree, so a clean 025-only delta cannot be isolated here. This task adds one ~400-line class (no package, no resource, no DI line); measure at wave end against a fresh master build as wave 2 did.
- Conformance host (`run-conformance.sh`): NOT run. It builds and `npm install`s the widgets, including 013's in-progress record-card widget, and would race with that task. Run after 013 lands.
- uac-r2 review of the caller path: not sent (no PR yet). Send the PR link when one exists.

## Review gates (self-run: code-review and adr-check skills' checklists, no sub-agent)
- code-review: no F-class finding. Cohesive single-responsibility file. AI smells: none. Known limits: (K2) a 403 on the target table is `record.unavailable` ("try again shortly") rather than an "not allowed" message — fail closed, and a 403 on a reference table is not expected for users who can use the wizard; (K2) a JSON argument containing an unpaired surrogate escape makes `JsonElement.GetString()` throw, as in the other record/document tools (the SDK answers a generic tool error, nothing is read); (K4) the contact search does not match email text (by design, FR-05c row).
- adr-check: ADR-001/008 (MCP tool, bare [Authorize], no new route), 002 (read only), 007 (no Graph), 009 (no cache), 010 (no interface), 013 (no AI type), 015 (logs: tool, outcome, count, latency, correlation id; sentinel test over success, failed read and invalid call), 019 (isError via McpToolResults), 028 A10 (caller client only, UserContextRequired before any read), 038 (KEEP paths, boundary double), 044 (lowercase GUIDs): compliant. No ADR tension, no escalation.
- Fix-the-class grep (Step 9.5 rule 6): none needed (no defect found).

- rework: none task 025.

## Fix round 1 (2026-12-13)

Two adversarial reviews; all findings fixed, nothing deferred.

**F2 — copied logic removed.** `DecisionLookupSearch` gained `internal static` `ReadAsCallerAsync` (caller read, catch filter, IsSuccess, UserContextRequired / Forbidden / Unavailable mapping, no-row-list check, logging; returns `CallerReadOutcome`) and `ReadCandidates` (row reader, optional `ClipBytes`, `hasMore` flag), with a `LookupColumns` record. Its private path now delegates (SignalId kept on helper log lines via a logger scope); `IDecisionLookupSearch` and its tests are unchanged. `SearchRecordLookupTool` calls the helpers; `CandidatesOf`/`StringOf` and the inline read are deleted. The file header and decisions.md rows ("FR-05c", "Search columns vs email", "Reason codes") now say what is true.

**K items.**
1. Assigned To searches `fullname` and `emailaddress1` (`RecordFieldSets.cs`); `RecordFieldSetsTests` updated for the two columns.
2. A 403 on the target table: `record.unavailable`, status 403, "You do not have access to these choices ... Ask your Spaarke administrator" (no retry advice; no `record.*` code means "may not read a table"). No list.
3. Body has `tooShort` (true for a contact query under 2 characters) and `minQueryLength` (2 for contacts, 0 otherwise).
4. The read asks for `$top=26`; `truncated: true` when a 26th usable row exists.
5. Body has `idColumn` and `nameColumn`.
6. `RecordLookupHost.cs` header comment (and the matching phrase in the MustNotLeak header) no longer claims a fallback "would fail to resolve".

**Tests** (all KEEP paths): `SearchRecordLookupToolTests` — `_ForAssignedTo_MatchesTheEmailToo_UsingOnlyTheColumnsTheFieldSetNames`, `_WhenTheCallerMayNotReadTheTargetTable_SaysSo_WithNoRetryAdvice_AndNoList`, `_ForAContactQueryUnderTwoCharacters_SaysTooShort_AndOtherSearchesDoNot`, `_WhenDataverseHasMoreRowsThanTheCap_FlagsTruncated_ElseNot` (25/26/40 rows), the six-lookup theory now asserts the contact email clause, `$top=26` and `idColumn`/`nameColumn`; the failure-read case no longer lists 403. `SearchRecordLookupMustNotLeakTests` 403 case asserts status 403.

**Before/after check** (the tool file is untracked, so the pre-fix state was simulated: `RecordFieldSets.cs` restored from HEAD, and in the tool the 403 branch removed, `TooShort` forced false, `$top` back to 25, `Truncated` false, `IdColumn`/`NameColumn` empty): 14 of 56 `SearchRecordLookup*` tests failed (every new test and the changed theory rows, plus the injection-attempt `$top` pin and the MustNotLeak 403 case). Restored; all pass.

**Results.** Build 0 warnings, 0 errors. `Sprk.Bff.Api.Tests` filter (SearchRecordLookup | DecisionLookup | RecordFieldSets | McpCallerPath | McpHostContract): 197 passed, 0 failed. Wider run adding DoLanePrivacy and PlanAndLookupTool: 265 passed. `Spaarke.ArchTests` (RouteAuthorization | Mcp): 136 passed. `dotnet format whitespace` on all 7 changed .cs files: no changes. 64 KiB max-length case and the sentinel log test pass unchanged.

## Completion (2026-12-13)

Two opus adversarial passes (F2 copied logic; K items) -> fix round 1 -> scoped sonnet re-check: no F. Removed the now-unused `DecisionLookupSearch.CandidatesOf` (re-check K2). Gates after commit of 013: BFF build 0/0; MCP+lookup filter 1,183 passed / 6 skipped; full ArchTests 3,403/3,403; conformance host baseline OK. Publish-size delta: measured for the wave at wave end (013 alone +0.206 MB).
