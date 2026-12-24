# Task 026: NDA review rules, skill text against server prompts

Read on master `3ebc5a3fdb` (2026-12-24). No evaluation answer key was opened.

- Skill text: `spaarke-nda-review/SKILL.md` steps 4 and 5, its `references/comment-library.md`, and the shared `guardrails.md` and `standards-protocol.md`.
- Server prompts: `agreement-edit-plan.action.json`, `agreement-edit-replan.action.json` and their seed rows.
- `spaarke-review-method.md` is left out: it is a chat review that makes no edits, for the Word agent, and most of the edit rules cannot apply to it.
- Draft list: `src/accelerators/core/shared-references/nda-review-rules.md` (20 rules). Check: `tests/Spaarke.ArchTests/D7ReviewRuleListGuardTests.cs`.

## Agreed state

18 rules are stated by both editions. Two are known gaps in the server prompt and are the only baseline entries: the fallback rule and
house positions (owner decision C2, open).

## Differences nobody had recorded

These are not on the list and not in the baseline. The task says to stop and report them; the owners decide each one before merge.

| # | Subject | Skill (standalone) | Server prompt | Effect | Proposal |
|---|---|---|---|---|---|
| 1 | Topics whose model language is `n/a` (4 of 24 in Mutual v1.3: one-sided carve-outs, residuals, non-solicit, housekeeping) | Says nothing about `n/a`. "When a topic has no model language, the comment says the wording was drafted", and `playbook_parse.py --check-plan` skips these topics ("drafted wording is allowed") | "never insert a clause for it" | The skill may draft a clause where the standard gives none by design; the server may not | Skill states the server's rule. The coordination map already lists it as an RC1 skill rule, but the text does not have it |
| 2 | Changing the state in the governing-law clause | Only when the "If missing" line directs it | Whenever the draft names a different U.S. state | The server can keep a counterparty's state in a replaced clause where the skill would restore the standard's | Content owners choose; both texts then say the same |
| 3 | Wording that is already in the clause | "Do not re-insert wording that is already in the clause: add only what is missing" | Not stated | The server may repeat a sentence the draft already has | Add to the prompt |
| 4 | Drafted wording | The comment says that the wording was drafted | Not stated | The attorney cannot tell the server's own wording from the standard's | Add to the prompt |
| 5 | Business confirmations (dates, names, venue) | A comment-only entry asks for confirmation | Not asked for | The server's review leaves them out | Content owners choose |

Number 5 is a separate bullet in the skill, so the list carries it under "one side only", marked `undecided`. Numbers 1 to 4 sit inside
parts that also state a shared rule, so the check cannot see them until the list has a rule for each.

## Limits of the check

It compares words, not meaning. A sentence added to a part that already states a listed rule is not noticed, and numbers 1 to 4 are
examples. A new paragraph, bullet or prompt constraint is noticed.

## Before merge

1. intake-pipeline-r1 agrees the list and the prompt side; spaarke-legal-ai-accelerator-r1 agrees the list, its path and the skill side.
2. Each difference above gets a decision: a rule on the list, or a "one side only" line with its reason.
3. Prompt changes land in intake's own PR (Action re-seed on dev and an output check), skill changes in the accelerator's.
