# Rules engine job: re-plan of tasks 414, 415 and 416

> Status: **uac-r2 agrees** (design review, 90b50925d5, 2026-12-23, with one change, made here). **The owner approved** the job, its identity, the store and the write cap on 2026-12-23, and added a preview for restricted rights (§5, piece 414f), whose design uac-r2 agreed on 2026-12-24.
> Decided by the owner (2026-12-23): docket build and impact preview run outside the BFF (D-DK-19), in **the rules engine's own job**, not an extension of the onboarding import job.

## 1. Shape

One Container Apps Job per customer stamp, `Sprk.Rules.Job`, does the heavy reading and evaluation for both. **It writes nothing to Dataverse.** Its results go to a private blob container. The BFF starts runs, shows results and writes the approved Tasks.

| Step | Who | What |
|---|---|---|
| 1. Start | BFF | Checks the rules administrator, records the run, puts the release bundles and settings in the container, sends an ids-only message to the job's own queue |
| 2. Evaluate | Job | Reads rights and Actions in pages, evaluates with `Spaarke.Rules`, writes one result file and one "done" marker per chunk |
| 3. Finish | Job, then BFF | The job sends a completion message; the BFF checks it against the run it recorded and marks the run completed |
| 4. Review | BFF | Reads the result files and returns only what this reader may see |
| 5. Apply (docket build only) | BFF | Writes the approved Tasks in small batches at a capped rate |

**Template: the intake engine job, already on master** (`infrastructure/bicep/modules/intake-engine-job.bicep`, `intake-staging-storage.bicep`). It is started by a queue message, has its own identity and completion queue, and uses no keys. That fits better than the onboarding job, which an operator starts, and it does not wait for onboarding's branch. Only the C# host layout is copied from onboarding.

**ADR-052:** heavy, bursty work (F2) that must be isolated from users (F4). Each run is one checkpointed job; parallel work stays inside its process, so it is not a durable workflow. The job never references `Sprk.Bff.Api`.

## 2. Answers to uac-r2's requirements

| Requirement | Proposal |
|---|---|
| Identity | One new identity for both runs. Dataverse: Read only, on a named list of tables and columns, never "all columns"; no field security profile beyond read on columns it compares; no Create, Write, Delete, Append, Assign or Share anywhere. Azure: receive on its request queue, send on its completion queue, read and write its own container. **It can read restricted rights**, which is its main risk |
| What leaves the job | Only Dataverse, its two queues, its container and telemetry. Logs, dead letters and error files hold ids and codes only |
| Restricted rights | "Effectively secure" (unknown counts as secure) is one shared rule, applied by the job before a preview writes anything. Today's check, `UpdateFieldHandler.HeldSecureAsync`, is in the BFF and works on one record at a time. 414c moves it to a shared library in a form that works on pages, and the BFF uses the same one |
| Trust rule | Unchanged. The BFF creates every Task, so `IsAppCreated` holds and no second identity is trusted |
| Ownership rules | Stay in the BFF; nothing moves. The bulk entry must refuse a row without a resolved owner |
| Start and stop | Only through BFF routes with the rules administrator check. The job accepts a message only if the BFF's staged run manifest exists and matches it. Stop is a marker the BFF writes and the job checks between chunks |
| Result rows | §3 |
| #4435, #4471 | Still preconditions: #4435 before the job evaluates at volume, #4471 before any docket build is applied |
| Secured columns | The job never reads the engine seal, run id, confirmation state, confidence band, completion outcome or field provenance of `sprk_event`, and never takes an empty value in them for "there is none" (uac-r2, 2026-12-25, PR 4664). Whether a Task's seal is valid, and whether a change would be held because a person set the value, the job marks "not checked"; the BFF checks both. The job's identity gets no read on these columns. Rules: §9 |
| Who writes the run row | Only the BFF application user, from the create to the last change, on nobody's behalf. The create sets `sprk_createdbyperson` from the signed-in caller, never from the request, except a restricted run (414f), which nobody asks for: its create leaves the column empty, and no later update fills it. The job never writes the row. A settings apply refuses a preview that breaks this (PR 4592). Accepted limit: deleting a row that a preview points to may change its `modifiedby`; the preview must then be run again |

## 3. Where results are stored

**Proposal: files in the private container, not Dataverse rows.** This replaces both the "per-right result rows" and the shared report file in the 414 task text.

- **Why:** the job then needs no Dataverse write access. It also avoids 33,000 to 95,000 rows per Mid preview, their permanent audit entries, and staging-row removal, which measured about 14 rows/s (volume-sizing §2.9). It settles the open staging-table question for the docket build.
- **Content:** ids, codes and dates only, one line per right.
- **Own storage account**, not intake's: that one holds untrusted documents. It also gives the job its own lifecycle policy. Only the job's and the BFF's identities get a role, on the container and never on the account. No account keys, no SAS. Read access is logged.
- **Hashes:** the job checks each bundle against the run manifest. The BFF checks each result file before it shows or applies it.
- **Reading, up to 95,000 rights:** the BFF does not ask about each right. It runs a paged query of right ids with the reader's own token and keeps only the result lines whose right is in that set. Lines and totals come from the same set, and no total is stored or shared between readers. If the query is cut short or fails, no report is shown. 414e measures this.
- **No Access decisions:** the reader's own query does not know them. Before a restricted family's docket file is shown or approved, the BFF asks for a No Access decision for that person (condition 3 in §5). No answer counts as no.
- **Restricted is asked again when a report is read:** a right that became restricted after the run disappears from the report.
- **Restricted rights in a run:** a preview leaves out every effectively secure right. A docket build keeps each secure family in its own file, because each needs its own approval.
- **Notice on every report, always the same sentence:** "Covers only rights you can open. Restricted rights are never included in previews."
- **Nothing else may reveal a count:** progress shows steps ("evaluating", "ready"), never the number of files or chunks, the time per part or the result hash.
- **Docket build, restricted family waiting for approval:** the people who can approve that family see it in their own list. Everyone else sees only the fixed sentence "Some parts may be waiting for other people's approval.", also when nothing is waiting.
- **Retention: 30 days for previews, 90 for docket builds, soft delete included** (deleted after 23 and 83 days, plus 7 days of soft delete). The BFF refuses an expired report even while the file exists. After deletion the run record keeps who approved, when, and the file hash.
- **Row totals:** `sprk_rulesimulation` keeps status and ids. Its count columns stay empty for previews, because a stored total would count rights some readers cannot see.

## 4. Effect on users and expected times

These are **calculations from DEV prototype figures**, to be measured again on a customer-sized environment.

**Docket build.** Evaluation is off the BFF. Writing the approved Tasks is not: it uses the BFF's Dataverse allowance. A cap keeps it small:

| Write rate | Mid Base (221,250 Tasks) | Mid Stress (442,500 Tasks) |
|---|---|---|
| **4.2 rows/s: what the access follow-up handles on DEV today** | **14.8 h** | **29.5 h** |
| 10 rows/s | 6.1 h | 12.3 h |
| 25 rows/s: proposed **upper limit** | 2.5 h | 4.9 h |

**25 rows/s is a limit, not a promise.** One follow-up job on DEV handled about 15,000 changed rows an hour per table, and 25 rows/s would produce 90,000 (uac-r2; #4471 with #4449). Until that is solved the usable rate is about 4 rows/s, which misses the 8-hour target and spreads a build over two or more nights. The apply runs at night and all day at weekends, pauses on any 429, stops at the end of the window and resumes the next night.

**Alternative: the job writes the Tasks itself.** This takes the writes off the BFF's allowance, but the trust rule must accept a second identity, the ownership code must move to a shared library, and the job gets write access to events. Dataverse carries the same load either way. **Not recommended** unless the capped rate still affects users in the re-measurement.

**Impact preview.** Nothing is written to Dataverse, so the case that could miss 15 minutes (about 14 minutes of result rows if every right is affected) goes away. **The new risk is reading.** Today's `ActionPlanEvaluator` makes several Dataverse calls for each Action, one of them an unindexed text search for its evaluate run. The prototype did not include these calls. At 5 calls per right, 100 ms each and 16 in parallel, 95,000 rights would take about 50 minutes. The job therefore needs a reader that fetches rights, Actions, runs and open Tasks in pages, and a measurement before the preview is built on it.

## 5. Approving and applying a docket build (415 and 416)

| Rule | How |
|---|---|
| An approval is bound to the file hash the approver saw | Another hash needs a new approval |
| Facts can change between evaluation and apply | Just before a right's Tasks are written, its inputs are compared again. If they changed, the right is skipped, listed and evaluated again, which gives a new file and needs a new approval. For renewals this is task 405n's guard (`RenewalRightGuard`, with its lease and fingerprint), used and not rebuilt. **It is not on master yet** (branch `t405n-land`). It covers renewal inputs only, so 415 must record the inputs of the other Tasks in the same way |
| The approver's right at apply time, when nobody is signed in | uac-r2's three conditions for work done for a person who is not signed in (ruling 2026-12-11), asked about the approver's stored user id: **(1)** an enabled, real user, by `InternalShareEndpoints.ClassifyEligibility` (a disabled user, an application user or an unreadable flag names nobody); **(2)** Write on the right, by `CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync`; **(3)** no No Access decision for that person on the right or on what it is filed under, by `SecureShareNoAccessGuard`. The non-secure part also needs the rules administrator privilege (`PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync`). No answer to any of them counts as no: nothing is written for that right, and it stays listed. Reuse `RunOnBehalfOfResolver` and `NotificationRecipientAccess`, which combine these conditions on master; extend them to ask for Write (today both ask for Read), never a second evaluator. 416 first checks that the No Access guard knows what an IP right is filed under |
| Exactly once, also against the engine's own runs | The same intent keys and atomic claims as every other engine write; no separate check |

**Owner's decisions (2026-12-23)**
1. **Approved:** the job, its read-only identity, its own storage account, and results kept 30 days for previews and 90 for docket builds. Each deployment to DEV still needs its own go.
2. **Approved:** at most 25 rows/s, at night and all day at weekends. The usable rate depends on #4471.
3. **Restricted rights need a preview of their own before go-live.** The owner did not accept previews that leave them out. This is piece 414f, in R1.

## 6. Work, in order

The existing task numbers stay; each is split so that one piece is one pull request.

| Piece | What | Waits for |
|---|---|---|
| 414a | Move the rule index and bundle reader (`CompiledRuleIndex`, `ReleaseBundleContent`) from the BFF into `Spaarke.Rules`, one copy, and fix #4435 there. **Merged 2026-12-23** (PR 4535). `RulesFor` (office, IP type, Action type) is replaced by `RulesForAction` (Action type, open blocks): a rule outside the office or IP type can still add a diagnostic, and versions of one key can differ in scope or trigger, so the narrower key changes plans. The golden suites and an ArchTest hold it | Nothing. One uac-r2 pass |
| 414b | Job host, image, CI and Bicep (own storage account), with a run that does nothing. **Merged 2026-12-24** (PR 4555), not deployed; choices in §7 | 414a. One uac-r2 pass |
| 414c | Paged reader of rights, Actions, runs and open Tasks in a shared library, with a test that it gives the same answers as the BFF's reader, and that the old and new secure rule answer the same for one record. The secured columns of §2 are never read, with the guard and the two exceptions of §9. Measure it | 414b; a live IP fact source on master. Two passes |
| 414d | Impact preview: evaluate old and new, compare, write files, resume after a kill | 414c |
| 414e | BFF routes: start, stop, status, and the per-reader report. A run that sends no completion (its message was dead-lettered) must end by a time limit, as intake's does; the correlation id must be set and match the job's `SafeId` rule | 414d. Two passes |
| 414f | Preview per restricted family (owner, 2026-12-23): its own file per family, shown only to people who can open that family, with the No Access check of §3. Its design (who starts it, who is told, and the notice's wording) goes to uac-r2 before any code: [`task-414f-restricted-preview-design.md`](task-414f-restricted-preview-design.md), agreed by uac-r2; owner's decisions 2026-12-24 | 414e. Before go-live. Two passes |
| 415 | Docket build, evaluation half, as a second run type | 414c; onboarding 040, 056 and 063 on master. Two passes |
| 416 | Reconciliation, approval and the capped apply in the BFF | 415, 417; 405n on master; onboarding 014, 015 and 016 on master; ADR-002 WP-7 amendment; #4471. Two passes |
| New deploy task | Deploy the job to DEV, after the conditions in §8. Task 707 covers only the BFF | 414e; owner's go through uac-r2 |

**Live IP facts are a blocker for real data.** Master has only `UnavailableIpFactSource`. IP task 061 (the fact read model) is done on the IP project's branch but not on master. 414a and 414b can go ahead without it.

**Tests that must exist**
- An outsider's report equals an insider's minus the rights they cannot read, with no difference in wording.
- The job's real role is refused a write to `sprk_event` and to every other table, tested against the deployed role and not a copy.
- A right made restricted after the run is absent from the report.
- A changed result file is refused, for reading and for applying.
- An approval of one hash does not apply another.
- A right whose facts changed after approval is not written.
- An approver who lost access, was disabled or got a No Access decision after the approval, or about whom Dataverse gives no answer, causes no write.
- An expired report is refused while its file still exists.
- A run killed part-way and resumed gives the same result hash.
- A message without a matching BFF manifest is dead-lettered.
- The apply never exceeds its cap, pauses on a 429, and writes nothing new when repeated.
- A non-administrator gets 403 on every route.

**Component justification (root CLAUDE.md §11).** Existing: the intake engine job and the onboarding job. Extension: intake's parses untrusted documents and must not read Dataverse; onboarding's exists only during migration and can write records. Cost of doing nothing: rule changes go live without a preview (FR-24), and an imported firm starts with no docket (FR-25).

## 7. Choices made while building 414b

| Choice | Alternative | Why |
|---|---|---|
| A failed run is not settled. Its lock lapses (at most 5 minutes) and the broker delivers it again; the fifth failure is dead-lettered | Send a delayed copy, as intake does | The job then needs no send right on its own request queue, and a killed run takes the same path |
| The atomic claim is a 60-second lease on the run's manifest, renewed while it works. The run stops itself before the lease can lapse | Intake's marker with an age limit | A dead run frees itself within a minute; nobody has to guess whether an old marker is still alive |
| The message carries the SHA-256 of the manifest. The job refuses a manifest with another hash, run, kind or version | Compare ids only | The manifest cannot be changed between the BFF's send and the run |
| Logs are JSON lines sent to Log Analytics by the environment. No Application Insights | Intake's Application Insights secret | The job then holds no secret at all |
| The contract (`RulesRunContract`, paths, manifest) is in `Spaarke.Rules` | A copy on each side | The BFF (414e) and the job use one definition |
| The image is built, tested and scanned in CI but not pushed | Push on every merge | Nothing is deployed yet. The deploy task adds the push |
| One execution at a time | Several | A run works in parallel inside its process; two runs would compete for Dataverse |

| The job and the BFF get a custom blob role: read, write, add. No delete | Storage Blob Data Contributor | Only the lifecycle rules delete runs (uac-r2, PR 4555) |
| An image without a registry address fails the deployment | Deploy without a job | A "successful" deployment with no job would go unnoticed |

## 8. Conditions before the first deployment (uac-r2, PR 4555, 2026-12-23)

The deploy task may not start until 1 to 6 are done. It also needs the owner's yes, the image push step, AcrPull for the identity (output `rulesJobIdentityObjectId`) and a time limit for a run (3600 s now, a placeholder until 414c measures).

1. An alert on both dead-letter queues, and a time limit in the BFF: the job never sends "failed" (414e).
2. A BFF consumer that ignores a repeated completion (414e).
3. Tests for `AzurePorts`, `Program` and `JsonLog`. Untested today: a storage error read as "manifest missing" (an outage would dead-letter a valid run), a lease error read as "busy", the identity not pinned, exit 0 on failure, exception text or a body in the log, a missing bus or queue setting.
4. A test that ties the queue's lock time and delivery count to the code's values.
5. Release order: the job refuses unknown envelope fields, so **a job that knows a new field is released before the BFF that sends it**.
6. The module says that the BFF's identity can also send to and receive from these queues. Done in `rules-job.bicep`.
7. 414d evaluates the manifest bytes that were checked and does not read the manifest again.
8. Checked live at the first deployment: the custom role can create, lease and renew, and a delete is refused; receive, settle, lock lapse, and that Data Receiver alone is enough for the scaler.
9. The role cannot delete a file but can overwrite one. The BFF compares the hash of every result file it reads with the hash in the completion before it shows or applies anything (414c, 414e).
10. When provisioning may turn `deployRulesJob` on, the same change updates section 6.0 of the customer deployment guide, `NewEnvironmentContentsTests`, PRQ-S-03 and H1's provider list (`Microsoft.App`).

The request for the owner's yes goes through uac-r2, with the cost and the list of what is created.

**Accepted limits:** switching the job off removes nothing. A failed settle on the fifth delivery, after the completion was sent, gives a false failure. The correlation id is logged as received. The stamp template has 59 of 64 outputs.

## 9. Secured columns: who answers what (uac-r2, 2026-12-25, PR 4665)

**414c, the job**
1. "The same answers as the BFF's reader" excludes the seal only. The test names that exception: for a row with a bad seal the job answers "not checked", never "valid". Every other difference fails.
2. A row that only holds a claim is recognised in the BFF by `ClaimOnlyRow.Is`, partly from the confirmation state, so the job cannot use that check. It tells such a row by columns it may read, with a test that shows it, or marks it "not checked". It never counts it as an ordinary Task, or as absent.
3. A guard fails when a query of the job names a secured column anywhere: select, filter, sort, join or FetchXML, or in a shared column list the job takes over. A filter on one would drop rows without an error. The job never reads all columns.

**414e and the apply, the BFF**
1. It reads the secured columns, as the application, only for lines whose right this reader may open. The answer carries the result only ("held for a person", "cannot be compared"), never the column's value or the reason in the data.
2. A read that fails, or a row that is gone, stays "not checked". It is never shown as "not held" or "valid".
3. A line whose Task has a seal that does not check out is shown as "cannot be compared", without the job's old and new values, and is never applied.
4. A held total appears only when every line this reader sees was checked, so never from one page of several. Otherwise the text says how many of the reader's own lines were checked. `sprk_heldcount` stays empty.
5. Before anything is applied, both are checked again per Task, under the same guard as the write. A check made for the report does not count.

This goes back to uac-r2 with 414c's code. If the BFF's check costs too much for the report, uac-r2 gets the numbers before the shape changes.
