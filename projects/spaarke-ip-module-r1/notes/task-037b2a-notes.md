# Task 037b slice b2a: run token, caller gate, run-id rule — state (2026-12-11)

Rigor FULL. Branch `ip-r1/task-037` (worktree `C:\wt\ip037`). Slice b2a only. b2b (`CommitAsync`, the 501 replacement) and b2c (completion) come later. Nothing deployed, no Dataverse writes, no schema change.

## First: uac-r2 b1 review F4-1 (own commit)

- `IpWizardRunWriter.StartAsync` reads the basis right as the application (`sprk_iprightid` + `sprk_familyid` = the run's family) before the owner call. A right of another family, or no right, is the one `NotBindable` outcome; nothing is written and no owner is asked. The resolver's citation entry for `sprk_basisrightid` relies on this.
- Nit: the `SecureChildLineage.cs` comment now names `sprk_createdbyperson` (not `sprk_requestedbyid`).
- Tests: `IpWizardRunWriterTests.ABasisRightNotOfTheFamily_IsNotBindable_NoOwnerAsked_NothingWritten` (2 cases). The test world answers the right's family read.

## What b2a adds

| Surface | File | What |
|---|---|---|
| `IEngineRunConfirmation` + `EngineRunConfirmationResult` (Known / NotKnown) | `Services/Rules/Evaluation/IEngineRunConfirmation.cs` | The engine-run contract, exactly as briefed. The rules engine implements it (task 406). |
| `UnavailableEngineRunConfirmation` | same file | Fail-closed default: always NotKnown. `TryAddSingleton` in `RulesModule.Evaluation.cs`. Not built on `sprk_processingjob`. |
| `IpWizardRunInputs` | `Services/Ip/IpWizardRunToken.cs` | THE canonical inputs JSON and its hash (`IpWizardRunWriter.InputsHashOf` of it). One function for preview, commit and run row. |
| `IpWizardRunTokenProtector` | same file | `ITimeLimitedDataProtector`, 1 h, purpose `Sprk.Bff.Api.Services.Ip.IpWizardRunTokenProtector.RunToken.v1`, existing key ring; payload = version, run id, family, basis right, action, inputs hash. Expiry checked by the protector (system clock) and against `TimeProvider`. `RunReference` = 12 hex of SHA-256 of the run id, for logs. Singleton in `IpModule`. |
| `IpWizardCallerGate` | `Services/Ip/IpWizardCallerGate.cs` | THE caller gate (7 checks, below). One refusal = the record filter's 403 (`sdap.access.deny.insufficient_rights`, same detail). Scoped. |
| `IpWizardRunBinding` | `Services/Ip/IpWizardRunBinding.cs` | THE run-id rule: gate first, then engine `VerifyAsync` or token, then the run-row lookup (`FindAsync` + `IpWizardRunWriter.Matches`). Writes nothing; returns run id + "row exists", never row content (K2). Scoped. |
| Preview | `IpFamilyWizardService.PreviewAsync`, `IpFamilyWizardContracts.cs` | Issues `runToken` in the response. The run id comes from a valid earlier token for the same family, basis and action, else it is minted; the request's `runId` is no longer read or echoed. The preview log carries `RunReference`, never the run id or token. |
| `IpWizardRunWriter.Matches` | `Services/Ip/IpWizardRunWriter.cs` | The writer's binding comparison (family, basis, action, inputs hash; never the person), shared by `Bind` and the run-id rule. |

### Caller gate, in order (first failure refuses; every fault refuses)

1. Write on the family, as the caller (`CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateAsync`, the timing-equalised form).
2. Read and AppendTo on the basis right, as the caller.
3. `prvCreatesprk_ipright` and `prvCreatesprk_iprightlink`, as the caller.
4. AppendTo on the matter, when named.
5. The caller is an enabled person, not an application user, not flagged external (`InternalShareEndpoints.ClassifyEligibility`, `rootIsRestricted: true`).
6. The caller is not walled off the family (`SecureShareNoAccessGuard.CheckRecordAndSecureParentsAsync`, `AsFlagged`; Walled or Unverifiable refuses).
7. Each approver user, now: the same eligibility rule, then `NotificationRecipientAccess.CheckAsync(approver, "sprk_ipfamily", family)` must be Allowed (Read as the approver through `GetPrincipalRightsAppOnlyOrUnknownAsync`, plus the No Access wall on the family's governing roots). `IAccessibleRecordSetService.CheckGranteeNoAccessAsync` is not used.

### Run-id rule

- Gate failure: refused at the gate, before any token is unprotected, the engine is asked or the run table is read.
- Exactly one handle. An engine run id and intent go to `VerifyAsync` (Known for this run, family and intent, or refused). Otherwise the token must unprotect, be unexpired and version 1, and carry this family, basis right and action, and the inputs hash the server re-derived. No handle (a raw GUID) or two handles refuses.
- Only then is the run row read (as the application). A row bound to another family, basis, action or inputs refuses.
- Every refusal is the same response (`IpWizardCallerGate.Refusal`). The stage and reason code go to the server log and the tests only.

## Component justification (CLAUDE.md §11)

| Surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `IEngineRunConfirmation` | `RunRecorder` writes engine runs but cannot answer "is this intent open and Confirm-gated"; `sprk_processingjob` is not the engine's run record. | The answer belongs to the engine's own store (task 406). A BFF-side reading now would copy the engine's rules. | uac-r2 run-binding item 1 (an engine run id binds only when the server recorded it) cannot be checked. |
| `UnavailableEngineRunConfirmation` | The `UnavailableIpFactSource` and `NullPlanExecutor` defaults: the same TryAdd idiom. | No existing implementation answers the question. | The binding cannot be built, and an engine-path id has nothing to be verified against. Fail-closed is the only safe default. |
| `IpWizardRunTokenProtector` | `RecordFamilyReader`'s continuation protector: its own purpose and payload. | A token kind needs its own purpose by design. The idiom and key ring are reused. | Only a server-minted id binds (uac-r2 run-binding item 1): a bare browser GUID cannot be told from a guessed one. |
| `IpWizardCallerGate` | Route filter, `CallerRecordAccessProbe`, `SecureShareNoAccessGuard`, `NotificationRecipientAccess`, `ClassifyEligibility`: all called unchanged. | The route filter decides one record per route; the commit and the completion need seven questions as one decision. | The commit (b2b) and the completion (b2c) would each compose the checks, and "one gate, fresh for every caller" would rest on two copies staying equal. |
| `IpWizardRunBinding` | `IpWizardRunWriter` binds a row to family and inputs, but by design does not decide whether an id is server-known. | Putting the gate, token and engine into the app-only writer would make it depend on the caller's token. | The commit and completion would each re-implement the rule. |

ADR-010 ceiling 177 → 178 for `IEngineRunConfirmation -> UnavailableEngineRunConfirmation` (falsifiable: it drops when the engine's implementation is registered beside the default).

## Access and guard changes, for uac-r2

1. **F4-1**: `IpWizardRunWriter.StartAsync` refuses a basis right that is not the run family's (app read; one NotBindable outcome; no owner asked).
2. **New caller gate** `IpWizardCallerGate` (7 checks above), with one refusal body identical to the family filter's 403.
3. **New run token**: own purpose string, 1 h, existing key ring, no person or content; never logged (`RunReference` only).
4. **Preview change**: the preview issues the token after its existing caller checks (route filter Read on the family, basis right read as the caller). The client `runId` is ignored. A valid earlier token for the same family, basis and action keeps its run id. The preview log line carries the run reference, not the run id.
5. **New run-id rule** `IpWizardRunBinding`: gate first; token or engine; row lookup only with a verified id (K1); no row content returned (K2). Not yet called (b2b and b2c wire it).
6. **New contract** `IEngineRunConfirmation` with the fail-closed default (TryAdd).
7. **New ArchTest** `IpWizardRunBindingGuardTests`:
   - `VerifyAsync` ← `BindRunAsync` ← `BindAsync` only;
   - `BindAsync` callers come from `AllowedBindCallers`, which is empty in b2a (b2b adds the commit and b2c the completion, with uac-r2 sign-off);
   - the purpose literal is in exactly one `src/` file and no file names `IpWizardRunTokenProtector.Purpose`;
   - must-fire and must-not-fire controls, and the maintenance procedure, are in the file.
8. **ADR-010 ceiling** 177 → 178 (entry in `ADR010_DITests`).

K3 is not touched: b2a writes nothing and never calls `UpdateProgressAsync`.

## Open questions

- **Engine action binding (F4, pass 2, settled).** The wizard request carries no action-event id, so `Known.ActionEventId` is not compared. Instead `EngineRunConfirmationResult.Known` gained `WizardAction`: the wizard action code the intent proposes, derived by the engine from the intent, never from the request. `BindRunAsync` compares it with `request.Action` (ordinal); a mismatch is the generic refusal, so a first bind with no run row binds the action too. The `VerifyAsync` signature is unchanged. The rules engine's implementation (406) must fill `WizardAction`.
- Contact approvers and Create privileges: settled by uac-r2's b2a rulings (K5, below).

## Pass-1 fix round (uac-r2 b2a verdict FIX)

| Item | Change |
|---|---|
| F1 | The preview keeps a token's run id only when family, basis right, action AND inputs hash all match. The hash is computed first from a composition under a fresh id (the hash does not depend on the run id); on a match the members are re-composed under the kept id. |
| F4 | Engine path also requires `known.RightId == basis right`. ActionEventId: see the open question above; no interface change. |
| F3.1 | Contract theory: a valid token for another family, basis right or action, with the request's own inputs hash, mints a new run. |
| F3.2 | Inputs drift cases: approval date, target filing date, contact approver (its own fact, user approver null on both sides), member key, basis right, member order. |
| F3.3 | Gate case: AppendTo but no Read on the basis right. |
| F3.4 | The raw-GUID case now sends the GUID as the run token (`ByToken(RunId.ToString("D"))`). |
| F3.5 | A line-capturing logger on the binding and the gate: no log line (message, structured values, exception) holds the run token, the caller token or the run id, for a bind, a run refusal and a gate refusal. |
| K1 | ArchTest pins: `TryRead` ← {PreviewAsync, BindRunAsync}; `Issue` ← {PreviewAsync}; `FindAsync`, `StartAsync` ← {BindRunAsync, the writer itself}; `VerifyAsync` of every implementer ← {BindRunAsync}. Must-fire controls for each (concrete implementer, foreign TryRead, Issue, FindAsync, StartAsync); a must-not-fire control for the own-type allowance. `StartAsync` has no reference yet (b2b), so its caller is not required to reference it. |
| K2 | `IpWizardGateSubject.ApproverUserIds` doc: from the server's re-composition of the request, which the inputs hash binds to the row; never the run row's list. |
| K3 | The inputs hash is `IpWizardRunInputs.InputsHash`, a sealed class with a private constructor; its only factory is `IpWizardRunInputs.HashOf`. `IpWizardBindRequest.InputsHash` takes that type, so a free string cannot reach the binding. |
| K4 | `IpWizardBindRequest` prints both tokens as `[redacted]` (`PrintMembers`), with a test. |
| K5 | Contact approvers (`ApproverContactIds` on the subject) and any approver id that is not a readable systemuser (a team: no row, or the read faults) are refused with `approver_not_eligible`, the code of a disabled user. Must-fire tests for contact, team (no row) and team (read faults), each asserting the same code as a disabled approver. |
| K6 | The preview carries `runTokenExpiresOn` (`Issue` returns the token and its expiry). |
| K7 | Filing types and offices are read AS THE APP (`IGenericEntityService`, one page, fail closed: a failed read is 503, a partial one 500). Every caller's hash of the same request is the same whatever reference-table Read their role grants (the IP roles lack some of it in DEV). Contract test: a caller who can read no filing type or office gets the same filing types, member keys and hash. |
| Nit | The gate's catch logs `LogWarning(ex, ...)`. |

### Fix-round results

- Filtered run (binding, inputs, writer, wizard contract, walled items, preview domain): 128/128 pass (106 before the round, +22).
- Mutation, one build with each fixed rule broken (keep rule without the hash and without the family compare, engine path without the basis compare, no `PrintMembers`, no contact refusal, approver read faults not caught, basis right without the Read check): 8 failed / 120 passed, one failing test per broken rule.
- ArchTests: 3545/3545 pass (3539 + 6 new controls in `IpWizardRunBindingGuardTests`).
- Build: 0 errors. `dotnet format whitespace --verify-no-changes` clean on every changed `.cs` file.

### The creating Action's lookups and the gate checks that cover them (K5 ruling b)

No caller Create check on `sprk_event`: the job writes the Action app-only with the fixed body.

| Action lookup | Covered by |
|---|---|
| `sprk_regardingipright` (the member right the Action is about) | Write on the family (every member joins the basis right's family) |
| `sprk_regardingipfamily` (where the Action carries one) | Write on the family |
| the basis right (parent, priority claim) | Read + AppendTo on the basis right |
| `sprk_regardingmatter` (the request's matter) | AppendTo on the matter |

## Tests and results

- **F4-1 commit `5f30fd4794`.** `IpWizardRunWriterTests` 31/31 pass. Mutation (the family check skipped): both new cases fail (2 failed, 29 passed).
- **New tests in b2a (KEEP paths).**
  - `tests/integration/auth/Ip/IpWizardRunBindingTests.cs`, 33 tests:
    - must-not-fire: a valid token is Bindable twice (retry); a matching run row started by another person; an open engine intent;
    - must-fire, run stage (14): tampered, expired (`FakeTimeProvider`), other family, other basis, other action, inputs drift, raw GUID, token plus engine, unknown engine run, another intent on the same run, decided intent, engine run with no intent, row bound to another family, token under another purpose;
    - must-fire, gate stage (13, each with a valid token, so the gate answers first): no Write on the family, no AppendTo on the basis right, no Create privilege, no AppendTo on the matter, walled caller, unverifiable wall, disabled caller, external caller, approver no longer allowed, disabled approver, application-user approver, approver check fault, no caller token;
    - plus: the engine is never asked when the gate fails; person B replaying A's token is refused when B lacks Write; the refusal renders the record filter's 403 and names nothing.
    - Each refusal case asserts the same result (no run id, no row flag) and no write against the application's Dataverse.
  - `tests/unit/domain/Ip/IpWizardRunInputsTests.cs`, 11 tests: the hash is stable across status, duplicate and existing-right changes and across fact case and order; it changes with office, fact, approver, matter, confirmation, filing type, family and action.
  - Preview: `IpFamilyWizardEndpointsContractTests.ThePreview_MintsTheRunId_IssuesARunToken_NeverEchoesAClientRunId_AndKeepsTheRunForItsOwnToken` replaces the echo test. `IpFamilyWizardWalledItemsTests` compares member previews with the run id taken out of the run keys, since each preview now mints its own id.
- **Filtered run.** Binding, inputs, writer, wizard contract, walled-items and preview-domain tests: 106/106 pass.
- **ArchTests.** 3539/3539 pass (baseline 3530 + 9 in `IpWizardRunBindingGuardTests`); `ADR010_DITests` at 178.
- **Mutation, one build with both rules broken** (the hash compare dropped and the gate skipped): 16 binding tests fail:
  - inputs drift;
  - all 13 gate cases;
  - the engine-not-asked test;
  - the person-B replay test.
- **Fail-before for the preview.** The old preview has no `RunToken`, so the contract test cannot compile against it, and its echo assertion is the behaviour removed.
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors. `dotnet format whitespace --verify-no-changes` is clean on every changed `.cs` file.

## Pass-2 fix round (uac-r2 b1 + b2a pass 2, verdict FIX)

| Item | Change |
|---|---|
| F4-a | `IpWizardRunWriter.UpdateProgressAsync` stamps `sprk_completedbyid` only when the progress is Completed AND the person is not the starter; a non-Completed progress naming another person is no longer refused (a third person may retry a stalled Completing run). "Set once" follows from Completed being final. |
| K1 | `UpdateProgressAsync` re-reads the row (`FindAsync`) and decides from that read: a forged or stale row cannot reopen a Completed run. The caller's row version must still equal the stored one (else `DBConcurrencyException`). ArchTest pin: `UpdateProgressAsync` is referenced only by the writer itself (b2b adds the commit; b2c and the run job later, each with uac-r2 sign-off), with a must-fire control. |
| F3-a | The binding test's engine double can answer Known naming another run, family or intent; one must-fire case each. |
| F3-b | The gate test's probe double keys rights by (entity set, record id). New must-fire cases: Write on the basis but not the family; Read+AppendTo on another right but not the basis; no `prvCreatesprk_ipright`; AppendTo on another matter but not the given one. |
| K3 | `IpFamilyWizardRequest` and `IpFamilyWizardPreview` print the run token redacted; `IpWizardRunTokenProtector.Issue` returns `IpWizardIssuedRunToken`, printed redacted. Test. |
| K7 | The IP roles hold no privilege on `sprk_ipwizardrun` (`Set-IpPartySchema.ps1`: the table stays in `$ServerWrittenTables`, so every privilege on it is asserted absent). The SpaarkeMaster role XMLs never listed it. The Secure Record Owners team keeps Read (an owner team needs it to own secure rows). Family readers get run status from a BFF read (b3 or later), tracked on #4128. Pester pin updated. |
| Nits | Doubled summary in the gate fixed; writer logs carry `RunReference`, never the run id (log test asserts it). `InputsHash.Of` is NOT made private: a nested type's private member is unreachable from `IpWizardRunInputs.HashOf`, so this is left to b2b's K4 `BoundRun` factory, which replaces the free-standing factory. |

Results: filtered run (writer, binding, wizard contract, walled items, inputs) 124/124; Pester `Set-IpWizardRunSchema.Tests.ps1` 17/17. Mutation, one rule at a time where checked: the writer deciding from the passed row fails the forged-row test; the old completer rule fails the starter test; dropping the engine run/family/intent comparisons fails exactly the three new engine cases; dropping `prvCreatesprk_ipright` from the privilege list and aiming the matter check at another record both fail the gate theory.
