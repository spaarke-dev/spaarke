# Task 035: users and owners (design; wins over the POML)

> Status: written 2026-12-26. Part A (the job only) is built; Part B is not. Part B changes who owns a row, so uac-r2 agrees first.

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
- `UsersMapResolver.PrepareAsync(definition, ct)` reads all users of the map in sets before the first row. Each user gets an outcome; a row that uses a
  bad one fails with its code: `user-unmapped`, `user-not-found`, `user-ambiguous`, `user-disabled` (the author marks the person departed),
  `user-without-contact`.
- Counts per source user and code, written as the code lists' counts are (`CodeListCounts`), in a report section that blocks. Logs hold counts and codes only.
- With section 7, also: `user-application`, `user-outside-units`, `user-contact-inactive`, `user-contact-shared`, `user-contact-linked`. The run
  stops with `ONBOARDING_USER_LINK_UNREADABLE` when the read of the link is not proven.

**Open after the build**

- **The unit rule.** The route's rule (`OwnerAnswersService.IsInCustomerUnitAsync`, `RestrictedContentOwnerTeam.CustomerTopBusinessUnitAsync`, the
  setting `ExternalAccess:CustomerBusinessUnitId`) is in the BFF. `ICustomerUnitRule` is the job's seam; its registered default stops the run with
  `ONBOARDING_USER_UNIT_RULE_MISSING`. The rule moves to the shared library and the job gets the customer's unit as a setting before a map that names a
  user can run.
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
