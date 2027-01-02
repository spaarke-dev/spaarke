# Task 040: the import trigger policy contract

Status: implemented 2026-12-09. Code in `src/server/shared/Spaarke.Dataverse/Onboarding/`:
- `ImportTriggerPolicy.cs`: the model, `Parse`, `ParseApproved`, `ToCanonicalJson`, `Hash`, `HashOfCanonicalJson`, `IsLive`, `DecideDontMonitorStamp`, `OpenFutureDoLaneLive`;
- `RowFacts.cs`, `LiveDecision.cs` (with `StampDecision`), `TriggerPolicyValidator.cs`, `TriggerPolicyPresets.cs`, `ITriggerPolicyColumnCatalog.cs` (with `TriggerPolicyColumns`).

Tests: `tests/unit/domain/Dataverse/ImportTriggerPolicyTests.cs`.

## The document (schema version 1)

Stored canonical, shown indented here:

```json
{
  "columns": {
    "sprk_matter": { "sprk_matterstatus": "status", "sprk_mattertype": "code", "sprk_opendate": "date" }
  },
  "default": "baseline",
  "schemaVersion": 1,
  "tables": {
    "sprk_matter": {
      "dontMonitorWhen": [ { "name": "inactive-status", "when": [ { "statusIn": [ "2" ] } ] } ],
      "liveWhen": [
        { "name": "active-from-cutoff", "when": [ { "statusIn": [ "1" ] }, { "date": "sprk_opendate", "onOrAfter": "2026-01-01" } ] }
      ],
      "openFutureDoLaneLive": true
    }
  }
}
```

Canonical text of the same policy (what `sprk_triggerpolicy` holds and `Hash` hashes):

```
{"columns":{"sprk_matter":{"sprk_matterstatus":"status","sprk_mattertype":"code","sprk_opendate":"date"}},"default":"baseline","schemaVersion":1,"tables":{"sprk_matter":{"dontMonitorWhen":[{"name":"inactive-status","when":[{"statusIn":["2"]}]}],"liveWhen":[{"name":"active-from-cutoff","when":[{"statusIn":["1"]},{"date":"sprk_opendate","onOrAfter":"2026-01-01"}]}],"openFutureDoLaneLive":true}}}
```

A policy with a rule on a code of a lookup has one more section, `codeColumns`, and codes of its own: `045-baseline-pass.md`.

## Decisions

1. **One hash.** `ImportTriggerPolicy.HashOfCanonicalJson` (lowercase hex SHA-256 of the UTF-8 text) is the only definition. `ImportBatchStateMachine.PolicyHashOf` now delegates to it (it was the same algorithm, so stored hashes and the 036 tests are unchanged). The approval hashes the stored text as it is; a consumer calls `ParseApproved(stored, approvedHash)`, which re-canonicalises and compares. If the stored text were not canonical, the comparison fails, so a consumer only ever decides on exactly the approved text.
2. **`ParseApproved`** was added beyond the POML's named methods. Three consumers (044, 045 and the docket build) need "parse, then check the approved hash", and three copies would drift (F2). Mismatch, or a missing approved hash, gives `trigger-policy-hash-mismatch`.
3. **Unknown fact keys are refused twice:** by `RowFacts.Create` against a catalog, and by `IsLive` and `DecideDontMonitorStamp` against the policy's own columns. `RowFacts` stays the agreed positional record, so a caller can build one by hand; the second check means a hand-built fact is never silently ignored either. For a table the policy does not know at all, any fact key is unknown; empty facts on such a table are baselined with `default`.
4. **The key check comes before the Don't Monitor answer,** so a flagged row with a misspelt key still throws.
5. **The stored policy is its own catalog.** `TriggerPolicyColumns` (the `columns` section) implements `ITriggerPolicyColumnCatalog` and declares no preset defaults, since a stored policy is already expanded. The job's descriptor catalog (task 030) is the other implementer.
6. **"Initial import" emits its live rule only when the table has BOTH active codes and a record date column.** A table with no defaults, or with only one of the two, gets no live rule, so its rows are baselined. Status alone would make all active history live; a date alone would make recent inactive rows live. That is the safe side of D-ON-17; a table where everything is live must be stated explicitly (an empty conjunction). Inactive codes empty means nothing is stamped. (Review finding 3.)
7. **Presets are validated** against the catalog that built them (the canonical text goes through the same validator), so a preset is held to the same rules as an edited document. Defaults that do not fit the catalog throw (for example a record date column that is a code column).
8. **Rule names:** 1 to 100 characters, unpadded, no control characters, unique per table across `liveWhen` and `dontMonitorWhen`. `default` and `Don't Monitor` are reserved, case ignored, because a decision names them.
9. **Strictness beyond the POML list:**
   - a duplicate JSON property is refused (`trigger-policy-duplicate-property`), so two different texts can never mean one document;
   - comments and trailing commas are refused;
   - a required property that is missing gets `trigger-policy-missing-property`;
   - a predicate that is not exactly one of the four shapes gets `trigger-policy-invalid-predicate`;
   - `statusIn` on a table with no status column gets `trigger-policy-no-status-column`.
10. **Relative cutoffs** ("today", "now", "yesterday", "tomorrow", `+`/`-` offsets, "ago", ISO durations such as `P30D`, short forms such as `30d`) get `trigger-policy-relative-date`. Any other value that is not `yyyy-MM-dd` gets `trigger-policy-invalid-date`. Errors never echo the value.
11. **Code lists keep their declared order** in the canonical form. Sorting them would add a transformation without a consumer need; duplicates in a list are harmless.
12. **Decision text:** `Predicate` is the policy's own words (for example `date sprk_opendate onOrAfter 2026-01-01`, `code sprk_mattertype notIn`); codes are not listed. `Reason` is one of:
    - `missing {column}`;
    - `{column} not in list`;
    - `{column} in excluded list`;
    - `{column} before {cutoff}`.

## Error codes (stable)

`trigger-policy-invalid-json`, `-too-large`, `-unsupported-schema-version`, `-unknown-property`, `-duplicate-property`, `-missing-property`, `-invalid-value`, `-invalid-default`, `-duplicate-rule`, `-invalid-rule-name`, `-unknown-column`, `-wrong-kind`, `-multiple-status-columns`, `-no-status-column`, `-invalid-predicate`, `-empty-list`, `-relative-date`, `-invalid-date`, `-unknown-fact`, `-hash-mismatch`.

## Consumer gate for rules-engine-r1 (POML constraint, 2026-12-09)

- **The link:** an imported row's batch is its `sprk_importbatch` lookup (`_sprk_importbatch_value`), one of the five landing columns task 012 adds to the eight landed tables, `sprk_event` among them. It needs no new column; task 012's live apply waits on the owner's OK, after task 011. A row with no batch link is not imported and is not gated. Tables outside task 012's eight (for example `sprk_ipright`) get the same landing columns from their own descriptor task (070).
- **The policy:** that batch's `sprk_triggerpolicy` (text) and `sprk_triggerpolicyhash` (approved hash).
- **The call:**
  1. `ImportTriggerPolicy.ParseApproved(batch.sprk_triggerpolicy, batch.sprk_triggerpolicyhash)`.
  2. If `policy.Columns.ColumnsOf(table)` is null, the policy does not cover the table: the row is baselined by `default` and needs no facts.
  3. Otherwise call `policy.IsLive(table, RowFacts.Create(table, policy.Columns, …))`.
- **Batch state:** rows of a batch that is not Released stay suppressed (the D-240 guard). The policy decides only for Released batches.

## Seeding proof (task 040 step 4)

Run 2026-12-09. In `RowFacts.ThrowIfUnknown` the unknown-key branch was changed from "add `trigger-policy-unknown-fact`" to `continue` (ignore the key). Three tests failed and 65 passed:
- `RowFactsCreate_RefusesAKeyTheCatalogDoesNotHoldForTheTable`;
- `RowFactsCreate_ComparesKeysOrdinally_AndRefusesWrongKindsAndAStatusWithoutAStatusColumn`;
- `IsLive_AndTheStamp_RefuseFactsBuiltByHandWithAnUnknownKey`.

The file was then restored from a byte copy. The unseeded run passes 68/68, and 652/652 with `ImportBatchStateMachineTests`.

## Adversarial review (one full pass, opus, 2026-12-09)

**Fixed:**
1. **F1. A lone UTF-16 surrogate crashed the validator.** A code, name or property such as `"\ud800"` made System.Text.Json throw `InvalidOperationException`, which escaped `Validate` and `Parse`. It is now caught and reported as `trigger-policy-invalid-json`. Tests cover a code and a property name.
2. **F1. Table names were looked up with the catalog's own comparer.** A case-insensitive descriptor catalog would have accepted `SPRK_MATTER`; every consumer would then baseline all of that table's rows, or throw. `TriggerPolicyColumns.OrdinalColumnsOf` now requires the exact name in `catalog.Tables`, and both the validator and `RowFacts.Create` use it. The test covers must-fire and must-not-fire.
3. **F4. "Initial import" with partial defaults dropped the cutoff.** Fixed: decision 6. One test per shape.
4. **K2, fixed because it was cheap: padded codes are refused.** They would never match, so they silently baselined rows.
5. **K4, fixed because it was cheap: `Don’t Monitor` with a typographic apostrophe is reserved.**
6. **K3, fixed because it was cheap: a golden test pins the canonical text and hash.** The text includes `é`, `+` and `<`, written as `é+<`. A change to the JSON escaping now fails a test instead of failing approved batches closed.

**Known limit (K1):** a table that is in neither `columns` nor `tables` throws `trigger-policy-unknown-fact` on non-empty facts, instead of returning `default`. It fails closed and catches misspelt table names. Presets always declare every catalog table. rules-engine-r1 is told to check `policy.Columns.ColumnsOf(table)` first and treat a null result as "baselined by default".

**Re-check:** the scoped fix diff, plus the affected suites (trigger policy, state machine, approval).

## Placement and publish size (BFF hygiene §10)

**Placement:** `Spaarke.Dataverse`, because three hosts share the contract: the onboarding job, the BFF and the rules engine's docket build. It is a pure library with no DI registration and no new package, and has no BFF surface.

Publish size was measured 2026-12-09 with the same method as 036c. `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/` ran from two fresh worktrees: `C:\tmp\bffm` on master and `C:\tmp\bffb` on the branch. Each output was zipped with `Compress-Archive -CompressionLevel Optimal`; both worktrees were removed afterwards.

| Side | Commit | Zip size | Files |
|---|---|---|---|
| Master | `origin/master` @ `7ec565ee5d` | 44,272,101 bytes (42.22 MB) | 186 |
| Branch | `7643e51dd4` | 44,412,986 bytes (42.36 MB) | 186 |

- **Delta: +0.14 MB (+140,885 bytes).** It covers the whole branch, which carries 60 commits not on master, while master carries 181 not on the branch.
- 036c's own run measured +0.12 MB, so 040 adds about +0.02 MB.
- Far below the +5 MB escalation; 42.36 MB is below the 55 MB review threshold.
- `dotnet build -warnaserror` of the BFF is clean.

## Test scope

The criteria's cases, plus one negative per null and determinism rule. Beyond them:
- the reordered-predicate hash case, because predicate order decides which predicate a decision names;
- `ParseApproved`, a new method that needs its own negative;
- the preset-defaults misfit throw, because presets validate.
