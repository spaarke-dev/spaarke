# Task 510: Dual-path verification

> spaarke-rules-engine-r1 task 510 (FR-34; design 9.0 step 4, 9.1 step 5). Built in worktree `spaarke-wt-rre-t409c` (folder name historical), branch `work/spaarke-rules-engine-r1-t510`, from master 396ea25d18. No live change of any kind, no push. Built against the 500 seams only (`Services/Rules/Intake/Gate`); the 500b adapters (IP lineage) are not needed and not touched.

## 1. What was built

All under `src/server/api/Sprk.Bff.Api/Services/Rules/Intake/DualPath/` (namespace `Sprk.Bff.Api.Services.Rules.Intake.DualPath`, all `internal`).

| File | What |
|---|---|
| `DualPathVerifier.cs` | `Verify(first, second)`: pure, no dependencies, no AI call, no logging. Compares right, Action type code, office date, every fact both paths extracted, and the computed plans (when both candidates carry one and right, code and date agree). Agreement goes through `CandidateDeduper.Merge` (one candidate, both sources, the deduper's band) and sets the marker. Any disagreement is red (except when both readings were already handled, K9). |
| `DualPathPlanComparer.cs` | Compares two `ProposedPlan`s by what they compute (per intent: kind, rule key, member key without its block prefix; the intent's presence and its dates), not by hash. A plan that does not parse, or has no text (null, empty, blank), is a difference. |
| `DualPathModels.cs` | `DualPathOutcome`, `DualPathSide`, `DualPathDifference`, `DualPathVerdict`, `DualPathCodes` (stable reason codes, the marker `dual-path agreed`, the constant escalation sentence). |
| `Infrastructure/DI/RulesModule.DualPath.cs` | `services.AddSingleton<DualPathVerifier>()` (concrete, no interface: ADR-010). |

Tests: `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/DualPath/` (verifier, plan comparer, registration).

## 2. Decisions (all settled inside the 500 contract; none changes a 500 file)

- **D-510-1 The caller pairs the candidates.** The dedupe key includes the office date (D-500-6), so two paths that disagree on the date are two candidates under two keys, and no store lookup finds the pair. The channel or job that knows both describe one office action (same source document, same office reference) hands both to `Verify`. The verifier does not pair and does not read the store. Pairing by right + code alone would false-red two genuine office actions of one type.
- **D-510-2 "Marked" lives on the verdict, not on the candidate.** `DocketCandidate` has no field for it and the 500 contract is not widened here (hand-off question Q-510-1). Red is carried on the candidate itself (below), so a red result survives storage; the agreed marker is derivable (`Sources` cites two readings) and carried on the verdict for the review card.
- **D-510-3 Agreement reuses the deduper's merge.** One candidate, both sources, facts unioned, the stronger resolution method kept, band by the deduper's rules: yellow when either path was yellow and none failed a post-check or conflicts; red otherwise. Agreement therefore cannot lift a failed post-check (a test pins it). Never green: the band type has no such member, and a sweep of ~25,000 pairs asserts it.
- **D-510-4 Disagreement is red and both values are on the candidate.** The authoritative reading's right, code, office date and plan stand; both sources are cited; both values are written as `ExtractedFact`s of one name (`dualPath.officeDate`, `dualPath.rightId`, `dualPath.actionTypeCode`, `dualPath.plan:...`), and a fact both paths extracted keeps both values through the union. That makes `CandidateDeduper.HasConflict` true, so the deduper's hard-red reason `FactsConflict` is recomputed on every later merge and a third signal cannot lift the candidate back to yellow (a test pins it; without it the verifier's own reason codes, which are not in `GateCodes.HardRed`, would be dropped by the next merge).
- **D-510-5 Authority order.** Deterministic resolution (code, form, title) over the AI interpreter's, then the authenticated feed over third-party data, email and request, then candidate id (so `Verify(a, b)` equals `Verify(b, a)`). Design 9.0 step 4: "the authenticated feed wins, and the mismatch is shown".
- **D-510-6 Outcome precedence.** Right, then Action type code, date, plan, facts. A different right stops the comparison (nothing else is meaningful until a person decides the right; the escalation note is a constant sentence with no right, code or date in it, ADR-015). Plans are compared only when right, code and date agree (they differ as a consequence otherwise). Every difference is still listed.
- **D-510-7 Plans are compared by dates.** Each path's dry run names its own Action id, which the evaluator hashes into every intent id and block id, so two correct plans for one office action never share a hash (a test shows it). A member key's block prefix is dropped only when it is the block id of the plan's OWN Action (`BlockKeys.BlockId(plan.Source.ActionId, rule key, rule version)`); a remedy added to an OPEN block of an earlier Action carries that block's id, identical in both plans, and keeps it, so two plans aimed at different open blocks differ (fix round 1; the first version stripped any `sha256:` prefix). Release and engine version are not compared. A plan with no counterpart (only one path has a plan) is not compared (`PlanCompared` false); an unreadable plan is red.
- **D-510-8 A handled candidate is never reopened, and a disagreement is never yellow with nothing red (rewritten in fix round 1; the first version returned the handled candidate unchanged on a disagreement, which was yellow with no red on it).** If either candidate is confirmed, corrected or dismissed, an agreeing copy only adds its source (the deduper's rule). On a disagreement the handled candidate is left exactly as it is and the red candidate is the PENDING reading: its own key, both values as conflicting facts, the handled reading's sources cited. If both were handled, the authoritative one is returned unchanged with the differences on the verdict (K9 below).
- **D-510-9 AI vs deterministic needs no second code path.** The AI interpreter's reading is a candidate with `ResolutionMethod.Ai`; a different Action type code is `ActionDiffers` (red, both codes, the map's code stands); the same code is agreement and the deterministic resolution is kept.

## 3. Not done, and why (questions for uac-r2 / the owner)

- **Q-510-1 Persisting the marker and the differences.** The verdict is returned, not stored. Option A (recommended when 501 shows the pair): add one nullable `Verification` member to `DocketCandidate` (outcome, marker, differences, note), additive in the payload, set by whoever stores the verdict; the red conflict facts above already survive without it. Option B: derive "agreed" at read from the sources and recompute the differences from the facts. Needs the 500 contract owner's go either way.
- **Q-510-2 Who pairs and calls the verifier.** 505 (email), 502/503 (feed) and 511 (requests) each know their source document; nothing calls `Verify` yet. The call site is where a signal's submission finds a candidate under another date but the same right, code and source document. Not built here (no call site exists, ADR-010).
- **Q-510-3 The first half of FR-34 (stated response period vs the engine's computed period).** TASK-INDEX maps FR-34 wholly to 510, but the 510 brief, the POML and the acceptance criteria specify the path-versus-path comparison only, and design 9.0a step 5 lists the stated-versus-computed check among 508's deterministic post-checks. It needs content this task does not have: the Action type's stated-period fact name and unit, which plan member is the response deadline, and a tolerance. Recommendation: 508 owns it and calls the existing `FailedChecks` seam; if the owner wants it in 510, a separate brief should name the three inputs.
- **Q-510-4 Fact text comparison.** Fact names and values compare as exact text (fix round 1: they were trimmed, while the deduper's merge and `HasConflict` compare exactly, so a verdict could say Agreed over a merged candidate that was red with `FactsConflict`; whitespace is now a red difference, the safe direction), so "2026-12-01" and "1 December 2026" in one fact name read as a difference (red, the safe direction). Date-valued facts should be normalised by the extractor (506) before they reach a candidate.
- **Q-510-5 Telemetry.** The design lists "dual-path mismatches" as a metric (input design v0.2). The verifier logs nothing (the values are client data); the caller counts outcomes by `DualPathOutcome`.

## 4. Component justification (CLAUDE.md section 11)

| Class | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `DualPathVerifier` | the 500 deduper (reused for the merge), the candidate contract | a comparison step on top of it, in its own folder: the deduper cannot do it, because its key holds the office date and it reports no plan or right conflict | conflicting sources pass silently, as one candidate or as two nobody connects (FR-34) |
| `DualPathPlanComparer` | `PlanJson` (the reader), `OutcomePlan` | compares intents by dates; the plan hash cannot (the Action id is hashed into it) | a 1-day plan difference between paths passes |

Placement (section 10; `bff-extensions.md`): the BFF, beside the intake the channels call. No endpoint, no package, no background work, no Dataverse column, no AI call; one registration, in `RulesModule.DualPath.cs` only.

## 5. Results

| Gate | Result |
|---|---|
| Build `Sprk.Bff.Api` (Release publish also built) | 0 warnings, 0 errors |
| `dotnet format whitespace --folder --verify-no-changes` on the 8 changed `*.cs` | clean |
| `FullyQualifiedName~Rules.DualPath` | 33 passed, 0 failed (23 verifier including 3 theory rows, 8 plan, 2 registration) |
| Filter `Intake\|Candidate\|DualPath\|Verification` | 1874 passed, 0 failed, 4 skipped |
| Seam `Sprk.Bff.Api.Tests.Seam.Rules` | 62 passed, 0 failed |
| ArchTests | 3481 passed, 0 failed. The first run failed `ADR-038 B3: no DI-registration assertions`: my registration test resolved the verifier from a container and asserted non-null. Removed; the descriptor and constructor assertions remain. |
| Full unit suite (`Sprk.Bff.Api.Tests`) | 65,812 passed, 1 failed, 47 skipped: `ProvisionProjectIdempotencyTests...FailsLoudlyAndLogsTheContainerId` (the known load flake, #2543); re-run alone: 55 passed, 0 failed |
| `dotnet list package --vulnerable --include-transitive` | no vulnerable packages; no package added, no `.csproj` / props change |
| Publish size (Release, framework-dependent linux-x64, PDBs included, PowerShell `Compress-Archive` Optimal, fresh short-path worktrees) | master side 43.34 MB, branch 43.32 MB, delta -0.02 MB (noise), 185 files each side. Caveat: `origin/master` moved one commit (098dd79cd6) between my branch base (396ea25d18) and the measurement, so the master side is base + 1 foreign commit; the folder adds three small files and no package, so the true delta is below measurement noise. Worktrees removed through `Remove-WorktreeSafe.ps1`. |
| `/conflict-check` | BFF hot path (tag `bff-api`). No open PR touches `Rules/Intake/DualPath`, `RulesModule.DualPath.cs` or `Rules/DualPath` tests (open rules-engine PRs checked: #4334, #4290, #4289). Soft warn only: the rules-engine worktrees share the BFF surface. |
| `check-task-status-drift.ps1 -Project spaarke-rules-engine-r1` | task 510 not listed. Six other tasks drift (407, 413, 418, 420, 421, 500: the POML still says `not-started` while the index says merged); pre-existing, not touched here (reported to the operator). |

### Seeding proof (every must-fire)

Each mutation was applied to the source alone, the `Rules.DualPath` suite run, and the file restored byte for byte. All 17 fail at least one test; the 3 that first failed to build or did not fail were corrected (two unreachable-code build errors rewritten as non-constant mutations; one mutation that no test caught led to a stronger test, commit e1574c1c10).

| Mutation | Tests failing |
|---|---|
| agreed marker not set | 3 |
| date comparison skipped (1-day difference) | 12 |
| right-difference escalation note dropped | 1 |
| disagreement band set to yellow | 8 |
| AI reading outranks the deterministic one | 11 |
| authority order depends on argument order | 1 |
| plans never compared | 5 |
| plans compared by hash instead of by dates | 6 |
| block-id prefix not stripped from member keys | 2 |
| unreadable plan skipped | 1 |
| shared facts not compared | 2 |
| conflict facts not written (red not sticky) | 2 |
| handled (terminal) candidate rewritten | 3 |
| verifier's own `dualPath.*` facts compared | 1 |
| agreement forced to yellow (lifts a failed post-check) | 2 |
| same candidate accepted | 1 |
| verifier not registered | 1 |

Review (Step 9.5, FULL): **self-review only**. The `/code-review` and `/adr-check` skills were not run as separate passes and no adversarial-reviewer agent was launched; uac-r2's review is the independent pass. Checked by hand against the ADRs: ADR-010 (concrete registration, no interface), ADR-013 (no AI call), ADR-015 (no client data logged; the escalation sentence is constant), ADR-032 (no seam, so not applicable). Known limits (K): Q-510-4 (exact-text fact comparison), a fact only one path has is not compared, the escalation note is the same constant sentence for every right difference. Defects found and fixed in this task:

- F2 (fixed, e1574c1c10): the `dualPath.*` exclusion from the shared-fact comparison had no test.
- F2 (fixed, d17052c93b): the registration test asserted non-null from a container (ADR-038 B3).

Class grep (Step 9.5 rule 6): the B3 shape `GetRequiredService<...>().Should().NotBeNull()` is what the ArchTest already catches; nothing else to list.

## 6. Fix round 1 (adversarial review findings)

Four fix-now findings and one small defect, fixed in this round; new tests fail before and pass after (seeding below).

| Id | Finding | Fix |
|---|---|---|
| F1 | Fail-open: when one reading was already handled and the outcome was not Agreed, the handled (yellow) candidate was returned and nothing was red. | `Disagreed(...)` is now built on the PENDING reading (red, both values as facts, the handled reading's sources cited); the handled candidate is untouched. Handled states are in the never-green sweep, which now also asserts "any disagreement, with one reading handled or none: a red, pending candidate exists". The old terminal test asserted the wrong thing (the handled candidate returned) and is replaced. |
| F2 | The verifier trimmed fact names and values; the deduper does not, so a verdict could say Agreed over a red merged candidate. | Exact comparison, as the deduper's. Tests: "90" against "90 " is a disagreement; a name differing in whitespace is another fact (the deduper sees no conflict either). |
| F3 | `LocalMember` stripped any `sha256:` prefix, but a remedy or close member key of an open block of an earlier Action carries that block's id, identical in both plans. | Strip only when the prefix is `BlockKeys.BlockId(plan.Source.ActionId, rule.RuleKey, rule.Version)` followed by `/`. Fixture rebuilt (`Dp.Plan(remedy: true)` goes to an open block of an earlier Action; `openBlock`, `ownBlockMember`). Tests: remedies to different open blocks B1 and B2 disagree; same open block and own-block members agree. |
| F4 | `CandidateDeduper` comment named task 509. | Comment now names task 510 (`DualPathVerifier`). |
| K7 | A null or empty `PlanJson` threw (null) or relied on the parser (empty). | Counts as unreadable (red), tested for null, empty and blank. |

### Known limits recorded in this round

- **K5 Fields that are not compared, and why.** Candidate level: `RightMatch`, `SourceDocumentId`, the resolution method and AI confidence, band reasons, sources. They describe how a path reached its reading or where it came from, and differ legitimately between a feed, an email and an AI reading; what is compared is what each path concluded (right, Action type code, office date, shared facts, computed plan). A fact only one path extracted is not compared (nothing to disagree with). Plan level: release, engine version, as-of date, calendar versions, diagnostics, traces and gates, and every intent field other than kind, rule key, member key and the dates listed on `DualPathPlanComparer` (kinds with no date are compared only by presence). They record how a plan was produced, not the dates it computes; a release or engine change that computes the same dates is not a difference worth a reviewer's time. If a field turns out to matter (an owner or a task title), it is added to `DatesOf` with a test.
- **K6 The other reading's key is freed.** A disagreement yields one candidate, under one reading's key. The other reading's key (right, code, office date) then holds no candidate from this verifier, so the same signal re-submitted later finds nothing under its key and looks new. The pairing call site (Q-510-2) must therefore re-pair and re-verify on EVERY submission, not only the first; the verifier keeps no state to do it for the caller.
- **K8 Authority order checks the method before the channel.** `Order` ranks a deterministic resolution (code, form, title) above an AI one first, and the channel (feed, third-party data, email, request) only on a tie. So a title-matched email outranks an AI reading of the authenticated feed. Design 9.0 step 4 says "the authenticated feed wins"; the two rules agree whenever both paths resolve by the same kind of method, which is the normal case, and the AI interpreter is only ever a second reading of a document the map already read. Either way the result is red with both values, so only which reading's key stands differs.
- **K9 Both readings already handled.** The authoritative candidate is returned unchanged (the band is whatever it was, possibly yellow) and the differences are on the verdict only. Nothing pending exists to carry red, and a handled candidate is never rewritten. The call site must treat a disagreement verdict with `Candidate.IsTerminal` as a report for a person, not as a candidate to store.

### Gates (fix round 1)

| Gate | Result |
|---|---|
| Build `Sprk.Bff.Api.Tests` (`--no-incremental`, builds the BFF) | 0 warnings, 0 errors |
| `dotnet format whitespace --folder --include` on the 7 changed `*.cs` | clean |
| `FullyQualifiedName~Rules.DualPath` | 44 passed, 0 failed (was 33) |
| Filter `Rules.DualPath` + `Rules.Intake` | 203 passed, 0 failed |
| ArchTests | 3481 passed, 0 failed |
| Seam `Sprk.Bff.Api.Tests.Seam.Rules` | 62 passed, 0 failed |

One suite at a time (shared machine). The full unit suite was not re-run: the change is confined to the `DualPath` folder, one comment in `CandidateDeduper.cs`, and the `DualPath` tests.

### Seeding (fix round 1)

Each mutation applied to the source alone, `Rules.DualPath` run, file restored and compared byte for byte.

| Mutation (old behaviour restored) | Tests failing |
|---|---|
| F1: a handled candidate returned on a disagreement | 7 (sweep, 3 + 3 handled-state rows) |
| F2: values trimmed again | 1 ("90" against "90 ") |
| F3: any `sha256:` prefix stripped | 2 (different open blocks; remedy present/absent field name) |
| K7: no blank check before the parser | 1 (null `PlanJson` throws) |

rework: fix-round-1 task 510
