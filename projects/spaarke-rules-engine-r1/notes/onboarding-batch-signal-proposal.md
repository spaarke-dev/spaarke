# Docket-build batch signal: agreed with data-onboarding 063 (2026-12-11)

Contract input for onboarding task 063 (batch signals), consumed by this project's task 415. Status: **agreed v1**, revised after data-onboarding-r1's review. The first proposal (beb60539df) used main-queue chunk messages and was withdrawn. Both sides pin the envelope with a contract test.

## Transport (onboarding owns it)

- **Queue:** `onboarding-batch-signals`, a JSON envelope defined in `src/server/shared/Contracts/ImportBatchSignalContract.cs` (a linked file, so no BFF reference is needed).
- **Claim:** the engine is a consumer. It claims each signal with `ImportBatchSignalClaim.TryClaimAsync(consumer, batchId, signalType)`, which writes one deterministic `sprk_processingjob` row (ADR-004 A2).
- **Run:** after claiming, 415 submits its own ADR-004 job, `rules.docketbuild.batch`, through `JobSubmissionService`, with an ids-only payload.

## Envelope v1 (body ≤ 4 KB, ids only)

| Field | Meaning |
|---|---|
| `contractVersion` | `1`; the engine refuses an unknown major version (dead-letter with a diagnostic). |
| `batchId` | The `sprk_importbatch` row. |
| `customerId` | The customer the batch belongs to. |
| `cutoverDate` | `yyyy-MM-dd`, the as-of date (`EvaluateActionPayload.AsOfDate`). |
| `signalType` | `Loaded` / `Released` / `RolledBack`. |
| `triggerPolicyHash` | Must equal the row's `sprk_triggerpolicyhash` (fixed at Approved); a mismatch is refused. |
| `releaseId` (optional) | The rules release approved against; when it is not the applied release, the build is held with a diagnostic. |

The correlation id follows `^[A-Za-z0-9._:|-]{1,128}$`.

## Engine side (415)

- **Rights:** the engine reads the batch's rights itself, paged, from `sprk_ipright` filtered by `sprk_importbatchid` (IP 029, #3938). It does its own chunking and resume; chunk state stays in the engine's job.
- **Loaded:** builds and stages the expected docket. Nothing is written to `sprk_event`. The 416 reconciliation diff runs against this build.
- **Released:** marks that build final, which 416's bulk apply requires. With no Loaded build, Released builds first.
- **RolledBack:** discards every staged build for the batch.

## Parity corpus shape (417)

`(table, row, principal) -> expected accept | (code, column)`. Data-onboarding adopts this shape for `InvariantParityTests` (its 015 step 5).