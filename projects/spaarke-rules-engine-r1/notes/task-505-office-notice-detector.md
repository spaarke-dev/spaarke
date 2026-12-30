# Task 505: Office-notice detector and asset match

Branch `work/spaarke-rules-engine-r1-t505` (worktree `C:\code_files\spaarke-wt-rre-t505`), on top of task 500's candidate contract and gate (001919f486). FR-31, design 9.1. Status line for the main session: built and tested, flag default off, call site not wired (open item 1).

## What was built

All under `src/server/api/Sprk.Bff.Api/Services/Rules/Intake/OfficeNotice/` (namespace `Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice`, every type `internal`):

| File | Role |
|---|---|
| `OfficeNoticeDetector.cs` | `IStructuralDetector` (rung 3 of the Communication engine). `Detect` answers a `StructuralMatch` (category `office-notice`, obligation `deadline-response`, confidence 0.85 placed / 0.70 unclassified, provenance `structural:office-notice:<code\|form\|title\|unclassified>`) and never a record. `Recognise` is the full reading (the processor and the tests call it). |
| `OfficeNoticeReader.cs` | Pure text reading: labelled application/serial/registration/patent numbers (parents, priorities, cited references skipped), labelled office date (forwarding-header `Date:` ignored, conflicts and unreadable labels named), the scan text. |
| `OfficeNoticeRouting.cs` | A foreign associate's report or a client's instruction (asset reference plus instruction/report phrases, never applied to a sender on an office domain) is routed to the docketing intake harness (task 511) as `IpReport` / `IpInstruction`. |
| `OfficeSignalMapSource.cs` | Holds one `SignalMapResolver` per release (task 115); filled from the rules store by the processor only. |
| `OfficeNoticeSeams.cs` | The two seams (below) and their fail-closed defaults. |
| `AssetMatcher.cs` | The five-step asset match. |
| `OfficeNoticeProcessor.cs` | Release load, recognise, match, build a `CandidateSignal`, submit through task 500's `CandidateIntake`. |
| `OfficeNoticeOptions.cs` | `Rules:OfficeNotice` (`Enabled` default false, offices, scan caps). |

Registration: `Infrastructure/DI/RulesModule.OfficeNotice.cs` (the whole area) plus ONE line in `CommunicationModule.cs` (the detector into rung 3, resolving the singleton). `CommunicationService.cs` is untouched (`git diff` empty for it).

## Reading rules (what the detector does)

- **Office** from the sender domain (the office's domain or a sub-domain; look-alikes such as `uspto.gov.example.com` and `notuspto.gov` are not it) or, for a forward from a firm, from the office's name in the text. Built-in: US only (the US maps are the content that exists, task 209); another office is added through options together with its signal map (task 512).
- **Signal** lifted from the text and resolved by task 115's `SignalMapResolver`: `Document Code:` lines and `[CODE]` in the subject (kind `IfwDocumentCode`), PTOL/PTO forms, every line (the subject whole and its " - " parts first) as title and template fingerprint. The IP type (US: application/patent number is a patent, serial/registration number a trademark) is passed to the map so a title shared by a patent and a trademark notice resolves. Best precedence tier wins; two different Action types in the best tier are a red conflict and nothing is picked. A code outranks a misleading title. An email never earns green (trust capped at yellow; the gate has no green anyway).
- **Unplaceable** office email (office, numbers and date, but no map entry): `OfficeNoticeUnclassified`, handed on for the AI interpreter (task 508); it is never given an Action type.
- **Date** is read deterministically from labelled lines (Mail Date, Issue Date, Notice Date, ...), not by task 506's AI extraction (deterministic first, AI is the last step; 506's `DocketFieldExtractor` remains for the glue in 509/510).

## The IP seam and how it maps to `IpRightNumberMatcher` (commit 0b520a08d3)

IP's class (on `origin/work/spaarke-ip-module-r1` only, read with `git show 0b520a08d3:src/server/api/Sprk.Bff.Api/Services/Ip/IpRightNumberMatcher.cs`; nothing of it copied):

```
public sealed class IpRightNumberMatcher
{
    Task<IpRightMatch> MatchAsync(string? officeSt3Code, string? printedNumber, IpNumberKind? numberKind, CancellationToken ct);
}
enum IpNumberKind { Application, Registration, International }
enum IpRightMatchOutcome { None, Matched, Ambiguous }
record IpRightMatch(IpRightMatchOutcome Outcome, IReadOnlyList<Guid> RightIds, string Code);
```

Our seam (`OfficeNoticeSeams.cs`) mirrors it name for name with an `Office` prefix: `IOfficeNumberMatcher.MatchAsync(string? officeSt3Code, string? printedNumber, OfficeNumberKind? numberKind, CancellationToken ct)` returning `OfficeNumberMatch(Outcome None|Matched|Ambiguous, RightIds, Code)`. (The brief wrote `Match(...)`; IP's method is `MatchAsync`, async, and the seam follows it.)

**Fail-closed default**: `UnavailableOfficeNumberMatcher` answers `None` with code `office_number_matcher_unavailable`, registered with `TryAddScoped`. Result with the default: every notice is an `Unresolved` outcome (`rules.office.asset_none`), never a guessed right.

**Wiring needed once IP's file reaches master** (one registration plus a small adapter; put both in `RulesModule.IpIntegration.cs` or wherever the IP integration registrations live, registered AFTER `AddOfficeNotice` so it wins over the `TryAdd` default):

```csharp
// Services/Rules/Intake/OfficeNotice/IpRightNumberMatcherAdapter.cs (or next to the IP integration)
internal sealed class IpRightNumberMatcherAdapter(IpRightNumberMatcher inner) : IOfficeNumberMatcher
{
    public async Task<OfficeNumberMatch> MatchAsync(string? office, string? number, OfficeNumberKind? kind, CancellationToken ct)
    {
        var match = await inner.MatchAsync(office, number, kind is null ? null : (IpNumberKind)(int)kind, ct);
        return new OfficeNumberMatch((OfficeNumberMatchOutcome)(int)match.Outcome, match.RightIds, match.Code);
    }
}

services.AddScoped<IOfficeNumberMatcher, IpRightNumberMatcherAdapter>();   // the one line
```

The enums are declared in the same member order as IP's (`Application, Registration, International`; `None, Matched, Ambiguous`), so the casts are exact; a mapping test in the adapter's PR should pin that. When the adapter lands the interface has two implementations and drops out of the ADR-010 1:1 list (ceiling 181 goes back to 180). Also then: replace `OfficeNoticeReader.Numbers` with IP's `IpOfficeNumberExtractor` (IP has an extractor and an `IpOfficeNumberRung`; ours is a narrow duplicate kept only because that code is not on this branch).

## Asset match (design 9.1 step 2)

`AssetMatcher.MatchAsync` stops at the first step that finds any right:

1. printed office numbers through `IOfficeNumberMatcher` (exact match; two numbers naming two different rights, or an `Ambiguous` answer, is ambiguous and ends the match);
2. `IdentifierReverseLookupRung`; 3. `ThreadContinuityRung`; 4. `ParticipantCorrelationRung`: the existing rungs, asked as they are and filtered to `sprk_ipright` targets (a matter or person target is context only). Exact only when a single right at confidence at least 0.85 and not participant correlation; otherwise weak (the gate turns weak red);
5. AI suggestion (`IOfficeAssetSuggester`), last, suggestion only: always weak, never exact; the default `NullOfficeAssetSuggester` suggests nothing and calls no model (ADR-018/032). Task 508 registers the real one.

A step that faults is a step that found nothing (type logged, never content). Two rights at one step are `Ambiguous`; a weaker step never picks between them.

## What the processor decides (never a guess)

`OfficeNoticeProcessor.ProcessAsync` outcomes: `Disabled` (flag off, nothing read), `NotAnOfficeNotice`, `RoutedToIntake` (with `IpReport`/`IpInstruction`), `Unclassified`, `Unresolved` (ambiguous signal, no/unreadable/conflicting office date, no right, two rights; reason code plus the tied entry or right ids), `Candidate` (yellow or red through `CandidateIntake`; dedupes with other channels by right + Action code + office date), `Unavailable` (no release in force or the store refused). An office date later than the day the email arrived (plus a day) fails the post-check `rules.office.date_after_receipt` and the candidate is red. Facts carry the printed numbers (`assetNumber`).

## Decisions

- **D-505-1 Seam not copy** (brief): see above. No IP code on this branch.
- **D-505-2 Step 2 is not on `sprk_externalidentifier`.** The brief says `IdentifierReverseLookupRung` on `sprk_externalidentifier`; in code that table holds invoices and matters, and the rung only covers the seven core types of `sprk_recordtype_ref`, and no existing rung returns a `sprk_ipright` today (no ipright in `RegardingFieldMap` on master). No new rung type was built (the brief's escalation trigger); steps 2 to 4 are wired and filtered to rights, and yield rights only once IP's regarding-field work lands. Until then step 1 (the IP matcher) is the effective path. Open question 3.
- **D-505-3 Reading is deterministic; precision first.** No notice is placed unless a signal-map entry says so; an unplaceable notice is unclassified, not guessed.
- **D-505-4 Detector stays flag-gated and cold.** `Rules:OfficeNotice:Enabled` default false; even when on, the singleton detector places nothing until the processor has published a release into `OfficeSignalMapSource` (the detector is sync, the store is async and scoped).
- **D-505-5 Sender-domain hygiene**: sender-domain match is exact-or-sub-domain; the corpus's `.example` domains are added only in tests.
- **D-505-6 Name phrase** is `United States Patent and Trademark` (no `Office`) plus `Commissioner for Patents/Trademarks` and `USPTO`, because the corpus's text-layer variants misread letters (`Offlce`).

## Tests (all under `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Intake/OfficeNotice/`)

Counts (final run on the committed tree): 72 tests in the OfficeNotice area, 72 pass (corpus 5, detector 17, reader and asset matcher 29, processor 14, signal-map source 3, registration 4; theory rows counted). `--filter FullyQualifiedName~Rules`: 2489 total, 2473 pass, 16 fail (all "408 ..." Provenance-endpoint tests, open item 7). Full ArchTests: 3385 of 3385 pass (ADR-010 ceiling 181). `dotnet format whitespace` on the 19 changed `.cs` files: no changes. Corpus golden (task 012, 184 items: 144 positives = 18 Action types x 8, 40 negatives): detection precision 100% (0 negatives detected, 0 wrong Action type); all 144 positives are detected (57 placed on their Action type, 87 flagged unclassified for the interpreter); recall on the positives a signal map can place (code/title signals the map resolves, oracle = the map asked with the corpus-labelled signals and IP type) is 57/57. The 87 not placed are: 36 interpreter-only paraphrases (no code or title, by design of the corpus), 15 whose standard title is not a title in the 209 maps ("Notice of Abandonment", "Final Office Action", "Notice of Publication" - a map content gap for task 209/512, listed here), and the Actions whose catalog code is null in `corpus-expectations.json` (no catalog Action). Task 013 defines no detection-precision number (its U-11 gate is for the AI interpreter: 0 negatives at or above the high threshold, 0 errors per type); this task applies 013's strictest reading, 100% precision, as the floor, and U-11 holds: the corpus is synthetic and narrow, so the figures are floors for clean input and task 509 calibrates on redacted real mail.

Mutation proof (each fails the named test with the line changed, passes restored): header-date skip removed; `sprk_ipright` filter removed; `date_after_receipt` check removed; AI step made exact.

## Placement Justification (CLAUDE.md section 10; `.claude/constraints/bff-extensions.md`; design 16.3)

The BFF (`Sprk.Bff.Api/Services/Rules/Intake/OfficeNotice`): the asset match uses the Communication engine's own rungs (BFF services), the candidate is written through task 500's store (the Dataverse write path lives in the BFF), and the detector must be an `IStructuralDetector` in the BFF's rung 3. Pure recognition (reader, routing phrases) holds no I/O and could move to `Spaarke.Rules` with the task 512 per-office readers; kept here because it is tied to `NormalizedMessage` (a BFF type). The AI `PublicContracts` facade is not touched (no AI call is made by this task).

## Component justification (CLAUDE.md section 11)

1. Existing: `IStructuralDetector` + the four detectors (CourtEFilingDetector is the closest), the rungs, task 115's `SignalMapResolver`, task 500's gate/intake, IP's `IpRightNumberMatcher`.
2. Extension: the detector IS an `IStructuralDetector` (no new detection engine); the matcher reuses the rungs; the candidate goes through the existing gate. New surface is the two seams, `AssetMatcher` (the ordered, rights-only, fail-closed composition no existing component does), the reader and the processor.
3. Cost of doing nothing: office mail would keep landing as an unclassified email with no candidate, so no Action would ever reach the confirm queue from the most common channel (FR-31).

ADR-010 1:1 interface ceiling raised 179 to 181 in `tests/Spaarke.ArchTests/ADR010_DITests.cs` with a dated justification (two seams with one implementation each; each drops out when its second implementation lands: the IP adapter, task 508's AI suggester). NOTE for the merge: other sessions in parallel (task 422, review fixes) may also edit that constant; resolve by summing the increments.

## Publish size and packages

- No `.csproj`, `Directory.Packages.props` or lock-file change in this task (`git diff --stat` shows source and tests only): no package added, so no new CVE surface; `dotnet list package --vulnerable` result recorded below.
- `dotnet list package --vulnerable --include-transitive` on `Sprk.Bff.Api`: "has no vulnerable packages".
- Publish-size delta: not measured as a Release publish against a fresh master build (the machine was saturated by other sessions' builds and test runs; a full publish pair did not fit). Because no package changed, the delta is the growth of `Sprk.Bff.Api.dll` alone: the Debug build of this branch is 35,595,264 bytes against 35,557,888 for the sibling worktree's build of the base plus the K3 fix, about +37 KB (Debug, includes symbols' effect only on the dll itself). The last measured total on master is 42.09 MB (PR #3907, 2026-12-08), so this task is far under the +5 MB and 55 MB thresholds. The owner or the main session should take the Release publish figure with the PR if a hard number is wanted.

## Open questions and items for the main session

1. **Call site**: nothing in the inbound pipeline calls `OfficeNoticeProcessor.ProcessAsync` yet (the pipeline files are shared with intake-pipeline-r1 and PR #3907). The one call to add: after the email is stored and normalised, `await processor.ProcessAsync(new OfficeNoticeInput(message, communicationId, emailDocumentId), ct)` and, on `RoutedToIntake`, hand the email to task 511's harness with `RequestType`. Until then the flag-on detector only contributes its rung-3 category. PR #3907 (merged 2026-12-08, task 158, email filing safety net) was checked: it gives the email-document filing mirror and `EmailDocumentFilingMirror.CreateFiling` (documents are filed like their email at create; only a Resolved email is confirmed). It adds no hook for a docketing step and no change this task needs; the useful consequence is that the `.eml` document an office-notice candidate cites as `SourceDocumentId` is filed with its email, so the candidate's source follows the email's filing. The call site belongs next to the inbound step that creates that document, which is in files #3907 changed.
2. **Unresolved notices have no stored home** (task 500 notes, item 5): an `Unresolved` outcome carries its reason and tied ids and is logged by code; the red queue and the unmapped-signals list (task 115) need the 500b adapters to hold them.
3. **Steps 2 to 4 yield rights only after IP's regarding-field and right-roster work lands** (D-505-2). Owner/IP question: should `sprk_externalidentifier` carry rights, or is IP's matcher the only lookup (recommended: the matcher only; then steps 2 to 4 can be dropped to keep the match simple)?
4. **The 15 titles missing from the 209 maps** (list above) are content for task 512's map work.
5. **511 harness**: consumes `RoutedToIntake` + `DocketIntakeRequestType`; the type enum lives here and may move to the harness when 511 lands.
6. **Corpus is synthetic** (U-11): precision/recall are floors, not production thresholds.
7. **Pre-existing failures outside this task**: 16 tests named "408 ..." (`FullyQualifiedName~Rules`) fail with `Body was inferred but the method does not allow inferred body parameters` (the Provenance endpoint, parameter `provenance`); they belong to the parallel 408 review-fix session, not to this task.

rework: none task 505

## Main session decisions (2026-12-11, on merge e5dab23596..)

- **Asset match:** IP's number matcher is the only right lookup. Rungs 2 to 4 (identifier reverse lookup, thread continuity, participant correlation) are dropped from the office-notice match before the flag is turned on; `sprk_externalidentifier` does not carry rights. This goes in the follow-up that adds the IP adapter.
- **Follow-ups, owned by this project:**
  - the IP adapter, plus replacing `OfficeNoticeReader.Numbers` with IP's `IpOfficeNumberExtractor`, once the IP branch is on master;
  - the inbound-pipeline call site, coordinated with intake-pipeline-r1 and #3907;
  - the unresolved-notice home (500b).
  The flag stays off until all three land.
- **Map content gap** (Notice of Abandonment, Final Office Action, Notice of Publication): task 512.

## A time-out has an outcome of its own (2026-12-26)

Every pattern has a time limit of one second, measured on the clock, so a busy machine can reach it on ordinary mail. The five places that caught the time-out answered as if nothing was there. Now nothing catches it below `OfficeNoticeDetector.Recognise`, which drops what was read so far and answers with the code `rules.office.timed_out`:

| Sender | Detector | Processor | Engine's rung 3 |
|---|---|---|---|
| On an office's own domain | `OfficeNoticeUnclassified` | `Unclassified` | the unclassified signal, as for any unplaced office mail |
| Any other | `Undetermined` (new) | `Unresolved`, for a person | nothing, and one log line |

- **A person, not a retry.** No caller exists that could retry, and a text that always runs out of time would be retried for ever. When the call site lands it may try again on this code first.
- **One log line** for each reading, with the message or communication id, the code and the kind.
- **Patterns in one record** (`OfficeNoticePatterns`), passed to the detector. Tests run without a limit, so they no longer depend on the machine's speed, and force a time-out at one chosen place with a pattern that cannot finish. The limit in production is unchanged, and a test holds it.
- **Component justification.** Existing: the static patterns in three classes. Extension: they are the same patterns, moved. Cost of doing nothing: a time-out could not be forced at each place, and the tests would fail on a busy machine.
- **Same pattern elsewhere in `Services/Rules/Intake`:** none. `DocketSpanVerifier` has time limits and catches nothing, so a time-out there is thrown to the caller, not answered as "no". `SignalMapResolver` answers `PATTERN-TIMEOUT` as unresolved, but the office path gives it no pattern rules, so it cannot happen there today.

**Follow-up:** [#4714](https://github.com/spaarke-dev/spaarke/issues/4714), a pattern time-out of the signal map once this path gets pattern rules.
