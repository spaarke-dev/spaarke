# Task 037b slice b2b: the family wizard's synchronous commit — state (2026-12-11)

Rigor FULL. Branch `ip-r1/task-037` (worktree `C:\wt\ip037`), on top of the work branch merge `ba00b7ac06`. Slice b2b only: b2c (completion by someone other than the starter), b3 (the run's background job), b4 (the creating Action) and the engine path come later. Nothing deployed, no Dataverse writes, no schema change.

## What b2b adds

| Surface | File | What |
|---|---|---|
| `IpFamilyWizardService.CommitAsync(request, caller, traceId, ct)` | `Services/Ip/IpFamilyWizardService.cs` | The commit. Shape check, then (engine path refused), the ONE re-composition shared with the preview (`ReadAndComposeAsync`: the caller's reads, reference data as the application; members never taken back from the client), the walled-duplicate check, `BindAsync`, the Planned stage, the run row (`StartAsync`), the member creates (bounded parallel, 4), then the run's progress (`UpdateProgressAsync`, status set by the server). |
| `POST /api/ip/family-wizard/commit` | `Api/Ip/IpFamilyWizardEndpoints.cs` | Replaces the 501. The caller is the request's bearer token and object id, never the body. 201 when this call created a member, else 200; whole-request refusals as they are (`ResultOf`). |
| `IpFamilyWizardCommitResult` / `IpFamilyWizardCommitMember` / `IpWizardCommitCaller` | `Services/Ip/IpFamilyWizardContracts.cs` | Answer: `runId`, `familyId`, `jobState` (`links-pending`, `failed`, `completed`), `members[]` (`index`, `runKey`, `status` = `created` / `already-created` / `refused` / `planned`, `rightId?`, `errorCode?`). No run-row content. |
| `IpWizardBoundRun` | `Services/Ip/IpWizardRunBinding.cs` | K4: the bound run (run id, family, basis, action, inputs hash, caller id, row exists). Created only by `IpWizardRunBinding.BindRunAsync` (IL pin). |
| `IpWizardRunInputs.InputsHash.Canonical` | `Services/Ip/IpWizardRunToken.cs` | K4: THE one factory. `Canonical.Of(...)` returns the canonical inputs JSON and its `InputsHash` together; `InputsHash` and `Canonical` have private constructors, so nothing else can make a hash (compile-time). `HashOf` / `CanonicalJson` are gone. |
| `IpWizardRunWriter.StartAsync(BoundRun, Canonical, memberCount, ct)` | `Services/Ip/IpWizardRunWriter.cs` | The only start the commit can call; refuses (ArgumentException) when the factory's hash is not the bound hash. The raw start is renamed `StartRowAsync` and pinned to the writer's own type. |
| `IpWizardCallerGate.CheckCallerAsync` | `Services/Ip/IpWizardCallerGate.cs` | Same seven checks; also returns the caller's systemuser id read at check 5, so the bound run carries the gate's caller. `CheckAsync` is unchanged for its callers. |
| `IpWizardMemberWriter` + `IpWizardMemberFacts` | `Services/Ip/IpWizardMemberWriter.cs` | One member create through `RecordCreationService` as the caller (`RecordCreationPrincipal.ForCaller`, mapping `RecordCreationMapping.ForCaller` with the member's purpose), closed body key set, typed Planned stage, run key (`sprk_filingbatchid` + `sprk_wizardmemberkey`), no owner and no party columns. Facts mapped to columns; outcome Created / AlreadyExists / Refused / Faulted. |

### Existing run rows (uac-r2 b1+b2a pass 2)

- Completed: nothing written; every member `already-created`, `jobState` `completed`.
- Another person's run: the one generic refusal (`IpWizardCallerGate.Refusal`), nothing written. Completion by someone else is b2c.
- The answer never carries `InputsJson`, `MembersJson`, `RequestedBy` or `StatusReason` (tested on the serialised answer).

### Idempotency (no check-then-create)

- A member is created whenever the re-composition says Ready (or cannot-evaluate-yet). A second create of the same run key fails on Dataverse's alternate key (`sprk_ipright_wizardrun`); `RecordCreationService` rethrows that duplicate for `sprk_ipright`, and the writer maps it (412 or `IsAlternateKeyDuplicate`) to AlreadyExists. The rights are then re-read AS THE CALLER (`RunRightsAsCallerAsync`) for the right ids.
- On a retry the re-composition sees this run's own rights and reports them `already-created` without a create.
- The run row: the run id's alternate key binds a second start to the first row (Existing).
- Two concurrent submits of one run: each member once. The run row's row version decides the progress write; the loser re-reads the run through the writer and answers its real state (K-b2b-1, fixed). When the loser settled every member and the winner left the run Failed or Started, the writer moves it to Completing (uac-r2 b2b pass 1 K2).

### Facts (decided 2026-12-11)

| Fact | Column | Kind | Applies to |
|---|---|---|---|
| `entitySize` | `sprk_entitysize` | choice | every IP type except trademark |
| `markForm` | `sprk_markform` | choice | trademark |
| `kindOfMark` | `sprk_kindofmark` | choice | trademark |
| `register` | `sprk_register` | text (≤ 50) | trademark |

- Choices are matched against the option-set metadata (`MetadataService.GetMetadataAsync("sprk_ipright")`, app-only, cached), ignoring case, by label, by code (label lower-cased, every non-alphanumeric run one hyphen: `3D shape` → `3d-shape`) or by the numeric value. Read only when a member has facts.
- An unknown value, an ambiguous match, a register over 50 characters or an unknown fact name refuses THAT member: `ip_classification_undecided`. A fact that does not apply to the IP type refuses that member: `ip_filingtype_iptype_mismatch`. Both were on the allow-list; no new code was added.

### `sprk_name`

Set by the server as `"{filing type code} {office code}"`, plus `" {n}"` for a member ordinal above 1 (`IpWizardMemberWriter.NameOf`). Non-sensitive (reference codes only: no title, claim or party). It is NOT set for a member whose purpose's mapping profile copies into `sprk_name` (mapping is fill-only, so the profile fills it); a profile that cannot be read is treated as not naming it.

### Progress and the b3 seam

- After the creates: `Completing` + `linksPending` (`jobState` `links-pending`) when no member faulted, else `Failed` with reason `member_create_failed` (`jobState` `failed`; the run stays re-drivable). Attempts go up by one. Written only through `UpdateProgressAsync` (the writer re-reads the row; Completed is final).
- `RunCompletionJobSeam(runId)` is the named seam for the b3 job (ADR-004); b2b submits no job.

### Engine path

Wired (2026-12-11 later; `notes/task-037b-engine-notes.md`, "Wiring (done)"): the engine path binds through `BindAsync` under the engine's derived wizard run id, with the members composed from the engine's proposal as the preview composes them. With no `IEngineRunConfirmation` registered yet (406), every engine-path commit is the generic refusal. `IpWizardCommitCaller` no longer carries engine ids.

### Whole-request refusals

- Shape: 400 `ip_wizard_request_invalid`.
- Gate, token, run binding, another person's run, engine path: the one 403 (`sdap.access.deny.insufficient_rights`, the record filter's detail).
- An unknown office and a walled duplicate: one 400 (`InvalidOfficeRefusal`), all or nothing. Indistinguishable in body; inferable against the preview by family writers (accepted known limit, uac-r2 b2b pass 1 K1).
- Run start or stage read unavailable: 503 / 500 with nothing written.

## Final per-member `errorCode` set

Per-member codes come only from `DecisionRecordWriter.IpFamilyWizardStorableRefusalCodes`; anything else (other pipeline refusals, faults, `fault:<type>`) maps to `ip_check_failed` (`MemberErrorCodeOf`).

Which create answers are faults (uac-r2 b2b pass 2, K1): only the transient ones, `Faulted` (run Failed, re-drivable, `ip_check_failed`): the kinds Unavailable, Upstream, PrincipalUnresolved and Undecided, and `RecordCreationRefusal.NumberUnavailableCode` whatever its kind. Every other pipeline refusal, every other Conflict included, is `Refused` and does not fail the run: a pipeline identity duplicate (`ip_identity_duplicate`) or number collision (`ip_number_collision`) keeps its own code (both on the list); any other code is `ip_check_failed`.

Codes the commit can emit: the preview's member codes on that list (duplicate open / possible duplicate / identity duplicate, filing type ambiguous / invalid at office / generic shadowed, IP type mismatch, parent missing / not allowed / second parent, required link / fact missing, link type not applicable / target incomplete / self link, single class / design exceeded, number collision / invalid / setting unusable / unavailable / undecided, identity undecided / invalid, classification undecided, link undecided, outside number invalid, record not found), the two fact codes above, and `ip_check_failed`. No new code.

## Access and guard changes (for uac-r2)

1. `AllowedBindCallers` = { `IpFamilyWizardService.CommitAsync(IpFamilyWizardRequest, IpWizardCommitCaller, string, CancellationToken)` }.
2. `IpWizardRunWriter.StartAsync` is now `(IpWizardBoundRun, IpWizardRunInputs.InputsHash.Canonical, int, CancellationToken)`; pin callers { `CommitAsync` }, must reference.
3. The raw start `StartRowAsync(IpWizardRunStart, CancellationToken)`: pinned, no callers outside the writer's own type (the writer tests call it directly).
4. `IpWizardBoundRun..ctor`: pinned to `IpWizardRunBinding.BindRunAsync`, must reference. New must-fire controls: `ForeignRawStart`, `ForeignBoundRun` (plus `ForeignStart` on the new signature).
5. `UpdateProgressAsync`: callers { `CommitAsync` }, must reference.
6. `InputsHash` and `Canonical` can be made only by `Canonical.Of` (private constructors; compile-time). `StartAsync` throws when the factory's hash is not the bound one.
7. `BindRunAsync` takes the caller id from the gate (`CheckCallerAsync`, check 5). An unresolved or empty caller id is refused at the gate stage (`caller_unresolved`).
8. Member creates run as the caller through `RecordCreationService` (caller checks, then the app-only write) with the closed body set; the only new application read is the fact option-set metadata.
9. The run token is never stored: not in the run row (inputs JSON holds no token), not in a member body, not in logs (`RunReference` only). Tested.
10. Route ledger entry for `IpFamilyWizardEndpoints.cs` updated (the commit's gate and bind before any write).
11. Run-row ownership for non-secure families is PENDING the new IP owner-team task (uac-r2 ruling 2026-12-11: all non-secure IP rows owned by a memberless IP owner team with Read Basic, its own task). b2b keeps `ResolveOwnerAsync(ForChild(row))`; no role or resolver change; Spaarke Basic User untouched.
12. (F4 (b)) `sprk_filingbatchid` and `sprk_wizardmemberkey` on `sprk_ipright` are writer-only (every generic create and update refuses them, `record_creation.changed_only_by_its_writer` family code) and mapping-protected (a mapping rule aimed at them is skipped; a post-mapping default is an argument error).
13. (F4 (b)) One channel: `RecordCreationRequest.IpWizardRunKey` (typed, internal, never bound from a body). Caller principal and `sprk_ipright` only, a known run id and member key, and the body's two values equal to the route's; it lifts only those two columns. Setter pinned to `IpWizardMemberWriter.CreateAsync` (`IpWizardRunKeyChannelGuardTests`, must-fire controls: a direct setter, a `with` in a lambda; must-not-fire: `nameof` only).

### Live checks for the deploy step (owner)

- A caller without the right-create privilege: commit → the one 403, no run row.
- A commit naming a matter the caller cannot append to: the one 403.
- A retry after a timeout: 200, every member `already-created`, one run row.
- A non-secure family: the starter can read the run row (blocked until the IP owner-team task lands, item 11).

## Known limits

- K-b2b-1: FIXED (it was a defect, not a limit). The loser of the progress race re-reads the run (`IpWizardRunWriter.SettleAfterConflictAsync`, pinned to the commit) and answers its real state.
- K4 (uac-r2 b2b pass 1): duplicate rights across different runs, or from a generic create, are check-then-create: there is no unique rule on (parent, office, filing type). Within one run the run key's alternate key makes each member exactly once.
- (uac-r2 b2b pass 2) The run-key columns (`sprk_filingbatchid`, `sprk_wizardmemberkey`) are writer-only in the BFF only. A direct Dataverse PATCH by a user who can write the right is still possible (ADR-002: the BFF is not the only door; the guards watch product code). The impact is bounded: a right is adopted under a run key only when it is of the run's family and has the member's parent, office and filing type (pass 1 F4 (a)). Column security on the two columns is optional, not planned for R1.
- (uac-r2 b2b pass 2) Low-risk test gaps, accepted: no contract test of an HTTP 400 for an engine-path body through the endpoint (the shape filter's 400 is tested at the service, `EngineCommit_ClientSentMembers_Are400_BeforeTheGateAndTheEngine`); no engine-path retry test (the retry path is shared with the token path, tested there); no progress-race test with a Started winner (only a Failed winner, `Commit_ThatLosesTheProgressRace_AnswersTheRunsRealState`).
- (uac-r2 b2b pass 2) The engine path's checks on the basis right, an empty proposal, the office, the family and the gate's pass flag are layered, so removing one alone is not observable (engine notes, "Mutations"). Accepted as redundant defence.
- (uac-r2 b2b pass 2) A non-secure family cannot commit until task 038 (the IP owner team) lands: the run row's owner resolution (`ResolveOwnerAsync(ForChild(row))`) has no team for a non-secure family yet (access item 11).

## Tests

| Path (KEEP) | What |
|---|---|
| `tests/integration/data-mutation/Ip/IpFamilyWizardCommitTests.cs` (14) | new run (row first, Planned body, K4 row hash = bind hash, starter = gate caller); token never stored; retry → `already-created`, no second member; partial failure → Failed + re-drive creates only the missing member; two concurrent submits → each member once; completed run writes nothing; another person's run → generic refusal; answer carries no row content; gate refuses before any write; no token / engine path → generic refusal; walled duplicate = unknown office; facts refuse that member only; run-key duplicate classification (direct, and AlreadyExists without a fault). |
| `tests/unit/domain/Ip/IpWizardMemberFactsTests.cs` (16) | label / code / value, case-insensitive; trademark facts; unknown value; register too long; fact not applicable; codes on the allow-list; option code form. |
| `tests/integration/contract/Api/Ip/IpFamilyWizardEndpointsContractTests.cs` | the 501 test replaced: commit 403 = the gate refusal's body, nothing written; 201 / 200 / refusal-as-is and the answer's shape (`ResultOf`); 401 on both routes (existing). |
| `tests/integration/auth/Ip/IpWizardRunBindingTests.cs` | the bound run carries run id, family, basis, action, gate caller, row exists, and the bind's own hash instance. |
| `tests/Spaarke.ArchTests/IpWizardRunBindingGuardTests.cs` | pins 1–5 above; must-fire controls `ForeignStart`, `ForeignRawStart`, `ForeignBoundRun`. |

Counts: the filtered wizard suites (`IpFamilyWizard*`, `IpWizard*`) 207 → 209 passed, 0 failed (commit + facts alone: 30 / 30). ArchTests (full run, after the pin changes): 3548 passed, 0 failed (baseline 3546; +2 must-fire control cases).

### Mutations (each applied alone, rebuilt, the filtered suites run, then restored)

| Mutation | Caught by |
|---|---|
| M1 the "another person's run" check dropped | `Commit_OfAnotherPersonsRun_IsTheGenericRefusal_AndNeverReturnsRunRowContent` |
| M2 the completed-run guard dropped | `Commit_OfACompletedRun_WritesNothing_AndAnswersAlreadyCreated` (mutated as an impossible status; `if (false)` does not compile under warnings-as-errors) |
| M3 the run-key duplicate not recognised (`IsRunKeyTaken` → false) | first run: SURVIVED (the commit's re-read of the run's rights as the caller reports the member `already-created` anyway, so the answer is the same). Two tests added; re-run: caught by `TheRunKeysDuplicate_IsRecognisedOnlyAsTheAlternateKeysAnswer` and `Commit_AMemberRefusedByTheRunKey_IsAlreadyCreated_WithoutAFault_InTheWritersOwnAnswer` |
| M4 an unknown choice value skipped instead of refused | `AnUnknownChoiceValue_Refuses_ClassificationUndecided` (2 cases), `Commit_AnUnknownOrInapplicableFact_RefusesThatMemberOnly_WithAStableCode` |
| F3-b-1 the gate's privilege list without `prvCreatesprk_ipright` | `IpWizardRunBindingTests.BindAsync_AGateFailureWithAValidToken_GetsTheGateAnswer_BeforeTheTokenIsRead_NothingWritten` (case "no prvCreatesprk_ipright"), alone |
| F3-b-2 the matter check asked of the family id instead of the matter | 26 binding tests, e.g. every `BindAsync_AHandleTheServerDoesNotKnowForThisRun_…` case, `BindAsync_AValidTokenForTheSameInputs_IsBindable_AndAgainOnRetry`, `BindAsync_AnOpenConfirmGatedEngineIntentOfThisFamily_IsBindable` (the test world grants AppendTo on the matter only)

## §11 answers

- **`IpWizardMemberWriter`**. Existing: `RecordCreationService` (the create pipeline) and the 037a commit seam. Extension: it is a thin pinned wrapper over `RecordCreationService`, not a second write path; it adds only the wizard's fixed body, fact mapping and the run-key duplicate classification, which the generic pipeline must not know. Cost of doing nothing: the commit would build Web API bodies and classify duplicates inline, and the fact-to-column rule would have no one owner to test.
- **`IpWizardBoundRun`**. Existing: `IpWizardBindResult`. Extension: it is carried on that result (`Run`); a separate type is needed because only the binding may create it (K4). Cost of doing nothing: `StartAsync` would take a raw run id, action and JSON, which is the K4 finding.
- **`InputsHash.Canonical`**. Existing: `IpWizardRunInputs.HashOf` / `CanonicalJson`, now removed and replaced by it. Cost of doing nothing: the row's JSON and the bound hash could come from two calls (K4).
- **`IpWizardCommitCaller`, commit result records**. Existing: the preview's records. Extension: the commit's answer has a different shape (run, members' outcomes). Cost of doing nothing: no typed contract for the rules engine (406/603 build against it).
- **DI**: one scoped registration (`IpWizardMemberWriter`) in `IpModule`.
- **Publish-size delta** (NFR-06, BFF Hygiene §10 + NFR-01; measured 2026-12-11 after the pass 2 fixes): branch `ip-r1/task-037` at `15ce9bf5b0` against a fresh detached worktree of `origin/master` at `cdd276e1bd`. Convention: `dotnet publish src/server/api/Sprk.Bff.Api -c Release -o <scratch>` (each from its own worktree), framework-dependent linux-x64 (csproj `RuntimeIdentifier`, `SelfContained=false`), `Compress-Archive -CompressionLevel Optimal` over the output, PDBs included.
  - Compressed: master **43.13 MB**, branch **43.50 MB**, delta **+0.37 MB** (below the +5 MB justification trigger; far below the 55 MB review and 60 MB hard stop). The delta is the whole branch against master (every IP module change not yet on master), not this slice alone.
  - Uncompressed: master 142.34 MB, branch 143.46 MB, delta +1.11 MB; 188 files each, none new or removed.
  - Changed assemblies over 100 KB: `Sprk.Bff.Api.dll` +774 KB, `Spaarke.Dataverse.dll` +201 KB, `Sprk.Bff.Api.pdb` +131 KB (`Spaarke.Dataverse.pdb` +31 KB). No package added, so no new CVE surface from this task (not re-scanned).

## uac-r2 b2b pass 1 fixes (2026-12-11)

| Finding | Change | Test (must fire unless noted) |
|---|---|---|
| F4 (a) | Run-key matching hardened: a right under a member's run key is adopted only when it is of the run's family (the caller re-read now filters the family) and has the member's parent, office and filing type, in the composition and in the re-read after a create; otherwise the member is refused `ip_check_failed`, nothing adopted, the run Failed, logged with codes and ids only. Starter check on the right (`sprk_createdbyperson`) not added: a completer (b2c) creates under another person. | `Commit_ARightUnderTheRunKeyThatIsNotTheMember_IsRefused_NeverAdopted` (another family; another office) |
| F4 (b) | Done (pass 1 follow-up): `sprk_filingbatchid` and `sprk_wizardmemberkey` are writer-only and mapping-protected on `sprk_ipright` (`RecordTableRules.Ip.cs`, `IpWizardRunKeyRoute.Columns`). The one channel is the typed `RecordCreationRequest.IpWizardRunKey` (`RecordCreationService.IpWizardRunKey.cs`): a caller's right create only (anything else is an argument error before any read), and it lifts the refusal for those two columns only when the body holds exactly the route's run key. Only `IpWizardMemberWriter.CreateAsync` sets it (ArchTest). | `RecordCreationServicePipelineSeamTests.IpWizardMember.cs`: generic create naming either column refused (3 cases), route not matching the body refused, route on a system create / a family / no run = argument error, post-mapping default refused, the registry and mapping sets (must fire); the member create writes both (must not fire). `IpWizardRunKeyChannelGuardTests` (pin + controls). |
| F2 | A failed caller re-read is logged; a member the run key refused with no matching right settled is a fault (run Failed, re-drivable); progress is written whenever the row's member list differs, even with nothing to create. | `Commit_ARetryWithNothingToCreate_StillWritesTheProgress_WhenTheRowsMemberListDiffers`; the F4 tests (AlreadyExists with nothing settled) |
| F3 (1) | Done (pass 1 follow-up): the REAL `IpWizardMemberWriter` over the REAL `RecordCreationService` and IP table rules (a partial of the pipeline seam fixture). The test world's right metadata gains the matter navigation (`sprk_MatterId`, as `Set-IpRecordSchema.ps1`). | `RecordCreationServicePipelineSeamTests.IpWizardMember.cs`: created as the caller (WhoAmI and every caller check before the one write, caller-checks step ran) with the closed body and no lookup lifted; a second create of the same run key = AlreadyExists through the identity catch (`IsRunKeyTaken`), one row, three attempts (number retry, then the run key); no AppendTo on the matter = Refused, `ip_check_failed` at the commit, nothing written. Mutations: `IsRunKeyTaken` false (caught by the AlreadyExists test); the system principal instead of the caller (caught by all four). |
| F3 (2) | `StartAsync` with canonical inputs whose hash is not the bound run's: `ArgumentException`, zero reads and writes. | `StartAsync_InputsOtherThanTheBoundRunsHash_Throw_WithNothingReadOrWritten` |
| F3 (3) | The row's hash is the bind hash (must not fire). | `StartAsync_TheRowsHash_IsTheBindHash` |
| K1 | Comment and notes: "indistinguishable in body; inferable against the preview by family writers (accepted known limit)". | - |
| K2 | The progress-race loser that settled every member moves a Failed or Started run to Completing (`SettleAfterConflictAsync`); the writer checks the row version before the Completed check. | `Commit_ThatLosesTheProgressRace_AnswersTheRunsRealState` (Failed winner → Completing) |
| K3 | An unavailable number is Faulted (transient), not Refused. Narrowed by pass 2 K1: a Conflict is no longer Faulted as such (see "Final per-member `errorCode` set"). | `Commit_ATransientAnswer_IsAFault_TheRunIsFailed` |
| K4 | Recorded under Known limits. | - |
| Main session | The run writer refuses any owner answer that names no team (Unchanged, Owned with no team): OwnerRefused, nothing written. | `AnOwnerAnswerNamingNoTeam_WritesNothing` |

## uac-r2 b2b pass 2 fixes (2026-12-11)

| Finding | Change | Test (must fire unless noted) |
|---|---|---|
| F4 | `IpWizardMemberWriter.CreateAsync(IpWizardBoundRun run, IpWizardMemberSpec spec, ...)`: the run id (body `sprk_filingbatchid` and the `IpWizardRunKeyRoute`) comes only from the bound run, which only `BindRunAsync` mints; `IpWizardMemberSpec` no longer has a run id. Pinned: `CreateAsync` is referenced only by `CommitAsync` (`IpWizardRunBindingGuardTests.Pins`, `CallersMustReference: true`). | `FiresOnAHandleTouchedOutsideItsPins(ForeignMemberCreate, "CreateAsync")`; the real-assembly pin (must not fire). |
| F3 | Engine-path approvers reach the full gate. | `EngineCommit_AnApproverTheGateDoesNotAllow_IsTheGenericRefusal_NothingWritten` (an approver `_recipients` refuses; a disabled user). Mutation `SubjectOf(b, null, m)` → `SubjectOf(b, null, [])`: caught by both cases. |
| K1 | Only transient answers are Faulted (Unavailable, Upstream, PrincipalUnresolved, Undecided, and `NumberUnavailableCode` of any kind); every other Conflict is Refused. See "Final per-member `errorCode` set". | `Commit_ATransientAnswer_IsAFault_TheRunIsFailed` (4 cases); `Commit_ASettledConflict_IsARefusalWithItsCode_NotAFault` (identity duplicate, number collision: failed on the old writer). Mutation: the `NumberUnavailableCode` clause dropped: caught by the two number cases. |
| 406 precondition | `IEngineRunConfirmation.VerifyAsync(Guid runId, Guid familyId, Guid intentId, Guid callerSystemUserId, CancellationToken ct)`: the binding passes the gate's resolved caller (the bound run's starter). Engine notes: 406 answers Known only for the intent's confirmer. | `BindAsync_EnginePath_TellsTheEngineTheGatesCaller_TheBoundRunsStarter`; the engine must-not-fire tests assert the caller. Mutation `Guid.Empty` passed instead: caught by 3 tests. |
| Known limits | Recorded under "Known limits" (run-key columns BFF-only, test gaps, layered engine checks, non-secure families until 038). | - |

Pass 2 follow-up (owner-accepted, 2026-12-11): `IpWizardMemberSpec` no longer carries `FamilyId` or `BasisRightId`; `IpWizardMemberWriter.CreateAsync` reads the family bind (`sprk_FamilyId@odata.bind`) and the field-mapping source from the bound run (`run.FamilyId`, `run.BasisRightId`), like the run id, so no client-settable path exists. Test: `MemberWriter_TheFamilyAndTheBasis_AreTheBoundRuns`.

Pass 2 counts: the filtered suites (`IpFamilyWizard*`, `IpWizard*`, `RecordCreationServicePipelineSeamTests*`) 451 → 458 passed, 0 failed. ArchTests full run: 3552 passed, 0 failed (baseline 3548; +1 must-fire control for the member create, plus the ArchTests' own changes on this branch since that count).
