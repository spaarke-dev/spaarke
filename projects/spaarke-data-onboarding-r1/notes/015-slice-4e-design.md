# Slice 4e: the owner and Secure rules (design)

> **Status:** AGREED by uac-r2 2026-12-23 with the conditions of §13, which win over the text above them. Owner: "Start 4e". Facts read at f12c103ff2.
> Contract rows 5, 6 and 15; the binding conditions are in `coordination-log.md` (2026-12-23).

## 1. The conditions, and where each is met

| # | Condition | Met by |
|---|---|---|
| 1 | Which job removes a raised row's existing shares, and how soon | §7; the evidence goes to uac-r2 by message, for a ruling |
| 2 | Parents before children; a parent in the same chunk is refused | §6 (stricter: the same writer call) |
| 3 | A parent's level and stamps come from one read | §6 |
| 4 | Every Update that moves the filing is conditional on the judged row version | §5; the writer already sends every Update that way, a test pins it |
| 5 | Writer tests for the version and the conflict | Done, 255e818f16 |
| 6 | A second load never moves a record back that a person moved | §5 (this is the short shape uac-r2 asked for) |
| 7 | An id plus a key is refused on every lookup that decides owner or access | §3, check 1 |
| 8 | No table opens until both 4e and 4d-4 are in | §8: 4e opens no table, contact included |
| 9 | What happens until 4d-4 to a row whose source is Secure | §4: refused, `invariant.I-2.secure_single_path` |

## 2. Who decides the owner

The BFF does, with `ResolveOwnerAsync` unchanged (contract row 5, class B). The job holds no copy of the rule.

**The question.** One per row, built from the row as supplied:
- the table;
- every lookup that can be an ownership parent, by column and id. This includes the document's service request;
- the regarding pair (type id and record id);
- for a row filed under nothing, the mapped legacy creator's `systemuser` id.

**What the route does with it.** The same steps in the same order as the single create:
1. Resolve the pair's type to its table. A pair whose typed lookup is empty counts as if the lookup were supplied.
2. Plan the core-ancestor stamps and ask over the row as it ENDS (the create's step 6½, then step 7).
3. Call `ResolveOwnerAsync`, then the create's own refusals for a Secure answer.

**The answer:** `Owned(team)`, `Secure`, or `Refused(code)`, plus the list of parents it was decided over.

**The check compares that list with the parents of the derived row.** Facts are asked before derivations, so this is what proves the answer is about the row that will be written. A difference is undecided, and the row is not written.

**A row filed under nothing** (most matters and projects; some events, documents and communications):
- The mapped legacy creator is the acting user, so the row goes to that person's business-unit team. This is what the product does when that person creates it. It extends staging plan §D2 from communications to every table.
- The route refuses a creator who is disabled, an application user, or outside the customer's unit.
- With no mapped creator the row is refused `invariant.I-6.no_owner_source`. The batch fallback team (A2, owner-approved) is task 035's: it is read from the batch record, never from the request, and the row is flagged. (Since task 035 part 2 the BFF is asked about such a row too, and its refusal is `invariant.I-6.owner_refused`: `035-users-owners.md` sections 9 and 10.)

**Contact:** the customer unit's default team, as the resolver answers today.

## 3. The checks (shared library, pure)

New fact: `OwnerAnswer`, keyed by the whole question. New fact: `OwnerTeamScope`, keyed by team id (in scope, out of scope, reserved).

| Order | Check | Refuses |
|---|---|---|
| 1. 205 | Parent named by id | A lookup or pair half that decides the owner and is not a reference by its id alone: `invariant.I-6.parent_not_by_id`. No question is asked for it. |
| 2. 207 | Changed since the load (Update only) | §5 |
| 3. 290 | Secure | §4 |
| 4. 300 | Owner | On Create, `ownerid` differs from the answer: `invariant.I-6.owner_mismatch`. The resolver refused: `invariant.I-6.owner_refused`, with its code in the reason. No answer, or other parents: `invariant.I-6.owner_undecided`. |
| 5. 310 | Owner in scope | The team is outside the loading identity's business-unit subtree, or in a reserved unit (Secure Record, Direct Messages, External Collaborators, by id): `invariant.owner_out_of_scope`. Not known: `...owner_scope_undecided`. |

- The owner must be a team. A `systemuser` owner is refused.
- The job asks once, sets `ownerid` from the answer, and the fact comes from the same answer. One call, two uses. The Create seam does not change.
- The list of lookups that decide the owner is one per table, in the shared library. A BFF test pins it to the resolver's parent set and the schema, so a new lookup fails the test.
- Contract row 15 (an unfiled communication) is this rule: its owner is the creator's team or it is refused. No separate check.

## 4. Secure

A row is refused `invariant.I-2.secure_single_path` when any of these holds, judged on the merged row, on Create and on Update:
- the route answers `Secure`: any record the row names, or one above it, is Secure. The project beside the matter counts, and so does a pair whose lookup is empty;
- the stored row or the payload is flagged Secure;
- the stored row is owned in the Secure Record unit.

An unread flag or unit, or a parent that cannot be read, is undecided and refused. It is never ordinary.

**Where such rows go:** the Secure pass through the BFF (staging plan B1), which gives them the Secure owner. They are counted at preflight and listed.

**One earlier note changes.** The 4d-2 note says a row whose pair names a Secure matter "gets the Secure owner". On the bulk path it is refused, because contract row 6 refuses every Secure row there. The test becomes: the bulk path refuses it with the Secure code, and the route's answer for the same row is `Secure`.

**Condition 9.** A mapping source is always one of the row's filing parents. If a filing parent is Secure, the row is refused here, before any mapping runs. 4d-4's Secure-source rule stays as a second barrier.

## 5. Updates: a load never undoes a person's move

Today the writer updates only rows of its own batch, so an Update is a resume, a re-run or the second pass. The rules read the stored row, so they also hold if task 060 later opens rows of an earlier batch.

1. **Nobody else has changed the row.** `modifiedby` on the stored row must be the loading identity. Otherwise the whole row is left as it is and reported: `invariant.update.changed_since_load`. It covers every Update, not only one that names the filing, because an Update that leaves the filing out would hide the person's change from the next load.
2. **A filing already there is never changed.** A filing lookup or pair half that differs from the stored value is refused `invariant.I-2.reparent_single_path` and goes to the re-file pass (B4).
3. **An empty filing may be filled** only when the route's owner for the filed row is the owner the row already has. Otherwise `invariant.I-6.owner_would_change`, to the re-file pass. The writer never sets `ownerid` on an Update, private messages included.
4. **The row version.** Every Update is sent on the version that was judged. A change in between is `onboarding.concurrent_edit`, and nothing is written.

The B4 pass must not undo a person's move either: it takes rows with code 2 or 3 only, never those with code 1. Those go to a person.

**Cost:** a Spaarke job that touches a loaded row before the second pass also stops that row. It is reported, not lost. The DEV trial counts these.

## 6. Order and reads

- **Same call, not only same chunk.** The writer judges every chunk of a call before it sends the first. So a parent anywhere in the same call is still unwritten when its child is judged. A row whose filing parent is a row of the same call is refused `onboarding.parent_in_same_call`.
- **For tasks 033 and 037:** a table that files under itself (event, document) loads one level per call, and the second pass is levelled the same way.
- **One read.** `IntermediateRow` (stamps) and `InheritedPermission` (level) each carry the row version of the parent they were read from. When both are asked about one parent and the versions differ, the row is undecided. A loader cannot pass by reading twice.
- **After the send:** a parent that becomes Secure during the load is caught as it is for any other row, by the Secure child reconciliation job.

## 7. A raised row's existing shares (uac-r2 ruling)

A raise happens only on an Update that fills an empty filing on a row of this batch that nobody else changed (§5), and never changes the owner. Sharing a record does not change `modifiedby`, so such a row can still hold shares.

- **To Limited:** raised by the load, and listed in the load report.
- **To Restricted:** not by the load. The row goes to the re-file pass (`invariant.I-16.restricted_refile`) until the release check below exists.
- **The release check:** for each row raised to Restricted, the BFF reads its shares and finds none for the External team or a flagged user. A share found, or an answer that cannot be read, blocks Release and names the row. It depends on that result, never on a job having run.

## 8. What opens

Nothing. `ClosedToLoads` keeps every table until 4d-4, contact included, although contact has no field mapping. A test names the contract rows each table needs, and a table leaves the set only when all of them are registered. The organization stays unregistered (Q-F5).

## 9. The route (BFF, read-only)

- `POST /api/onboarding/batches/{batchId}/owner-answers`, moved here from task 035. Task 035 keeps the user map, the fallback team and the job's client.
- **Caller:** an app-only token of this tenant with its own app role, whose identity is the loading identity recorded on that batch (task 049). A person's token is refused. Precedent: `KeylessProofAuthorizationFilter`.
- **Batch:** Staged (the validate stage runs then), or Loading with its approval holding. Every other case gets one identical 404.
- **Body:** ids and column names only. At most 200 questions, and an unknown table, column or duplicate refuses the whole call.
- **It never answers** a person, an application user, the loading identity, or the Secure team's id (only the word `Secure`).
- **A fault** on one question is a refusal of that question. A failed call refuses its rows; the job retries, then parks the batch (staging plan C2). There is never a default owner.
- **Cache:** configuration answers only, for one request. The job may reuse an answer to the same question within one writer call and for at most one minute, whichever ends first.
- ArchTests: the route's entry in the authorization ledger, and one caller.
- Live steps, each on the owner's go: the app role, its assignment to the job's identity, and the deploy.

**Component justification (CLAUDE.md §11).** Existing: `ResolveOwnerAsync` and the create's owner step. Extension: they read Dataverse inside the decision and live where the job cannot reference them, so the job has to ask; no existing route answers for an app-only caller. Without it: every imported row is refused, because no owner exists to bind.

**Speed.** Each distinct question costs the BFF one or more reads. Not measured. The DEV trial must state questions per row and answers per second before any customer load.

## 10. Pull requests

1. **4e-1, shared library:** the two facts, the five checks, the version on the two parent facts, the per-table lookup list and its pin. One uac-r2 pass.
2. **4e-2, the route.** Two uac-r2 passes (access).
3. **This branch, with the writer:** same-call parents, the loading identity on the write context, tests through the writer. Covered again when the writer goes to master.

## 11. Tests that must exist

- Pair names a Secure matter and the lookup is empty: refused as Secure.
- An ordinary matter with a Secure project beside it: refused as Secure.
- A document under a service request: that request's owner; by key: refused.
- The answer was decided over other parents than the derived row holds: undecided.
- An intermediate whose core record is in another business unit: the bulk owner equals the single create's.
- Owner in a sibling unit, and in each reserved unit: refused. In a child unit: accepted.
- Update: changed by someone else; filing changed; empty filing filled with the same owner; with another owner; version conflict.
- A parent in the same call, in the same chunk and in another one: refused. In an earlier call: accepted.
- The route: a person's token, another app, another batch's identity, a batch in every other status, and a resolver fault.
- Parity: the route's answer equals the single create's for the same row, for each table, filed and unfiled.

## 12. Questions for uac-r2

1. Condition 1: the ruling asked for in §7.
2. §2: the mapped creator as acting user for every unfiled row, not only communications.
3. §5 rule 1: `modifiedby` as the test that a person has changed the row.
4. §9: is Staged an allowed state, so that Secure rows are counted before the approval?
5. §4: the changed note on the pair that names a Secure matter.

The short shape for email documents (staging plan B8) follows separately, before 4f.

## 13. uac-r2's conditions (2026-12-23, read at 99dd85497f)

1. **Raised rows:** §7 as ruled.
2. **The mapped creator as acting user, every unfiled row: agreed.** The number of rows per owner team, and the refused ones by reason, are shown BEFORE the approval (tasks 034 and 035). No "created by person" value is loaded from the map; the column stays empty. This replaces that part of staging plan §D2.
3. **`modifiedby` as the test: agreed.** Also: `modifiedonbehalfby` must be empty, and nothing else uses the loading identity. **A row the batch's own record says was created, but is gone, is reported and never created again** (writer; tested).
4. **Answering while Staged: agreed**, with the same caller and batch checks. Those answers are for counting only; the load asks again. The batch's status, approval and identity are read from columns the loading identity cannot write.
5. **The pair naming a Secure matter: agreed**; it replaces the 4d-2 note.
6. **The route:**
   - `Unchanged` (keep the creator) is never passed on. Always ask with the acting user, and map `Unchanged` to `Refused` with its own code, tested.
   - The body cannot set the resolver's special questions (Procedure, official rules release, change set, reminder).
   - An id that does not exist and one that cannot be read get the same answer.
7. **Passes:** one for 4e-1, two for 4e-2, two when the writer goes to master. The app role, its assignment and the deploy each need the owner's go; the deploy goes through the release coordinator. Send the 4e-1 head with a complete run, every test project named.

## 14. The route: uac-r2's rulings of 2026-12-23 (they win over §9)

`sprk_loadedby` is written once, at load start (task 042), so a Staged batch has none. The column comes with task 049.

1. **Order.** Token, app role, and the caller's one enabled application user come first. Only then the batch: status and `sprk_loadedby` in one read, as the application.
2. **Loading:** `sprk_loadedby` is set and is the caller. **Staged:** empty, or the caller.
3. **One 404** for no such batch, any other status, Loading with an empty column, and another user in either state. Same body, same log level; the log holds the reason code and ids only.
4. **Not read is not empty.** A missing column, a failed read, or a value that is no user reference is 503, retryable, in both states.
5. **The response states the batch status it was given under**, the one read before the answers. The loader refuses to write from an answer that was not given while Loading: a check in the loader, with its own test.
6. **The app role is this route's own.** A guard pins that no other route accepts it and that this one accepts no delegated token. Assigning it is a live step: the owner's go, after uac-r2 has seen that only the migration identity gets it.
7. **Built on the project branch**, not as a PR to master: the batch code is only here. Two passes on one named commit range with a complete run. uac-r2 compares the range again when the BFF code goes to master.
8. **NEW-7's text** changes in the same range: complete the pair from the source record, do not drop it; a person decides when the source has only half.

## 15. uac-r2 on 4e-2, both passes (2026-12-24)

- An acting user who may not act refuses only a row nothing else owns: agreed.
- A customer unit that is unset, the root, missing or unreadable is a fault of the configuration (undecided, logged as an error), never a refusal of the person. So is an unreadable unit chain of the person. A person who sits in the root unit is refused.
- An empty `sprk_loadedby` counts as empty only with the secured-column read proof for the BFF. Otherwise 503, in both states.
- A missing column or a failed batch read is 503 for every status. An unreadable value under another status is the 404.
- The approval is judged from the one read. The caller lookup counts disabled users. Refused answers list no parents.
- **For the loader:** a refusal that comes from configuration (no Secure team, no default team) is final and keeps its code, and is reported as a configuration fault, not as a row to correct.
- **For the email-document shape, before 4f:** a document filed only under an unfiled message is refused here, where a create gives the person's team.
