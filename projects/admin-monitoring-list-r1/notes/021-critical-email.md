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
| For a guest the domain is the one at home, decoded by `SpaarkeGuestTokenValidator.HomeUpnOf`, which the guest token check also uses; a name that cannot be decoded gives no mail | The domain after `@`; a second decoder | `domainname` of a guest ends in the host's domain, which is not where the guest's mail is |
| No mail to a mailbox Spaarke reads (`read-by-spaarke`), found as the AP export does: the receive-enabled accounts and `MailboxKey` | Send it | Such a mail would come back in as an incoming communication, whose readers are not those of the list |
| The accounts are read once per alert, by the first mail that is due. If that fails: no mail for this alert, one log line, all bells | Read per person; send without the check | One read is enough, and it takes no bell's place |
| The mail ends with "Do not reply to this e-mail." | No such sentence | Nobody handles a reply |
| Default sender mailbox (`FromMailbox` empty) | A mailbox of its own | Exists on every environment |
| The `SystemMail` option without a stored body | A communication record per mail | The people who read communications are not the people who read the list (FR-18). `StoredBody` may now be null: then the send writes no record. Every other send is unchanged |
| A send without a stored body is refused when it has associations, attachments, a reply parent, inherited regarding fields, a thread or a private context | Ignore those fields | They need the record that is not written. Fields that only say how a record is stored (`IsInternalOnly`, `CreateThreadPrivate`) are not checked |
| The link is `InquiryRecordFacts.AppLink` | A new helper | It gives the bell's path with `Dataverse:EnvironmentUrl` in front; a test compares the two. If that setting is not https, the mail has no link |
| `CommunicationService` is taken from a scope when a mail is due | In the constructor | It is a singleton, so both work; this way it cannot join a cycle with the job scheduler |

## What a sent mail leaves behind

No record in Dataverse, no copy in Sent Items, nothing in SharePoint Embedded; only the log lines of the send. Each mail counts toward the sender mailbox's daily limit; mails sent at the same moment can be counted as fewer (the counter is best effort for every send). At the limit the mail is refused and the bell still arrives.

## Accepted limits

- An alias, a distribution list or a forwarding rule that leads to a mailbox Spaarke reads is not detected. The AP export has the same limit.
- The accounts come from the shared cache of `CommunicationAccountService`, so a change to them counts after at most 5 minutes.

## Tests

- No alert code is Critical and the list is closed, so the test makes its own code through `UnsafeAccessor`. The product code was not opened for it.
- Beyond the acceptance criteria: the texts, link and encoding (NFR-01); the stored record (choice above); no usable address (choice above); a failed bell (choice above); guests and mailboxes Spaarke reads (choices above); the shared time limit and slow mails (NFR-02).

## Deviations

- `CommunicationService.cs` and `SystemMailOptions.cs` changed after the review: the send without a record, and the refusal of what needs one.
- `SpaarkeGuestTokenValidator.cs`: the decoding of a guest name is now a method of its own; the token check is unchanged.
- `SystemAlertOptions.cs`: only a comment changed.
- `SystemAlertBellTests`, `SystemAlertServiceTests`, `SystemAlertSweepJobTests`, `AlertingBackgroundJobStoreTests`: two new constructor arguments, no other change.
