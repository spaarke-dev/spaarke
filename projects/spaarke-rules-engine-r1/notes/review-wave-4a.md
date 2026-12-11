# Wave 4a adversarial review (tasks 200, 201, 203, 400 + follow-ups)

> 2026-12-08. One opus adversarial pass over e28d153c11 (200), f7add4e7d3 (201), c1710a6ce9 (203), dd259e7eb3 (office report, fact rename), 61d04ff2ec (400), 20875fb229 (link filter), 943dcc40d4 (CLI catalog). Static trace, no test run. Gate before the review: Rules 2171, Migration 197, Cli 114, BFF build 0 warnings, BFF rules tests 1545, ArchTests 3106.

## Fix-now (F)

| # | Class | Finding | Fix owner |
|---|---|---|---|
| R4a-1 | F2 | Legacy "Local/National Filing Date" mapped to `asset.dates.nationalPhaseEntry` for every rule. Divisional drafts (e.g. `CN-PAT-L1398`, `DE-PAT-L3443`, `filingType.code in [XX-PAT-DIV]`) anchor and trigger on a fact that is null off the PCT phase routes and classified NotApplicable, so they never fire and nothing reports it. 41 drafts to re-check | fix C (migration) |
| R4a-2 | F2 | Parent-country tests use `asset.parent.officeCode`; the contract has `parent.officeSt3Code` (already in 1.3.0). 126 drafts report a missing fact on every right; wrongly flagged MG-04. Behind it: `"parent": null` becomes one null fact `asset.parent`, so `asset.parent.officeSt3Code` is missing rather than null on a right with no parent (defeats G11 `matchesNull`) | fix C (rename), fix D (child of a null object reads as null) |
| R4a-3 | F2 | Relationship / procedure tests whose filing-type codes exist at only some of the rule's offices use the partial code list with no gap: widens (Hague designations at JP/US pass `notIn [WO-DES-IR, XX-DES-HD]`, `ANY-DES-L2080`) or narrows (Divisional over {DE, BR} misses BR) | fix C |
| R4a-4 | F2 | Three IP fact-document readers that disagree (CLI `FactGoldenSuite`, BFF `IpFactMapper`, task-107 test runner): links (CLI keeps INCOMING and unclaimed), non-integer numbers (CLI throws) | fix D: one pure reader in `Spaarke.Rules`, BFF keeps only null classification |
| R4a-5 | F3 | `golden` exits 0 when no rule was evaluated; rule files that fail to parse are dropped without printing the load findings | fix D (CLI) |
| R4a-6 | F4 | `FixtureFactResolver` can run in any environment (a production `FixtureDirectory` makes every real right NotFound, silently left out). `FactCaller.ForBackgroundRun()` is public and unguarded | fix D (environment guard); ArchTest for ForBackgroundRun folded into 401 |
| R4a-7 | F4 | Duplicate JSON property or dotted key collision throws a raw `ArgumentException` in `IpFactMapper`; fixture parse error does not name the file | fix D |

| R4a-8 | F2 | (From the IP clarification after fix C.) `dates.filing` is the right's own date; legacy "Filing Date" may hold the deemed date on a right with a parent. Drafts mapping legacy "Filing Date" to `dates.filing` on rules that can apply to child rights (divisional, continuation, CIP, phase and designation routes) may anchor on the wrong date | migration fix (queued); 205-207 check promoted rules |

**Fix status (2026-12-08):** fix C (3412cc382f) fixed R4a-1..3; fix D fixed R4a-2 (reader half: null child paths of `parent` and `renewal` from the contract list, not a generic child-of-null rule, so misspelt names still report missing), R4a-4 (one reader `Spaarke.Rules.Evaluation.IpFactDocument`), R4a-5 (`--allow-no-rules`, `GOLDEN-NO-RULES`, load findings fail), R4a-6 (fixture reader only in Development/Testing), R4a-7. Rules 2479, Cli 134, BFF rules 1561, RulesPurity 13. R4a-8 fixed in the migration tool: 145 drafts that read legacy "Filing Date" (or "Priority Else Filing Date") and can apply to a right with a parent (IP 017 filing types with a required parent or link, narrowed by office, IP type and filing-type tests; fail safe when unknown) carry gap MG-17 with low confidence; anchors unchanged (choosing the ancestor is a legal reading). Migration tests 251; counts and regression gate unchanged. Promoted rules: 205 BENEFIT-CLAIM-PARENT is the one promoted rule affected (R4b-1).

## Known limits (K)

- **K-4a-1** `ReleaseManifest.FindBundleMismatch` does not check each artifact's bytes or the calendar / provisional-day list against the bundle; the importer (210) must not trust `calendars[]` for roll behaviour. Until signing (A2).
- **K-4a-2** `BundleEnvironment.EngineVersion` strips `+sha`: deterministic but uninformative (OQ-201-1).
- **K-4a-3** `FactResolverAccessTests.Resolve_BackgroundRunReadsTheWalledRight…` exercises the fake; the pass-through tests do test the real resolver.

## Refuted

Bundle determinism (RFC 8785 canonicalisation; line endings, Prettier, BOM, key order cannot change the hash), path traversal via the version label, bundle exit codes, denied vs missing indistinguishable, MAJOR-1 version gate, link filter, fail-closed draft validation.
