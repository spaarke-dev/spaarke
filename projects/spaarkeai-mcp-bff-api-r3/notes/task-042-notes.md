# Task 042 notes — spaarke_update_record (FR-10)

(Written by the task-execute run; the main session records completion in the POML and TASK-INDEX, commits, and measures publish size.)

## What was added
- `Api/Mcp/LegalOperations/Records/UpdateRecordTool.cs` — model-visible, reversible write that stages only (NFR-04): `recordType` (matter|project), `record` (id|number|exact title), `changes` (`{ field, value }[]`, ≤ 5), optional `files` (≤ 5, base64, as `spaarke_create_record`), `idempotencyKey` (required). Opens `ui://spaarke/record-card.html` (visibility `["model","app"]`). `ReadOnly false, Destructive false, Idempotent true, OpenWorld false`; "use for / not for" description (≤ 1,024 chars). Found by `[McpArea]` scan: no DI registration.
- `GetRecordDraftTool.cs` — now also returns an update draft: the create body plus `proposal` (contract below). A create draft's body is unchanged (`proposal` is null and omitted). An update draft with no proposal is the same not-found.
- `RecordToolSupport.ResolveAsync` — optional `retryTool` (default `spaarke_show_record`) so the ambiguous-record message asks to call the right tool again. `CreateRecordTool.TryReadFiles` private → internal (reused, not copied).
- `RecordDraftModels.RecordUpdateProposal` — three optional members: `CurrentValues` (editable fields' values from the staging read, by field key), `RecordNumber`, `RecordTitle` (display only), and (fix round 1) `PinnedFields`. All optional, so 011/023 callers and stored drafts are unchanged.
- `McpToolAuthorization.cs` — `spaarke_update_record` in `ModelCallableWrites` (one line).
- Ledger partial `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp.RecordsUpdate.cs` (`McpToolsRecordsUpdate`, seam `RecordUpdateService`) + one area-list line in `RouteAuthorizationGuardTests.Mcp.cs`; pins in `McpHostContractTests` (tools/list) and `McpCallerPathTests` (static schema).
- Tests (KEEP paths, boundary doubles only): `tests/integration/contract/Api/Mcp/Records/{RecordUpdateHost,UpdateRecordToolContractTests}.cs`, `tests/integration/auth/Mcp/Records/UpdateRecordToolMustNotLeakTests.cs`.
- mcp-r2 gate: the owner approved this task's `Api/Mcp/**` and ledger edits in mcp-r2's place (brief; decisions.md 2026-12-13 row).

## ADR tension — cite in the PR
- **Path A (owner D-003):** r1/r2's "each MCP tool wraps its REST route's service" — the update tools wrap `RecordUpdateService` (task 041); there is no REST update route. This tool calls only `RecordUpdateService.CheckColumns` and `RefuseBeforeConfirmAsync` (the chat tool's pre-confirm checks); Save (task 043) calls `ApplyAsync`. Code review approves the path explicitly.
- uac-r2 caller-path review owed at PR (as 024/026): resolution through the record routes' Read decision, one caller read, caller lookup search, draft keyed tid + oid, no app-only fallback.

## Flow
1. No caller / no `tid`+`oid` → `UserContextRequired`; nothing read or written (not even a retry key).
2. Closed argument check (messages name arguments and fields, never values). Field: a field-set key (case-insensitive) or a label/synonym of an **editable** field (`RecordFieldSets.Resolve`); anything else (attorney, paralegal, law firm, external, Number, unknown) → `record.field_not_editable` listing the editable labels, before any read.
3. FR-02 file check (`RecordToolSupport.CheckFiles`, 024's validator).
4. `McpIdempotency.RunOnceAsync` (fail open). First call:
   - resolve the record (`ResolveAsync`: id → record routes' Read decision; number/title → caller record search, exact); none / several (≤ 5 numbered candidates) / unreadable as 012.
   - ONE caller read (`ReadCardAsync`, all fields + `versionnumber`); no row version → `record.unavailable`.
   - per change (field-set order): text equal to the current (whole, ordinal, not a truncated read) → dropped; lookup searched as the caller (`SearchRecordLookupTool.SearchAsync`): resolved iff the list was not cut and (exactly one exact name/email match, case and spacing ignored, or no exact match and a single row); resolved id = current id → dropped; else candidates (≤ 25) for the pick. A search error stops the call (fail closed). A field the read omitted (field security) is staged with `CurrentValue` null.
   - nothing left and no files → success `{ mode: "unchanged", recordType }`, text "No change is needed …", nothing staged, nothing remembered.
   - pre-confirm: `PreConfirmAsync` → `CheckColumns` refusal → its reason code; `RefuseBeforeConfirmAsync` non-null → `inquiry.disposition_required`; status 409, fixed words; nothing staged.
   - NFR-02 budget: the card's read of the proposal + 12 KiB reserve for file proposals < 64 KiB, else `mcp.invalid_argument`.
   - store (`RecordDraftStore.CreateAsync`, kind Update, tid + oid); THEN queue the pre-fill if files (task 023 note b), `CancellationToken.None`.
5. Replay: same key + inputs → first draft id; the draft is read again (gone → `record.draft_not_found` "no longer open … new idempotencyKey"; expired → `CreateRecordTool.DraftExpired`; store down → `record.draft_store_unavailable`).

## Decisions and deviations (confirm at review)
1. **One retry mechanism: McpIdempotency only** (as 024). Fingerprint: record type, record as named, changes in field-set order `[key, value]`, files `[name, contentType, SHA-256]`. The store's own retry key is not used.
2. **`GetRecordDraftTool` serves update proposals** (044's A13 / escalation trigger 2): the card needs one read; adding a second app-only tool would duplicate the draft read. Description updated (≤ 1,024).
3. **`CurrentValues` on the proposal** (POML note c): the job writes file proposals with `CurrentValue` null; the view fills them from the staging read and drops ones equal to it (`RecordFieldSets.Normalize`). Typed changes win over a file proposal for the same field (POML note a; tested).
4. **`mode: "unchanged"`** for the nothing-to-change answer (no draft id, no card).
5. **Clearing a field is not supported in v1** (an empty value is `mcp.invalid_argument` "clearing a field is not supported here"). Nothing in FR-10 asks for it; a null write path would need its own review at 043.
6. **Record named by number in model text** (title only when it has no number) — never a value being changed. The text lists changed field labels, pick-needed labels, already-set labels, file count, pre-fill-failed and replay sentences.
7. **Values budget:** a value ≤ 2,000 chars (lookup ≤ 100 = `DecisionLookupSearch.MaxQueryLength`); new values together ≤ 16 KiB escaped JSON. Non-ASCII is escaped on the wire (6 bytes/char), so two 2,000-char non-ASCII values are refused as "too long together" rather than producing a card read over 64 KiB.
8. **A replay's text has no record number and no "already set" list** (the retry entry keeps no values or names, ADR-015); it keeps changed/pick field keys, file count and the pre-fill flag.
9. **A lookup value shorter than the search minimum** (contacts 2) stages an empty pick ("No match found" on the card) rather than an error. Arguable; low impact.
10. **Pre-confirm refusal is unreachable on a real matter/project path today**: no field-set column is fixed-after-create, writer-only or an event inquiry. `PreConfirmAsync`'s mapping is tested directly with a writer-only table (`sprk_signal`), and a matter test pins that every field-set column passes. Known limit (K-class), no defect.
11. **A cache that throws only on reads still stages** (the retry key fails open, as 024; the store's create only writes). A throwing write → `record.draft_store_unavailable`.

## Ledger split (spec named one file)
Four partials, so parallel tasks never edit one file: `RouteAuthorizationGuardTests.Mcp.RecordsView.cs` (012), `.RecordsLookup.cs` (025), `.RecordsCreate.cs` (024/026), `.RecordsUpdate.cs` (042; 043 adds the save tool's row).

## Contract for task 044 (card confirm mode) and task 043 (save)
**`spaarke_update_record` result** — `structuredContent`:
- staged: `{ draftId: "<D guid>", mode: "confirm", recordType: "matter"|"project", recordId: "<D guid>" }`
- nothing to change: `{ mode: "unchanged", recordType }` (no draft, no card)
- errors: `isError` with `structuredContent.reasonCode` (`record.not_found`, `record.ambiguous`, `record.unavailable`, `record.field_not_editable`, `record.files_*`, `record.file_*`, `mcp.invalid_argument`, `mcp.idempotency_key_reused`, `record.draft_not_found`, `record.draft_store_unavailable`, `mcp.idempotency_in_progress`, `ACCESS_CHECK_UNAVAILABLE` (the record search withholds a row when the rights check cannot answer, as `spaarke_show_record`), `DATAVERSE_USER_CONTEXT_REQUIRED`, a `RecordUpdateService` pre-confirm code).

**`spaarke_get_record_draft { draftId }` for an update draft** — the create body (`draftId`, `recordType`, `hints` (empty), `files[]`, `preFill?`, `expiresAt`) plus:
```
proposal: {
  recordId: "<D guid>",
  changes: ChangeView[],          // typed, field-set order
  fileProposals: ChangeView[],    // from the job; never a typed field (nor one typed equal to its current value); equal-to-current dropped; a lookup row only with its candidates; [] until the job is done
  saveFileToRecord: bool|null,
  recordNumber: string|null,      // display only (as read at staging)
  recordTitle: string|null        // display only: the CURRENT title before any change
}
ChangeView: {
  field,                          // RecordFieldSets key: title|description|type|practiceArea|assignedTo — what Save names
  label, column, targetEntity?,   // column = logical name (sprk_mattername, sprk_assignedtointernal, …); targetEntity for lookups
  currentValue?,                  // clipped: description 8,000 bytes, others 600
  newValue?,                      // TYPED: whole, never cut (Save writes the stored value; title <= 1,000 chars, others <= 2,000, all values <= 16 KiB).
                                  // FILE: clipped as currentValue. LOOKUP (typed or file): the matched row's label when exactly one matched, else absent
  source: "typed"|"file", included: bool,
  candidates?: [{ id, label }],   // EVERY lookup row, typed or file: one = resolved, several (<= 25) = pick, [] = no match; absent = plain text field only
  selectedId?                     // lookup (typed or file): the staged row when exactly one matched; absent when the user must pick
}
```
**044 assumptions (task-044-notes A1–A6, A11, A13) checked against the final shapes:** A1 matches. A2 matches (stage strings are the existing `DraftPreFill` ones). A3 matches; `recordNumber`/`recordTitle` are new, additive. A4 matches. A5 matches (typed beats file; one row per field). A6 matches the server rule (one candidate only when resolved). A11 matches (`record.draft_not_found`, `record.draft_store_unavailable`, `DATAVERSE_USER_CONTEXT_REQUIRED`). A13: the extension is in this change. **Changed in fix round 1 (044 reads this):** a **file** proposal for a lookup field now carries `candidates` and `selectedId` exactly as a typed lookup does (decisions.md "Task 044 — lookups proposed from a file"): `newValue` is the matched row's label when one row matched, else absent; a lookup row never reaches the card without `candidates` (an empty list means "no match, pick needed and nothing to offer"). The card therefore needs no "file lookup by name" path and 043 never resolves a name at save. A typed `newValue` is no longer clipped. The file row of a field the user typed equal to its current value is no longer shown (`PinnedFields`).

**Contract change (fix round 2):** a search error, a Forbidden on the target table or no caller client no longer makes `spaarke_get_record_draft` return `record.unavailable`. That one file lookup row is absent from `proposal.fileProposals`; the typed `changes`, the other file rows and `preFill` are returned as usual (so the card's poll no longer sticks until `timed_out`). The drop is logged with the reason code and field key only.

**For 043 (save):** read the stored `RecordUpdateProposal` (not the view): `RecordId`, `RowVersion` (string of `versionnumber` from the staging read → `RecordUpdateConcurrency.CopilotVersioned(long)`), `Changes[].Field` = field-set keys → map to columns through `RecordFieldSets` (`EditableFields.Single(f => f.Key == field).LogicalName`; lookups `{ relatedTable: Lookup.TargetEntity, recordId }` as `UpdateRecordTool.ItemOf` builds them), `LookupChoices[].SelectedId` (null = pick needed; the user's pick arrives from the card), `FileProposals` (field keys; display names for lookups — **save must NOT resolve these by name**: the card's pick arrives as a row id, so a file lookup is saved from the card's chosen candidate id like a typed one), `PinnedFields` (never proposed from a file), `CurrentValues` (display only), `SaveFileToRecord`. Pass table names only from `RecordFieldSets`. Delete the draft on save and on Cancel (`discard`). **Re-verify every picked lookup id (fix round 2):** the stored proposal has NO candidates for file lookups (they are resolved only in the view, as the caller, and a failed search drops the row), so `spaarke_save_record_changes` MUST re-verify every picked lookup id as the caller before writing it: a keyed read of that row in the field's target table (`RecordFieldSets` `Lookup.TargetEntity` only), active (`statecode eq 0`) and readable by the caller. Never trust `lookupPicks` (or a candidate id the card sends): a pick that cannot be verified is refused, and nothing is written.

## Fix round 1 (review findings F1, F4; owner decision on file lookups)
1. **Typed value uncut (F1).** `GetRecordDraftTool.ProposalViewOf` no longer clips a TYPED change's `newValue` (it was cut to 600 bytes, 8,000 for Description, while Save writes the stored value). Current values and file proposals stay clipped; the 16 KiB values budget and `FitsTheCard` still bound the result. Title is capped at the column's 1,000 characters at staging (`UpdateRecordTool.TitleMaxLength`, refused as `mcp.invalid_argument` "The value for Title must be at most 1000 characters", field named, no value). Test: a 120-char CJK title and a 1,400-char CJK description round-trip uncut.
2. **Typed-equal pin (F1).** A field typed equal to its current value was dropped, and then the pre-fill job proposed it from the file. The keys of those fields are stored in `RecordUpdateProposal.PinnedFields`; the job's typed set (`RecordPrefillJobHandler.FinishAsync`) and the view (`TypedKeysOf`) exclude them. Tests: contract (typed-equal Title + file title proposal → no file row; stored `PinnedFields`) and job (a pinned `title` is not proposed).
3. **File-proposed lookups (owner decision).** Resolved in the **draft view, as the caller**, not in the job: `spaarke_get_record_draft` now takes `IDataverseUserClient` and, for an update proposal, runs `SearchRecordLookupTool.SearchAsync` (the one search the typed path and the card's pick use) for each file lookup the user did not type and that differs from the current value; `UpdateRecordTool.ResolveLookup` is the one rule (single exact match → selected single candidate; else up to 25 candidates, nothing selected; none → `[]`), shared with the typed path. A search error (or no caller client) no longer fails the read: see Fix round 2 (that file lookup row is dropped from the view). **Why not the job (ADR-028 A10):** the job carries only draft id + tenant + `oid` and has no user token; resolving there would be an app-only read of reference rows on the caller's behalf (the exact fallback A10 forbids), and the caller's read rights on the reference tables could differ. The view runs as the authenticated caller, so the candidates are exactly the rows that caller may read. Cost: up to two searches (type, practice area) per read of a proposal that has file lookups; the card reads it once per progress tick, and rows equal to the current value are not searched. File candidate labels are cut to 120 bytes (`FileCandidateLabelBytes`; names, no emails) and `FileProposalReserveBytes` was raised 12 → 22 KiB so a worst-case read (8,000-byte description, 600-byte title, two 25-candidate lists) still fits under 64 KiB; the 64 KiB check at read time is unchanged. Tests: one exact match → selected; several → candidates, none selected; none → `[]`; search fault → `record.unavailable`; equal-to-current → dropped without a search.
4. **Secured field (F4, POML list).** Test `UpdateRecord_ADescriptionTheCallerCannotRead_…` (MustNotLeak): the matter row returns `sprk_matterdescription` null and the caller-read catalog says it is secured → the change is staged (`mode: confirm`, not "unchanged"), `currentValue` absent in the card's view, the model text names the field and no value.
5. **Telemetry (F4).** The tool's one log line reported 1 or 0 rows; it now reports the number of changes staged (`onStaged` callback into `DecisionToolCall.LogAroundAsync`'s row count; a replay reports the original's change count; "unchanged" 0). Test reads the log line.
6. **Small.** `HeaderOf`'s comment was wrong: the title was shown even when the Title is among the changes. Now a record with no number is named by its title only when the title is not being changed; otherwise "the matter" / "the project" (MustNotLeak test updated, plus its inverse). `TooLargeToShow` ("start the create again") no longer applies to an update view: `ProposalTooLargeToShow` ("Stage it again with shorter values or fewer files"), tested with an oversize stored proposal. The `FileProposalReserveBytes` comment now matches what it reserves. The realistic-maxima test carries a Description file proposal (and a 30-row type table, so the type lookup resolves to 25 candidates) and passes under 64 KiB. Added: the `DraftExpired` replay test, a project-record update test (`sprk_projecttype_ref`, record named "project PRJ-0007"), and the error list above.

Known limit (not fixed): the search for a file lookup repeats on each read of the proposal (no per-draft cache of the resolution); a cache would have to hold reference-row names under the draft (ADR-015) and the read count is small.

## Test scope justification (beyond the stated contract)
- Not-editable theory adds Number and an unknown name (FR-14 closed set); bad-argument theory (closed schema, duplicates, empty value, length caps, joined budget: decision 7); lookup-search failure (the file lookup row is dropped, fix round 2; typed changes stay); queue-unavailable (task 023 parity with 024); rejected call not remembered (retry-key semantics); another caller's same key (per-caller retry key, tenant isolation); record with no number named by title (decision 6); create draft has no `proposal` (create bytes unchanged).

## Verification
- `dotnet build tests/unit/Sprk.Bff.Api.Tests/` (builds the BFF): 0 warnings, 0 errors. Whitespace check (`--folder --verify-no-changes`) on every changed .cs: clean.
- New tests: `UpdateRecordToolContractTests` 46 + `UpdateRecordToolMustNotLeakTests` 11 — all pass.
- `--filter Mcp|RecordUpdate|Records` (all MCP suites incl. McpHostContractTests, McpCallerPathTests, CreateRecordTools, ShowRecordTools, CommitRecordCreate, SearchRecordLookup, RecordUpdateService, draft store, pre-fill): 3,048 passed, 8 skipped (pre-existing), 0 failed.
- `dotnet test tests/Spaarke.ArchTests` (full): 3,403 passed, 0 failed. The first run caught the MCP tool text rule: a tuple element named `Entry` matched an AI-internal type name (ADR-013 token scan) → renamed to `Remembered`.
- Conformance host (`run-conformance.sh`, Git Bash, MCP_SKIP_WIDGET=1 so task 044's widget folder was not rebuilt): exit 0, "Baseline check passed: all failures are expected."
- CVE: `dotnet list ... package --vulnerable --include-transitive` → no vulnerable packages (no package added).
- Publish size: NOT measured (main session's job per the brief); no package or asset added.
- Fail-before (new code, so by mutation; restored after):
  - caller check reduced to "http not null": `UpdateRecord_WithNoCaller_…(unauthenticated)` fails (the tool staged a proposal for an unauthenticated principal);
  - text "equal to current" drop disabled: the three unchanged tests fail;
  - file proposals not given the staging read's current value and not excluded for typed fields: `GetRecordDraft_FileProposals_…` fails;
  - **seeding proof (caller-bound proposal):** `RecordDraftStore.MetaCacheId` without the oid → `GetRecordDraft_AnotherCallersUpdateProposal_IsNotFound` fails; restored → passes (`git diff` of the store empty after).
- Gates: code-review and adr-check checklists run by this task (ADR-002 no rule copied: field eligibility from RecordFieldSets, refusals from RecordUpdateService; ADR-009/015 no authorization decision or value cached beyond the draft, no values in logs; ADR-010 no DI registration; ADR-013 no AI-internal type; ADR-028 A10 caller only; ADR-044 "D" GUIDs). The two adversarial-verifier passes (tenant-isolation) are left to the main session (current-task: "042 two passes: caller path").

## Fix round 2
1. **A failed file-lookup search drops only that row.** `GetRecordDraftTool.ResolveFileLookupsAsync` now returns the choices only; on a search error, a Forbidden on the target table, or no caller client it logs `{ReasonCode}` and `{FieldKey}` (never a value or query) and leaves that field out of the choices. `ProposalViewOf` already omits a file lookup row that has no choice, so the row is absent from the view and can never be shown or saved; the typed changes, other file rows (plain fields, other lookups) and `preFill` are returned. Before, the whole read returned `record.unavailable`, which hid the typed changes (saveable) and left the card stuck mid-poll until `timed_out`.
2. **Test.** `GetRecordDraft_WhenAFileLookupSearchFails_DropsOnlyThatRow_AndKeepsTheTypedChangesAndOtherFileRows` (503 and 403 cases) replaces `..._IsTheUnavailableError_NotAViewWithAMissingList`: the read succeeds, `changes` = [title], `fileProposals` = [description] only, the dropped value is nowhere in the result, one drop log line carries `record.unavailable` and `type` and no value. Failed against the previous fail-closed behaviour (the read returned `record.unavailable`).
3. **For 043:** see "Re-verify every picked lookup id" above.

## Completion (2026-12-13)

Two opus adversarial passes (pass 1 caller path / tenant: F4 secured-field test missing, K items for uac-r2: 4 h cache of record values in the proposal, staging needs Read only; pass 2 behaviour: F1 typed value clipped on the card, F1 typed-equal field lost to a file proposal, F4 telemetry count) -> fix round 1 (also: file-proposed lookups resolved into caller-readable candidates in the draft view, per decisions.md) -> scoped sonnet re-check (no F1-F3; F4 one failed search took down the whole card) -> fix round 2 (drop only that row). Main-session gates: BFF build 0/0; Sprk.Bff.Api.Tests Mcp|Record 14,447 passed / 8 skipped; full ArchTests 3,403/3,403; conformance (Git Bash, MCP_SKIP_WIDGET=1) exit 0. ADR tension path A (D-003): the update tool wraps RecordUpdateService, no REST route — cite in the PR. uac-r2 to accept explicitly at PR: record values cached in the proposal for up to 4 h (same tid+oid only; Save re-checks).
