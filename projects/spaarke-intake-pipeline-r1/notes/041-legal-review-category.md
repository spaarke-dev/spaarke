# Task 041, part 1: the triage category "Request for legal review"

The owner approved the category on 2026-12-27. Task 041 uses it as the signal for the "Submit as request" suggestion at ordinary mailboxes. ontology-r1 has no objection to the name, the guidance or weight 78; the only live policy that uses triage categories (POL-COMMIT-BUDGET) matches Fee / rate change and Scope / budget change by row id.

Row: `scripts/seed-data/reference/sprk_triagecategory.json`, id `2772dec9-b6a2-4103-bc16-a522dc70095c`, the same id in every environment.

## How it was measured

`ClassifierRecallLiveHarness` (ontology-r1 task 074) against dev, with the proposed row added inside the test only (`ONTOLOGY_RECALL_OVERLAY`). A = the live categories, B = the same plus the new row. Two synthetic sets of 60 emails (32 requests, 28 near misses): `legal-review-set-1.json` and `legal-review-set-2.json` in `tests/fixtures/ontology-classifier-recall/`. Each was drafted by one agent and labelled by another that saw only the text and the guidance; the labels agreed with the intent on all 120.

The pass criteria were fixed before the first run. The first wording missed one of them, so the wording was changed once and measured on the second, new set.

| Criterion | Needed | First wording, set 1 | Final wording, set 2 |
|---|---|---|---|
| Ontology set (92), fee or scope, recall in B | at least 45 of 55, at most 2 below A | 49 (A 47) | 48 (A 47) |
| Ontology set, exact in B | at most 2 below A | 79 (A 78) | 80 (A 78) |
| Ontology set, given the new category | at most 1 | 1 (L049) | 1 (L049) |
| Requests given the new category | at least 26 of 32 | **25** | 28 |
| Near misses given the new category | at most 3 of 28 | 0 | 1 (S058) |
| Near misses, exact in B | at most 2 below A | 26 (A 25) | 25 (A 24) |
| Run valid, no warning | yes | yes | yes |

The first wording missed requests that are asked as a question ("Am I ok to sign this?"). Without the category, almost all requests are sorted as Client instruction.

Known miss: L049 (extend a contract review that is under way; label Scope / budget change) is given the new category. It was missed before as well, as Client instruction. The text is not tuned to it, because that would use up the second set.

The recall figures stored on the Fee / rate change and Scope / budget change rows (88.89 and 89.29, 2026-10-10) were measured with 10 categories, before this row.

Limits: synthetic emails, one run per side and set, and run-to-run noise of 1 to 2 items. Recall on real mail is not known.

## Running it again

The variables are listed in the class comment of `ClassifierRecallLiveHarness`. A live run also needs `SPAARKE_TESTS_ALLOW_OUTBOUND=1` (the documented switch of the test network guard), set for that run only. Use `ONTOLOGY_RECALL_PARALLEL=2` and one run at a time: more goes over the dev model's rate limit, which real mail shares.

The new category has been live on dev since 2026-12-27. A plain run there now measures 11 categories, not the 10 of the 2026-10-10 run, so the two are not directly comparable. The overlay is no longer needed for this row, and the harness refuses an overlay with a name that already exists.
