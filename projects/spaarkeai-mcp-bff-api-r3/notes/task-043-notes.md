# Task 043 notes — spaarke_save_record_changes (FR-12, FR-11 c)

Rigor: FULL (writes Dataverse and SPE; tags include tenant-isolation, so two adversarial passes are owed — run by the main session).

## What was added / changed

- `src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/Records/SaveRecordChangesTool.cs` — new app-only tool (`Meta = AppOnlyMeta()`, ReadOnly false, Destructive false, Idempotent true, OpenWorld false, title, 392-char "Use for / Not for" description). No DI registration (found by `[McpArea]`). Placement and component justification in the file header.
- `SearchRecordLookupTool.VerifyPickAsync` (+ `PickCheck`) — the keyed caller read of one picked row (`{set}({id})?$select={idcol},statecode`) through the tool's existing `Targets` map, so the table map stays in one place.
- `McpToolAuthorization.AppOnlyTools` — `spaarke_save_record_changes` added (the brief's instruction; the set's doc comment now says it names one write so the app-only declaration is pinned by name too). Not in `ModelCallableWrites`.
- `RecordUpdateService` — `RecordUpdateOutcome.Wrote` (+ `RefusedAfterWrite`) for the four "written, then a later step failed" refusals (task 041 review note a): SecuringIncomplete, email DocumentFilingUnfinished, invoice-family PartlySaved, project filing core OtherColumnsSaved. Code and message unchanged, so the chat output is unchanged (frozen-bytes suite green, below).
- Ledger row `SaveRecordChangesTool` in `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp.RecordsUpdate.cs`; pins in `McpHostContractTests` (tools/list) and `McpCallerPathTests` (static schema args).
- Tests: `tests/integration/data-mutation/Mcp/Records/SaveRig.cs` (rig + `SaveUserClient`), `SaveRecordChangesToolTests.cs` (34 incl. theory rows), `tests/integration/auth/Mcp/Records/SaveRecordChangesAuthTests.cs` (10); one assertion added to `RecordUpdateServiceTests` (412 → `Wrote == false`).

## ADR tension — cite in the PR

r1/r2 "each MCP tool wraps its REST route's service" — **path A, owner D-003**: the save wraps `RecordUpdateService` (versioned mode); there is no REST update route. Code review approves explicitly.

## Flow

1. No caller / no tid / no oid → `UserContextRequired` before anything is read (ADR-028 A10).
2. Closed arguments (`draftId`, `idempotencyKey` required; `action` save|discard; save: `fields` (required array), `lookupPicks` (object of key → GUID), `saveFile` (bool); discard takes none of the save arguments). Bad shape → `mcp.invalid_argument`, nothing read.
3. Save runs through `McpIdempotency.RunOnceAsync` keyed by the **proposal id** (per caller), fail closed, pending entry, 15-min lock; the payload fingerprint (ticked keys, picks, file answer — no values) is kept inside the entry (task 026 pattern). The replay runs before the proposal read.
4. Proposal read under tid + oid + id; must be `Kind == Update` with a proposal and a known field set (else `record.draft_not_found`).
5. File answer: files staged + `saveFile` absent → `record.file_question_unanswered` (400); no files + `saveFile: true` → invalid argument; nothing ticked and no file → invalid argument.
6. Selection (pure): every ticked key must be an editable `RecordFieldSets` key AND a row the card was shown (`GetRecordDraftTool.ProposalViewOf`, the one view rule; file lookup rows kept for the check) → else `record.field_not_editable` naming the editable fields. Picks only for ticked lookups. Every ticked lookup needs a pick (`record.lookup_pick_invalid`); a typed lookup's pick must be one of its staged candidates.
7. Every pick (typed and file) is read again as the caller in the field's one target table; anything but readable + active → refused (`record.lookup_pick_invalid` 409, or `UserContextRequired`, or `record.unavailable`). Nothing written.
8. `RecordUpdateService.ApplyAsync(table from RecordFieldSets, record id from the proposal, item from UpdateRecordTool.ItemOf, CopilotVersioned(RowVersion))` on a 4-min deadline (TimeProvider), never the caller's token. Throw → `record.save_outcome_unknown`, kept under the key (never writes again), proposal kept. Refused and not `Wrote` → its reason code with fixed user-facing words (`record.changed` → "The record changed; ask again." 409; access denied → "You do not have permission to change this {type}, so nothing was saved."; otherwise a generic "could not save … nothing was saved"); nothing kept under the key, proposal kept. Refused but `Wrote` → treated as written plus a warning.
9. Files (only when `saveFile: true`): `StagedDocumentPersistService.SaveAsync` per file on `CancellationToken.None`, the deadline checked before each start; a file not saved is a warning by position (no file name, no code; the code is logged); a file saved whose indexing was not queued is a notice.
10. Proposal deleted (`CancellationToken.None`); card read again as the caller → success body `{recordType, recordId, rowVersion, consoleLink, fields?, warnings, notices?}` (`spaarke_get_record_card`'s shape + warnings/notices; see the contract below). Text names the type, number and changed field labels only.
11. Discard: same key; while a save holds it → `mcp.idempotency_in_progress` (nothing deleted); after a saved entry → `record.already_saved` 409; after an unknown outcome → deletes the proposal and answers `record.save_outcome_unknown` ("discarded, but could not confirm"); repeated discard → success; discard only deletes an **update** proposal (a create draft's id is not found here).

## Decisions and deviations (confirm at review)

1. **A value is written exactly as the card showed it, whole** (fix round 1 replaces the earlier "write the stored value, the view clips" rule): the view never clips a typed or file plain value that can be written, and a file value that cannot be shown whole is not offered (see Fix round 1, F1). Tests `Save_AFileProposedCjkDescriptionOf1500Characters_IsShownWholeOnTheCard_AndSavedWhole`, `Save_AFileProposedDescriptionAtOrOverItsColumn_...`.
2. **`RecordUpdateProposal.SaveFileToRecord` is not read**; the card's `saveFile` answer of this press decides (D-002 Q6: nothing preselected).
3. **A ticked lookup without a pick is refused**, even when the proposal holds a resolved `SelectedId` (the card always sends its pick, incl. a single resolved candidate — task 044 `buildSaveArguments`).
4. **Field keys match case-insensitively** (`fields`, `lookupPicks`); the card sends the exact keys.
5. **New reason codes** (for task 080's docs): `record.file_question_unanswered` (POML), `record.lookup_pick_invalid`, `record.save_outcome_unknown`, `record.already_saved`, `record.save_cancelled` (caller went away before the write; nothing written, nothing kept).
6. **`Wrote` paths are unreachable from the matter/project field sets today** (they need a secured re-file, an email communication, an invoice-family table or the project's matter pair). K-class: only `Wrote == false` on the 412 path is pinned by a test; the `true` branch of the tool is covered by review, not a test.
7. **Pick check** (fix round 1 tightens it): a pick for a FILE-proposed lookup must be among the candidates the view resolves for that field NOW (the same caller search as `spaarke_get_record_draft`), then `VerifyPickAsync` (readable + active). A "no match" row (no candidates) cannot be saved.

## Test scope justification (beyond the stated contract)

- Theory rows for bad arguments (closed schema, duplicate key, discard with save arguments, picks for non-lookup fields) — the closed set is the contract the card relies on.
- Deadline-during-PATCH test — the started write stands, the file is a warning (copies 026's deadline rule).
- Pending entry left by a dead writer — fail-closed semantics of the key.
- Create-draft id on this tool — the update-only rule protects 026's drafts from this tool's discard.
- Pick read answering `UserContextRequired` — no app-only fallback on the pick check.

## Fail-before proofs (mutation, each restored; `git diff` of the mutated file empty after)

| Mutation | Tests that failed |
|---|---|
| M1 write every shown change, not only the ticked ones | 3 (title-only, file-proposed lookup, file-only) |
| M2 skip the pick check | 3 (inactive pick, unreadable file pick, pick read UserContextRequired) |
| M3 treat a 412 as written | 1 (record.changed test) |
| M4 key by the press's idempotencyKey, not the proposal | 6 (retries, key reused, pending entry, unknown outcome, in-flight discard, sentinel replay) |
| M5 drop the file-question check | 1 |
| M6 drop the typed-candidate check | 1 |
| M8 caller check reduced to "http not null" | 1 (unauthenticated row) |
| M9 discard any draft kind | 1 (create draft id) |
| **Seeding proof:** `RecordDraftStore.MetaCacheId` without the oid | `Save_AnotherCallersProposal_IsDraftNotFound_AndWritesNothing` failed; restored → passes |

## Verification

- BFF build: 0 warnings, 0 errors. Test project build: 0/0.
- New tests: 44/44 (SaveRecordChangesToolTests 34, SaveRecordChangesAuthTests 10).
- Sprk.Bff.Api.Tests filtered `Mcp|Record|FrozenBytes`: 14,508 passed / 8 skipped / 0 failed (before the last wording-only change); after it, the touched suites (save tool, RecordUpdateService, frozen bytes, caller path, host contract, update and lookup tools): 353/353. The chat update's frozen-bytes suite (`DataverseUpdateRecordHandlerFrozenBytesTests`) and `RecordUpdateServiceTests` (If-Match `*` vs `W/"v"` wire tests) are unchanged and green: the Console chat update keeps `If-Match: *`.
- ArchTests `Mcp|RouteAuthorization|RecordUpdate`: 142/142.
- Conformance (Git Bash, MCP_SKIP_WIDGET=1): exit 0, "Baseline check passed: all failures are expected."
- CVE: `dotnet list ... --vulnerable --include-transitive`: no vulnerable packages.
- Format: whitespace `--verify-no-changes` on every changed file: clean (ENDOFLINE findings are the Windows default only; the repo files are LF, as CI on Linux expects).
- `Mcp:Enabled=false`: the tool is found by `[McpArea]` on the same host as every r3 tool, so the existing off-switch covers it (no new registration).
- Publish size: not measured here (main session).

rework: none task 043

## Owed by the main session

- Two adversarial passes (caller path / tenant; behaviour vs task-044 "What 043 must honour" and task-042 "For 043").
- uac-r2 caller-path review at PR (save as caller, pick re-check, `RecordUpdateService.Wrote`).
- mcp-r2 owns `Api/Mcp/**` and the ledger until its wrap-up: `McpToolAuthorization.AppOnlyTools` row and the ledger row need its OK.
- Publish-size delta and the CVE line in decisions.md (CVE check run here: no vulnerable packages).

## Contract for the record card (fix round 1; the card agent implements the other side)

- **Success body** `structuredContent`: `spaarke_get_record_card`'s shape (`recordType`, `recordId`, `rowVersion`, `consoleLink`, `fields`) plus
  - `warnings: string[]`: one user-facing line per FILE NOT SAVED only, by position ("File 2 of 3 was not saved. Add it from the matter record."), no file name, no "(code)" suffix. Always present (empty array when none).
  - `notices?: string[]`: informational lines, omitted when none (e.g. "File 1 of 1 was saved, but searching and summarising it will be delayed.", or "The changes were saved, but Spaarke could not finish every step after the save. ..."). No code suffixes.
  - `fields` is OMITTED (never `[]`) when the card read after the save fails or would exceed 64 KiB; `recordType` and `recordId` stay (`rowVersion` is absent too).
- **File-only save with nothing saved** (`fields: []`, `saveFile: true`, no file saved): `isError`, `reasonCode` `record.file_not_saved`, message = the first failure's user-facing words; the key is freed (a second press runs), the proposal and its staged files are KEPT.
- **Reason codes the card reads** (exact): `record.save_outcome_unknown`, `mcp.idempotency_key_reused`, `record.already_saved`, `record.changed`, `mcp.idempotency_in_progress`, `record.draft_not_found`, `record.unavailable`, `record.proposal_too_large`; also `record.file_not_saved`, `record.file_question_unanswered`, `record.lookup_pick_invalid`, `record.field_not_editable`.
- **Draft view (`spaarke_get_record_draft`, update proposal):** a file-proposed plain row's `newValue` is whole or the row is absent; `currentValue` stays clipped (display only). Absent = cannot be ticked; Save refuses it as `record.field_not_editable` if it was never proposed, and as `record.unavailable` if it was proposed but could not be checked or was dropped to fit (fix round 2).

## Fix round 1 (server side)

- **F1 file text never seen.** (a) `RecordPrefillJobHandler.FinishAsync` drops a file plain value longer than its column (title 1,000; description 4,000 matter / 5,000 project, from `SpaarkeMaster/Entities/*/Entity.xml`; `ColumnMaxLength`). (b) `GetRecordDraftTool.ProposalViewOf` never clips a file `newValue` and does not offer one over its column; `currentValue` stays clipped. (c) If the whole view is over 64 KiB, `FitBodyOf` drops file plain rows, largest first, instead of clipping or failing the read; Save asks the same function (with the file lookups resolved now, as the caller), so a dropped row is absent and refused by `SelectChanges`. The Save writes the row's value from that view (what the card showed). Replaces `Save_AFileProposedDescription_IsWrittenWithItsStoredValueWhole`.
- **F2** one over-long file value no longer sinks a save: `Save_ATypedTitleAndAFileDescriptionWithinTheirColumns_SaveTogetherInOnePatch`.
- **F1 warnings semantics:** saved-but-not-queued and the `Wrote` follow-up are `notices`; `warnings` are files not saved only; codes go to the log, not the body. `RetryEntry.Notices` (optional, so entries written by the earlier build still read).
- **F1 file-only save that saved nothing:** `record.file_not_saved` (above).
- **F1/F4 unreadable or oversize card:** `fields` omitted.
- **K1 tightening:** a file-lookup pick must be one of the view's candidates now.
- **K5 telemetry:** a replay reports 0 rows written (`onSaved(0)`).
- Existing test updated: the realistic-maxima view test (`UpdateRecordToolContractTests`) now seeds a 4,000-char description (a matter column's worth, shown whole).
- Not changed: `FileProposalReserveBytes` stays 22 KiB at staging (see the 042 notes' budget line: the read-time drop is what keeps a view under 64 KiB now).

## Fix round 2 (server side; nothing committed)

- **F4 "could not check" is not "never proposed".** Save re-resolves the file-proposed lookups as the caller (`GetRecordDraftTool.ResolveFileLookupsAsync`, now reports the keys whose search failed or had no caller's client) and fits the view (`FitBodyOf`, now reports `Dropped`). A ticked field that is absent from the view ONLY because of one of those two is `isError` `record.unavailable` (HTTP 503): "Spaarke could not check one of the ticked changes just now, so nothing was saved. Try again shortly." Nothing is written, the key is freed, the proposal is kept (same `(Failure, null)` return as every other pre-write refusal). A ticked key that was never a proposed change (not editable, not proposed, equal to its current value, over its column) keeps `record.field_not_editable`. Tests: `Save_AFileProposedLookupWhoseSearchFailsAtSave_...` (search fails at save -> `record.unavailable`, no PATCH, the SAME key saves once the search answers), `Save_WhileAFileLookupSearchFails_ANeverProposedKeyIsStillFieldNotEditable`, and `Save_WhenTheViewWouldExceed64KiB_...` now expects `record.unavailable` for the dropped description (it was `field_not_editable`, which was false: the row had been proposed).
- **K3 own code for "too large to show".** An update proposal whose view is over 64 KiB is `record.proposal_too_large` (500, message words unchanged) on BOTH the read (`spaarke_get_record_draft`) and the save, not `record.draft_store_unavailable` (which means "try again shortly"; the answer cannot change). The create draft's `TooLargeToShow` keeps the store code (not asked). Tests: `GetRecordDraft_AnUpdateViewOver64KiB_IsTheProposalTooLargeError_...` (renamed, was pinned to the store code), `Save_AProposalTooLargeToShow_IsProposalTooLarge_...`.
- **Reason codes the card reads** (the 043 contract list above, plus): `record.unavailable` (a ticked change that could not be checked; also the pick-check fault), `record.proposal_too_large`.
- Failing before (4 of 214 in the filtered run `SaveRecordChanges|GetRecordDraft|UpdateRecordTool`): the dropped-row test, the search-fails-at-save test, the oversize save test, the oversize read test; the never-proposed test passes before and after by design. After: 236/236 with `RouteAuthorizationGuard|McpHostContract` added. `dotnet build src/server/api/Sprk.Bff.Api/` 0 warnings, 0 errors; `dotnet format whitespace --folder --verify-no-changes` on the changed `.cs` clean.

## Completion (2026-12-13)

Two opus adversarial passes (pass 1 caller path / tenant / write safety: no F; K items incl. file-lookup picks not limited to shown candidates -> tightened; pass 2 behaviour / card contract: six F1 — file text saved unseen, one over-long file value sank the save, the card misread save_outcome_unknown / key_reused / already_saved, any warning read as file-not-saved, file-only save that saved nothing reported Saved and deleted the file, empty card after a failed read) -> fix round 1 (server + card, contract set by the main session) -> scoped sonnet re-check (all fixed; F4 transient search failure surfaced as field_not_editable) -> fix round 2 (record.unavailable for unchecked rows; record.proposal_too_large; key_reused and draft_not_found card outcomes). Main-session gates: BFF build 0/0; Sprk.Bff.Api.Tests Mcp|Record|FrozenBytes 14,527 passed / 8 skipped (Console chat If-Match: * unchanged); full ArchTests 3,403/3,403; conformance (Git Bash, MCP_SKIP_WIDGET=1) exit 0; record-card jest 202/202, tsc clean, build + size gate 0.84 MB. ADR tension path A (D-003): writes through RecordUpdateService, no REST route — cite in the PR. uac-r2 caller-path review and mcp-r2 OK on the AppOnlyTools and ledger rows owed at PR.
