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
