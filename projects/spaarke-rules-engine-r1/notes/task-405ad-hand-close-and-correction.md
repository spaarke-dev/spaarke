# Task 405ad: a renewal closed by hand, and its correction

Status: first part built (slices 1, 2a, 2b, 2c and 3). Nothing of it can be reached yet: the gateway says that it does not take these raises, and no released rule or catalog uses the new members. Slices 4 to 7 follow together with IP's routes.

## What the first part does

| Slice | What |
|---|---|
| 1 | The plan of a right starts after the highest of the last recorded period, the parent's paid one where the rule counts it, and the last period that is not payable. The fact is optional; left out, there is none. The inputs fingerprint has one line for it, only when there is one. Planner number 4 |
| 2a | `match.trigger` of a next-fee rule may be a list of two or more Action types. Every reader of a trigger reads the list. An answer of the rules store keeps `trigger` and adds `triggers` |
| 2b | A renewal Task type may name a `notPayableAction`. It is a completion Action. An Action on the outcome Not applicable stays refused, and the message names the new member |
| 2c | Six next-fee rules at version 2 answer the Not payable Action too, with golden cases. Not released |
| 3 | The intake takes a period that a person closed: Not payable, or Paid by another channel |

## The intake of a period that a person closed

- The outcome comes from the renewal's own row, never from the raise.
- Not payable closes the period's open engine Tasks as Not applicable and records the Task type's Not payable Action. Paid by another channel closes them as Completed and records the paid Action. Both Actions are dated by the row's due date.
- The key is IP's own raise key with the Decision Record, so the same request again records nothing twice.
- A period without any engine row, and without a rule key on its renewal, is answered `period_never_raised`. Any doubt is `no_period_claim`.
- A missing due date is answered (`due_date_missing`) before `period_never_raised`.
- A Task whose own Action is about another right, or about none, stays open and is counted.
- A Task already closed as Completed keeps the answer "already paid" when the period is paid by another channel.

## For a release

- A release with a list of triggers or a `notPayableAction` is published in an environment only when every instance there runs a build with slices 2a and 2b, and the rules browser that reads `triggers` is live. After that a rollback goes only to such a build.
- `analyze` is a required step of every release: the checks of these members (SA107, SA132) run there.
- The codes US.PAT.MAINT.FEE.NOT_PAYABLE, US.TM.RENEWAL.NOT_PAYABLE and US.TM.S71.TENTH_YEAR.NOT_PAYABLE are proposals; the rules administrator confirms them and the six rules at the release.
- Planner number 4 stands for all slices of this task until a build with it is deployed; a later change of the plan takes 5.

## Until IP's contract 1.10.0

The facts do not say which period was last not payable. A right with such a renewal therefore does not agree with its facts, and its calculation is tried again and then shown to a person. No code writes that outcome before the contract is in the same build.

## Checks of the first part

- Complete run on the head that landed: 0 failed. ArchTests 4,614; `Sprk.Bff.Api.Tests` 82,681 (49 skipped); `Spaarke.Rules.Tests` 3,333, `Rules.Cli` 233, `Rules.Migration` 276, `Core` 64, `Scheduling` 90; `Spe.Integration.Tests` 450 (19 skipped) and `Sprk.Bff.Api.IntegrationTests` 424, both without the live tests and `DataverseRecordShareRoundTripTests`.
- Rules browser: 50 tests, type check and lint, clean.
- Publish size: 46,200,212 bytes (zip, linux-x64), 11,453 more than before this part. No package was added.
- Nothing ran against a live environment.

rework: none task 405ad
