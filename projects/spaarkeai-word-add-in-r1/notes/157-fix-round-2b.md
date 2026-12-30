# Task 157 fix round 2b — restore C's prior status after a failed Clear (uac-r2 pass 1, item 1)

Main-session decision 2026-12-15 (option a): the identity answer carries C's association status so the dialog can restore it.

## Server

- New optional field on `DocumentIdentityResponse`: `communicationStatus` (int, the raw `sprk_associationstatus` option value), emitted ONLY where `communicationRecord` is emitted (resolved .eml answer and C-only answer), under exactly the same checks (Read on C incl. the Restricted veto, Read on the record). Left out (null, omitted from JSON) everywhere else, so every not_saved refusal stays byte-identical — the existing byte-identical contract tests must stay green unchanged.
- A C with no status: the field is left out (the client treats absent as "no status" only when `communicationRecord` is present).
- Read the column in the read that already fetches C's record (`DocumentUrlIdentityResolution.FindEmailCommunicationAsync` / `DocumentEmailIdentityFilter.ReadableCommunicationAsync` — whichever owns the column set); no extra Dataverse call.
- Contract tests (new tests in the task's existing new files): status present for a readable C with a record (resolved and C-only); absent when `communicationRecord` is absent; absent for no status; refusal bodies unchanged.

## Client

- `documentIdentityService.ts` reads `communicationStatus`; the pane passes it to `openRefileDialog` with `currentRecord`.
- Clear in `refileDialog.ts`:
  - C already Resolved (100000000) → no confirm; send the clear only.
  - Otherwise confirm, then clear. If the clear fails after the confirm was saved → one status-only PATCH restoring the prior status (`null` when C had none; the route accepts a null status-only body, `ChildRecordEndpoints.CommunicationFilingShapeProblem`). Outcome = the clear's own: `refused{detail}` on 403, `error` otherwise. Restore failing → `unfinished`.
- Tests (must fail first): already-Resolved → one PATCH; clear refused after confirm → restore with prior status + refused detail; clear faults → restore + error; restore fails → unfinished; prior "no status" → restore sends null.

## Gates

BFF Release build 0/0; ArchTests; `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~DocumentEmailIdentity"` single process, no `--no-build`; `dotnet format --verify-no-changes` on changed C#; full office-addins jest; typecheck (no new errors, ~68 known); `npm run build` NODE_ENV=production + workflow env. Update `157-notes.md` "Fix round 2" (item 1 now done). Small commits, `git commit -F`, never `--no-verify`, no stash, no push. First commit adds this brief.
