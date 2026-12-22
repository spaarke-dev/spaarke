# DEF-40 (c): the stage change checks the caller, then writes as the application

> Build notes, 2026-12-22. Shape and rulings: `def40-c-stage-change-shape.md` (§15 wins). Branch `ip-r1/stage-change-check`.
> Later rulings the same day: `sprk_stageid` is secured together with `sprk_lifecycle` and `sprk_closedreasonid`; and every change of a right compares
> the three values the caller read with the application's read of them (§1, "Stored status compared").

## 1. What changed

| Area | Now |
|---|---|
| Order of a stage change (`IpStageChange.ApplyAsync`) | Shape; the right read as the caller; Write and Append on the right asked as the caller; the stored status compared; the unchanged rules; AppendTo on every row the write names, as the caller; one write |
| The routine write, reopen included | One application update of the 8 `StageChangeColumns`, conditional on the version read first |
| The non-routine close | The same check and the same result type; the Ontology writer's transaction is unchanged. Organization-owned stage and closed-reason rows are answered through the table privilege (F1) |
| The check's result | `CallerOnRight` and `CheckedWrite`: private constructors, called only inside their own check. A write without one does not compile |
| Not permitted | Denied, unknown and faulted: one 403 `record_creation.denied` with one body, on both branches. The log tells them apart by code and ids |
| Approver | Not found, or not available to the caller: one 404 that says to choose another approver or ask for access |
| Stored status | `IpKeyFieldChange.ReadStoredAsync` refuses a stage without a lifecycle and a lifecycle without a stage, for the stage, key-field and base-date changes. Neither set is read as "no stage yet", and the next row confirms it |
| Stored status compared | `IpKeyFieldChange.StoredStatusRefusalAsync`, one method for all three routes. After the caller's rights are confirmed and before any rule or write, the application reads stage, lifecycle, closed reason and row version, and they must be what the caller's read returned |
| Order of a key-field change | New for a right: before any rule, Write on it is asked as the caller, and Append when the change points a lookup at another record. A family has no status columns, so its change is as before |
| Clears | `DBNull.Value`, tested against the real mapping (`DataverseServiceClientImpl.BuildConditionalUpdate`) |
| `sprk_closedreasonid` | Writer-only and mapping-protected on `sprk_ipright` |
| Who moved it | The caller's `systemuserid` is on the "moved to stage" log line |

**A lifecycle with no stage: no shipped path creates one.** The status rule derives a lifecycle only from a named stage and refuses one sent directly
(`IpStatus.Evaluate`); the family wizard always names a Planned stage; both stage-change writers set the pair together; the column has no default value;
and the stage lookup's delete is Restrict.

### The comparison

| Application's read | Answer (nothing written) |
|---|---|
| The version moved | The ordinary 409 `ip_change_conflict`, whether or not a value differs |
| Same version, a value differs | 500 `ip_check_failed`: "The record could not be checked, so nothing was changed. Ask your administrator to check the record." The log has the right's id and the column names, never a value |
| It fails, returns no row, or returns no version | 500 `ip_check_failed`: "A check could not be completed, so nothing was changed." The log has the exception type only |
| Everything is the same | The change goes on, and the rules run on the caller's read. The application's read reaches no rule and no answer |

The caller's side holds ids and whole numbers (from Web API JSON); the application's side is reduced to the same from `EntityReference` and
`OptionSetValue`. A value of any other type counts as different.

| Route | Order before | Order now |
|---|---|---|
| Stage | Read; Write and Append; rules; AppendTo; write | Read; Write and Append; **compare**; rules; AppendTo; write |
| Key-field (a right) | Read; rules; write as the caller, where Dataverse decided the caller's rights | Read; **Write (and Append)**; **compare**; rules; write as the caller, unchanged |
| Base-date | Read; Write; rule; creating Action; write | Read; Write; **compare**; rule; creating Action; write |

The key-field route now asks the caller's rights before its rules. The comparison must come after that question, so that a caller who could not make the
change gets the same 403 whatever is stored. The question uses the caller's own client, which the route already has. In the stage change the comparison is
inside `CallerOnRight.CheckRightAsync`, the only place that makes a `CallerOnRight`, so no stage write can be reached around it. On the other two routes
it is a call of its own, held by the tests (mutants 14c and 14d).

**A new route must compare too** (uac-r2, 2026-12-22). `IpStageChangeAppWriteGuardTests` part 3 fails when:
- another type that writes and names the right also names a key field or a base date. The columns come from the two changes' own lists. Ten existing types are
  reviewed, each with its exact columns and reason; a further column in one of them fires. Part 2 already did this for stage, lifecycle and closed reason;
- the key-field or base-date change writes in a method not listed, or one of its writing steps is called from anywhere but `ApplyAsync`;
- `ApplyAsync` of either has no comparison, or reaches a write before it;
- the comparison is asked from anywhere but the three places.
Six must-fire and three must-not-fire controls. Limit: it can't see a column name built at run time. The generic update paths refuse these columns by table rule.

## 2. Answers that changed

| Case | Before | After |
|---|---|---|
| The right is deleted between the read and the write | 404 | 500 `ip_check_failed`: reload before trying again |
| Dataverse throttles the write | 429 | The same 500 |
| The caller's rights on a non-routine close cannot be confirmed | 403 `ip_close_access_unverified` | 403 `record_creation.denied`; the old code is retired |
| The caller may not make the change and a rule would refuse it too | The rule's 400 | The 403 |
| Approver not found or out of reach | Dataverse's own refusal | 404 `ip_record_not_found`, which says what to do |
| Stored stage without a lifecycle, or the reverse | Decided by the rules | 500 `ip_check_failed`, on all three routes, nothing written |
| The caller's read of the stage, lifecycle or closed reason is not what is stored | Decided by the rules | 500 `ip_check_failed`, on all three routes |
| The right changed between the two reads | The rules, then 409 at the write | 409 before any rule |
| The application cannot read the right's status | Not asked | 500 `ip_check_failed`, on all three routes |
| Key-field change of a right: the caller's rights are denied or cannot be confirmed | The rule's 400, or Dataverse's own refusal of the write (403 with its code; 503 when it did not answer) | 403 `record_creation.denied`, with the stage change's wording |
| A create that names a closed reason | Routine: created. Non-routine: 400 | Refused as writer-only for both |
| No Decision Record writer wired for a non-routine close | 403 | 500 `ip_check_failed` |

No answer became more permissive.

**Golden file** (`RefuseAppOnlyWriteCharacterization`): regenerated. The generator's column list gains `sprk_closedreasonid` and nothing else. Of the
58,041 old calls, 58,035 answer the same and none answers differently. The other 6 are multi-column samples in which the generator now picks the new
column instead of `sprk_filingbatchid`, with the same refusal code. All new refusals are on `sprk_ipright`. The repository's diff script reports FAIL
because it accepts only appended columns and this one sorts into the middle of the list; the comparison above was made by column name instead.

## 3. Mutants

Each was applied alone to the finished code, run against the stage-change, key-field, base-date and IP endpoint contract classes (277 tests), and
restored. Numbers follow shape §13 and §15; 13 is the new direction. None survived.
14 to 20 are the comparison's and the key-field question's, run the same way on the finished comparison (333 tests, `IpStoredStatusCheckTests` included).

| # | Mutant | Tests that fail |
|---|---|---|
| 1a | Check removed | 18 |
| 1b | Check run after the write | 17 |
| 2a | Append not asked | 2 |
| 2b | Write not asked | 2 |
| 3a | Stage AppendTo dropped | 7 |
| 3b | Closed reason AppendTo dropped | 3 |
| 3c | User approver AppendTo dropped | 1 |
| 3d | Contact approver AppendTo dropped | 1 |
| 4a | Unknown rights allowed | 3 |
| 4b | Faulted rights question allowed | 3 |
| 4c | Faulted AppendTo question allowed | 2 |
| 5a | Version read after the check | 1 |
| 5b | Version not sent (an unconditional update) | 45 |
| 6 | Null instead of DBNull on the closed reason | 3 |
| 7 | A ninth column | 15 |
| 8 | Write sent as the user | 45 |
| 9a | Conflict answered 500 | 2 |
| 9b | Conflict answered 204 | 2 |
| 10a | Hook run before the commit (so also on a refused move) | 2 |
| 10b | Hook also run when the write is refused | 1 |
| 11 | Rule refusal before the check | 8 |
| 12 | Stage-without-lifecycle refusal removed | 6 |
| 13 | Lifecycle-without-stage refusal removed (added with the later ruling) | 6 |
| 14a | Comparison removed, all routes | 34 |
| 14b / 14c / 14d | Comparison removed: stage / key-field / base-date | 12 / 11 / 11 |
| 15a | Closed reason left out of the application's read | 187 (the test double pins the four columns read) |
| 15b | Closed reason read but not compared | 6 |
| 16 | A difference answered as a conflict | 15 |
| 17a | An application read fault taken as equal | 3 |
| 17b | No row, or no version, taken as equal | 6 |
| 18a / 18b / 18c | Comparison after the write: stage / key-field / base-date | 12 / 10 / 10 |
| 19 | Version not compared | 6 |
| 20a | Key-field: the caller's rights not asked | 6 |
| 20b | Key-field: comparison before the caller's rights | 1 |
| 20c | Key-field: Append not asked | 1 |

## 4. Tests run

All filtered; the full suites are the coordinator's run.

| Run | Result |
|---|---|
| **With the comparison:** unit project, stage-change, key-field, base-date, link, family wizard, IP endpoint contract and the comparison's own class | 535 before, 594 after, 0 failed |
| **With the comparison:** ArchTests, every IP guard, the route-authorization ledger, the owner census and the write guards | 578 passed, 0 failed |
| Unit project: stage-change, key-field, base-date, IP endpoint contract, record-creation pipeline and mapping seams, status rules, golden file, Decision Record IP writer, link change, table rules | 1,335 passed, 0 failed |
| ArchTests: stage-change, close, creating-action, base-date, rule-core and renewal guards; route-authorization ledger; owner-assignment census; core-record pair, invoice lock, document narrowing and dry-run guards | 450 passed, 0 failed |
| Old `IpKeyFieldChange.cs` put back | 12 of 261 fail: the refusals in both directions, on all three routes |
| Old `RecordTableRules.Ip.cs` put back | 5 of 720 fail: the closed-reason create and mapping tests, and the golden file |

The new stage-change tests do not compile against the old `ApplyAsync` signature, so the mutants above are their before-and-after proof. For the
comparison, mutants 14a to 14d put each route back as it was.

Guards updated for the comparison: `IpStageChangeAppWriteGuardTests` (the check's signature takes the entity service; it still allows one application
write and any number of reads) and the route-authorization ledger's text for the three routes. No guard refused the extra read.

## 5. Before the three columns are secured

The live step secures `sprk_stageid`, `sprk_lifecycle` and `sprk_closedreasonid` in one run and grants Read in the same run. These reads happen as the
user, so they need the Read grant:

| Reader | Stage | Lifecycle | Closed reason |
|---|---|---|---|
| Server: stage, key-field and base-date changes (`IpKeyFieldChange.ReadStoredAsync`) | Yes | Yes | Yes |
| Server: link delete (`IpLinkChange.DeleteAsync`, the required-link rule) | Yes | | |
| Server: family wizard (`IpFamilyWizardService.ReadFamilyRightsAsync`) | | Yes | |
| Right actions dialog (`ipRightActionsService.ts`, the right's `$select`) | Yes | Yes | Yes |
| Create right wizard (`ipRightService.ts`) | Sends it on create; reads the stage list only, not a right | | |
| Main form of `sprk_ipright` (and the lifecycle in its header) | Yes | Yes | Yes |
| Views: IP Portfolio, Patents, Utility Models, SPCs, Trademarks, Designs, Family Members, Designations of an International Registration | Yes | Yes | |
| Grid configuration (`sprk_gridconfiguration.json`) | Yes | Yes | |

**What the live step's `-Verify` must prove:** Read on **all three** columns for an IP User **and** an IP Administrator, not only that the profiles
exist. The comparison (§1) refuses a change when a caller's read does not hold what is stored, so a missing grant stops that person's changes; it does
not replace the grant. `-Verify` must also prove Read on all three for the application: the comparison relies on it.

- **Create:** a person who creates a right sends the stage through the BFF's create, which writes as the application. The writer profile therefore
  needs Create as well as Update on `sprk_stageid`.
- **Link delete** reads the stage only. An empty stage counts as "not Planned" (`IpLinks.PlanLinkChange`), so the last link the filing type requires is
  refused, 400 `ip_required_link_missing`, even when the stored stage is Planned. A link nothing requires is deleted as usual; the stage plays no part
  there. The strict side, so the code is unchanged (`IpLinkChangeTests`).
- **Family wizard** reads the lifecycle of the family's rights only, for the duplicate check. An empty lifecycle counts as open, because only a readable
  Closed is not a duplicate (`IpFamilyWizardService.Compose`): the member is refused on a one-per-office route and needs a confirmation on the others,
  even when the stored right is Closed. The check for rights the caller cannot read at all reads as the application. The strict side, so the code is
  unchanged (`IpFamilyWizardPreviewTests`).
- **Application reads** (the comparison, the renewal writers, the creating-Action raiser, the wizard's own check, the rules engine's subject state, the
  fact source) need Read through the writer profile.
- **Order and rollback:** shape §11, with the stage added to the two columns it names.

## 6. Known limits

- The comparison requires the application to hold Read on the three columns (§5).
- A stage without a lifecycle, or the reverse, is refused at the caller's read, before their rights are asked, with a message that names which of the
  two could not be read. It tells the caller only what their own read returned.
- The key-field question asks Write and Append on the right. AppendTo on the records the change names is still Dataverse's answer at the write (the
  new family's is asked first, as before).
- The comparison adds one application read to each change; the key-field route also asks two questions as the caller.
- The caller's rights are asked before the write and can change in between (one request).
- `CheckCallerMayAppendToAsync` returns the same refusal for "no" and for a question Dataverse did not answer, so the log says `append_to_refused` for
  both, and an approver question that was not answered gets the approver's 404.
- The status-writer scan works per type and cannot see a column name built at run time. The generic paths are covered by the write-path refusals.
- The mapped closed reason is tested on the protection step, as the renewal sequence is, not through a whole mapped create.
- The base-date route keeps its own 403 and 500 (DEF-43); the approval columns are DEF-44; the import allowance is OQ-7.
- Whether Dataverse asks anything about the old row when a lookup is cleared is not checked here. The write is the application's, so no caller right depends on it.

## 7. §11 component answers

| New | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `CallerOnRight`, `CheckedWrite` (private, in `IpStageChange`) | `CallerRecordAccessProbe`, `CallerWriteAuthorization`: both reused unchanged | They replace `CallerCloseAccessAsync` and `NonRoutineCloseWriter`; neither shared class can carry the version and columns of this write | The three columns cannot be secured, so the engine renewal switch stays off |
| `StoredStatusRefusalAsync`, `CallerWriteRefusalAsync` (in `IpKeyFieldChange`) | `ReadStoredAsync` reads as the caller only; `CallerWriteAuthorization` holds the rights questions, reused unchanged | One method beside the read it confirms, called by all three routes; no new service, setting or registration | A change could be decided on a status that is not the stored one |
| `IpStageChangeAppWriteGuardTests` | `IpStageChangeFieldSecurityGuardTests` reads solution XML; `IpCloseWriterCallSiteGuardTests` pins the close | It reuses the second one's reference reader; its own rules are about another write | A second write site, or a write without the check, would merge unnoticed |

## 8. Draft PR text

**Title:** `feat(ip): the stage change confirms the caller's rights, then writes as the application (DEF-40 c)`

**What:** a stage change now confirms, as the caller, Write and Append on the right and AppendTo on every row it names, and then makes one
version-conditional write as the application. A non-routine close uses the same check. The closed reason is set only by the stage change. A stored
right whose stage and lifecycle do not come together is refused by every IP change. The stage, key-field and base-date changes also compare the stage,
lifecycle and closed reason the caller read with the application's read of the same version, after the caller's rights are confirmed and before any rule;
a difference is refused with nothing written. The key-field change of a right now confirms the caller's Write first.

**Why:** the stage, lifecycle and closed reason are to be field-secured together. That requires every write of them to be the application's, made only
after the caller's rights are confirmed. The rules decide on those columns, so each change also requires the caller's read of them to be what is stored.

**Changed answers:** the table in §2. In short: 404 and 429 at the write become 500 "reload before trying again"; one 403 for a permission that is
denied or cannot be confirmed, now on the key-field change of a right too and before its rules; 500 "ask your administrator to check the record" when
the stored status cannot be confirmed; a create that names a closed reason is refused.

**Before the columns are secured:** `-Verify` proves Read on all three for an IP User, an IP Administrator and the application (§5).

**Placement justification:** in the BFF. It changes existing BFF routes that already receive everything they use. No new
endpoint, DI registration, package or background work, and no AI. Publish-size delta: to be measured before merge.

**Hot paths:** `<bff-api>` yes (declared in `design.md`); SpaarkeAi, CI, skills and root CLAUDE.md no.

**ADRs:** ADR-028 met (asked under the caller's token, written with the managed identity, no credential change); ADR-015 met (logs carry codes and ids);
ADR-010 met (no registration). No ADR tension.

**Tell:** rules-engine-r1 (its tasks branch from here) and data-onboarding-r1 (closed reason writer-only: shape §8, OQ-7).

🤖 Generated with [Claude Code](https://claude.com/claude-code)
