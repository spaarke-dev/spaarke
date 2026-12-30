# Task 080 — email-document record links are refused field-mapping targets

Owner direction 2026-12-04: "Yes, start 080" (word-add-in-r1 task 144 option A).

## Rule

- **Every `sprk_document`:** a field-mapping rule never writes `sprk_relatedcommunication` or `sprk_parentdocument`.
- **An email document:** a field-mapping rule never writes any record lookup in `DocumentLinkFields.All` (the direct matter, project, invoice and work assignment, every `sprk_related*`, and `sprk_email`).
  - A document is an email document when `sprk_isemailarchive` is true, or either link column is set.
  - This is decided from the row and fails closed.
- **Unchanged:**
  - plain-data columns are still mapped;
  - a caller-supplied value on create is kept;
  - other tables are not affected;
  - `RefuseAppOnlyWrite` and every non-mapping writer.

## Trace of the three surfaces (branch task/fm-080 from master 3f71c6da76)

The one predicate is `Services/Dataverse/FieldMapping/EmailDocumentMappingTargets.cs`:
- `Refuses(table, column, isEmailDocument)` normalises the column with `SecureRootInheritance.NormalizeColumn` (a call only).
- `IsEmailDocument(row)` applies the three-marker test.
- `EmailDocumentsAmongAsync(appOnly, table, ids, targets, writableAmong, ct)` is used by the push only.

**Create** (`RecordCreationService.Mapping.cs`):
- The row is the merged payload before mapping. Lookups arrive as `EntityReference` under the column name (`CallerEntity`).
- Refused rules are removed from `copyable` before fill-only runs.
- The refused rules are run on a copy, and each column one of them would have filled gets a warning.
- The always-refused pair was already dropped by `DropAppOnlyRefusedRules`.

**Push apply** (`FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync`):
- One batched app-only marker read, only for children the caller may write. The write filter is asked as the caller in one batch (`CallerWritableAmongAsync`, the preview's question).
- A non-writable child is never read and counts as an email document. With no filter, no child is read.
- Per child and rule, each refused value becomes a `Skipped` result carrying `RecordId`.
- Columns are named in the warnings only from children whose results are reported.
- A safety net strips refused payload keys.

**Push preview** (`FieldMappingPushFamily.PreviewAsync`):
- The same read, for the writable children only.
- The reduced child payload feeds `SourceGate.RefusalForChildAsync`.
- Skips are listed only for a child the apply would write.

**Repair** (`RecordCreationService.Repair.cs`):
- The row is read whole, so the markers are present.
- A refused column reports `Skipped / record_repair.mapped_value_email_document_link`, or Present if it already holds a value.

## Review (one adversarial pass, Opus)

There were no fix-now findings. Known limits:
- **K1, the Family panel does not show the skips:** filed as DI-060 / #3684.
- **K2, the app-only marker read:** UAC-r2 has no objection, on five conditions, each now tested (see the PR's "Access review" section):
  1. writable children only — this needed a code change, since the apply had read every confirmed child;
  2. no marker value in a response or a log;
  3. fail closed;
  4. `$select` of exactly the three markers, in batches of 50;
  5. a single-caller source guard.
- **K3, preview and apply naming for a child refused whole:** fixed.
- **K4, the Repair theory whose two link-marker cases held before the change:** removed.
- **K5, no test that a marker-read fault writes nothing:** test added.
- **K6, Repair reported a held link as Skipped:** it now reports Present.
- **K7, the admin guide described the mirror as shipped:** reworded.
- **K8, `sprk_canonicaldocument` and `sprk_currentversionid` stay mappable:** out of scope.
- **Side effect sent to UAC-r2:** when the caller may not write a child and every rule onto it is refused, the apply reports the child as skipped with no write attempted (before this change it was reported as a failed write). This holds for every such child whatever its markers.

## Gates

At 1b750031c8:
- filtered BFF suites (`EmailDocument|PushRuleSelection|FieldMappingPush|RecordRepairMode|RecordCreationServiceMappingSeam|ChildAccessPermission`): 3120/3120 passed;
- ArchTests: 2996/2996 passed;
- `dotnet format --verify-no-changes` on the edited files: clean.

Publish delta at 3c3067170d: +5,463 bytes (186 = 186 files, 41.95 MB), no vulnerable packages. The later commits change only small code paths and tests.

Implementer negative control: with the change removed, 9 of its 65 new tests failed (the must-fire tests).

## PR

- #3685 (task/fm-080: cc7bf1b8ea, 3c3067170d, 54f0220def, 1b750031c8). Open. It waits on UAC-r2's access review, then the owner's merge.
- word-add-in-r1 has been told: its 154/155 wait for this PR on master before dev, and its 156 criterion is covered by the push contract tests.
- Not deployed.

## UAC-r2 access review

- Verdict at 1b750031c8: ACCESS PASS with conditions.
- **F1 (must do), fixed in 4ff2cf0114:**
  - when the push asks the caller's rights, a child the caller may not write fails before any rule, with `field_mapping.push.child_not_writable`;
  - it is not a skip, not a per-field result and not an email-document warning, and it is never left to the write.
  - Test: `Apply_AChildTheCallerMayNotWrite_Fails_AsNotWritable_NotAsAnEmailDocumentSkip`.
- **Nits, done:**
  - the source guard matches any reference;
  - the apply test's mutation note is corrected.
- **Accepted limits (in the PR):**
  - K1: the one bit for a writable child can come from a field-secured link column;
  - K2: with OBO unavailable, every document child counts as not writable (fails closed);
  - K3: one rights lookup per child per push.
- Gates at 4ff2cf0114:
  - filtered suites: 3121/3121 passed;
  - ArchTests: 2996/2996 passed;
  - format clean.
- Sent to UAC-r2 for confirmation; the owner merges after that.

## Merge

- #3685 was MERGED on 2026-12-04 as f2f8a4ec7a.
  - The owner said "continue" in reply to "Merge PR #3685 once CI is green?".
  - CI: 45 passed, 8 skipped, 0 failing.
  - UAC-r2 gave ACCESS PASS at 4ff2cf0114.
- Not deployed. It goes to dev in UAC-r2's next BFF candidate, on the owner's go per SHA.

## Deploy

- LIVE on dev: BFF 4890f7f3fb, deployed by uac-r2 at 2026-12-05T22:01:39Z on the owner's go.
- `git merge-base --is-ancestor f2f8a4ec7a 4890f7f3fb`: true.
- GATE PASS (uac-r2): over a 30-minute window, 0 5xx, 0 exceptions and no new failure codes.
- Rollback: 82100e5dfb.
