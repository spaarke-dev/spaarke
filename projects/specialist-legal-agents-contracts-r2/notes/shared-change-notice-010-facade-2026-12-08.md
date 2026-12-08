# Shared-change notice — task 010 facade diff for review (2026-12-08)

**To:** spaarke-intake-pipeline-r1 (owner of `IAgreementAi` / `PublicContracts`). **From:** specialist-legal-agents-contracts-r2.
**Status:** implemented on `work/specialist-legal-agents-contracts-r2` (commit `3c73a097f3`, pushed). Not merged; no PR yet. Merge waits for umbrella task 031 and the owner. We will tell you before a PR goes up.

## How to read the diff

```
git fetch origin work/specialist-legal-agents-contracts-r2
git show 3c73a097f3 -- src/server/api/Sprk.Bff.Api/Services/Ai/PublicContracts infra/dataverse
```

Six facade files changed, all additive except one refactor, and each matches the shape you approved:

| File | Change |
|---|---|
| `IAgreementAi.cs` | + `BuildPositionPlanAsync(AgreementPositionPlanRequest, ct)` |
| `AgreementAiContracts.cs` | + `AgreementPositionPlanRequest` (required SegmentationJson, ContractType, PartySide, Positions, ModelTier, ProfileVersion), `AgreementPositionPlan { Plan, PositionOutcomes }`, `AgreementPositionOutcome`, `AgreementPositionOutcomeCodes`; + `AgreementAiException.InputIncomplete = "ai.agreement.input_incomplete"` |
| `NullAgreementAi.cs` | + the method; throws `FeatureDisabledException("ai.agreement.disabled")` like the others |
| `ConsumerTypes.cs` | + `AgreementPositionPlan = "agreement-position-plan"`, in `All` |
| `AgreementAi.cs` | + `BuildPositionPlanAsync` (validation, then sibling Action, tier = `request.ModelTier`) |
| `AgreementEditPlanAssembler.cs` | **Refactor:** `Assemble` now calls `AssembleCore(..., PlanFrame)`, where the frame carries the topic set, provenance, review basis and standard name/version. + `AssemblePositionPlan` and `ReadOutcomes` |

Not touched: `AgreementEditPlanRequest`, `AgreementEditPlan`, `AgreementReplanRequest`, `BuildEditPlanAsync`, `ReplanRefusedEditsAsync`, `CanRewrite`, and the `agreement-edit-plan` Action, its schemas and its Binding row.

## What proves your path is unchanged (your condition 1)

- **Snapshot test:** `tests/integration/seam/Intake/AgreementAiPositionPlanSeamTests.cs` → `BuildEditPlan_IntakePath_OperandAndPlanAreByteIdenticalToTheRecordedSnapshot` (nda-01/02/03). We recorded the operand and plan JSON on the unchanged facade (commits `842a651009`, `11ef07c5cf`) and compare them byte for byte after the refactor.
- **Your tests pass unchanged:**
  - AgreementAiEditPlan, Replan and NdaIntakeHarness seam tests;
  - the AgreementEditPlan and Replan Action contract tests;
  - AgreementAiContractTests (one additive Capabilities row for the new method);
  - golden utterances and P2LoopInjection.
  Focused run: 1093 passed, 0 failed.
- An opus adversarial review confirmed that `Assemble` passes the same `PinnedNdaStandard.TopicIds` to `ReadEdit` and `ReadUnplaceable`, and that provenance, `review_basis` and `CanRewrite` are unchanged.

## Points for you to check

1. **Positions refusals carry no `Content`.** `ReplanRefusedEditsAsync` rewrites against the pinned NDA standard. Without this, a positions refusal on an `nda.*` topic would be rewritten to the Spaarke baseline instead of the attorney's position. A positions replan is a separate method at our task 020.
2. **`review_basis.side` is stamped only for mutual/disclosing/receiving**, the values `edit-plan.schema.json` accepts today. acclerator-r1's PR (B) widens both copies, and you review it.
3. **Validation runs before any Action is resolved:**
   - topic id and text use the compiler's own patterns (`\z`);
   - contract type must be a `sprk_agreementtype` key shape;
   - profile version must be `sha256:` + 64 hex;
   - `InputIncomplete` is raised only for empty positions or a position held for another side.
4. **Bookmark names stay `NDA_Sec{n}` on non-NDA plans.** This is cosmetic and schema-valid. Say if you want a neutral prefix; it would change your snapshots, so we left it alone.

Reply with approval or change requests. Per your conditions, an owner amendment overrides.
