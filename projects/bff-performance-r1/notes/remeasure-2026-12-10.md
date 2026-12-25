# Re-measure on dev after task 040 (task 041), 2026-12-10

Dev BFF candidate 74 (`7fc6201c40`, live 04:27:03Z) with PR #3999; wizard pages deployed ~04:31Z; timeline controls
1.0.12 / 1.0.10 at 04:33Z. Runs by the coordinator in the browser pane with the owner's OK ("Yes you can run"). Same
procedure as baseline §8: Create Matter from the Matters list, no association, two generated text PDFs (~1 KB),
AI pre-fill accepted, Matter Type Commercial / Practice Area Commercial Transactions, "Send Notification Email" from the
Spaarke shared mailbox to the owner's own dev mailbox only. Names start "TEST perf-remeasure 2026-12-10"; deletable.
The wizard iframe was checked to be the new page (no `index-file` in it).

## Run A: wizard files NOT attached to the email

Click 2026-12-10T04:40:28.738Z; "Matter created!" at **10.5 s** (baseline Run A 43.8 s; target ≤ 15 s).

| Start ms | End ms | Duration ms | Call |
|---:|---:|---:|---|
| 2 | 185 | 183 | Dataverse metadata (sprk_matter relationships) |
| 187 | 3,139 | 2,952 | `POST /api/v1/child-records/sprk_matter` |
| 3,142 | 3,256 | 115 | Dataverse metadata (sprk_document relationships) |
| 3,143 | 5,060 | 1,916 | `PUT /api/obo/records/sprk_matter/{id}/files/…agreement.pdf` |
| 3,144 | 5,061 | 1,917 | `PUT /api/obo/records/sprk_matter/{id}/files/…sow.pdf` |
| 3,145 | 8,879 | 5,735 | `POST /api/communications/send` |
| 5,063 | 8,144 | 3,081 | `POST /api/v1/child-records/sprk_document` |
| 5,064 | 8,145 | 3,081 | `POST /api/v1/child-records/sprk_document` |
| 8,148 | 10,001 | 1,853 | `POST /api/v1/documents/{id}/file` |
| 8,148 | 10,009 | 1,861 | `POST /api/v1/documents/{id}/file` |
| 10,011 | 10,372 | 361 | `POST /api/documents/{id}/analyze` |
| 10,012 | 10,360 | 349 | `POST /api/documents/{id}/analyze` |

- The send starts once the matter exists and overlaps the file chains (P3); 5.7 s against 17.7 s (P1: tail queued).
- The two file chains run side by side (P3); no `index-file` call (P2).

## Run B: both wizard files attached to the email

Click 2026-12-10T04:42:53.519Z; "Matter created!" at **17.8 s** (baseline Run B 36.1 s; target ≤ 20 s).

| Start ms | End ms | Duration ms | Call |
|---:|---:|---:|---|
| 1 | 171 | 170 | Dataverse metadata (sprk_matter relationships) |
| 174 | 2,589 | 2,415 | `POST /api/v1/child-records/sprk_matter` |
| 2,591 | 2,686 | 96 | Dataverse metadata (sprk_document relationships) |
| 2,591 | 4,598 | 2,007 | `PUT /api/obo/records/sprk_matter/{id}/files/…agreement.pdf` |
| 2,591 | 4,462 | 1,871 | `PUT /api/obo/records/sprk_matter/{id}/files/…sow.pdf` |
| 4,465 | 6,640 | 2,176 | `POST /api/v1/child-records/sprk_document` |
| 4,601 | 6,723 | 2,123 | `POST /api/v1/child-records/sprk_document` |
| 6,643 | 8,940 | 2,298 | `POST /api/v1/documents/{id}/file` |
| 6,726 | 8,990 | 2,264 | `POST /api/v1/documents/{id}/file` |
| 8,992 | 9,350 | 358 | `POST /api/documents/{id}/analyze` |
| 8,993 | 9,343 | 351 | `POST /api/documents/{id}/analyze` |
| 8,994 | 17,606 | 8,613 | `POST /api/communications/send` |

- The send waits for the attached files' documents (by design, FR-03), then takes 8.6 s against 15.6 s (P1).
- The file chains run side by side; no `index-file` call.

## Summary against the targets

| Run | Baseline | Now | Target | Met |
|---|---:|---:|---:|---|
| A (files not on email) | 43.8 s | 10.5 s | ≤ 15 s | yes |
| B (files on email) | 36.1 s | 17.8 s | ≤ 20 s | yes |
