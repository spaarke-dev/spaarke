# Task 013: choices and additions

Placement: in the BFF, for the reasons in `design.md` §9. No endpoint, no background work, no new package. One new registration, `SystemAlertRecipients`.

## Choices where the task left room

| Choice | Alternative | Why |
|---|---|---|
| `TellEachAsync` takes the send as a parameter and makes the three checks itself | Return a list of allowed people | The checks run right before each message and cannot be skipped by a caller. Task 021 (e-mail) uses the same method |
| Up to 8 people at the same time | One after another | With 50 members, one after another can need more than 30 seconds, and one slow answer would delay everybody after it |
| The access probe is taken from a new scope per question | Hold it in the service | It is a typed HTTP client; a singleton must not keep one |
| Of a fault in a check only the type is logged | Log the exception | The text of a fault can hold a name (NFR-01). A bell that fails is also logged by `NotificationService`, as for every other bell, with the exception |
| A setting that is not an id stops the start; an empty one means "no group" | Ignore it with a warning | The same as `Enabled` |
| High priority for Critical, Normal otherwise; category `error` | One priority | The bell shows the matching symbol |

## For the review by uac-r2 (task 017)

The entry for `SystemAlertRecipients.cs` in `NoticeGroupGrantsNothingGuardTests.AllowedFiles`. The file reads the group and writes nothing to it; the write scan of that guard covers it.

## Tests beyond the acceptance criteria

- A person whose check never answers: the others get the bell, the call ends at 30 seconds and a late answer sends nothing (NFR-02). Proved by removing the check before the send: the test fails.
- The note of the row is neither read nor copied (a constraint of the task).
- The checks are asked again in the next opening (FR-14, "not cached").
- An hourly job rings at the second failure: the service uses the rule's answer.

## Publish size

Release publish, zipped with .NET `ZipFile` (Optimal), both built on 2026-12-26: master `5d2bb252cb` 45.572 MB, this branch 45.587 MB, change +0.015 MB (all of step 1 so far). No new package; no vulnerable package.
