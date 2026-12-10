# Task 208: intake attachment classification job (EB-D-281)

- **Merged** to master as 014ee43a2f (#4054) on 2026-12-10.
- **Contract:** `InvoiceAttachmentClassificationJobHandler.BuildJob(documentId, correlationId)`, payload `{DocumentId}`, key `InvoiceClassification:{id}`, MaxAttempts 3. Only intake-pipeline-r1 task 042 enqueues it, PDFs only.
- **Reviews**
  - One Opus adversarial pass, then fixes F1, K2, K5 and K6.
  - Codex on #4054: the threshold now applies before rounding; the UTC+12 date is tracked as ISS-072 (#4061).
  - uac-r2 access review: CLEAN, no F findings (pointer check before download, internal-only enqueue, one If-Match PATCH behind RefuseAppOnlyWrite, logs carry ids and codes only, DEV columns match).

## Known limits (uac-r2, 2026-12-10)

- **K1:** the five `sprk_invoice*hint` columns are not field-secured. Anyone who can read the document row sees the vendor, number and total. That is the same group who can open the file, and it matches the document profile summary columns.
- **K2:** a hand-set `sprk_classification` with no classification date and no review status would be overwritten by the job. No real path sets it that way today.
- **ISS-072 (#4061):** the date hint shows the next day for users at UTC+12 and later, until the column is changed to DateOnly behavior.
- **Text extraction:** images give no text, so intake sends PDFs only. A PDF with no text layer is written as Unknown and goes to review.
