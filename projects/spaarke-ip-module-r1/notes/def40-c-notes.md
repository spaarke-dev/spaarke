# DEF-40 (c): the stage change checks the caller, then writes as the application

> Build notes, 2026-12-22. Shape and rulings: `def40-c-stage-change-shape.md` (§15 wins). Branch `ip-r1/stage-change-check`.
> Later ruling the same day: `sprk_stageid` is secured together with `sprk_lifecycle` and `sprk_closedreasonid`.

## 1. What changed

| Area | Now |
|---|---|
| Order of a stage change (`IpStageChange.ApplyAsync`) | Shape; the right read as the caller; Write and Append on the right asked as the caller; the unchanged rules; AppendTo on every row the write names, as the caller; one write |
| The routine write, reopen included | One application update of the 8 `StageChangeColumns`, conditional on the version read first |
| The non-routine close | The same check and the same result type; the Ontology writer's transaction is unchanged. Organization-owned stage and closed-reason rows are answered through the table privilege (F1) |
| The check's result | `CallerOnRight` and `CheckedWrite`: private constructors, called only inside their own check. A write without one does not compile |
| Not permitted | Denied, unknown and faulted: one 403 `record_creation.denied` with one body, on both branches. The log tells them apart by code and ids |
| Approver | Not found, or not available to the caller: one 404 that says to choose another approver or ask for access |
| Stored status | `IpKeyFieldChange.ReadStoredAsync` refuses a stage without a lifecycle and a lifecycle without a stage, for the stage, key-field and base-date changes. Neither set still means "no stage yet" |
| Clears | `DBNull.Value`, tested against the real mapping (`DataverseServiceClientImpl.BuildConditionalUpdate`) |
| `sprk_closedreasonid` | Writer-only and mapping-protected on `sprk_ipright` |
| Who moved it | The caller's `systemuserid` is on the "moved to stage" log line |

**A lifecycle with no stage: no shipped path creates one.** The status rule derives a lifecycle only from a named stage and refuses one sent directly
(`IpStatus.Evaluate`); the family wizard always names a Planned stage; both stage-change writers set the pair together; the column has no default value;
and the stage lookup's delete is Restrict.

## 2. Answers that changed

| Case | Before | After |
|---|---|---|
| The right is deleted between the read and the write | 404 | 500 `ip_check_failed`: reload before trying again |
| Dataverse throttles the write | 429 | The same 500 |
| The caller's rights on a non-routine close cannot be confirmed | 403 `ip_close_access_unverified` | 403 `record_creation.denied`; the old code is retired |
| The caller may not make the change and a rule would refuse it too | The rule's 400 | The 403 |
| Approver not found or out of reach | Dataverse's own refusal | 404 `ip_record_not_found`, which says what to do |
| Stored stage without a lifecycle, or the reverse | Decided by the rules | 500 `ip_check_failed`, on all three routes, nothing written |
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

## 4. Tests run

All filtered; the full suites are the coordinator's run.

| Run | Result |
|---|---|
| Unit project: stage-change, key-field, base-date, IP endpoint contract, record-creation pipeline and mapping seams, status rules, golden file, Decision Record IP writer, link change, table rules | 1,335 passed, 0 failed |
| ArchTests: stage-change, close, creating-action, base-date, rule-core and renewal guards; route-authorization ledger; owner-assignment census; core-record pair, invoice lock, document narrowing and dry-run guards | 450 passed, 0 failed |
| Old `IpKeyFieldChange.cs` put back | 12 of 261 fail: the refusals in both directions, on all three routes |
| Old `RecordTableRules.Ip.cs` put back | 5 of 720 fail: the closed-reason create and mapping tests, and the golden file |

The new stage-change tests do not compile against the old `ApplyAsync` signature, so the mutants above are their before-and-after proof.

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

**Both columns masked at once looks exactly like "no stage".** A masked column reads as empty, with no error. One masked column is refused by
`ReadStoredAsync`; the stage and the lifecycle masked together cannot be told from a right that has no stage yet. So the live step's `-Verify` must prove
Read on **all three** columns for an IP User **and** an IP Administrator, not only that the profiles exist. No code check can replace it.

- **Create:** a person who creates a right sends the stage through the BFF's create, which writes as the application. The writer profile therefore
  needs Create as well as Update on `sprk_stageid`.
- **Link delete:** an empty stage counts as "not Planned", the strict side, so a required link cannot be removed.
- **Application reads** (renewal writers, the rules engine's subject state, the fact source) need Read through the writer profile.
- **Order and rollback:** shape §11, with the stage added to the two columns it names.

## 6. Known limits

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
| `IpStageChangeAppWriteGuardTests` | `IpStageChangeFieldSecurityGuardTests` reads solution XML; `IpCloseWriterCallSiteGuardTests` pins the close | It reuses the second one's reference reader; its own rules are about another write | A second write site, or a write without the check, would merge unnoticed |

## 8. Draft PR text

**Title:** `feat(ip): the stage change confirms the caller's rights, then writes as the application (DEF-40 c)`

**What:** a stage change now confirms, as the caller, Write and Append on the right and AppendTo on every row it names, and then makes one
version-conditional write as the application. A non-routine close uses the same check. The closed reason is set only by the stage change. A stored
right whose stage and lifecycle do not come together is refused by every IP change.

**Why:** the stage, lifecycle and closed reason are to be field-secured together. That requires every write of them to be the application's, made only
after the caller's rights are confirmed.

**Changed answers:** the table in §2. In short: 404 and 429 at the write become 500 "reload before trying again"; one 403 for a permission that is
denied or cannot be confirmed; a create that names a closed reason is refused.

**Placement justification:** in the BFF. It changes an existing BFF route that already receives the access probe and the entity service. No new
endpoint, DI registration, package or background work, and no AI. Publish-size delta: to be measured before merge.

**Hot paths:** `<bff-api>` yes (declared in `design.md`); SpaarkeAi, CI, skills and root CLAUDE.md no.

**ADRs:** ADR-028 met (asked under the caller's token, written with the managed identity, no credential change); ADR-015 met (logs carry codes and ids);
ADR-010 met (no registration). No ADR tension.

**Tell:** rules-engine-r1 (its tasks branch from here) and data-onboarding-r1 (closed reason writer-only: shape §8, OQ-7).

🤖 Generated with [Claude Code](https://claude.com/claude-code)
