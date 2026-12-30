# Task 501: review queue backend

## What it is

| Route (under `/api/rules/review-queue`) | Who | Does |
|---|---|---|
| `GET` | internal user | One page of waiting yellow and red candidates of rights the caller can read |
| `GET /{id}` | internal + Read on the right | Card: sources, evidence spans, facts with grounding, plan preview |
| `POST /{id}/reassign` `/dismiss` | internal + Read and Write on the right | `CandidateDispositions`, unchanged |
| `POST /{id}/confirm` `/correct` | the above + the event create check on the right + every value readable | `CandidateDispositions`, unchanged |
| `GET /labelled-examples` | `SystemAdmin` + docketing administrator | Corrected candidates without identifiers or values, in known words only |

A missing candidate and one the caller cannot read give the same 404. Read without Write is 403. A candidate store that does not answer is 503 `rules.candidate.unavailable`; until the Dataverse adapter (500b) is registered, that is every route.

Code: `Services/Rules/Intake/ReviewQueue/`, `Api/Rules/RulesReviewQueueEndpoints.cs`, `Infrastructure/DI/RulesModule.ReviewQueue.cs`.

## Access rules settled by review (uac-r2), for this task and 500b

1. **A fact value follows its source.** It is shown only when the caller can read the part it was read from, asked as the caller: the email (`CommunicationThreadReadService.ReadVisibleCommunicationAsync`) or the document (`IAiAuthorizationService`). No part, a part of an unknown form, a part that is gone, or a check that does not answer: withheld (`valueState`). A withheld fact shows its name and "withheld" only: no value, span or evidence entry. A reader of the right always sees that the candidate exists, its Action type, state and reviewer.
2. **A typed value.** A correction may name a fact without a span. It takes the span of the candidate's one fact of that name; otherwise it has none, and is shown only to the person who made the correction (`Correction.CorrectedBy`), and only for facts that correction set.
3. **The plan** is computed from facts. A correction drops the stored plan. The card shows a plan body and hash only when every value of the facts and of the original's facts is readable.
4. **Source names.** A source's `signalRef` is returned only when it names a part the caller can read (otherwise the channel and date only); `sourceDocumentId` only when the caller can read that document.
5. **A caller from whom any value is withheld** can neither confirm nor correct: 403 `rules.review.source_withheld`. A span a correction names is checked the same way. Dismiss follows the write check.
6. **Confirm and correct** also need what an ordinary create of an event under the right needs: `prvCreatesprk_Event` and Read + AppendTo on the right (`RecordRouteAccessAuthorizationFilter.DecideDeclaredTargetAsync`, the decision `IEventsCapability.CreateAsync` asks). Write on the right is also still required.
7. **The version.** The card gives `version`, and all four decisions send it back (400 without it). A decision applies only when that is the stored version and the one the route's filter checked; otherwise 409 `rules.candidate.conflict` and nothing is written. Asked of a waiting candidate, and of one whose finishing was stopped, because confirming that one makes the caller its confirmer. A repeat of a decision that is stored is answered (`alreadyDone`), or resumed while it is being finished, whatever version it names. Details: `task-500b-candidate-adapters.md`, "The version of the card".
8. **State** comes from the payload, never from a copied column.

Reuse: `CandidateSourcePart` (the reference form), `CandidateFactVisibility`, `CandidateAuthorization`.

**For every channel that grounds a fact:** `GroundingSpan.SourceRef` is `email:{sprk_communicationid}` or `document:{sprk_documentid}` (`CandidateSourcePart.ToRef`). A channel fact without it is withheld from everyone, so its candidate can only be dismissed or reassigned.

## Contract added for the store adapter (500b)

`ICandidateStore.QueryAsync(CandidateQuery)` returns a `CandidatePage`: the items and `HasMore`. A store that cannot answer throws (503).

- `CandidateQuery.After` is a position, the last row's earliest received date and id, or null for the start.
- `Open` scope: Pending, plus Confirmed or Corrected with no Action id. `Corrected` scope: state Corrected.
- Order: earliest source received, then id.
- Filters: owner, band, office, age (`ReceivedOnOrBefore`). Copied columns may answer them only when the answer cannot miss a waiting candidate (a superset is allowed); the reader checks state, owner, band and age again. The candidate carries no office code, so the adapter resolves it from the right.
- A page with `HasMore` holds at least one item.
- The store returns no count. The reader checks every item's right.

## Behaviour notes

- The list reads store pages until it has one readable waiting item more than the page holds, the store has no more, or 500 rows have been looked at. A continuation is returned only in the first and the last case. Nothing says that a candidate was left out.
- The continuation is a protected token (`ReviewQueueCursor`, 15 minutes) bound to the tenant, the caller, the scope and the filters. Any other token is 400 `rules.review.invalid_continuation`. The export uses the same token with its own scope.
- A right whose read check faults: its items are left out, the right id is logged, and the page says `incomplete`. 503 when no check answered and at least one faulted. An `{id}` route answers the uniform 404.
- `status`: `open`, `finishing` (confirmed or corrected, Action not yet recorded), `confirmed`, `corrected`, `dismissed`.
- `needsOwner`: a waiting candidate with no owner, yellow or red (500b). The card checks the stored reviewer: `task-500b-candidate-adapters.md`, slice 2b.
- Labelled examples need no store of their own: they are the Corrected candidates (`Original` against the correction).
- The export carries an Action type code only when the applied release knows it, and a fact name only when that release or the extraction (`baseDate`, `assetNumber`) declares it; anything else is `unknown`. 503 when the release cannot be read (`ReleaseRulesReader.ReadCurrentContentAsync`). The committed releases declare no facts yet.

- `stopReason` on the card: null while a `finishing` candidate is being finished; otherwise it was stopped and a person has to confirm it again (`right_changed`, `right_closed`, `right_gone`, `tries_spent`, `no_person`, or `stopped` for any other reason).

## Differences from the POML

The two acceptance criteria on Task ids and on red owners are amended in the POML to what is built.

| POML | Built | Reason |
|---|---|---|
| `LabelledExampleStore` | No store; a projection | The corrected candidate already holds both sides |

## Open items

1. **Escalation (POML): evidence text.** A span holds a source reference, a start and a length. No reader returns a part's text, as the caller, in those positions. The card returns spans with `textState: "withheld"` and no text. To show text, add a caller-scoped text reader for emails and documents whose positions match the ones extraction records.
2. Reassign: done in 500b (`task-500b-candidate-adapters.md`, slice 2b).
3. **Office filter** is meaningful once the adapter resolves a right's office.
4. **Grounding by the channels.** The office feed processor emits facts with no source part, and the document extraction spans (`DocketSourceSpan`, by part index and name) are not yet turned into `GroundingSpan` references. Until the channels write the reference form, candidates with such facts cannot be confirmed (rules 1 and 5).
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
| `ReviewQueueCursor` | `SemanticSearchCursor` is bound to a search request and an offset | The same approach for a position and the queue filters | A continuation must hold only for the caller and filters it was issued for |
| `ReviewQueueRelease` (delegate registration) | `ReleaseRulesReader.ReadCurrentContentAsync` | The delegate only names that call, as `OfficeReleaseLoad` does | The export needs the release's codes and declared fact names |

## BFF placement justification

The code is in the BFF (`.claude/constraints/bff-extensions.md`; design 16.3): it needs the caller's identity and record rights, the candidate store, and the Action recorder that feeds the job pipeline. No new package, no new interface, no background work, no AI call.

## Checks

- Publish size (BFF hygiene §10, NFR-01): merge base `f4a184ebcd` 45.18 MB, branch `9f7a42ed0e` 45.22 MB, **+0.04 MB** (185 files both). `dotnet publish -c Release`, framework-dependent linux-x64, `Compress-Archive -CompressionLevel Optimal`, PDBs included, each side from a fresh worktree.
- `dotnet list package --vulnerable --include-transitive` (2026-12-26): no vulnerable packages.
- ArchTests ledger rows added (`RouteAuthorizationGuardTests.Ledger.cs`): one `GovernedFiles`, one `AdminOnlyRoutes` group, one `HandlerDecisions`, three `CreditedForms`, `ICandidateAccess` in `DecisionServices`, endpoint file count 175 to 176. Complete unit tests and ArchTests: the pull request's checks.
- Rules and review queue unit tests on `9f7a42ed0e`: 6508 of 6508 passed.
