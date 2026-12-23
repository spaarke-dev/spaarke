# Task 167 (design): the Outlook save no longer waits for the AI classification

Status: **design, not built.** Owner asked for the design 2026-12-23 ("Yes, design it"). uac-r2 agreed 2026-12-23 with conditions, included below (section 6). Building needs the owner's go.
Read against master `269ed21b2f`.

## 1. What takes the time
On build 97 a new email save took 16.5 s. One AI call in the matching step took 3.0 s, plus 0.45 s to read its category list first (operation `bb38c95d4a59d2505109f620ca1d37d8`). It is `AiClassificationRung` ("rung 5"), run by `IncomingAssociationResolver.EvaluateInternalAsync`.

## 2. What the call does, and does not do
It returns labels: category, urgency, obligations, suggested actions, candidate record *types*, a privilege flag and a rationale. It never returns a record:

- `AiClassificationRung.MapResult` sets `Target` and `RegardingFieldName` to null on every match.
- `AssociationStatusMapper.Decide` builds the filing from matches that have both. So the regarding lookups, the status, `AutoFiled`, the conflicts and the confidences are the same with or without rung 5.
- The owner, the container and the Access Permission are derived from the regarding lookups, so they are the same too.

**One later effect, in the job.** Triage can route an UNFILED email to a team by its category (`AssignOwningTeamAsync`, conditional on the row version). It already runs in the job. If the labels are not stored, that email is not routed and its owner stays as it was.

Only two parts of the stored trail (`sprk_associationprovenance`) differ: `signals` and `rungsFired`.

**So it can be deferred for every Outlook save, not only when the user picked a record.** One rule, no condition on the pick.

The other AI step, `SemanticMatchRung` ("rung 4", a record search), stays in the save. It does propose records and can change which record wins a field.

## 3. Who reads the labels
| Reader | When | Effect of deferring |
|---|---|---|
| Enrichment: triage, propose, RI-confidence | In the background job since task 165 | Must run after the labels are stored (section 4) |
| Review panel, CommunicationActions, CommunicationConnections (suggested types and create actions) | When a person opens the email in Spaarke | Labels appear a few seconds after the save instead of with it |
| Suggestion preview endpoints | Evaluate live | None: they do not defer |
| Outlook pane | Uses the preview endpoints, not the stored trail | None |
| Mailbox intake | Its own path | None: it does not defer |

Without this step before triage, triage is skipped (`RunEmailTriageAsync` returns null when there is no classification). That is the main thing the build must not break.

## 4. Design
1. **Save.** `AssociationContext` gets one flag, `DeferClassification` (default false). `EmailUploadCaptureService.BuildContext` sets it on all of its returns. `EvaluateInternalAsync` leaves out the `AiClassification` rung when it is set.
2. **Job.** `CommunicationPostSendJobHandler`, in the `CapturedIncoming` branch of `EnrichOnceAsync`: after the already-enriched, already-started and review-row checks and `AsCaptured(message)`, just **before** the `:enrich-started` marker, call a new resolver method, `AddDeferredClassificationAsync(communicationId, message, ct)`. Running it before the marker means a crash during the AI call is redelivered instead of losing the whole enrichment.
3. **The new method:**
   - Reads the row's trail and version in **one read**, again on every attempt. Does nothing when the trail already holds an `ai-classify` signal (a redelivery, or a job queued before the deploy).
   - Runs rung 5 with the same rung, prompt and limits.
   - Adds its signals and the rung name to the stored JSON. It edits the JSON node, not the typed record: the review panel writes `overrideReason`, `overriddenField` and `overriddenAt` into it, which the typed record does not know and would drop. Only `signals` and `rungsFired` change; `candidates` and `decision` stay as read, also when a filing landed in between.
   - Keeps the column limit: candidates and existing signals stay; a new signal that does not fit is left out, as `SerializeProvenance` does today.
   - Writes exactly one key, `sprk_associationprovenance`, never the status, a regarding column, the pair or the owner. It uses `IGenericEntityService.UpdateIfRowVersionMatchesAsync` (existing, already a dependency of the resolver; changed in the build from `UpdateRecordFieldsIfUnchangedAsync`, same version check and same conflict exception). If the row changed meanwhile, it reads again and retries, three attempts in all.
   - Stops without a retry when the row no longer exists. Leaves a trail that is not valid JSON as it is, with one Warning.
   - Never throws for an AI or write fault: one Warning, and enrichment goes on without labels. That is today's result when the AI call fails. The host's own cancellation is the exception: it propagates before the marker, so the job is redelivered.
4. **Saving an email that is already in Spaarke but unfiled** (`ReconciledEmailFiling`). This path overwrites the stored trail with the new decision's, and queues no job. Without care, deferring would erase the labels the email already has. So:
   - `ApplyToExistingRecordAsync` carries the row's stored AI signals into the trail it writes, with their `obligations` and `triageCategory`, and the rung name in `rungsFired`. They are selected by the provenance prefix `ai-classify:` (both rung 5 signals start with it), not by category, which is free text from the model. Stored labels that cannot be read never stop the filing. The column limit keeps candidates first.
   - It also carries `overrideReason`, `overriddenField` and `overriddenAt`, which this path erases today.
   - After a filing, `FileIfUnfiledAsync` **always** calls the new method, inside the save. The filing's write is not conditional, so labels a job stored between the read and that write would otherwise be lost. The method does nothing when the labels are there; when they are not, this rare path is as slow as today.
5. **Queue down.** Task 165's fallback runs the job's work inside the save, this step included. Same total as today.

No new endpoint, column, setting, package or DI registration. One new method and one new flag (CLAUDE.md §11: they extend the resolver and the job; without them the save keeps waiting about 3.4 s).

## 5. Expected gain
About 3.4 s per new email save: 16.5 s to about 13 s on the measured save, and a usual one from about 13.6 s to about 10 s. These are estimates from one sample. The number of AI calls does not change. Change is not affected.

What is left in the save after this is about 60 Dataverse calls one after another.

## 6. uac-r2's answer (2026-12-23, by reading the code on master `2a786db259`)
Agreed: (1) the filing, and what is derived from it at the save, cannot change; the semantic search must stay in the save; (2) the one-column, app-only, conditional write needs no `ReparentAsync` and no mirror; (3) carrying the labels over on a re-save. Their conditions are in sections 2, 4, 7 and 8.

**Review:** when built, send uac-r2 the head with a complete run, every test project named. One Opus pass, which can be our own independent review.

## 7. Known limits
- For a few seconds after the save (longer if the queue is backed up) the review panel shows no AI labels, the privilege flag included. No access decision reads that flag.
- A re-save while the first save's job is still pending can make two AI calls for one email.
- During the deploy, a job picked up by the old version finds no labels and skips triage for that email. Low volume; not worth a payload flag.
- The panel's override-reason write has no version check (existing). If a person saves a reason from a form loaded before the labels arrived, it overwrites them. Triage has normally read them by then.

## 8. Tests
- Same envelope evaluated with and without the flag: same status, writes, candidates, conflicts and `AutoFiled`, for a filed, an unfiled, an ambiguous and a semantic-only case.
- The Outlook save makes no classification call, and still makes the record search.
- Mailbox intake and the preview endpoints still classify.
- The job stores the labels before triage reads them; triage gets the same classification as today.
- Unfiled email, category mapped to a team: labels stored, routed as today; labels missing, owner unchanged.
- The job's write holds exactly one key; `candidates` and `decision` are unchanged, also when a filing lands between the read and the write.
- A deleted row stops without a retry; an unreadable trail is left as it is.
- Host cancellation during the AI call leaves no marker and the job is redelivered.
- A second delivery, a delivery that finds the started marker or a review row, and a trail that already has labels, make no AI call.
- An AI fault, a write fault and three version conflicts each log one Warning, and the remaining enrichment steps run.
- `overrideReason` written between the read and the write survives.
- A trail near the column limit keeps every candidate and stays valid JSON.
- Re-save of an unfiled email: stored labels and the override reason survive; labels stored during the filing are restored; a row with none gets them; unreadable labels do not stop the filing.
- Existing `EmailUploadCaptureSeamTests`, `EmailTriageSeamTests`, `CommunicationPostSendTests.CapturedEmail` and `ReconciledEmailFilingTests` updated where they pin the old timing.

Then measure one save on dev the same way as build 97 (needs the owner's go).

## 9. Alternatives not chosen
- **Skip the call when the user picked a record.** Triage, priority and suggested actions would stop for most saved emails.
- **Run it beside the other steps of the save.** The labels are part of the row's create, so the save would still wait for the slower of the two; it saves less and adds concurrency to the filing decision.
- **Defer all matching.** The record search and the rules decide the filing, and the filing decides the owner. Not safe.
