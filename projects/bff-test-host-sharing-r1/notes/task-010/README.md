# Task 010 — seeded regressions (FR-09), for the record

The `seed-*.patch` files are the must-fire seeds of task 010. They are notes, not changes: each was applied to `src/**`
temporarily (`git apply`), built, run over the four pilot classes, and reverted (`git checkout -- src/...`) — once on the
unconverted tests (base `a71011d7ea`) and once on the conversion branch. None is committed to `src/**`.

| Seed | Patch | What it breaks | Class it targets |
|---|---|---|---|
| S1 | `seed-S1-skip-communication-link-write.patch` | `OfficeDocumentPersistence` no longer writes `sprk_relatedcommunication` on an email-derived create (task 130) | `OfficeEmailDocumentCommunicationLinkTests` |
| S2 | `seed-S2-job-status-names-unreadable-duplicate.patch` | `OfficeEndpoints.WithholdContentDuplicateJobIdentityIfUnauthorizedAsync` returns the job with its artifact even when the caller may not see it (task 143 A1) | `OfficeContentDuplicateJobStatusTests` |
| S3 | `seed-S3-unreadable-version-answered-duplicate.patch` | `OfficeService.IsStillTheSameOperationAsync` answers "same operation" when the document's content cannot be read — the fail-closed direction reversed (task 047) | `OfficeVersionSaveRevertTests` |
| S4 | `seed-S4-save-names-unreadable-duplicate.patch` | `OfficeEndpoints.WithholdContentDuplicateIdentityIfUnauthorizedAsync` names the existing document to any signed-in caller (task 143 A1) | `OfficeAttachmentContentDuplicateTests` |

The failing-test lists, before and after, are in `../task-010-notes.md`.
