# Task 606a: rules browser reads (FR-39)

Ad-hoc task added for task 606 (Rules browser code page): master had no route that lists or reads a release's rules. Routes added in task 210's file, `Api/Rules/RulesStoreEndpoints.cs`, as 606's POML requires.

## Contract (for the 606 code page)

Both routes: `RequireAuthorization("SystemAdmin")` then `RequireDocketingAdministrator()`, the same as `GET /api/rules/releases/current`. Errors are ProblemDetails with `errorCode`.

**`GET /api/rules/releases/current/rules`**

- Query parameters: `jurisdiction`, `ipType`, `ruleType`, `trigger`, `stage` (task 606b: one of the six stages or `unset`, case ignored), `q`, `skip` (default 0), `top` (default 50, max 500).
- Matching ignores case. `jurisdiction` must equal one of the rule's office codes; `ANY` matches only rules scoped to ANY. `q` matches a substring of the rule key or the title.
- 200 body: `{ releaseId, versionLabel, contentHash, total, skip, top, items[], facets }`. `total` counts every match across all pages.
- Each item: `{ ruleKey, version, title, ruleType, jurisdictions[], ipTypes[], trigger, triggers[], stage (606b; null when the rule declares none), assurance, assuranceLabel, effectiveFrom, effectiveTo, sourceCount }`. Items are ordered by rule key, then version. `triggers` is every Action type code of the rule, in its order; `trigger` is the code of a rule with one trigger and is left out for a rule with a list (task 405ad). The `trigger` filter finds a rule by each of its codes.
- `facets`: `{ jurisdictions, ipTypes, ruleTypes, triggers, stages }` (`triggers` counts a rule under each of its codes; `stages` counts a rule with no stage as `unset`; task 606b), each a list of `{ value, count }` sorted by value. Facets always cover the whole release; filters do not change them.
- Errors:

  | Status | errorCode | When |
  |---|---|---|
  | 400 | `rules.rules.query_invalid` | Bad `skip` or `top`, or a `stage` that is not one of the six or `unset` (606b) |
  | 404 | `rules.release.none_applied` | No release has been applied |
  | 503 | `rules.release.store_unavailable` | The release files cannot be read |
  | 503 | `rules.release.unknown_marker` | A rule of the release holds a domain or a trigger this build does not know, or a reserved name; the detail names the rule and the kind (task 405ad) |

**`GET /api/rules/releases/{releaseId}/rules/{ruleKey}[?version=N]`**

- `releaseId` must be URL-encoded: release ids contain `/`.
- With no `version`, or an empty one, the highest version is returned.
- 200 body: `{ releaseId, versionLabel, ruleKey, version, title, ruleType, jurisdictions[], ipTypes[], trigger, triggers[], stage (606b), assurance, assuranceLabel, effectiveFrom, effectiveTo, contentHash, explanation, sources[] }`.
  - `sources[]` uses the provenance lookup's shape: `{ authorityCode, edition, locator, quote, url }`.
  - `explanation` is the output of `RuleExplainer.ExplainRule`.
- Errors:

  | Status | errorCode | When |
  |---|---|---|
  | 400 | `rules.rules.query_invalid` | Bad `version` |
  | 404 | `rules.release.not_found` | No release has that id |
  | 404 | `rules.rule.not_found` | No rule has that key, or no rule of that key has that version |
  | 500 | `rules.rule.explanation_failed` | The rule cannot be explained |
  | 503 | `rules.release.store_unavailable` | The release files cannot be read |
  | 503 | `rules.release.unknown_marker` | A rule of the release holds a domain or a trigger this build does not know, or a reserved name; the detail names the rule and the kind (task 405ad) |

## Decisions

- **Paging and filters.** The full draft release has 1,491 rules (1,534 artifacts). The slim list of all of them is about 675 KB of JSON, the BFF does not compress responses, and the library is designed to grow to 4,000–6,000 rules (design 5.1), so one payload is too big. The default page is 50 because ADR-051 calls for lazy scroll and pages of about 25–50. Facets cover the whole release, so the page can fill its filters without reading every page.
- **Family.** Family is the trigger Action type (`trigger`). This matches 606's UI test ("non-final rejection" is a trigger family). `ruleType` is returned and filterable too.
- **Stage: resolved by task 606b (owner decision 2026-12-15, option 1): see `task-606b-rule-stage.md`.** The text below is the question as it stood when 606a was written. Rule schema v1 had no stage field. Stage codes appear only inside match tests and `CycleSchedule` start conditions, and nothing is derived from them. 606's acceptance criterion ("filter by stage") and its UI test (".. prosecution ..") cannot be met as written. Options:
  1. Add `stage` to the rule schema, with a content migration.
  2. Derive stage from the rules area (PAT vs PAT-MAINT).
  3. Drop the stage facet from 606 for R1.

  Adding a `stage` field to the response later would not break existing clients.
- **One code path for release content.** `ProvenanceService` used to resolve a release's verified content itself. That logic moved to `ReleaseRulesReader.ReadReleaseContentAsync`, and `ProvenanceService` now calls it, so the two reads cannot drift apart. The adversarial review compared `ProvenanceService` behaviour before and after the move for every release state and found no difference.

## Known limits

- **Reader depends on the Provenance area.** `ReleaseRulesReader` (Store area) uses `VerifiedReleaseCache`, which is registered in `RulesModule.Provenance`. Both registrations are unconditional today. If `AddProvenance` is ever gated, move the cache registration into `AddStore`.
- **Pages can span two releases.** Each page reads the applied release again, so a page read during a release apply can come from the newer release. The response carries `releaseId` and `contentHash`, so the client can detect the change.
- **"Missed" is checked on the fixture release only.** The test covers the explanations of the 46-rule fixture release. Rule titles are shown as written.

## Quality gates

- Adversarial review: one full pass.
  - Fixed: F1, a blank `?version=` returned a false 404. The fix has a test that fails before it and passes after.
  - Added: HTTP tests for the 503 paths.
  - Also fixed: the hand-built Closure and HeldChange auth test hosts needed the reader stubbed, like every other Rules area.
- adr-check: no violations. ADR-051 led to the default page size of 50.

rework: fix-round-1 task 606a

## uac-r2 pass 1 (a2c89dbbb2): AGREE, no F1-F3
- F4 fixed: RulesStoreEndpoints.cs header says "every route" (was "both routes").
- K1: a retired release that still has AppliedOn is served with no retired flag. When task 413 lands, add a retired field or refuse it in ReadRuleAsync only; provenance must keep explaining Tasks created under a retired release.
- K2: ReleaseRulesReader.cs:140 - a fault loading the current index makes a healthy older release answer 503. Follow-up: catch it and fall through to the read by id.
- K3: VerifiedReleaseCache (Capacity 4) is now shared with the browser, so admin browsing can evict provenance entries.
- K4 (corrected pass 2): a release whose scan is pending is never applied (`AppliedOn` is null), so the browser answers 404 `rules.release.not_found`, not 503. It stays 404 after the scan clears, until an import applies it. `ReleaseRulesReaderTests.Detail_NeverAppliedRelease_IsNotFound` covers it. The 503 for an applied release with a pending scan is `ProvenanceServiceTests.ScanPending_IsUnavailable`.

## uac-r2 pass 2
- F3 fixed: the never-applied release is tested (see K4).
- F4 fixed: the two reads answer 503 only for a store or Dataverse fault (`HttpRequestException`, SDK `FaultException`, `Azure.RequestFailedException`, `IOException`, `TimeoutException`, or a timeout that is not the caller's cancellation). Any other exception reaches the global 500. The logger gets the exception. Test: `CodeBug_Is500Not503`.
- F4 fixed: "gate before validation" is locked by `?top=0` and `?version=x` rows in the `Routes()` matrix of `ReleaseImportAuthTests` (a refused caller gets 401/403, never 400).
- K5: the release id in the path depends on every network hop keeping `%2F` encoded. If a gateway ever decodes or rejects it, move the id to a query parameter.
- K6: a cached older release is served without re-checking its files, the same as provenance and `CompiledIndexCache`.
