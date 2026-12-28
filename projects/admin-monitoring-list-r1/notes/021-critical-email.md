# Task 021: choices and deviations

Placement: in the BFF, for the reasons in `design.md` §9. No endpoint, no background work, no new package, no new setting and no new registration.

## Choices

| Choice | Alternative | Why |
|---|---|---|
| The mail starts inside the one call of `SystemAlertRecipients.TellEachAsync`, after that person's bell | A second round over the group | The checks run once and decide for both |
| "Bells first" holds per person: a mail starts after that person's bell and takes no bell's place | All bells, then all mails | One check that never answers would otherwise use up the time of every mail |
| A failed bell does not stop that person's mail | No mail then | The person was allowed; the mail is a second way to the same person |
| At most 4 mails at the same time | 8, as for the bells | Graph takes four requests at once per app and mailbox |
| Address: `systemuser.internalemailaddress`, only when its domain is that of the sign-in name (`domainname`) | Use it without a condition; use the sign-in name as address | The product already uses this column as a user's address. The condition keeps an alert inside the organization's own mail domain. Otherwise: bell only and one log line (`no-address` or `other-domain`) |
| Default sender mailbox (`FromMailbox` empty) | A mailbox of its own | Exists on every environment |
| The `SystemMail` option, with the same text as stored body | A normal send | No AI indexing or triage, no copy in Sent Items, no message id lookup. The option was made for mails with a secret; there is none here |
| `IsInternalOnly` | The default | An alert is for administrators only |
| The link is `InquiryRecordFacts.AppLink` | A new helper | It gives the bell's path with `Dataverse:EnvironmentUrl` in front; a test compares the two. If that setting is not https, the mail has no link |
| `CommunicationService` is taken from a scope when a mail is due | In the constructor | It is a singleton, so both work; this way it cannot join a cycle with the job scheduler |

## What a sent mail leaves behind

One `sprk_communication`, one new `sprk_communicationthread` and up to two `sprk_communicationparticipant` rows. `SendAsync` has no option to leave them out. Nothing is archived to SharePoint Embedded. Each mail counts toward the sender mailbox's daily limit; at the limit the mail is refused and the bell still arrives.

## Tests

- No alert code is Critical and the list is closed, so the test makes its own code through `UnsafeAccessor`. The product code was not opened for it.
- Beyond the acceptance criteria: the texts, link and encoding (NFR-01); the stored record (choice above); no usable address (choice above); a failed bell (choice above); the shared time limit and slow mails (NFR-02).

## Deviations

- `SystemAlertOptions.cs`: only a comment changed.
- `SystemAlertBellTests`, `SystemAlertServiceTests`, `SystemAlertSweepJobTests`, `AlertingBackgroundJobStoreTests`: two new constructor arguments, no other change.
