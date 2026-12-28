# Task 026: NDA review rules, skill text against server prompts

Read on master `3ebc5a3fdb` (2026-12-24). No evaluation answer key was opened.

- Skill text: `spaarke-nda-review/SKILL.md` steps 4 and 5, its `references/comment-library.md`, and the shared `guardrails.md` and `standards-protocol.md`.
- Server prompts: `agreement-edit-plan.action.json`, `agreement-edit-replan.action.json` and their seed rows.
- `spaarke-review-method.md` is left out: it is a chat review that makes no edits, for the Word agent, and most of the edit rules cannot apply to it.
- Draft list: `src/accelerators/core/shared-references/nda-review-rules.md` (21 rules). Check: `tests/Spaarke.ArchTests/D7ReviewRuleListGuardTests.cs`.

## Agreed state

17 rules are stated by both editions. Three are baseline entries on the server side: the fallback rule (the prompt states something else)
and house positions (intake r2 scope); and the re-plan prompt's missing "no outside authority" wording, which intake adds.

The 21st rule, `nda.review.governing-law-state`, is an owner decision (2026-12-25, given in intake's session and relayed by it: "use home
state only, as recommended"). No text states it yet, so the skill and both prompts have a baseline entry until their owners correct them.

Owner decision C2 is made (2026-12-25, in this project's session: "yes, accept clauses that already meet the fallback"). The server leaves
such a clause alone, as the skill does. The rule was already worded that way; the baseline entry stays until intake corrects the prompt.

## Differences nobody had recorded

These are not on the list and not in the baseline. The task says to stop and report them; the owners decide each one before merge.

| # | Subject | Skill (standalone) | Server prompt | Effect | Proposal |
|---|---|---|---|---|---|
| 1 | Topics whose model language is `n/a` (4 of 24 in Mutual v1.3: one-sided carve-outs, residuals, non-solicit, housekeeping) | Says nothing about `n/a`. "When a topic has no model language, the comment says the wording was drafted", and `playbook_parse.py --check-plan` skips these topics ("drafted wording is allowed") | "never insert a clause for it" | The skill may draft a clause where the standard gives none by design; the server may not | Skill states the server's rule. The coordination map already lists it as an RC1 skill rule, but the text does not have it |
| 2 | Changing the state in the governing-law clause | Only when the "If missing" line directs it | Whenever the draft names a different U.S. state | The server can keep a counterparty's state in a replaced clause where the skill would restore the standard's | Decided 2026-12-25: a party's home state only |
| 3 | Wording that is already in the clause | "Do not re-insert wording that is already in the clause: add only what is missing" | Not stated | The server may repeat a sentence the draft already has | Add to the prompt |
| 4 | Drafted wording | The comment says that the wording was drafted | Not stated | The attorney cannot tell the server's own wording from the standard's | Add to the prompt |
| 5 | Business confirmations (dates, names, venue) | A comment-only entry asks for confirmation | Not asked for | The server's review leaves them out | Content owners choose |

Number 5 is a separate bullet in the skill, so the list carries it under "one side only", marked `undecided`. Numbers 1 to 4 sit inside
parts that also state a shared rule, so the check cannot see them until the list has a rule for each.

## Intake's answer (2026-12-24, prompt side only)

Intake agrees the list with two corrections, both applied: the fallback rule is a conflict, not a gap, and "gives no legal advice" does
not state the no-outside-authority rule. It may merge with the prompt side as baseline entries. Its prompt PR follows the owner's NDA test.
The accelerator's answer is below.

| Difference | Intake's view |
|---|---|
| `n/a` topics never get an inserted clause | Supports it for the skill. A customer playbook that merely has no model language is a different case and keeps the drafting rule |
| State in governing law | Shared, and both texts are wrong: "Replace the Model language's state only with a party's home state, and only where the topic's Preferred or If missing line calls for it." **Decided by the owner, 2026-12-25**; now a rule on the list |
| Wording already in the clause | Shared: "Leave out Model language sentences the clause already states." |
| Drafted wording | Shared, narrowed: the comment says so when an edit writes new words for a topic without model language |
| Business confirmations | Shared; the list comes from the standard's `nda.housekeeping`. Venue belongs to `nda.governing-law-venue` |

Intake saw a few lines of the nda-01 expectations by accident, so someone else judges the nda-01 output check for its prompt PR.
This project's session saw one line of the same file in a search on 2026-12-25 (the governing-law line), so it does not judge that check
either. The state rule is the owner's own decision and was already worded before that.

## The accelerator's answer (2026-12-27, skill side)

The accelerator agrees the list and the skill side, with one wording change, applied: the fallback rule now names the skill's exception
for the Aggressive approach (`SKILL.md` step 4). The server has no such setting, so the owner's decision C2 stands for the prompts.
It confirmed all 21 skill quotes. Differences 1, 3, 4 and 5 above are now rules on the list (25 rules), each with a baseline entry where a
text does not state it yet. Its optional wording for the governing-law state rule was not taken: the owner's wording stays, and "only
where the line calls for it" already covers the one-sided standards, which name whose home state.

Three skill corrections follow in the accelerator's own pull request, and this merge does not wait for them: the governing-law state
rule, no inserted clause for topics that have none by design, and business confirmations that also cover notice details and
signatory authority. The owner decides there whether they go in before or after the RC1 install test.

## Limits of the check

It compares words, not meaning. A sentence added to a part that already states a listed rule is not noticed, and numbers 1 to 4 are
examples. A new paragraph, bullet or prompt constraint is noticed.

## Before merge

1. intake-pipeline-r1 agrees the list and the prompt side; spaarke-legal-ai-accelerator-r1 agrees the list, its path and the skill side.
2. Each difference above gets a decision: a rule on the list, or a "one side only" line with its reason.
3. Prompt changes land in intake's own PR (Action re-seed on dev and an output check), skill changes in the accelerator's.
