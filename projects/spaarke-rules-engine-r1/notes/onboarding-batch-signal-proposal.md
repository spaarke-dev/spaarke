# Docket-build batch signal: rules-engine proposal for onboarding 063 (2026-12-11)

Proposed to data-onboarding-r1 as the contract input for its task 063 (batch signals), consumed by this project's task 415. Both sides pin it with a contract test. Status: **proposed**.

## Transport

A queue job on the main Service Bus queue, submitted through `JobSubmissionService.SubmitJobAsync` (ADR-004), job type `rules.docketbuild.batch` (owned and handled by task 415). Ids only (ADR-015, ADR-044 canonical GUIDs); no names, no fact values, no rule text.

## Payload (one message per chunk)

| Field | Type | Meaning |
|---|---|---|
| `schemaVersion` | string | `"1.0"`; a consumer refuses an unknown major version (dead-letter with a diagnostic). |
| `signalId` | GUID | Unique per message; the consumer's idempotency key with `chunkIndex`. |
| `batchId` | GUID | The `sprk_importbatch` row. |
| `triggerPolicyHash` | string | The batch's `sprk_triggerpolicyhash` fixed at approval; the consumer refuses a mismatch with the row. |
| `cutoverDate` | `yyyy-MM-dd` | The as-of date the docket build evaluates at (`EvaluateActionPayload.AsOfDate`). |
| `chunkIndex` / `chunkCount` | int | For resume and completeness (a kill at chunk 3 resumes from 3). |
| `rightIds` | GUID[] | The IP rights in this chunk; at most 500. Rights only: the engine reads each right's facts itself through `IFactResolver`. |
| `releaseId` | string, optional | The rules release the batch was approved against; when present and not the applied release, the consumer holds the batch (no evaluation) with a diagnostic. |

The job's `CorrelationId` carries the onboarding run id.

## Parity corpus shape (417)

`(table, row, principal) -> expected accept | (code, column)`; data-onboarding adopts this shape for `InvariantParityTests` (its 015 step 5).
