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
loader, the one 404. Read only, no-store, bounded in entries and body size, the same rate limit.

**The question:** an entry has an id of its own and exactly one of `upn` or `sourceKey` (the contact's stored key; the source system is the batch's, read by the
BFF). At most 200 entries a call. A malformed call is refused whole.

**The answer per entry:** its id, a state, and by state the contact id, the user id or a code. Never a name or a UPN.

| Entry | State or code | When |
|---|---|---|
| `upn` | contact and user id | One enabled person inside the customer's units, whose linked contact is active and belongs to nobody else |
| `upn` | `user-not-usable` | No such user, more than one, an application user, or outside the customer's units: one code for all four |
| `upn` | `user-disabled` | Disabled, and inside the customer's units |
| `upn` | `user-without-contact` | No linked contact. The user id is still given: the person may be a creator |
| `upn` | `user-contact-shared`, `user-contact-inactive`, `user-contact-differs` | Another user has the contact; it is inactive; link and object-id binding name different contacts. The user id is still given |
| `sourceKey` | contact id | One active contact of the batch's source system with this key, linked to no enabled user |
| `sourceKey` | `contact-not-found` | None yet: the batch may still create it. Not an error of the map; 034's parent check decides |
| `sourceKey` | `contact-linked` | An enabled user is linked to it, or bound by `sprk_externalobjectid` |
| `sourceKey` | `contact-inactive` | Inactive |
| either | `undecided` | Anything it needs could not be read, the proof of the secured link included. Never "not usable", never "without contact" |

- "Belongs to nobody else" and "linked" count every user: disabled ones and every business unit. For `contact-linked` only an enabled user counts.
- The read of the secured link is proven per call.
- Logs hold counts and codes only.
- The shared contract (`PersonAnswersContract`, beside `OwnerAnswersContract`) has the one reading of the response, with the same `Write` / `Preview` rule.

**The job.** `UsersMapResolver.PrepareAsync(definition, batchId, use, ct)` asks for the whole map. `undecided` for any entry: no outcome is kept and the
stage stops with a code, to be run again. `user_ref` and `CreatorOf` work as in sections 3 and 4. `ICustomerUnitRule`, the job's column read proof and its
user reads go.

**As built**
- One reading order per entry, so a code tells no more than the table. By name: found once, a person, inside the units, enabled, then the contact: none,
  another user's, inactive, different. By key: found, an enabled user's, active.
- "Another user has the contact" also holds when the contact is bound to that user's object id. A link to a contact that is bound to an object id of
  nobody, or a second contact bound to the user's object id, is `user-contact-differs`.
- The read of the contact's binding (`sprk_externalobjectid`, `sprk_identityplane`) is proven per call as the link is: an empty binding would else
  read as "bound to nobody". What needs neither (not usable, disabled, not found) is still told.
- Undecided too: two contacts with one key, a batch without a usable source system, a state or unit the row does not give, a user's unit that cannot
  be told, and the customer's unit not configured.
- A name is at most 256 characters, without control characters or white space around it. The loader drops the white space and refuses the others with
  their line, because the route refuses the whole call for one of them.
- The job stops with `ONBOARDING_USERS_UNDECIDED`. A departed person under policy `placeholder` gets the placeholder unless the entry's own contact is
  `contact-linked`. A `contact` entry gives the key, resolved or not found, so the row binds it as any parent.
- The 503 is the gate's and has the owner route's code (`ONBOARDING_OWNER_ANSWERS_UNAVAILABLE`).

**The home directory's binding and what the first review changed (2026-12-26; wins over "As built" and the table)**

uac-r2 decided that the binding counts for "belongs to an enabled user" and for "another user has the contact", by the rules of
`Infrastructure/ExternalAccess`. The review showed how they fit a call of 200 entries:
- **The rules are reused, the reads are sets.** The pure functions judge the rows (`ContactBindingDecision.ReadBinding`, `DecideHomeLink`,
  `MatchHomeContact` and their row types); the rows come from `In` reads as the service's others do. Never the key mirrors, never one call per entry.
- **WorkforceHome:** the key is the pair of home directory and object id, never the object id alone.
- **Every other plane** compares the object id with `azureactivedirectoryobjectid`, as before: a contact without a plane, or on the External plane, that
  holds a user's object id stays `contact-linked` by key, and `user-contact-differs` by name when it is another's.
- **Proof:** `SecuredColumnReadProof`, per call, for `systemuser.sprk_hometenantid`, `systemuser.sprk_homeobjectid` and `contact.sprk_externaltenantid`.
  `ProbeHomeReadabilityAsync` is no proof and is not used. The user's pair has a read of its own.
- **Columns missing in the environment** (told apart from "not proven"): no user has a pair; a contact on that plane is undecided, all others go on.
  **Not proven:** every entry that needs a pair is undecided. A name needs it (a second contact may hold the user's pair); a key needs it when its
  contact is on that plane.
- **Outcomes:** pair and linked contact match: resolved. A second contact holds the user's pair: `user-contact-differs`. The contact's pair is another
  user's, disabled ones included: `user-contact-shared` with the user id. By key: an enabled holder, one or several: `contact-linked`; only disabled ones:
  as for the link; a holder whose state is not given, or a contact on the plane without a directory: undecided.
- **Only people:** a non-interactive, support or delegated-admin user is `user-not-usable`. The people part of `InternalShareEndpoints.ClassifyEligibility`
  (access mode 0 to 2, no application id) is shared, not copied. It is asked before anything else is told of the user; an access mode that is not given is undecided.
- **"External access removed"** refuses nothing. A resolved answer has the member `externalAccessRemoved`: true, false, or null for "not known" (read not
  proven). The report counts true and null on lines of their own (034).
- **An undecided answer has a cause**, one of `read-failed`, `read-unproven`, `configuration`, `record-incomplete`. The BFF logs a count per cause. The job
  still stops, and first writes per source user or contact entry the cause to the report's staging, as `UserMapCounts` does, so the operator knows which
  record to repair. An unknown or missing cause reads as undecided.

**Person lookups filled by a relationship** (`MappingDefinitionLoader`)
- `matchOn` is refused, with its line, on a lookup to a table that holds people: nobody is found by name or email.
- `parent_key` stays. 034 and 037 ask the route, by source key, about every contact such a rule puts in an access-giving column, as about `sourceKey` entries.

**Tests:** the same object id with another directory; the pair by name and by key; a masked pair; missing columns; a Workforce contact is not looked up by the
pair; a contact without a plane; the External plane; a support user; each cause in a log; the log double records the exception's text, proven by mutation.

**At the load (037):** asked again while Loading. An answer that differs from the approved one stops the load. Asked once more after the contact step and before any
table that names people, for every `sourceKey` entry, contacts created by the batch included; a hit stops the load there with its reason.
**In the report (034):** the dedupe targets of contact rows that an entry names are asked about too.

**Component justification (CLAUDE.md §11).** Existing: the owner-answers route and the BFF's user and contact rules. Extension: owner-answers answers for rows and knows no
UPN; the rules need sight of every user, which the job must not have. Without it: every map with a user in it is refused.

**Pull requests:** 1. Part A with this route: two Opus passes and uac-r2's read. 2. The fallback team (section 5, conditions in section 7).
