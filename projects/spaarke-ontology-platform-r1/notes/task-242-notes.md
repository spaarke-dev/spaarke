# Task 242 — budget inquiry footer names the record (DI-185, #3415)

Branch `fix/ontology-242-inquiry-footer-label`, off master `9bf61cb93d`.

## Cause (proven)

The footer and `sprk_communication.sprk_regardingrecordname` named the inquiry's subject because `InquiryRecordFacts` returned **no
label for any record on a real Dataverse**, not only for this recipient. The record read never saw a Standard matter.

1. `DataverseWebApiService.ConvertJsonElementToObject` (`src/server/shared/Spaarke.Dataverse/DataverseWebApiService.cs:2419`) is
   `JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble()`. The type of that conditional is `double`
   (`long` converts implicitly to `double`, not the other way), so **every JSON number is boxed as a `double`**, a whole choice value
   included. `RetrieveRecordFieldsAsync` therefore returns `sprk_accesspermission` as `100000000.0` (a `System.Double`), never a `long`.
2. `InquiryRecordFacts.IsStandard` (`InquiryRecordFacts.cs:314-319` at `9bf61cb93d`) matched `int` and `long` only, so `100000000.0`
   fell to `_ => false`. `ReadLabelAsync` returned null **silently** (no log), `ReadAsync` returned a null label, and
   `BudgetInquiryExecutor.Build` (`BudgetInquiryExecutor.cs:176`) fell back to the subject.
3. The recipient classification, the link choice, the externality read and its cache were all correct, which is why the app link was
   chosen, the matter GET returned 200 and no Warning was logged: every step but the one silent `return null` did its job.

The unit tests missed it because `BudgetInquiryComposerAndLinkTests.Facts` returned `(long)accessPermission` from its fake of
`IFieldMappingDataverseService`, with the comment "As the real service answers ... the picklist as a long". The real service does not.

### How it was proved

- `InquiryRecordFactsRealShapeTests` runs `InquiryRecordFacts` on the production `DataverseWebApiService` (through its protected test
  constructor, over a faked HTTP wire carrying Dataverse's JSON), `DataverseContactIdentityStore` (same wire) and the production
  `SystemUserIdentityResolver` (a faked `IDataverseService` returning real `Entity` rows, a real `MemoryDistributedCache`).
- The first version of that rig, run on `9bf61cb93d` before any edit, failed 16 of 19: the dev case gave a null label and no Warning.
- A throwaway probe through the same real reader printed the type of a choice read from `{"sprk_accesspermission":100000000}`:
  `System.Double` (not committed).
- Isolation: with the final tests and every other edit in place, disabling only the `double` arm of `IsStandard` fails 27 of 94
  (the dev case among them); restoring it passes all 94.
- Ruled out by the same rig, which passes with only that arm added: the typed address in a different case from
  `internalemailaddress`, a user matched only by `domainname`, an empty externality cache, a cache holding an earlier internal
  answer, `sprk_isexternal` absent on the row, and the ordering of the concurrent label read and recipient checks.

## Fix

- `IsStandard` also accepts a `double` (exact comparison, so `100000000.5`, NaN, a string, a bool and a decimal are still not
  Standard). `InquiryRecordFacts.cs` only; `DataverseWebApiService` is unchanged (see Found, not fixed).
- One Warning per send that leaves the name out, naming the core record's type and id and a fixed reason: `label read null`,
  `record not Standard`, `recipient not confirmed internal`, `deadline`. The per-task Warnings that carried exception text
  (`ReadLabelAsync`, `AllInternalAsync`) moved to Debug so a send logs the reason once, not per recipient. A deadline now always
  leaves the name out.
- Fix round 1 (review F1): when a read threw, the Warning also carries `Fault`, the exception's TYPE name (`ex.GetType().Name`, never
  the message, an id or an address), so a failed externality or matter read does not read the same as a genuinely external recipient
  (production logs at Information, and `SystemUserIdentityResolver.IsExternalAsync` logs nothing itself). The first externality fault is
  kept (`Interlocked.CompareExchange`; the checks run concurrently); the fault shown is the one behind the reason. A reason that is not
  a fault (not Standard, a missing row, no name or number, an external recipient, a deadline) has no `Fault`. No new reason code.
- Fix round 1 (review F2): a core type with no entry in `LabelColumns` (anything but a matter: `AssignTaskNotifier` asks about
  project, work assignment and invoice) logs at Debug whatever the recipients are, as master did. The first version of this fix logged
  the "recipient not confirmed internal" Warning for those cores too; the earlier statement here and in the PR that such a core logs
  nothing above Debug was therefore wrong until round 1. The deadline Warning is shared by every core type, as on master.
- Fix round 1 (review K2): after the wait, `timedOut |= deadline.IsCancellationRequested && !ct.IsCancellationRequested`, so a deadline
  that races the completion of the reads (the cancelled reads return as "not found", or one answers at the deadline) still reports
  the deadline and never names the record.
- The existing fake in `BudgetInquiryComposerAndLinkTests.Facts` now returns a `double`, as the real reader does.

## D-181 kept

The name reaches the email only when every recipient (To, Cc, Bcc) is positively internal and the record is positively Standard.
Tests (real reader, each a single Warning with its reason, link lines unchanged): external, unknown (no systemuser; failed lookup),
flagged-external systemuser, cached external answer, Bcc external, Limited, Restricted, blank permission, record read failed,
record missing, no name and number, failed externality check, deadline, several non-internal recipients, no recipients.

## Found, not fixed (outside this task)

- `DataverseWebApiService.ConvertJsonElementToObject` (`:2419`) is the origin: every caller that reads a whole number by `long` or
  `int` alone is wrong on a real Dataverse. `InvoiceTotalsService.ReadMoney`, `ProjectMatterFiling.VersionOf` and
  `SignalEvaluationService` already accept a `double`.
- `InvoiceFamilyLockedWrite.cs:192` (`value switch { long l => l, int i => i, _ => (long?)null }` on `systemuser.accessmode` from
  `RetrieveRecordFieldsAsync`) has the same shape bug: `mode` would always be null, so the locked-write check would deny every user.
  Not run here; it needs its own check and fix, in the invoice-family owner's code.

## Results

- `FullyQualifiedName~Inquiry`: 465 passed, 0 failed.
- `FullyQualifiedName~Signals`: 5,875 total, 5,868 passed, 6 skipped, 1 failed. The one failure,
  `WorkItemOrderAndMembershipTests.NothingWritesOrReadsASavedRankScore_RankLivesInTheReadRoute`, fails the same way on master: its only
  offender is `src/server/services/Sprk.Provisioning.ControlPlane.Tests/Handlers/WorklistGridConfigurationTests.cs`, which names
  `sprk_rankscore` in code (added with ISS-050 #3379). Not touched by this task. No contract baseline changed.
- `tests/Spaarke.ArchTests` (built first, run in full): 2,915 passed, 0 failed.
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings.
- Publish size (Release, `Compress-Archive` Optimal, master vs this branch): 194 files and 43,954,460 bytes before, 194 files and
  43,954,684 bytes after (+224 bytes).

### Fix round 1 results

- New tests failed with the round-1 lines reverted (source at `d97cf0c4de`): 7 of 44 real-shape tests failed (the failed-externality
  fault, the failed-matter-read fault, the three no-label-column cores, the privacy test, the deadline race). With only the K2 line
  disabled, the deadline-race test alone fails (1 of 44). With the round-1 source all 44 pass.
- `FullyQualifiedName~Inquiry`: 473 passed, 0 failed (465 before round 1, +8 new tests).
- `FullyQualifiedName~AssignTask|FullyQualifiedName~BudgetInquiry`: 396 passed, 0 failed.
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings. Only `InquiryRecordFacts.cs` and its test file changed, so
  ArchTests and the publish size were not re-run (a few more bytes of IL at most).

## Fix round 2: secure matters (uac-r2 access review, binding F-class)

- **Gap.** `ReadLabelAsync` checked only that `sprk_accesspermission` is Standard and every recipient is internal. A matter flagged
  `sprk_issecure` is visible only to its secure family (`SecureRecordRoot.Matter`; D-33, D-123: no stamp or text lets a non-member infer
  a hidden secure item), so an internal recipient outside the family would have been told the name (it can be a codename) by the footer
  and `sprk_regardingrecordname`. Master never named anything, so this PR is what opened the path.
- **Fix.** `sprk_issecure` (`SecurableEntityRegistry.SecureFlagAttribute`, the existing constant) is added to the SAME
  `RetrieveRecordFieldsAsync` select as the name, number and access permission. A label is returned only when the value is exactly the
  boolean `false`. The real reader returns a two-option as a boxed `bool` (`ConvertJsonElementToObject`: `JsonValueKind.True/False`), pinned
  by a test over the faked wire. `true` logs `record is secure`; null (never set, or masked by field-level security), a missing key, a
  string, a number or any other type logs `secure flag not confirmed`. Both are fixed words in the same closed set of log reasons as
  `label read null` / `record not Standard` / `recipient not confirmed internal` / `deadline`; they are log wording, not Decision
  Action reason codes, and no code was added. A matter that is both not Standard and secure logs `record not Standard` (checked first).
- **Other outgoing names on this path.** The only producer of a record label is `InquiryRecordFacts.ReadLabelAsync`.
  `BudgetInquiryExecutor.Build` (`EntityName = extras?.RecordLabel ?? subject`) and `AssignTaskNotifier.RecordFactsAsync` (`_facts.ResolveAsync(...).RecordLabel`,
  internal assignee only; an external assignee never gets a name) both take it from that gate, so both pick up the secure test; a
  non-matter core never has a label. Two other places write a name into a communication association and do NOT go through the gate:
  `DecisionActionExecutors.cs:1299` (`EntityName = core.Name`) and `:1502` (`sprk_regardingrecordname` from `core.Name`).
  `DecisionCoreRecord.Name` is never set by any production constructor call (every `new DecisionCoreRecord(...)` omits it), so they are
  dormant today; they would name a record to its recipients with no secure or access test the day something sets `Name`.
  Not changed here. `DecisionParameterSources.BudgetInquiryTextAsync` reads the matter name AS THE CALLER to pre-fill the subject and body
  the caller then approves; that text is caller-authorised, not the footer label.
- **Dev check to watch.** `sprk_issecure` is field-secured (field-level security). If the BFF app identity cannot read it, it comes back
  null and every matter is left out with `secure flag not confirmed` (fail closed); the Warning says so, so it will not look like an
  external recipient. `ProvisionProjectEndpoint` already reads it back as the app identity, so the profile is expected to allow it.
- **Tests.** Real reader over the faked wire: the two-option arrives as a `bool`; `false` is named; `true` is not (`record is secure`);
  JSON `null`, an omitted attribute, `"false"`, `"true"`, `0` and `1` are not (`secure flag not confirmed`); a secure and Limited matter
  logs `record not Standard`; the send-level `EntityName` is the subject and the body keeps the link; the select asks for all four columns
  in one call; the privacy test includes the secure matter. The composer test's fake now returns the flag as a bool.
- **Fail-before (secure).** With `InquiryRecordFacts.cs` at the round-1 commit `cb30342516`, 14 of 118 tests in the two facts test
  classes fail (the secure matter, six non-boolean shapes, the three send-level cases, the column list in both classes, the composer
  fail-closed test, the no-Fault test). With the round-2 source all 118 pass.
- **Results.** `Inquiry`: 489 passed, 0 failed. `AssignTask|BudgetInquiry`: 397 passed, 0 failed. `Signals`: 5,899 total, 5,892 passed, 6
  skipped, 1 failed: the known master failure (`WorkItemOrderAndMembershipTests.NothingWritesOrReadsASavedRankScore_RankLivesInTheReadRoute`,
  unrelated; see Results above). BFF build: 0 errors, 0 warnings.
