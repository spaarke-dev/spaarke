# Intake NDA path snapshots (task 010)

`AgreementAiPositionPlanSeamTests.BuildEditPlan_IntakePath_OperandAndPlanAreByteIdenticalToTheRecordedSnapshot` compares intake's
`IAgreementAi.BuildEditPlanAsync` path byte for byte with these files: the operand the model is given (the prompt's `## Input`) and the
plan returned, for the three synthetic NDAs of `tests/fixtures/intake/agreement-edit-plan/`.

- **Recorded from:** the facade as it was BEFORE specialist-legal-agents-contracts-r2 task 010 changed it, on branch
  `work/specialist-legal-agents-contracts-r2` at commit `88896ed18b`. That commit includes master with intake PR #3857 (Mutual v1.3).
- **Recorded how:** `SPRK_RECORD_NDA_SNAPSHOT=1 dotnet test --filter AgreementAiPositionPlanSeamTests`.
- **When it fails:** intake's NDA behaviour changed. Do not re-record to make it pass. Show the diff to intake-r1, which owns
  `IAgreementAi`. Re-record only when intake has agreed to the change (for example, a re-pin of the NDA standard), and update this note.

Synthetic corpus only: no real agreement and no scoring key.
