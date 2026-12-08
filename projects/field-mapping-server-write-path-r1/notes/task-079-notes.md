# Task 079 — push names One-time Copy rules (#2181)

Owner direction 2026-12-04: "Fix #2181", then "Preview + guide".

## What #2181 still needed

- The seeder half was fixed by task 040 (class-aware sync mode). The deployment guide runs `Set-FieldMappingRuleSyncMode.ps1` after an upgrade, and dev was migrated 2026-11-12.
- What remained: a Copy rule created by hand in the native form defaults to One-time (0). A push skipped it with only a count. The admin guide never mentioned Sync Mode, and the Family view showed one fixed line naming no column.
- A read-only dry run of the script on dev (2026-12-04) found 57 rules: 45 One-time, 12 Manual Refresh. 7 of the One-time rules are plain data (my FMSWP-024/028/029 live-check profiles). They are NOT changed (no owner go).

## Change (branch task/fm-079 from master 568eeefc19)

**BFF**
- `PushRuleSelection.Select` names a plain-data Copy rule skipped for Sync Mode.
  - It produces `OneTimeRuleWarning(column)` (column only, fixed text) and `Selected.OneTimeRuleColumns`.
  - Not named: Assigned-To, display copy, filing (`IsFilingColumn` = `RecordFamilyEdges` Filing edges + the pair type column, the script's Filing class), non-Copy, typed-writer and blank targets.
  - Selection and SkippedCount are unchanged.
- `PushFieldMappingsResponse.OneTimeRuleColumns` is set on every response after Select: the no-rules-selected return, the field-secured return, the preview, the no-children return and the apply.
- The log line is reworded so it covers both kinds of named skip.

**Client**
- `parsePushResponse` reads `oneTimeRuleColumns`, keeping strings only; an absent field reads as `[]`.
- The panel collects the columns across tables, deduplicated case-insensitively, and shows one line with fixed text (`oneTimeRulesText`). Server text is never shown.

**Docs**
- Admin guide: Step 2a (Sync Mode by class; the script is an environment-wide, owner-gated operator tool), a rule-table row, a quick-reference row and a troubleshooting row.
- Framework doc: the sync-mode row.

## Review (one adversarial pass, Opus)

Fix-now, all fixed:
- **F2:** filing Copy rules would have been named with "set Manual Refresh". They are now excluded, with must-not-fire tests, using the same source as the script.
- **F3:** the contract tests hit only the no-rule early return. Added the preview and the apply of a profile that pushes plus a One-time rule.
- **F4:** the guide called the script a per-rule bulk tool. It now says the script is environment-wide, overrides deliberate One-time choices, needs pwsh 7 and az, and needs the owner's OK for `-Apply`.

Taken:
- **K5:** the panel says "If these fields should be updated by a push, an administrator can set their rules to Manual Refresh."
- **Nits:** the guide describes the ribbon button as opening the Family view, and a no-op test mapping was removed.

Known limits:
- **K4:** the panel lists a column once across tables, without its table. The next preview after a fix narrows it down; the change list already shows columns without a table.
- **K6:** the response before selection (a profile with no rules) now carries `"oneTimeRuleColumns": []`. This is additive and nothing reads it there.

## Gates

- Implementer run:
  - filtered BFF tests: 289/289; with the naming branch turned off, 6 fail as they should;
  - ArchTests: 2996/2996;
  - client jest: 105/105.
- Publish delta: +492 bytes (186 = 186 files, 41.95 MB). No vulnerable packages.
- Re-run after the review fixes (7e5ed289ef):
  - filtered BFF tests (`PushRuleSelection|FieldMappingPush|SyncMode`): 307/307;
  - ArchTests: 2996/2996;
  - client jest: 105/105;
  - eslint and prettier: clean;
  - `dotnet format --verify-no-changes`: clean.
  - My first filing test cases named `sprk_event` pair columns. `sprk_event` has no pair Filing edge (only `sprk_project` does), so I replaced them with the project's pair columns and the event's `sprk_regardingservicerequest`.

## PR

- #3648 (task/fm-079: b1c4d8fe19, 01a254e72a, 7e5ed289ef), MERGED 2026-12-04 as 24dfe2cb9b (owner "Merge when green"; CI 49 passed, 5 skipped, 0 failing). #2181 closed by the merge.
- Deploy needs the owner's go: the BFF goes through the UAC-r2 gate, and the panel bundles (`sprk_recordfamily`, the Console).
