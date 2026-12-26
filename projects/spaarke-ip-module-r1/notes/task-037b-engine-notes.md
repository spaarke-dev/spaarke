# Task 037b engine path ("stricter form"): status notes

Status 2026-12-11 (later): wired into the commit and the binding (see "Wiring (done)" below). No `IEngineRunConfirmation` implementation is registered yet (rules engine task 406): until one is, `UnavailableEngineRunConfirmation` answers NotKnown and every engine-path commit is the generic refusal.

## Contract for the rules engine (task 406)

`EngineRunConfirmationResult.Known` (in `Services/Rules/Evaluation/IEngineRunConfirmation.cs`) gains two members, and `VerifyAsync` gains the caller (uac-r2 b2b pass 2, changed before 406 builds against it):

```csharp
Task<EngineRunConfirmationResult> VerifyAsync(Guid runId, Guid familyId, Guid intentId, Guid callerSystemUserId, CancellationToken ct);
```

`callerSystemUserId` is the committing caller's systemuser id as the commit's caller gate resolved it under the caller's own token (the same id the bound run carries as its starter), never a client value. Without it, on the engine path the first family writer who passed the gate would become the run's starter. The placeholder (`UnavailableEngineRunConfirmation`) still answers NotKnown.

Binding preconditions for 406:

- The proposal is read from the stored, engine-written intent row (never from the request).
- 406 answers Known only for the intent's confirmer (the caller id matches the intent's confirming user); any other caller is NotKnown, with no reason.

| Member | Type | Meaning |
|---|---|---|
| `WizardRunId` | `Guid` | The wizard run id the engine derives for (engine run, intent): `EngineWizardRunId.Derive(engineRunId, intentId)`, an RFC 4122 version-5 GUID under the fixed `EngineWizardRunId.Namespace`. The only run id the commit binds and writes under. |
| `Proposal` | `EngineWizardProposal` | What the intent proposes, read by the engine as the application from the stored, engine-written intent row. |

`EngineWizardProposal(Guid BasisRightId, ImmutableArray<EngineWizardProposalMember> Members)`; `EngineWizardProposalMember(string OfficeCode, string FilingTypeCode, string MemberKey)`.

## Request shape (done)

The engine path is selected by any of `familyId`, `intentId`, `approvals`. Its body is `runId` (the engine run), `familyId`, `intentId` and optional `approvals` (`memberKey`, `approvedByUserId`, `approvedOn`). Members, basis right, action, run token or matter are a 400 in the shape filter, before the route filter and the gate. The preview refuses the engine shape. The route filter authorizes the engine path on the family itself.

## Caller gate (done)

`IpWizardCallerGate.CheckFamilyScopeAsync`: the gate's checks that need no basis right, approver or matter, for the binding to run before it asks the engine. It is never a pass on its own: the binding must then run the full gate fresh on the subject composed from the proposal.

## Wiring (done)

Binding (`IpWizardRunBinding`, the engine path binds only through `BindAsync`):

1. `BindAsync`: an engine handle runs `IpWizardCallerGate.CheckFamilyScopeAsync` first (Write on the family, Create privileges, an eligible caller, the wall); the token path keeps the full `CheckCallerAsync`.
2. `BindRunAsync`: an engine handle with no composition callback (`IpWizardBindRequest.EngineCompose`) refuses; then `VerifyAsync`. Refused unless Known names this run, family and intent; `Known.WizardRunId == EngineWizardRunId.Derive(run, intent)` and differs from the engine run; `Proposal.BasisRightId == Known.RightId`; the proposal has members; the action is one the wizard knows.
3. The callback composes the members (below); a null answer refuses; the composition must name the request's family, `Known.RightId` as basis and the engine's action.
4. The FULL gate, fresh, on the composed subject (basis right, approvers), as the same caller (`caller_changed` otherwise).
5. Bound under `Known.WizardRunId` only; the run row lookup and `Matches` use the composed basis, action and hash. `IpWizardBindRequest.InputsHash` is nullable (the engine path has none until it composes; a token request without one refuses).

Commit (`IpFamilyWizardService.CommitAsync`):

- `ComposeEngineProposalAsync` builds a request from the proposal (basis right, the engine's action, the offices in order, approvals by member key; an approval for an unproposed key refuses) and runs THE composition (`ReadAndComposeAsync`: basis right as the caller, reference data as the application). Refused (generic) on: a read failure, the basis right's family not the intent's, a member with no office or with an office-not-valid-for-filing-type code (`ip_filingtype_office_invalid`, generic shadowed, IP type mismatch, ambiguous, unknown office), a filing type code or member key other than the proposal's, an empty or oversized proposal.
- The bound run's hash must be the same instance as that composition's hash; then the shared commit steps. On the engine path an unknown office and a walled duplicate are the generic refusal (not the 400).
- `IpWizardCommitCaller.EngineRunId/EngineIntentId` dropped: the engine handle is the request body's (`IsEnginePath`).

Tests (KEEP paths):

- `tests/integration/data-mutation/Ip/IpFamilyWizardCommitTests.EnginePath.cs`: must-not-fire valid proposal commits both members under the derived id (run row and rights), nothing under the engine run id; two intents = two runs; an approval is carried. Must-fire (generic refusal, nothing written): invalid office, basis outside the family, empty proposal, run id not the derivation, the engine run id as run id, `Known.RightId` not the proposal basis, other filing type, other member key, approval for an unproposed member, unconfirmed intent; client-sent members = 400 before the gate and the engine; the full gate on the composed subject refuses.
- `tests/integration/auth/Ip/IpWizardRunBindingTests.cs`: the engine must-not-fire now expects the derived id (and the composed basis, action, caller and hash); two intents = two derived ids; full gate fresh on the composed subject; eight new handle refusals (derivation, engine id as run id, proposal basis, empty proposal, not composable, composition action, composition family, no callback); "another action" is now an action the wizard does not know.

Mutations (each alone, rebuilt, the commit and binding suites run, restored): bind under the engine run id (caught by 4 tests); no derivation check (caught by 4); no member key comparison in the composition (caught by 1); the full gate on the composed subject replaced by a pass (caught by 2). A weaker form (only the gate's pass flag ignored) survived because the caller-id comparison after it also refuses; several checks are layered the same way (proposal basis, empty proposal, office, family), so removing one alone is not observable.

## Remaining (was: next slice; items 1 to 3 done above)

1. Binding: replace `IpWizardBindRequest.EngineRunId/EngineIntentId` with an engine handle carrying a compose callback. In `BindAsync`: family-scope gate, then in `BindRunAsync`: `VerifyAsync`; refuse unless Known's run, family and intent match, `WizardRunId == EngineWizardRunId.Derive(run, intent)` and differs from the engine run, `Proposal.BasisRightId == Known.RightId`, members not empty; compose; full gate fresh on the composed subject (same caller); bind under `WizardRunId` only.
2. Commit: compose from the proposal (synthetic request: basis, Known's action, proposal offices, approvals by member key; any approval for an unproposed key refuses) through `ReadAndComposeAsync`; refuse generically on any read failure, basis outside the family, a member with no office or filing type, or a filing type code or member key other than the proposal's; a walled duplicate on the engine path is the generic refusal too (invalid office is generic there). Then the shared `CommitAsync` steps. Drop `IpWizardCommitCaller.EngineRunId/EngineIntentId`.
3. Tests (KEEP paths): client members → 400 before the gate; invalid office; basis outside the family; empty proposal; two intents → two derived ids and two runs; derived id used, never the engine run id; `Known.RightId` ≠ proposal basis refused; must-not-fire valid proposal commits and binds to the derived id. Update the binding tests' engine must-not-fire (it still expects the engine run id).
