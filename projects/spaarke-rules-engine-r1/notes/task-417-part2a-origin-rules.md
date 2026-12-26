# Task 417 part 2a: the origin column in the bulk writer

> Date: 2026-12-26. Branch: `work/spaarke-rules-engine-r1-task-417-2a`. `BulkRecordWriter` and its codes.

## What is built

| Rule | Where |
|---|---|
| A row that names `sprk_source` (any letter case; null or blank too) is rejected at intake, lasting, whether or not the table takes the stamp. Other writer-owned columns are still dropped and replaced | `PlanChunks`, `OriginColumnOf` |
| A registry-derived value for it rejects the row with the same code. Not lasting, as for an ownership column proposed by the registry: the source row is not the cause | `ApplyDecision` |
| The stamp goes on a create only; an update payload never carries the column | `CopyPayload` |
| On a table that takes the stamp, every read of a stored row compares its origin: the keyed read (bulk and row-by-row sends follow it) and the read that resolves an ambiguous create. Another origin or an empty one rejects the whole row, lasting; it is not filled in | `OriginRefusal`, called by `Classify` and `ReconcileCreatesAsync` |
| An absent origin the identity cannot read (`run.Read.Includes`) is not "empty": `invariant-derivation-conflict`, column `sprk_source`, not lasting | `OriginRefusal` |
| A table without the column keeps its update as before | `OriginRefusal` (`run.StampSource`) |

A version conflict is not retried within a call; the next run reads the row again and compares again.

A lasting refusal is recorded in the ledger with its chunk, so a later run of the same batch reports it again without reading the row.

When an ambiguous create cannot be confirmed because the origin cannot be read, the row is reported refused although that create may have landed. The chunk is not recorded, so a later run judges it again.

## Codes

| Code | Constant | Lasting |
|---|---|---|
| `onboarding.origin_column_refused` | `BulkWriteCodes.OriginColumnRefused` | Yes from the source row; no from the registry |
| `onboarding.stored_origin_differs` | `BulkWriteCodes.StoredOriginDiffers` | Yes |

Both are listed in `docs/data-model/onboarding-landing-contract.md`. No report, run handler or other consumer keeps a closed list of bulk writer codes. The onboarding job's mapping loader and table descriptors already refuse a writer-owned column, `sprk_source` included.

## CLAUDE.md section 11 (the two codes)

1. **Existing:** `OwnershipColumnRefused` names a different column set with a different meaning; `DerivationConflict` is about a registry proposal and unread columns.
2. **Extension:** A caller branches on the code, so reusing the ownership or conflict code would not tell an origin refusal from those; the unread case does reuse `DerivationConflict`.
3. **Cost of doing nothing:** A run report could not say that a row was refused because it names the origin, or because the stored record's origin is not the load's.

## Verification

Tests: `tests/unit/domain/Dataverse/Bulk/BulkRecordWriterTests.cs`, section "The origin column". The fake's stored rows now hold the Migration origin, as rows the writer creates do. Two fixtures that named `sprk_source` in a caller row were corrected.

| Run | Result |
|---|---|
| `Sprk.Bff.Api.Tests`, writer, onboarding, `Domain.Dataverse` and import-batch decision-owner tests | 7115 passed, 0 failed |
| `Sprk.Onboarding.Job.Tests` | 581 passed, 0 failed, 42 skipped |

Each rule removed once, writer tests only (265 per run):

| Removed | Failed |
|---|---|
| The whole change to the writer | 34 |
| Intake refusal | 10 |
| Derived-value refusal | 5 |
| Create-only stamp | 3 |
| Comparison on the keyed read | 12 |
| Comparison on the read after an ambiguous create | 4 |
| Unread-origin branch | 2 |

Complete unit tests and ArchTests: the pull request's checks.

Publish size (BFF hygiene §10, NFR-01): merge base `48acf2a16c` 45.44 MB, branch `5e533a558f` 45.44 MB, **+0.00 MB** (185 files both). `dotnet publish -c Release`, framework-dependent linux-x64, `Compress-Archive -CompressionLevel Optimal`, PDBs included, each side from a fresh worktree. `dotnet list package --vulnerable --include-transitive`: no vulnerable packages.
