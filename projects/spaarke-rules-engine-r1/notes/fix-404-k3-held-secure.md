# Fix: 404 held changes on secure or Restricted targets (K3), for candidate 79

Found 2026-12-11. uac-r2 accepted it as a defect and shipped candidate 78 with it as a known limit (see conditions below). The diff goes to uac-r2 before merge.

## Defect

`UpdateFieldHandler.WriteFieldAsync` (`Services/Rules/Execution/Outcomes/Fields/UpdateFieldHandler.cs:178-189`) raises a held change for any engine-event target. The held change's key `hfc:{target}:{column}:{raised-over}:{proposed}` (`HeldFieldChange.KeyFor`, stored in the non-secured `sprk_intentkey`) and its description carry the current and proposed values. On a secure or Restricted target that breaches uac-r2 K3 (`notes/task-404-field-writes.md` §11).

Not reachable on DEV: the only release there (`docketing/full/2027.Q1-full-draft`) has 14 UpdateField outcomes, all on `asset.dates.expiry`, which are refused as `target_not_writable` (line 152) first. DEV has 0 `hfc:` rows (checked 2026-12-11).

## Required change (uac-r2 spec, 2026-12-11)

1. **Hold branch.** Before `RaiseAsync`, decide whether the target is secure. Use the definition the codebase already uses everywhere: the target, or any secure root in its family, plus `RanksAsRestricted` on the target. Find and reuse the existing helper; do not write a new definition.
   - **Secure:** raise nothing and return `FieldWriteResult(FieldWriteOutcome.Refused, "rules.field.held_secure_waiting", field)`. Log ids only.
   - **Check fails:** fail closed with the same refusal, or throw so the run retries; never raise.
2. **Release importer.** `ReleaseImporter` refuses a bundle containing an UpdateField outcome whose field targets the engine event (final due date or base date). Use code `rules.release.held_change_unsafe`, mapped to 422 in `RulesStoreEndpoints`, with nothing written. Mark the guard as temporary in a comment: it is lifted when 413c brings the opaque-token storage.
3. **Tests**
   - Must-fire: on a secure target and on a Restricted target, no held-change Task is created, and neither value appears in any key, description or Task column that was produced.
   - Must-not-fire: a non-secure target still raises the held change exactly as before.
   - Importer: an event-date UpdateField is refused; the existing `asset.dates.expiry` bundle still imports.
   - One seeding proof for the must-fire guard (break it, see the test fail, restore).
4. **Gates:** BFF build, Rules unit tests, full ArchTests, `dotnet format whitespace` on the changed files.

Uses the next free agent slot (opus/high, FULL rigor) in its own worktree. It merges into the work branch; the diff goes to uac-r2, then a PR to master for candidate 79.

## Result (2026-12-11, branch work/spaarke-rules-engine-r1-k3fix)

- **Hold branch** (`UpdateFieldHandler.cs`): before `RaiseAsync`, `HeldSecureReasonAsync` reads the target (its `SecureChildLineage` lineage columns, owner, `sprk_accesspermission`; committed read) and refuses with `rules.field.held_secure_waiting`, raising nothing, when the target is Restricted (`InheritedAccessPermission.RanksAsRestricted`: Restricted or no known level), has a secure root in its family (`SecureChildShareSynchronizer.SecureRootsAboveAsync`, the ownership resolver's upward walk) or is itself owned by the Secure Record owner team (`IsSecureOwnerTeamAsync`). This is the composition `ExistingDocumentIsolationCheck` already uses (ebilling 050a, uac-r2 F1-a/F1-b); no new definition. Fail closed: a missing row, an undetermined family or an ambiguous Secure Record owner team refuses the same way; a Dataverse fault propagates, so the run retries. The log carries ids, a fixed reason word and the code only.
- **Importer** (`ReleaseImporter.cs`): `HeldChangeUnsafeRules` refuses a bundle with an UpdateField outcome whose field `FieldAllowList.Find` places on the engine event (`sprk_finalduedate`, `sprk_basedate`) as `rules.release.held_change_unsafe`, 422 in `RulesEndpoints.StatusOf`, before any read or write. Marked TEMPORARY (lifted by 413c).
- **Tests**: must-fire Theory (7 cases: Secure-team-owned, under a secure matter, Restricted, unknown level, flagged-not-isolated parent, ambiguous Secure team, row gone) asserts no create, no row, no update, and no value in the log; must-not-fire Theory (3 cases: ordinary family Standard, Limited, no Secure Record setup) asserts the same key and description as before; a fault test (propagates, nothing raised); importer must-fire (both columns, 422, nothing written) and must-not-fire (the committed 2027.Q1-full-draft, 14 `asset.dates.expiry`, still applies).
- **Seeding proof**: with the guard's condition forced false (`... is { } reason && reason == "SEEDED-BREAK"`), `UpdateFieldHandlerTests` went 7 failed / 51 passed (all 7 must-fire cases failed, every must-not-fire passed); restored, 58/58.
- **Not in this fix**: K3's first half (raise only when the target is a child of the Task's source Action) stays with 405/413. Restricted is read on the target's own stored value, as specified; a Restricted parent whose cascade has not yet reached the event is not seen in that window.

### Result, part 2: uac-r2's two edges (closed in a second commit on the same branch)

- **Edge 1 (Restricted parent not yet cascaded).** `HeldSecureReasonAsync` now reads `sprk_accesspermission` as the app from every non-null lineage parent the event names (the `SecureChildLineage` lookups of `sprk_event`). It reads only parents whose table carries the column (`InheritedAccessPermission.SourceCarriesColumn`); other tables cannot be Restricted. It refuses `rules.field.held_secure_waiting` when any parent ranks as Restricted. A parent that does not come back is undetermined (refused); a fault propagates. The check is one hop (direct parents), as asked.
- **Edge 2 (Secure Record business unit with its owner team missing or ambiguous).** It is decided in `HeldSecureReasonAsync` through `SecureChildShareSynchronizer.SecureOwnerTeamAsync(CancellationToken)`. That is the existing mapping-copy-gate resolution, which tells "not set up" from "set up but not found or ambiguous". Any refusal means "undecided" and the held change is refused. Only an environment with neither the business unit nor the team raises. The synchronizer itself is unchanged for its other callers. A `SecureRootsAboveAsync` answer of NotApplicable after a team was found also refuses now (fail closed).
- **Tests.** The must-fire theory gained 4 cases: "filed under a Restricted matter, its own value still Standard" (edge 1), "filed under a matter that does not come back", "in a Secure Record business unit without its owner team" (edge 2) and "in an environment with two Secure Record business units". The must-not-fire case "no Secure Record setup in the environment" (neither exists) still raises exactly as before. `UpdateFieldHandlerTests`: 62/62.
- **Seeding proofs.** With the edge 1 parent check disabled: 1 failed / 61 passed, and the failure was the Restricted-parent case. With the edge 2 refusal disabled: 3 failed / 59 passed (business unit without its team, ambiguous team, two business units). Both were restored, and the suite was back to 62/62.
