# Task 021: IP write path foundation — final state (2026-12-08)

Rigor FULL. On `work/spaarke-ip-module-r1` only, uncommitted (the main session commits). Nothing deployed, no dev Dataverse writes. Merge-order rule: this stays on the branch until task 030.

## What was built

- **Registry** (`Services/RecordCreation/RecordTableRules.Ip.cs`, a partial of the one registry; `RecordTableRules.cs` takes it in):
  - entries for `sprk_ipfamily`, `sprk_ipright`, `sprk_iprightlink`, `sprk_ipinventor`, `sprk_ipinventorlink`, `sprk_ipownership` (all `Child` until task 030);
  - the four reference tables are refused on create with `ip_reference_row_protected`; their Spaarke columns are fixed after create (a firm may still rename, hide, re-suffix).
- **Checks** (`Services/Ip/`): caller-independent static cores, each wrapped as a `PreWriteRule` (`IpRuleRow`):
  - `IpFamilyInvariant` (family required);
  - `IpIdentity` (derive the identity number, normalised application number and discriminator; caller values replaced);
  - seams for tasks 022/023/024 (`IpClassificationRules`, `IpStatusRules`, `IpLinkRules`, `IpPartyRules`, `IpReferenceNumberAllocator`) that admit.
  - `IpRightChecks.All` is the ONE ordered list of the right's checks; the create registers its rules, the key-field change runs its cores.
- **E2 family-less right** (`RecordCreationService.CreateRightWithOneMemberFamilyAsync`): the family is created through the pipeline (pre-chosen id), then the right bound to it. The family is deleted again (app-only, never throws) when the right is refused or faults, or when the family's own create faults.
- **Identity duplicate**: a 412 on a right create is confirmed by an app-only id query (`IpIdentity.DuplicateQuery`) → 409 `ip_identity_duplicate`; any other key refusal rethrows.
- **E1 edits**:
  - key fields are `FixedAfterCreateColumns` (generic updates refuse them);
  - lifecycle and the reference number are `WriterOnlyColumns`;
  - the typed route `PATCH /api/ip/{table}/{id}/key-fields` (`Api/Ip/IpEndpoints.cs` → `IpKeyFieldChange.ApplyAsync`):
    - reads the row as the caller;
    - runs the right's cores on the row as it will be;
    - writes once as the caller, conditional on the version read (412 → duplicate or change conflict);
    - fails closed on any non-text derived value.
- **Endpoints**:
  - the IP tables are on `ChildRecordEndpoints.CreateTables`;
  - IP refusals map through `RecordCreationProblemMap` with `errorCode`/`reasonCode`;
  - `IpModule` (empty; the POML's placement point).
- **Fixture** `tests/fixtures/ip-module/negative-cases.json`: every code is final.
- **Criterion 11**: option 1 — matching compares the printed form, with tests for both forms. EP 23 123 456.7 gives EP231234567; 23 123 456.7 gives 231234567.

## Deviations (for the PR)

- **Generic update codes**: a generic update that clears the family gets `record_update.fixed_after_create`, not `ip_family_missing`. Only the typed route (and the core) answers `ip_family_missing`. A writer-only column would also block the create, so the key fields are fixed-after-create.
- **Owner lookup cache**: the family's create is not handed the request's owner-lookup cache (ArchTest `RequestOwnerLookupCacheCallerGuardTests`).
- **Guard lists extended**, each with a reason:
  - `CoreRecordPairUpdateCheckGuardTests.FixedPayloadWriters`;
  - `WriterOnlyTablesDeleteGuardTests.FixedTableDeletes`;
  - `RecordOwnerAssignmentCensusTests.RunAsUserWritesThatFileNothing` (known limit owned by task 030);
  - `InvoiceFamilyFieldLockGuardTests`;
  - the route ledger: `GovernedFile` + `HandlerDecision` citing `IpKeyFieldChange.cs:143/:154/:175/:234`, endpoint file count 163.
- **Registry parsers read the partials**: the census parser and `noClientRegistryCreate.test.ts`.
- **Test-only exemptions**:
  - `ChildRecordCreateTablesAgreementTests`: the IP tables are server-only, like the ribbon-only tables. Whether they join the client adapter set `BFF_CHILD_CREATE_TABLES` is task 042's decision.
  - `SecureChildOwnershipAiToolTests.ChildRecordRoutes`: the census exempts the 6 IP tables until task 030 (a stale entry fails).
- **ADR-008**: Path C (comply). The route names its resource, and the handler authorises as the caller through `IDataverseUserClient`. The route ledger credits this as a verified `HandlerDecision`, which is the same mechanism as `ChildRecordEndpoints`.

## Known limits

- **K1**: Repair does not ask `RefuseFixedAfterCreateColumns`. It is unreachable for IP tables today (`NotCreatedHereTables`); task 030.
- **K2**: the duplicate 409 reveals that a walled right holds the identity. The alternate key reveals it anyway; uac-r2.
- **K3**: not verified live:
  - 412 vs 409 on an update PATCH duplicate;
  - a lookup clear `nav@odata.bind: null`;
  - two numberless Planned rights. These depend on Dataverse's null-key behaviour.
- **K4**:
  - the key-change row carries only the key fields. Tasks 022/023 must widen its `$select` when a core needs the stage, closed reason or parent, or every key change fails closed;
  - a caller who cannot read a filing type gets 500 `ip_check_failed`;
  - a key change on a legacy family-less right is refused `ip_family_missing` until the change names a family;
  - the fail-closed branch for non-text derived values has no test (no core derives one today);
  - the compensating family delete does not undo post-create side effects (the search-index drop is logged). Task 030's atomicity supersedes it.
- **Not derived here**: the publication and registration normalised columns. The 052/053 discriminator parts (class, design, repeat) are not derived either. `WebApiKeyPath` is kept for future key reads.

## For task 030

- Stamp and restamp `sprk_regardingipfamily` on a family move.
- Make the family `Kind = Root`.
- Atomic family + right (ExecuteTransaction).
- Add the IP tables to the secure lists. Then remove the `RunAsUserWritesThatFileNothing` entry and the census exemption.
- E3: run `/conflict-check` and rebase before merge.

## Verification

- **Build**: 0 errors.
- **New tests**: 84 passing — 53 domain, 13 seam, 11 data-mutation, 7 contract.
- **Full BFF suite** (one run of 8,016 tests): 8,003 passed, 10 skipped, 3 failed. All three were `ChildRecordCreateTablesAgreementTests` failures caused by the IP tables; a census failure from the same cause showed up in an earlier run. All four were fixed in scope, and their classes were rerun green (1,089 tests).
- **ArchTests**: 3,085 of 3,086 pass. The one failure is ISS-039 `ReferenceSeedColumnsExistTests` for `sprk_ipfilingtype_ref`, from task 016's seed; it is DEF-4, owned by task 046.
- **TS guard**: 15 of 15 pass.
- **Publish size**: fresh `origin/master` (b0d5d5e94f) vs the branch plus the uncommitted diff, short-path worktrees, `Compress-Archive` Optimal, 186 files each.
  - Master 42.209 MB, branch 42.115 MB, delta −0.094 MB. Master is ahead of the branch base; the IP code adds well under that.
- **CVE**: none; no package added.
- **Reviews**:
  - one adversarial pass (opus): no F1/F2. F4-1 (fail closed on non-text derived values), F4-2 (one shared check list), F4-3 (pre-chosen family id plus compensation on the family's own fault), F3-4 and F3-5 were fixed;
  - code-review (sonnet): no Critical. The F4 test gaps were fixed: a write 403, a family IP-type change, and a typed family clear → `ip_family_missing`. The rest are the K items above;
  - adr-check (sonnet): 0 violations. Warnings: ADR-008 (Path C above), ADR-010 (`IpModule` is empty by the POML's design), and ADR-002 (the K4 row-width note).

## Escalation summary (resolved 2026-12-08, commit 91d6ea4952)

- **E1**: the update path had no per-table pre-write hook. Owner decision: lock the key fields on generic updates plus a typed change op; no hook.
- **E2**: there is no transaction for family + right. Owner decision: family then right, with compensation; atomicity in task 030.
- **E3**: an open PR touches `ChildRecordEndpoints.cs`. Owner decision: proceed, with `/conflict-check` and a rebase before merge.
- **System principals**: caller-independent cores, tested without a caller.
