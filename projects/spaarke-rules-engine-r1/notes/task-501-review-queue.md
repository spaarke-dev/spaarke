# Task 501: review queue backend

## What it is

| Route (under `/api/rules/review-queue`) | Who | Does |
|---|---|---|
| `GET` | internal user | One page of waiting yellow and red candidates of rights the caller can read |
| `GET /{id}` | internal + Read on the right | Card: sources, evidence spans, facts with grounding, plan preview |
| `POST /{id}/reassign` `/dismiss` | internal + Read and Write on the right | `CandidateDispositions`, unchanged |
| `POST /{id}/confirm` `/correct` | the above + the event create check on the right + every value readable | `CandidateDispositions`, unchanged |
| `GET /labelled-examples` | `SystemAdmin` + docketing administrator | Corrected candidates without identifiers or values |

A missing candidate and one the caller cannot read give the same 404. Read without Write is 403. A candidate store that does not answer is 503 `rules.candidate.unavailable`; until the Dataverse adapter (500b) is registered, that is every route.

Code: `Services/Rules/Intake/ReviewQueue/`, `Api/Rules/RulesReviewQueueEndpoints.cs`, `Infrastructure/DI/RulesModule.ReviewQueue.cs`.

## Access rules settled by review (uac-r2), for this task and 500b

1. **A fact value follows its source.** It is shown only when the caller can read the part it was read from, asked as the caller: the email (`CommunicationThreadReadService.ReadVisibleCommunicationAsync`) or the document (`IAiAuthorizationService`). No part, a part of an unknown form, a part that is gone, or a check that does not answer: withheld (`valueState`). A reader of the right always sees that the candidate exists, its Action type, state and reviewer.
2. **The plan body** is computed from the facts, so it is withheld with any value.
3. **A caller from whom any value is withheld** can neither confirm nor correct: 403 `rules.review.source_withheld`. The facts a correction names are checked the same way. Dismiss follows the write check.
4. **Confirm and correct** also need what an ordinary create of an event under the right needs: `prvCreatesprk_Event` and Read + AppendTo on the right (`RecordRouteAccessAuthorizationFilter.DecideDeclaredTargetAsync`, the decision `IEventsCapability.CreateAsync` asks). Write on the right is also still required.
5. **State** comes from the payload, never from a copied column.

Reuse: `CandidateSourcePart` (the reference form), `CandidateFactVisibility`, `CandidateAuthorization`.

**For every channel that grounds a fact:** `GroundingSpan.SourceRef` is `email:{sprk_communicationid}` or `document:{sprk_documentid}` (`CandidateSourcePart.ToRef`). A fact without it is withheld from everyone, so its candidate can only be dismissed or reassigned.

## Contract added for the store adapter (500b)

`ICandidateStore.QueryAsync(CandidateQuery)` returns a `CandidatePage`, or null for a continuation the store did not issue.

- `Open` scope: Pending, plus Confirmed or Corrected with no Action id. `Corrected` scope: state Corrected.
- Order: earliest source received, then id.
- Filters: owner, band, office, age (`ReceivedOnOrBefore`). The candidate carries no office code, so the adapter resolves it from the right.
- The store returns no count. The reader checks every item's right.

## Behaviour notes

- One store page per request. A page may hold fewer items than asked for while a continuation remains.
- A right read check that faults: the list answers 503; an `{id}` route answers the uniform 404.
- `status`: `open`, `finishing` (confirmed or corrected, Action not yet recorded), `confirmed`, `corrected`, `dismissed`.
- `needsOwner`: a waiting red candidate with no owner.
- Labelled examples need no store of their own: they are the Corrected candidates (`Original` against the correction).

## Differences from the POML

| POML | Built | Reason |
|---|---|---|
| Confirm returns the created Task ids | Returns the recorded Action's id | D-500-1: confirm records the Action; the evaluation job creates the Tasks |
| `LabelledExampleStore` | No store; a projection | The corrected candidate already holds both sides |
| Every red item has an owner after triage | Unowned red items are flagged; reassign assigns | No routing rule chooses an owner yet |

## Open items

1. **Escalation (POML): evidence text.** A span holds a source reference, a start and a length. No reader returns a part's text, as the caller, in those positions. The card returns spans with `textState: "withheld"` and no text. To show text, add a caller-scoped text reader for emails and documents whose positions match the ones extraction records.
2. **Reassign** needs a reader that answers whether a named user can read a right. The registered one answers no, so reassign returns 422 `rules.candidate.assignee_invalid` until it exists (500b).
3. **Office filter** is meaningful once the adapter resolves a right's office.
4. **Grounding by the channels.** The office feed processor emits facts with no source part, and the document extraction spans (`DocketSourceSpan`, by part index and name) are not yet turned into `GroundingSpan` references. Until the channels write the reference form, candidates with such facts cannot be confirmed (rule 1 and 3).
5. **Office date** is a field of the candidate, not a fact with a source part: it is shown to every reader of the right.
6. **Signal ambiguity** (task 115): the candidate contract does not carry `IsAmbiguous` or `AlternativeEntryIds`, so the card cannot show them. It needs those fields on `CandidateResolution`, written by the channels.

## Component justification (root CLAUDE.md section 11)

| New surface | Existing | Extension | Without it |
|---|---|---|---|
| Review queue routes | Closure and interactive routes act on Tasks and Actions; no route reads candidates | The `/api/rules` group is extended with one area file | A person cannot see or disposition a candidate, so no yellow or red candidate ever becomes work |
| `ReviewQueueService` | `CandidateDispositions` acts on one candidate by id | Listing and projection are reads with a different caller; adding them would give the disposition class two responsibilities | No list and no export |
| `RequireReadableCandidate` / `RequireWritableCandidate` | `RecordRouteAccessAuthorizationFilter` decides on a record id in the route | The write half reuses its decision; the route names a candidate, so the right must be looked up first | The card and dispositions could not be authorized per right |
| `RequireConfirmableCandidate` | The ordinary event create asks the same create check | Its decision is called, not copied | Write on a right would be enough to create work under it |
| `CandidateFactVisibility` | The email reader and the document authorization service each decide one record | It only maps a fact's source part to the reader for it | Values would be shown to callers who cannot read their source |
| `ICandidateStore.QueryAsync` | Find by id and by key only | One method on the existing interface | The queue cannot be listed |

## BFF placement justification

The code is in the BFF (`.claude/constraints/bff-extensions.md`; design 16.3): it needs the caller's identity and record rights, the candidate store, and the Action recorder that feeds the job pipeline. No new package, no new interface, no background work, no AI dependency.

## Checks

- Publish size, compressed: 44.09 MB at the branch point, 44.12 MB with this change (+0.03 MB, 185 files both), same commands.
- `dotnet list package --vulnerable --include-transitive` (2026-12-26): no vulnerable packages.
- ArchTests ledger rows added (`RouteAuthorizationGuardTests.Ledger.cs`): one `GovernedFiles`, one `AdminOnlyRoutes` group, one `HandlerDecisions`, three `CreditedForms`, `ICandidateAccess` in `DecisionServices`, endpoint file count 175 to 176. ArchTests are run by the coordinator.
