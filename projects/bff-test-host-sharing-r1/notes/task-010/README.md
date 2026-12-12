# Task 010 — seeded regressions (FR-09), for the record

Each seed below was applied to `src/**` temporarily, built, run over the four pilot classes and reverted — once on the
unconverted tests (base `a71011d7ea`) and once on the conversion branch. Seed patches are never committed
(conversion-procedure §4); this table describes each one well enough to recreate it. Later conversions apply seeds in a
throwaway worktree (§4), not by reverting files in the project worktree.

| Seed | What it breaks | Class it targets |
|---|---|---|
| S1 | `OfficeDocumentPersistence` no longer writes `sprk_relatedcommunication` on an email-derived create (task 130) | `OfficeEmailDocumentCommunicationLinkTests` |
| S2 | `OfficeEndpoints.WithholdContentDuplicateJobIdentityIfUnauthorizedAsync` returns the job with its artifact even when the caller may not see it (task 143 A1) | `OfficeContentDuplicateJobStatusTests` |
| S3 | `OfficeService.IsStillTheSameOperationAsync` answers "same operation" when the document's content cannot be read — the fail-closed direction reversed (task 047) | `OfficeVersionSaveRevertTests` |
| S4 | `OfficeEndpoints.WithholdContentDuplicateIdentityIfUnauthorizedAsync` names the existing document to any signed-in caller (task 143 A1) | `OfficeAttachmentContentDuplicateTests` |

The failing-test lists, before and after, are in `../task-010-notes.md`.
