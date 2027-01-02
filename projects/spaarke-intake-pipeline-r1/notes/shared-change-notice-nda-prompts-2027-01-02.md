# Shared-change notice: the server's NDA prompts state the agreed review rules

From: spaarke-intake-pipeline-r1. Date: 2027-01-02. Branch: `work/intake-nda-prompts`.
To: spaarke-ai-platform-consolidation-r1 (coordination, check D7-4), spaarke-legal-ai-accelerator-r1 (skill text),
specialist-legal-agents-contracts-r2 (uses `IAgreementAi` and a sibling prompt).

## What changes

| Shared item | Change |
|---|---|
| `agreement-edit-plan` and `agreement-edit-replan` prompts (action files and seed rows) | They now state the rules of `nda-review-rules.md` that they lacked or contradicted |
| `src/accelerators/core/shared-references/nda-review-rules.md` | `Plan` and `Replan` quotes only. No rule text and no `Skill` line changes |
| `tests/Spaarke.ArchTests/D7ReviewRuleListGuardTests.cs` | Nine baseline entries deleted. `nda.review.house-positions` stays (intake r2) |

The rules, all agreed earlier:

| Rule | What the prompt says now |
|---|---|
| `fallback-passes` | A clause that meets the Fallback is accepted, with no edit and no comment. A harmful term the clause adds still gets an edit. Same reading as the owner's decision of 2026-12-31 in contracts-r2 |
| `governing-law-state` | The state changes only to a party's home state, where Preferred or If missing calls for it |
| `no-repeated-wording` | An insertion leaves out sentences that the clause already states. A replacement of a whole clause does not, because it removes the clause's own text |
| `drafted-wording-flagged` | The comment says that the wording was drafted |
| `business-confirmations` | One comment-only edit for the effective date, legal names, notice details and signatories. Venue: a comment, never an edit. The governing law itself is still edited, to the home state the position calls for |
| `no-outside-authority` | The second pass says it too |

## What does not change

`IAgreementAi`, `AgreementEditPlan`, both schemas' shape, the input the model is given, the standard, the engines, and the skill text.
One description in the edit-plan output schema now says "Empty when there is nothing to change or to comment on."

Two lines are the server's own, both for defects seen in the test below: one topic's inserted sentences go in one edit, anchored on
the draft's own words; and a sentence must stay complete after an edit.

## Tested on the dev model (2027-01-02, three made-up NDAs, old and new text)

| | Old text | Final text |
|---|---|---|
| Edits refused | 1 of 52 | 0 of 47 |
| Return clause that meets the Fallback | rewritten in 3 of 3 | accepted in 3 of 3 |
| Use clause that meets the Fallback | rewritten in 3 of 3 | accepted in 3 of 3 |
| Prior-possession exclusion that meets the Fallback | rewritten in 3 of 3 | accepted in 3 of 3 |
| Business facts asked | 0 of 3 | 3 of 3 |
| Venue | replaced in 3 of 3 | asked in 3 of 3 |
| Governing law | changed with the venue in 3 of 3 | changed in 3 of 3, with its own comment and row |
| Whole clauses not word for word | 1 | 0 |

Three more made-up drafts, final text: courts named but no law (only the law sentence is added), an unrelated law with non-exclusive courts
(the law is changed), and no home state shown (a question, no change). Perpetual obligations get a comment, as the standard asks.

The model varies from run to run, and six documents are a small sample. The line on an acceptable venue was
tightened after these runs; only the second extra draft was run again with it.

## Two readings of the standard, for its owner to confirm

- Non-exclusive jurisdiction, the second alternative in the governing-law Fallback, excuses only the courts, never an unrelated law.
- A Representatives clause that binds them but is silent on responsibility meets the Fallback and is accepted, by the owner's decision
  of 2026-12-31: a Fallback excuses what a clause leaves out. The Prohibited line "No responsibility for Representatives" then
  applies only to a clause that says so.

## Who must change something

Nobody. An environment gets the new text only when its two action rows are seeded again. On dev that needs the owner's go.

## Question, not part of this change

The contracts prompt forbids naming the fallback in a comment, because the other party may read the comments. The NDA rule list has
no such rule, and the skill's comment library has an example that names it. Should the list get that rule for both editions?
