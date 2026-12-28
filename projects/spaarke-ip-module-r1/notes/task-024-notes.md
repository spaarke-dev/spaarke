# Task 024: reference-number allocator for families and rights (FR-15, NFR-01) — final state (2026-12-09)

Rigor FULL. Branch `ip-r1/task-024` (worktree `C:\wt\ip024`), from `work/spaarke-ip-module-r1` at e2dfc55875. BFF code on the branch only. Nothing deployed, no dev Dataverse writes, nothing pushed.

## Scope

Every IP family and right gets its reference number in the create write. A family's number comes from the firm's token pattern and scope, or is typed by the user (unique). A right's is `{family number}-{office}{seq:2}{suffix}`. Ten parallel creates in one scope get ten distinct consecutive numbers. A named number that is already held is refused `ip_number_collision`. A number never changes after create; the key-field change never writes one.

## What was built

- **`Services/Ip/IpNumberPattern.cs`** (new, pure): parse and validate the pattern (`{client}`, `{type}`, `{yy}`, `{yyyy}`, exactly one `{seq:n}`, literals; scope `firm | client | type`), `Render`, `SequenceMatch` (the index-friendly leading text and the regex that picks the sequence out of a number), `Normalize` (the key copy).
- **`Services/Ip/IpNumberSettings.cs`** (new): where the pattern and scope live and how they are read (see Decisions 1).
- **`Services/Ip/IpReferenceNumberAllocator.cs`** (filled the task 021 seam):
  - `AllocateAsync` / `Rule`: the registered pre-write check (name kept from 021's seam so the shared seam test line is untouched): a number the row names must be usable (not blank, at most 100 characters, a letter or digit in it). Caller-independent, reads nothing.
  - `PlanAsync(IpRuleRow, IpNumberReads, now, ct)`: settles how a create is numbered before anything is written: validates a named number, or reads what the pattern needs (the firm's setting, the client's number, the right's family number, office ST.3 code and filing type suffix) and builds a computed plan.
  - `WriteAsync(plan, reads, write, isDuplicateKey, logger, ct)`: the loop, copied from `TrackingNumberAllocator`: read the highest sequence, write the row with the next number, retry ONLY when `isDuplicateKey(ex)` AND a row of the table holds the number (`HoldsAsync`), `floor` = the number just lost, `MaxAttempts = 10`. A named number that is held returns `ip_number_collision` (Conflict) and is never changed. Exhaustion returns `record_number_unavailable`. A duplicate key no row of the number explains (the right's identity key) and every other failure are rethrown.
  - `HoldsAsync`, `AppendAlias`, `IpNumberPattern.Normalize`: the seam task 027's audited renumber uses (check the new key is free, write the old number to the alias).
- **`RecordCreationService` step 11** (one branch, three members): before the write, `PlanIpNumberAsync` (a read fault is `record_creation.check_failed`, never a pass); the one app-only create runs inside `IpReferenceNumberAllocator.WriteAsync`; the number columns join `WrittenColumns`. The right's identity-key handling (task 021) is unchanged and still reached, because the allocator rethrows a duplicate it does not own.
- **`RecordTableRules.Ip.cs`**, family entry only: `sprk_referencenumber` moved from writer-only to fixed-after-create, so a user may type the number at create and no update may change it. The key copy and the alias stay writer-only; the right's trio stays writer-only.
- **Docs**: `docs/data-model/sprk_ipfamily.md` and `sprk_ipright.md` reference-number rows; `notes/decisions.md` row (proposal).

## Decisions (proposals; the owner can overrule — one row in notes/decisions.md)

1. **Storage** (the task's escalation trigger was a new table or column outside the IP tables; none is needed): one Dataverse environment variable, `sprk_IpFamilyNumbering`, whose value is JSON `{"pattern":"…","scope":"firm|client|type"}`. One value, so the pair is written atomically and validated together. The BFF reads it app-only (`environmentvariabledefinition` by schema name, then the `environmentvariablevalue` row, else the definition's default, else the code default `{type}{yyyy}-{seq:4}` firm scope). A stored value that does not parse refuses the family create (`record_creation.check_failed`, 503) instead of falling back, because a number never changes afterwards. **Task 024 creates no definition in any environment** (a live change; it needs the owner's OK): until one exists every firm uses the default. Task 027's set creates the definition on first use and writes the value row, using `IpNumberSettings.ToJson` and `IpNumberPattern.Parse` for the 400 validation.
2. **Scope semantics.** A client scope needs `{client}` and a type scope `{type}` in the pattern (else two clients' first families render the same number and the key refuses the second). A row counts toward a sequence when its number matches the pattern with the scope's token fixed to this family's value, a year token fixed to the creation year, and every other token free. So `{client}-{type}{yyyy}-{seq:4}` with client scope numbers the 12th family of ACME in 2027 `ACME-P2027-0012` whatever its types, and the sequence restarts each year. A number typed in another shape is not counted (it still holds its place in the key).
3. **Client code** is `sprk_organization.sprk_organization_number` (the record number the record-type catalog already names). A pattern that uses the client for a family that names none, or whose client has no number, is refused `record_creation.invalid_payload` (400), nothing written. A one-member family made for a family-less right has no client, so such a pattern refuses that create; the default pattern does not use the client.
4. **Type letters** P, U, D, T, S for the five `sprk_iptype` values (659490000 to 659490004) are fixed in code. Design 5.7 says "firm-editable"; that is deferred (see Deferred).
5. **Right sequence** is per family and office whatever the suffix, as design 5.7 says; the suffix is the filing type's firm override, else the seed. A right with no office omits the office segment.
6. **Key copy**: letters and digits upper-cased, each run of any other character one dash. `98/12345` is displayed with its slash and keyed `98-12345`. Two numbers that differ only in separators are the same number to the key.
7. **Who may name a number.** A user may type a family's number at create; a right's number is never named through the registry (writer-only). An imported right keeps its legacy number through the core (`PlanAsync` with the number in the row); see Deferred for the missing create path.
8. **Year** is the UTC year at create.

## Component justification (CLAUDE.md §11)

- `IpNumberPattern`: Existing: none holds a token pattern (the platform autonumber cannot count per client, type or family; `TrackingNumberAllocator` formats one fixed shape). Extension: not possible, they are specific to their tables. Cost of doing nothing: families get no firm docket number (FR-15).
- `IpNumberSettings`: Existing: Dataverse environment variables hold per-environment settings; `sprk_ebillingsetting` is eBilling's. Extension: one new definition on that mechanism, no new table or column. Cost of doing nothing: the pattern is fixed in code and a firm can never set its own.
- `IpReferenceNumberAllocator` (`PlanAsync`, `WriteAsync`): Existing: `TrackingNumberAllocator` (instance service tied to the submission table and write) and the numbered create in `RecordCreationService` (platform autonumber retry). Extension: wraps the write the create path already makes, in the static-class style of the other IP cores (ADR-010); the loop is copied, not shared, because the original is tied to its table. Cost of doing nothing: no docket number, and no defence against ten parallel creates (NFR-01).

## Tests

New and changed tests (all in `Sprk.Bff.Api.Tests`, ADR-038 KEEP paths):

| File | What it pins |
|---|---|
| `tests/unit/domain/Ip/IpNumberPatternTests.cs` (new, 20 cases) | The design example renders `ACME-P2027-0012`; parse refusals (empty, no or two `{seq:n}`, unknown token, unbalanced brace, scope not visible in the number, too long); the key copy (`98/12345` -> `98-12345`); what a client sequence counts |
| `tests/unit/domain/Ip/IpReferenceNumberAllocatorTests.cs` (new, 27 cases) | AC1 (12th ACME patent family -> `ACME-P2027-0012`, other client / other year / typed shape not counted); default pattern; type scope; AC2 (`ACME-P2027-0012-US01C`; sequence per family and office; firm suffix override; family with no number refused); AC5 (a typed family number and an imported right's legacy number kept, nothing read); AC6 (a held typed or imported number -> `ip_number_collision`, one write, no retry; blank / letterless / over-long numbers refused); AC7 (a 500 is not retried; a duplicate key no row of the number explains is rethrown, once); exhaustion after 10 attempts with consecutive numbers (`floor`); settings read and parse; `AppendAlias` (seam for 027) |
| `tests/integration/data-mutation/Ip/IpNumberingConcurrencyTests.cs` (new, 2) | AC3 / NFR-01: ten parallel family creates and ten parallel right creates in one scope get ten distinct consecutive numbers and none fails; deterministic (every caller is held after its first read until all ten have read), the store's key is real |
| `tests/integration/seam/RecordCreation/RecordCreationServiceIpNumberSeamTests.cs` (new, 8) | Through the real service and real IP rules: a family gets its number and key copy in the one create; a typed `98/12345` is kept for display and keyed `98-12345`; a held typed number is 409 `ip_number_collision` after one attempt; a lost race is retried on the same id with the next number; a family-less right gets the family's number then `{family}-TT01A`; the next right takes `TT02A`; a caller naming a right's number, or a family's key copy or alias, is refused; the family's registry entry |
| `tests/integration/data-mutation/Ip/IpKeyFieldChangeTests.cs` (+1) | AC4: a filing-type change writes no reference-number column |
| `tests/unit/domain/Ip/IpNumberStore.cs` (new helper) | In-memory Dataverse with a real alternate key, shared by the above |
| `tests/integration/seam/RecordCreation/RecordCreationServiceIpRightSeamTests.cs` (changed) | `Patent` = the real 659490000 (the number letter needs a real IP type); the numbering world is set up in `IpWorld()`; two 021 tests answered every query with one row, so they now answer only the identity probe that way (the allocator's own queries go to the store) |

Fail-before proof (fail before / pass after): the new tests cannot compile against the 021 stub (it has no `PlanAsync`, `WriteAsync`, store or settings), so each behaviour was broken in turn on the committed code and the tests run. With all of these on at once, 19 of 124 tests failed; each regression was caught by its own tests; the code was restored from git afterwards (`git status` clean):

| Mutation | Tests that failed |
|---|---|
| The create path no longer numbers (`Numbers(table)` off in step 11) | 6 seam tests (family number, typed number, held number, lost race, family-less right, second right) |
| Retry on any failure, with no check that a row holds the number | `AFailureThatIsNotADuplicateKey_IsNotRetried_AndPropagates`, `ADuplicateKeyThatNoRowOfTheNumberExplains_IsRethrown...` |
| `floor` never advanced after a lost number | `WhenEveryNumberIsTaken_TheAllocatorGivesUpAfterTheBound_WithConsecutiveNumbers...` |
| The family registry entry as 021 left it (number writer-only) | `TheFamilysRegistryEntry_LetsACallerTypeTheNumber...` |
| No key normalisation | 4 `Normalize` cases, the imported-slash, typed-number and held-number cases |
| No retry at all on a computed number (separate run) | both `TenParallel...` tests |

Results on the final tree:

- BFF build: 0 warnings, 0 errors. `dotnet format --verify-no-changes` on every changed file: clean.
- Affected suites (`.Ip.`, `RecordCreation`, `RecordTableRules`, `ChildRecord`, `TrackingNumber`): 2038 passed, 3 skipped (live-environment tests), 0 failed. The IP and record-creation area alone before the last additions: 1371 passed.
- ArchTests: 3131 passed, 3 failed. The three are the known ones on this branch (022b access-permission tables guard, ISS-039 seed columns, Core User linking ratchet; DEF-4 / DEF-13, task 046). Nothing else failed.
- **Publish-size delta** against a fresh `origin/master` (27936c9f03) Release publish, short-path worktrees, `Compress-Archive`, 186 files each: 44,280,360 -> 44,349,527 bytes zipped = +69,167 bytes (+0.066 MB; raw +199,000 bytes). Total 42.3 MB zipped (the 55 MB review line is far off). The delta is the whole project branch against master (tasks 021, 022, 030 and the others already merged on it are in it), so task 024's own share is smaller. No package added, so no new CVE. Baseline worktree removed with `Remove-WorktreeSafe.ps1`.
- Placement (CLAUDE.md §10): `Services/Ip` (the IP module folder task 021 created) and the existing `RecordCreationService`; no new project, package, DI registration, endpoint or background work.

## Known limits (K)

1. A right's sequence is per family and office, whatever the suffix: two parallel creates with different suffixes can both take the same sequence (`US02C`, `US02D`). The numbers are distinct, so the key does not refuse them; only the "consecutive" reading is lost for that mix.
2. A sequence past its width (`seq:4` past 9999 in a scope) sorts below the scan and is not seen. The key then refuses the next number and the allocator walks past held numbers up to 10 attempts, then refuses `record_number_unavailable`. It never duplicates. Fix: widen the pattern.
3. A family sequence read scans at most 5000 numbers (the highest by text). For a firm- or type-scoped pattern that starts with `{client}` a higher sequence can sit outside the scan; the key and the retry absorb it as in 2.
4. The right's number reads the family number app-only, so a caller who may append to a family but not read it sees the family number inside the right's number. The family number is not otherwise returned.
5. The sequence is read, then written: the window is the create's own latency, closed by the key (as `TrackingNumberAllocator`).

## Deferred

- **Onboarding and legacy numbers**: no create path can name a RIGHT's number today (the registry makes it writer-only and system principals are refused for IP tables). `PlanAsync` honours a named number and the unit test covers an imported right, but the onboarding project must either call the core from its own writer or have a system-principal path opened. Not done here (out of scope; onboarding owns it).
- **Firm-editable type letters** (design 5.7): fixed in code; needs a settings place (a second environment variable, or a reference column). Owner decision.
- **The live definition** `sprk_IpFamilyNumbering`: not created (owner OK needed). Until created every firm uses the default pattern.
- **Task 027** (next): reads and sets the setting through `IpNumberSettings` / `IpNumberPattern.Parse`; renumber = write the new number and its key copy, `AppendAlias` the old number, check the new key with `HoldsAsync`, audit entry. The numbering columns remain fixed after create for every generic writer.
- **First live check** (needs the deploy, so it is not run here): this is the first BFF code that reads `environmentvariabledefinition` and `environmentvariablevalue` (no earlier precedent in `Sprk.Bff.Api`). The BFF application user is a System Administrator in the customer unit (provisioning H10), which reads them; the first family create after the 024 deploy proves it, and a privilege fault would refuse every family create as `record_creation.check_failed` (fails closed, nothing written) instead of numbering.
- Other writers of IP rows that bypass `RecordCreationService`: none found (every IP create goes through it).

## Review

Step 9.5 was run by the implementer as a self-review of the allocator, the service hook and the settings reader (no F-class finding; K1 to K5 above are known limits, none holds a defect on a real path). The ADR check: ADR-002 (the number is assigned in the BFF write path, one owner, no plugin), ADR-010 (static classes, no DI, no new registration), ADR-019 (stable refusal codes, `ip_number_collision` 409, `record_number_unavailable` 409, `record_creation.check_failed` 503, `record_creation.invalid_payload` 400), ADR-038 (tests at the KEEP paths). An independent adversarial pass is the main session's to schedule (it is the one per-task pass root CLAUDE.md §8.5 allows); brief it to try: a lost race on a right whose identity key also collides, a named number that differs only in separators from a held one, a pattern whose scope token is not in the number, and the five-thousand scan limit.
