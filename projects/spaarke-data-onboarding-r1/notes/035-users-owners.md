# Task 035: users and owners (design; wins over the POML)

> Status: written 2026-12-26. Part A and the route of section 8 are built; Part B is not. Part B changes who owns a row, so uac-r2 agrees first.

## 1. What is settled elsewhere

- **The owner:** the BFF's owner-answers route decides it (`015-slice-4e-design.md` §2, §9, §13-§15; on master). The POML's first escalation does not
  fire and its route constraint is done. No `OwnershipAssignment` with rules of its own, and no second parity test: `OwnerAnswersDecisionTests` has it.
- **The staged BFF passes (B1, B2, B4):** task 037, whose POML holds the same constraint.
- **Created-by-person:** never loaded from the map (uac-r2, 4e §13.2).
- **Server-owned columns:** the loader refuses a column its table's descriptor lacks. No second list. A test pins that no shipped descriptor holds
  one of them, `overriddencreatedon` included, and that a rule for `ownerid` fails with its line.

## 2. Part A: the format

- `users.map` kinds:
  - `systemuser` with `upn`.
  - `contact` with `sourceKey`: one text, or the list of values that `source_key` was given. The job computes the key, so nobody writes a hash.
  - `departed`, with an optional `sourceKey`. The author says who left; the job never infers it. Policy `contact` requires the `sourceKey` (load error
    with its line). Policy `placeholder` gives the placeholder.
- User names are compared without regard to case. Refused: an empty name, white space around a name, two names that differ in case only.
- `users.defaultPersonField` goes: it names no source column, so nothing can fill it, and `user_ref` states the same openly. The planner's line for it goes too.
- New: `users.creators`, by entity: the source column with the record's creator. Only the owner question uses it (section 4).

## 3. Part A: `user_ref(column)`

- Every person lookup of the shipped descriptors targets `contact`; none targets `systemuser`. The loader refuses `user_ref` on anything but a lookup to
  `contact`, and without a `users` section. Task 021's role needs no AppendTo on `systemuser`.
- A user becomes the contact in `systemuser.sprk_primarycontact`, the link the BFF reads. Never a match by name or email.
- Result: blank gives null; a user gives the contact's id (`Guid`); a contact gives its stored source key (text). In a lookup column a text is a
  parent key: 034 checks it as it checks any parent (in the batch or in Dataverse), 037 binds it by key.
- `UsersMapResolver.PrepareAsync` (section 8) learns who all users of the map are before the first row. Each user gets an outcome; a row that uses a
  bad one fails with its code: `user-unmapped`, or the code of section 8's table. `user-disabled` means the author marks the person departed.
- Counts per source user and code, written as the code lists' counts are (`CodeListCounts`), in a report section that blocks. Logs hold counts and codes only.

**Open after the build**

- **For 034:** a staged row holds no `Guid` (`StagingRowCodec` takes text, numbers and booleans), and `user_ref` gives a user's contact as a `Guid`
  and another contact's key as text. 034 keeps the two apart when it stages mapped rows. `UsersMapResolver.PrepareAsync` comes before the first row,
  and `UserMapCounts.WriteAsync` after the last. The report's counts per access-giving column (section 7) are 034's: the client reads answers only,
  not `conferringColumns`.

## 4. Part A: the owner client

- `CreatorOf(source value)`: the `systemuser` id of a mapped user who passes the checks on the user, else none with a reason (`creator-blank`,
  `user-unmapped`, `creator-departed`, `creator-contact`, `creator-placeholder`, or the user's code). A problem of the user's contact does not take
  the creator away. A departed person, a contact and the placeholder are none: an owner is never guessed from a placeholder.
- `OwnerAnswersClient.AskAsync(batchId, questions, use, ct)`: distinct questions, at most 200 a call, token of the job's identity, response read with
  `OwnerAnswersContract` only. A failed or timed-out call, after its retries, leaves its questions `Undecided`. Never a default owner.
- An answer for `Write` counts only when given while Loading; the contract does that, the client adds no rule.
- Settings `Onboarding__Bff__BaseUrl` and `Onboarding__Bff__Scope`; without them the client throws when first used, not at start. Task 022 sets them.
- **Limit for 034:** before the load a parent of the same batch has no id, so its rows cannot be asked about. The preview asks about rows with no parent or an
  existing one, and counts the others under the answer of the batch parent they hang from.

## 5. Part B: the fallback team (owner approved the idea 2026-12-11, A2)

- A lookup to `team` on `sprk_importbatch`, server-written, secured as `sprk_loadedby` is. The route reads it with the batch, never from the request.
- Used only where the answer would be "no owner source" or "acting user refused". The answer says that it is the fallback, and the report counts it.
- The team must be an owner team inside the customer's unit and in no reserved unit; otherwise the refusal stands.
- Needs uac-r2's agreement (two passes), and the owner's go for the DEV column.
- Until it exists those rows are refused, counted and shown before the approval.

## 6. Questions to uac-r2

1. Is `systemuser.sprk_primarycontact` the right link for a person field that can give access, and may the loading identity read it?
2. Section 4: a departed or placeholder creator gives no acting user.
3. Section 5 as a whole.

## 7. uac-r2's conditions (2026-12-26; they win over sections 3 to 5)

**Person fields: agreed.**
- The link is read through the existing reader profile only. The read is proven before the first use; unproven stops the run. `-Verify` checks it.
- The user: one by UPN, enabled, a person, inside the customer's business units. Read again when the load starts.
- The contact: active and linked from exactly one user. A `departed` or `contact` entry whose contact is linked to an enabled user is an error.
- Before the approval the report counts, per access-giving column (`conferringColumns`), the rows that name a person, users and contacts apart. No list: "not known", and it blocks (034).
- Update rows keep the 4d-4 rules. No UPN, name or contact id in logs; the report may name the source user.

**Creator: agreed.** Rows without an acting user are counted by reason (departed, contact, placeholder, unmapped).

**Fallback team: agreed in principle; own PR, two passes and uac-r2's read.**
- Only for a row that names no parent and no pair, on "no owner source" or "acting user refused". Never for a fault, an unresolved parent, Secure, a pair that disagrees or an unreadable person.
- Chosen while Staged by a batch approver through a BFF route, in the approved fields: a later change voids the approval.
- Checked on every call: owner team, enabled unit inside the customer's unit, no reserved unit, not the Secure owner team. An unfinished check is a fault.
- Shown before the approval: the team, how many people are in it, rows per table and reason, "acting user refused" apart.
- The answer has its own marker, and the loader accepts only markers it knows. The column is secured as `sprk_loadedby` is and is in `-Verify`; empty counts only with the read proven.
- No team: the refusal stands. The DEV column waits for the owner's go, asked by uac-r2 with the merged SHA and the dry-run list.

## 8. The BFF resolves the people (uac-r2, 2026-12-26; wins over sections 3, 4 and 7 where they differ)

The job reads no `systemuser` and no contact for the map. It asks `POST /api/onboarding/batches/{batchId}/person-answers`, and the BFF answers by its own rules.
The migration role is not widened and the loading identity needs no read of the secured link.

**The gate** is that of owner-answers, the same code and not a copy: app-only token, the same app role, one enabled application user, batch status and
loader, the one 404, the 503 with the owner route's code (`ONBOARDING_OWNER_ANSWERS_UNAVAILABLE`). Read only, no-store, bounded in entries and body size, the
same rate limit.

**The question:** an entry has an id of its own and exactly one of `upn` or `sourceKey` (the contact's stored key; the source system is the batch's, read by the
BFF). At most 200 entries a call. A malformed call is refused whole. A name is at most 256 characters, without control characters or white space around it: the
loader drops the white space and refuses the others with their line.

**The answer per entry:** its id, a state (`resolved`, `refused`, `undecided`), and by state the members of the table. Never a name or a UPN.

| Entry | State or code | When |
|---|---|---|
| `upn` | contact and user id | One enabled person inside the customer's units, whose linked contact is active, is bound to nobody or to him, and belongs to nobody else |
| `upn` | `user-not-usable` | No such user, more than one, no person (an application, support, non-interactive or delegated-admin user), or outside the customer's units: one code for all, and nothing more is told |
| `upn` | `user-disabled` | A disabled person inside the customer's units |
| `upn` | `user-without-contact` | No linked contact. The user id is still given: the person may be a creator |
| `upn` | `user-contact-shared` | Another user is linked to the contact, or the contact is bound to another user. The user id is still given |
| `upn` | `user-contact-inactive` | The contact is inactive. The user id is still given |
| `upn` | `user-contact-differs` | The contact is bound, and to no user; or a second contact is bound to this user. The user id is still given |
| `sourceKey` | contact id | One active contact of the batch's source system with this key, linked and bound to no enabled user |
| `sourceKey` | `contact-not-found` | None yet: the batch may still create it. Not an error of the map; 034's parent check decides |
| `sourceKey` | `contact-linked` | An enabled user, one or several, is linked to it, or it is bound to one |
| `sourceKey` | `contact-inactive` | Inactive |
| either | `undecided`, with a cause | Something it needs is not known. Never "not usable", never "without contact" |

- The table is in the order of the questions, so a code tells no more than the table. By name: found once, a person, inside the units, enabled, then the
  contact: none, another user's, inactive, different. By key: found, an enabled user's, active.
- "Another user" and "linked" count every user: disabled ones and every business unit. For `contact-linked` only an enabled one counts.
- **A person** is a user with access mode 0 to 2 and no application id: `InternalShareEndpoints.IsPerson`, shared with the share route and not copied. It is
  asked before anything else is told of the user.

**Bound to a user.** A contact's binding is its plane, its object id and, on the home directory's plane, its directory. The rows are judged by the pure functions
of `Infrastructure/ExternalAccess` (`ContactBindingDecision.ReadBinding`, `DecideHomeLink`, `MatchHomeContact` and their row types).

| Plane of the contact | Bound to the user who has |
|---|---|
| WorkforceHome | the same pair of home directory and object id (`sprk_hometenantid`, `sprk_homeobjectid`), never the object id alone |
| Workforce, External | the object id as `azureactivedirectoryobjectid` |
| none given | the object id as `azureactivedirectoryobjectid`. When no user has it: undecided (`record-incomplete`), because it may be a home binding whose plane was lost |

- A second contact that carries the object id of the user's home pair without a plane, or on the home plane without a directory, is undecided as well.
- Half a home pair, or one that is no id, is not a pair and not none: undecided. So is a contact on the home plane whose object id stands in a pair without a directory.

**Reads are sets, complete or undecided.** One `In` read per question, every page to its end; a page that fails, or more pages than the cap, is a failed
read and never a shorter answer. Never one call per entry, never the key mirrors. Each entry needs only its own reads: the others stand.

**Secured columns are proven per call** with `SecuredColumnReadProof`, because an empty column that is not readable looks like "none":
`systemuser.sprk_primarycontact`, `sprk_hometenantid`, `sprk_homeobjectid`; `contact.sprk_externalobjectid`, `sprk_identityplane`, `sprk_externaltenantid`,
`sprk_externalaccessremovedon`. A proven Read on each is a requirement per environment. The runbook is the customer deployment guide, and the `-Verify` of
`Set-ContactIdentityBindingSchema.ps1`, `Set-WorkforceHomeIdentitySchema.ps1` and `Set-ExternalAccessContactSecuritySchema.ps1` checks them.
- The home pair not proven: every name with a linked contact is undecided (a second contact may hold the user's pair), and every key whose contact is on
  the home plane.
- The home columns missing in the environment, which is told apart from "not proven": no user has a pair, a contact on the home plane is undecided
  (`configuration`), and all others go on. These columns are in reads of their own.

**An undecided answer has one of four causes:**

| Cause | When | What to do |
|---|---|---|
| `read-failed` | A read or a proof failed | Run again. When it comes back, the BFF log names the read and its fault |
| `read-unproven` | A secured column is not proven readable | Grant the BFF's user Read on it |
| `configuration` | The customer's unit is not configured, the batch has no usable source system, or a home column is missing | Repair the setting or the schema |
| `record-incomplete` | A state, unit or access mode is not given; two contacts with one key; a binding without what its plane needs | Repair the record |

A missing or unknown cause reads as undecided. The BFF logs a count per cause.

**`externalAccessRemoved`** stands on a resolved answer: true or false; left out when it is not known (not proven, or the read failed). It refuses nothing. The
report counts true and not known on lines of their own (034).

**Logs** hold counts, codes and fault types only, on both sides.

**The shared contract** (`PersonAnswersContract`, beside `OwnerAnswersContract`) has the one reading of the response, with the same `Write` / `Preview` rule.

**The job.** `UsersMapResolver.PrepareAsync(definition, batchId, use, ct)` asks for the whole map. `user_ref` and `CreatorOf` work as in sections 3 and 4.
- One undecided entry: no outcome is kept and the stage stops with `ONBOARDING_USERS_UNDECIDED`. Before it stops it writes the undecided entries, each with its
  cause, to the staging table of `UserMapCounts`. The report section `unresolvedUsers` lists them by cause and blocks the batch. `departedPolicy` is the line of
  the placeholder account; `cause-unknown` is an entry without an answer or a known cause. The next run that maps its rows replaces them.
- The log line says "run the stage again" only when every cause is `read-failed`. When the rest is `cause-unknown` it points to the log line of the failed call (a missing
  app role ends there); else to the section.
- A departed person under policy `placeholder` gets the placeholder unless the entry's own contact is `contact-linked`. A `contact` entry gives the key, resolved
  or not found, so the row binds it as any parent.

**Lookups filled by a relationship** (`MappingDefinitionLoader`; every refusal has its line, the target comes from the table descriptor)

| The lookup | `parent_key` | `matchOn` |
|---|---|---|
| points at a table that holds people | yes | refused: nobody is found by a name, an email or another column |
| points at `systemuser` or `team` | refused | refused; the text points to the section `users`. A code list with such a target is refused as well |
| is an access-giving column (`RecordColumnSets.AccessConferringColumns`, the one shared list) | yes | refused, whatever it points at |
| any other | yes | yes |

- A descriptor states one target per lookup. A second one cannot be written: an unknown member or a list stops the job at start, and customer or owner
  columns are no lookups there. The test of the descriptors against the solution source fails when a column has several targets.
- Under `fields` a lookup to a table the job loads takes `user_ref` only, and only when it points at a person. A copied text fills none.
- 034 and 037 ask the route, by source key, about every contact a `parent_key` rule puts in an access-giving column, as about `sourceKey` entries.

**At the load (037):** asked again while Loading. An answer that differs from the approved one stops the load. Asked once more after the contact step and before any
table that names people, for every `sourceKey` entry, contacts created by the batch included; a hit stops the load there with its reason.
**In the report (034):** the dedupe targets of contact rows that an entry names are asked about too.

**Component justification (CLAUDE.md §11).** Existing: the owner-answers route, the BFF's user and contact rules, and `ContactUserRepresentation`. Extension:
owner-answers answers for rows and knows no UPN; `ContactUserRepresentation` tells whom a contact represents, and there a user linked to another contact and an
inactive contact do not count, while here both do; the rules need sight of every user, which the job must not have. Without it: every map with a user in it is refused.

**Pull requests:** 1. Part A with this route: two Opus passes and uac-r2's read. 2. The fallback team (section 5, conditions in section 7).
