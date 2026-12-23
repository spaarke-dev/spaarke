# Task 167 (design): the Outlook save no longer waits for the AI classification

Status: **design, not built.** Owner asked for the design 2026-12-23 ("Yes, design it"). Building needs the owner's go and uac-r2's view (section 6).
Read against master `269ed21b2f`.

## 1. What takes the time
On build 97 a new email save took 16.5 s. One AI call in the matching step took 3.0 s, plus 0.45 s to read its category list first (operation `bb38c95d4a59d2505109f620ca1d37d8`). It is `AiClassificationRung` ("rung 5"), run by `IncomingAssociationResolver.EvaluateInternalAsync`.

## 2. What the call does, and does not do
It returns labels: category, urgency, obligations, suggested actions, candidate record *types*, a privilege flag and a rationale. It never returns a record:

- `AiClassificationRung.MapResult` sets `Target` and `RegardingFieldName` to null on every match.
- `AssociationStatusMapper.Decide` builds the filing from matches that have both. So the regarding lookups, the status, `AutoFiled`, the conflicts and the confidences are the same with or without rung 5.
- The owner, the container and the Access Permission are derived from the regarding lookups, so they are the same too.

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
2. **Job.** `CommunicationPostSendJobHandler`, in the `CapturedIncoming` branch of `EnrichOnceAsync`: after `AsCaptured(message)` and **before** the `:enrich-started` marker, call a new resolver method, `AddDeferredClassificationAsync(communicationId, message, ct)`. Running it before the marker means a crash during the AI call is redelivered instead of losing the whole enrichment.
3. **The new method:**
   - Reads the row's trail and version. Does nothing when the trail already holds an `ai-classify` signal (a redelivery, or a job queued before the deploy).
   - Runs rung 5 with the same rung, prompt and limits.
   - Adds its signals and the rung name to the stored JSON. It edits the JSON node, not the typed record: the review panel writes `overrideReason`, `overriddenField` and `overriddenAt` into it, which the typed record does not know and would drop.
   - Keeps the column limit: candidates and existing signals stay; a new signal that does not fit is left out, as `SerializeProvenance` does today.
   - Writes that one column with `UpdateRecordFieldsIfUnchangedAsync` (existing). If the row changed meanwhile, it reads again and retries, three attempts in all.
   - Never throws for an AI or write fault: one Warning, and enrichment goes on without labels. That is today's result when the AI call fails.
4. **Saving an email that is already in Spaarke but unfiled** (`ReconciledEmailFiling`). This path overwrites the stored trail with the new decision's, and queues no job. Without care, deferring would erase the labels the email already has. So:
   - `ApplyToExistingRecordAsync` carries the row's stored `ai-classify` and `privilege-flag` signals into the trail it writes.
   - If the row had none, `FileIfUnfiledAsync` calls the same new method after the filing, inside the save. This rare path stays as slow as today and loses nothing.
5. **Queue down.** Task 165's fallback runs the job's work inside the save, this step included. Same total as today.

No new endpoint, column, setting, package or DI registration. One new method and one new flag (CLAUDE.md §11: they extend the resolver and the job; without them the save keeps waiting about 3.4 s).

## 5. Expected gain
About 3.4 s per new email save: 16.5 s to about 13 s on the measured save, and a usual one from about 13.6 s to about 10 s. These are estimates from one sample. The number of AI calls does not change. Change is not affected.

What is left in the save after this is about 60 Dataverse calls one after another.

## 6. For uac-r2 to check
- Section 2's claim: owner, shares, container, Access Permission, status and regarding lookups cannot change.
- The background write touches `sprk_associationprovenance` only, app-only, conditional on the row version. It does not go through the filing writers or the email-document mirror. Is that right for a write that changes no filing?
- Carrying the stored signals over in `ApplyToExistingRecordAsync` (section 4, item 4).

## 7. Known limits
- For a few seconds after the save (longer if the queue is backed up) the review panel shows no AI labels, the privilege flag included. No access decision reads that flag.
- During the deploy, a job picked up by the old version finds no labels and skips triage for that email. Low volume; not worth a payload flag.
- The panel's override-reason write has no version check (existing). If a person saves a reason from a form loaded before the labels arrived, it overwrites them. Triage has normally read them by then.

## 8. Tests
- Same envelope evaluated with and without the flag: same status, writes, candidates, conflicts and `AutoFiled`, for a filed, an unfiled, an ambiguous and a semantic-only case.
- The Outlook save makes no classification call, and still makes the record search.
- Mailbox intake and the preview endpoints still classify.
- The job stores the labels before triage reads them; triage gets the same classification as today.
- A second delivery, and a trail that already has labels, make no AI call.
- An AI fault, a write fault and three version conflicts each log one Warning, and the remaining enrichment steps run.
- `overrideReason` written between the read and the write survives.
- A trail near the column limit keeps every candidate and stays valid JSON.
- Re-save of an unfiled email: stored labels survive; a row with none gets them.
- Existing `EmailUploadCaptureSeamTests`, `EmailTriageSeamTests`, `CommunicationPostSendTests.CapturedEmail` and `ReconciledEmailFilingTests` updated where they pin the old timing.

Then measure one save on dev the same way as build 97 (needs the owner's go).

## 9. Alternatives not chosen
- **Skip the call when the user picked a record.** Triage, priority and suggested actions would stop for most saved emails.
- **Run it beside the other steps of the save.** The labels are part of the row's create, so the save would still wait for the slower of the two; it saves less and adds concurrency to the filing decision.
- **Defer all matching.** The record search and the rules decide the filing, and the filing decides the owner. Not safe.
