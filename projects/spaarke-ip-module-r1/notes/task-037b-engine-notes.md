# Task 037b engine path ("stricter form"): status notes

Status 2026-12-11: groundwork committed (`wip`), not wired into the commit. The commit still refuses the engine path with the generic refusal.

## Contract for the rules engine (task 406)

`EngineRunConfirmationResult.Known` (in `Services/Rules/Evaluation/IEngineRunConfirmation.cs`) gains two members. `VerifyAsync` is unchanged.

| Member | Type | Meaning |
|---|---|---|
| `WizardRunId` | `Guid` | The wizard run id the engine derives for (engine run, intent): `EngineWizardRunId.Derive(engineRunId, intentId)`, an RFC 4122 version-5 GUID under the fixed `EngineWizardRunId.Namespace`. The only run id the commit binds and writes under. |
| `Proposal` | `EngineWizardProposal` | What the intent proposes, read by the engine as the application from the stored, engine-written intent row. |

`EngineWizardProposal(Guid BasisRightId, ImmutableArray<EngineWizardProposalMember> Members)`; `EngineWizardProposalMember(string OfficeCode, string FilingTypeCode, string MemberKey)`.

## Request shape (done)

The engine path is selected by any of `familyId`, `intentId`, `approvals`. Its body is `runId` (the engine run), `familyId`, `intentId` and optional `approvals` (`memberKey`, `approvedByUserId`, `approvedOn`). Members, basis right, action, run token or matter are a 400 in the shape filter, before the route filter and the gate. The preview refuses the engine shape. The route filter authorizes the engine path on the family itself.

## Caller gate (done)

`IpWizardCallerGate.CheckFamilyScopeAsync`: the gate's checks that need no basis right, approver or matter, for the binding to run before it asks the engine. It is never a pass on its own: the binding must then run the full gate fresh on the subject composed from the proposal.

## Remaining (next slice)

1. Binding: replace `IpWizardBindRequest.EngineRunId/EngineIntentId` with an engine handle carrying a compose callback. In `BindAsync`: family-scope gate, then in `BindRunAsync`: `VerifyAsync`; refuse unless Known's run, family and intent match, `WizardRunId == EngineWizardRunId.Derive(run, intent)` and differs from the engine run, `Proposal.BasisRightId == Known.RightId`, members not empty; compose; full gate fresh on the composed subject (same caller); bind under `WizardRunId` only.
2. Commit: compose from the proposal (synthetic request: basis, Known's action, proposal offices, approvals by member key; any approval for an unproposed key refuses) through `ReadAndComposeAsync`; refuse generically on any read failure, basis outside the family, a member with no office or filing type, or a filing type code or member key other than the proposal's; a walled duplicate on the engine path is the generic refusal too (invalid office is generic there). Then the shared `CommitAsync` steps. Drop `IpWizardCommitCaller.EngineRunId/EngineIntentId`.
3. Tests (KEEP paths): client members → 400 before the gate; invalid office; basis outside the family; empty proposal; two intents → two derived ids and two runs; derived id used, never the engine run id; `Known.RightId` ≠ proposal basis refused; must-not-fire valid proposal commits and binds to the derived id. Update the binding tests' engine must-not-fire (it still expects the engine run id).
