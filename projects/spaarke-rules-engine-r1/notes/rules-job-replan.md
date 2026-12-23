# Rules engine job: re-plan of tasks 414, 415 and 416

> Status: **draft for uac-r2's review and the owner** (2026-12-23). No code is written until uac-r2 has reviewed it. Nothing here is a security sign-off.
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
| Identity | A new one for this job. Dataverse: Read only, on the tables it compares; no Create, Write, Delete, Append, Assign or Share anywhere. Azure: receive on its request queue, send on its completion queue, read and write its own container. **It can read restricted rights**, which is its main risk (§5, question 1) |
| Trust rule | Unchanged. The BFF creates every Task, so `IsAppCreated` holds and no second identity is trusted |
| Ownership rules | Stay in the BFF; nothing moves. The bulk entry must refuse a row without a resolved owner |
| Start and stop | Only through BFF routes with the rules administrator check. The job accepts a message only if the BFF's staged run manifest exists and matches it. Stop is a marker the BFF writes and the job checks between chunks |
| Result rows | §3 |
| #4435, #4471 | Still preconditions: #4435 before the job evaluates at volume, #4471 before any docket build is applied |

## 3. Where results are stored

**Proposal: files in the private container, not Dataverse rows.** This replaces both the "per-right result rows" and the shared report file in the 414 task text.

- **Why:** the job then needs no Dataverse write access. It also avoids 33,000 to 95,000 rows per Mid preview, their permanent audit entries, and staging-row removal, which measured about 14 rows/s (volume-sizing §2.9). It settles the open staging-table question for the docket build.
- **Content:** ids, codes and dates only, one line per right.
- **Access:** only the job's and the BFF's identities can open the container. No user role, link or shared key.
- **Reading:** the BFF checks Read on each right as the signed-in user. Rights they cannot read are left out of the lines and of every total.
- **Restricted rights:** a preview leaves out every effectively secure right (unknown counts as secure), as condition (b) of `sprk_rulesimulation` already requires. A docket build keeps each secure family in its own file, because each needs its own approval.
- **Notice:** every report shows the same sentence, whether or not anything was left out: "Covers only rights you can open. Restricted rights are never included in previews." A fixed sentence tells the reader the limits without revealing that hidden rights exist. The docket build gets its own version.
- **Retention:** preview files 30 days; docket build files 90 days, then deleted by a container rule. A storage account has only one lifecycle policy, so these rules must be merged with intake's 7-day rule, never deployed separately.
- **Row totals:** `sprk_rulesimulation` keeps status and ids. Its count columns stay empty for previews, because a stored total would count rights some readers cannot see.

## 4. Effect on users and expected times

These are **calculations from DEV prototype figures**, to be measured again on a customer-sized environment.

**Docket build.** Evaluation is off the BFF. Writing the approved Tasks is not: it uses the BFF's Dataverse allowance. A cap keeps it small:

| Write cap | Mid Base (221,250 Tasks) | Mid Stress (442,500 Tasks) |
|---|---|---|
| 10 rows/s | 6.1 h | 12.3 h |
| **25 rows/s (proposed start)** | **2.5 h** | **4.9 h** |
| 100 rows/s (about the measured prototype speed) | 0.6 h | 1.2 h |

At 25 rows/s the BFF sends one batch of 100 every 4 seconds, outside working hours, and both profiles stay inside the 8-hour target. It pauses on any 429 and stops at the end of the window, then resumes the next night.

**Alternative: the job writes the Tasks itself.** This takes the writes off the BFF's allowance, but the trust rule must accept a second identity, the ownership code must move to a shared library, and the job gets write access to events. Dataverse carries the same load either way. **Not recommended** unless the capped rate still affects users in the re-measurement.

**Impact preview.** Nothing is written to Dataverse, so the case that could miss 15 minutes (about 14 minutes of result rows if every right is affected) goes away. **The new risk is reading.** Today's `ActionPlanEvaluator` makes several Dataverse calls for each Action, one of them an unindexed text search for its evaluate run. The prototype did not include these calls. At 5 calls per right, 100 ms each and 16 in parallel, 95,000 rights would take about 50 minutes. The job therefore needs a reader that fetches rights, Actions, runs and open Tasks in pages, and a measurement before the preview is built on it.

## 5. Questions

**For uac-r2**
1. May one read-only identity serve both runs, given that it reads restricted rights? If not, the BFF would have to export the facts, which puts the portfolio read back on the BFF.
2. Is a private container acceptable as the store, although it does not carry each record's own access? Every read goes through the BFF's check.
3. Is the fixed notice acceptable? It is meant to satisfy both "say that some are hidden" and "a hidden record is absent everywhere" (U-22).
4. Are 30 and 90 days acceptable?

**For the owner, after uac-r2's answer**
1. Approve the job, its identity and its container (ADR-052, ADR-028).
2. Approve the write cap and the hours it may run.
3. Approve the store and the retention periods.
4. Accept that previews never cover restricted rights. A rules administrator would not see a rule change's effect on them.

## 6. Work, in order

The existing task numbers stay; each is split so that one piece is one pull request.

| Piece | What | Waits for |
|---|---|---|
| 414a | Move the rule index and bundle reader (`CompiledRuleIndex`, `ReleaseBundleContent`) from the BFF into `Spaarke.Rules`, one copy, and fix #4435 there | uac-r2's review of this plan |
| 414b | Job host, image, CI and Bicep, with a run that does nothing. Not deployed | 414a |
| 414c | Paged reader of rights, Actions, runs and open Tasks in a shared library, with a test that it gives the same answers as the BFF's reader. Measure it | 414b; a live IP fact source on master |
| 414d | Impact preview: evaluate old and new, compare, write files, resume after a kill | 414c |
| 414e | BFF routes: start, stop, status, and the per-reader report | 414d |
| 415 | Docket build, evaluation half, as a second run type | 414c; onboarding 040, 056 and 063 on master |
| 416 | Reconciliation, approval and the capped apply in the BFF | 415, 417; onboarding 014, 015 and 016 on master; ADR-002 WP-7 amendment; #4471 |
| New deploy task | Deploy the job to DEV. Task 707 covers only the BFF | 414e; owner's go through uac-r2 |

**Live IP facts are a blocker for real data.** Master has only `UnavailableIpFactSource`. IP task 061 (the fact read model) is done on the IP project's branch but not on master. 414a and 414b can go ahead without it.

**Tests that must exist**
- An outsider's report equals an insider's minus the rights they cannot read, with no difference in wording.
- The job's identity is refused a write to `sprk_event`, and to every other table.
- A run killed part-way and resumed gives the same result hash.
- A message without a matching BFF manifest is dead-lettered.
- The apply never exceeds its cap, pauses on a 429, and writes nothing new when repeated.
- A non-administrator gets 403 on every route.

**Component justification (root CLAUDE.md §11).** Existing: the intake engine job and the onboarding job. Extension: intake's parses untrusted documents and must not read Dataverse; onboarding's exists only during migration and can write records. Cost of doing nothing: rule changes go live without a preview (FR-24), and an imported firm starts with no docket (FR-25).
