# Task 028: IP lookup endpoints (FR-13, FR-19 step 3, FR-25) - final state (2026-12-10)

Rigor FULL. Branch `ip-r1/task-028` (worktree `C:\wt\ip028`), from `work/spaarke-ip-module-r1` at 49da173069. BFF code on the branch only. Nothing deployed, no Dataverse writes (no Dataverse access at all: the tests run over the real seed files and a fake of the caller's client).

## What was built

Four GET routes in their own group `/api/ip/lookups` (`Api/Ip/IpLookupEndpoints.cs`, mapped from `IpEndpoints.MapIpEndpoints` with one line placed ahead of task 027's group). Group: authorized, rate limited (`dataverse-query`), internal scheme only.

| Route | Query | Answer |
|---|---|---|
| `offices` | `ipType`, optional `filingType` code | active offices where at least one live filing type of the IP type is valid; with `filingType`, where that one is |
| `filing-types` | `ipType`, `office` (ST.3 code) | live filing types of the IP type valid at the office; firm name applied (`sprk_firmnameoverride`), firm-hidden and inactive ones excluded; code, name, parent rule, same-office flag |
| `allowed-parents` | `filingType`, `familyId`, optional `office` | the family's rights the caller can read that the filing type allows as parent (number, application number, filing type code, office; never the title) |
| `inventor-matches` | `name`, optional `employerId` | existing inventors of that employer (none = inventors with no employer) whose name matches: id, name, employer, status, kind `exact` or `normalized` |

`ipType` is the choice value (659490000..04) or `patent`, `utilityModel`, `design`, `trademark`, `spc`.

- **One definition of valid.** The lists call the write path's own functions on rows read as the caller: `IpClassificationRules.OfficeAndType`, `GenericShadowed` (so the nine US patent types come out and the generic `XX-PAT-*` do not at US) and `ParentRule`. No second copy of any rule. `IpFilingTypeReader.ToEntities` is the one JSON-to-text-form conversion, extracted from `CallerSiblings` (behaviour unchanged).
- **`IpInventorMatcher`** (`Services/Ip/`): pure static; exact (case and spacing) then normalised (`TimekeeperNameParser.AreSameName`, reused); all matches returned, strongest first then name then id; employer must equal the one asked (none = none). No AI stage (personal data to a model: no).

## Access

- Every read is as the caller (`IDataverseUserClient`), so Dataverse applies table privileges and row access: a parent or inventor the caller cannot read is not listed; a caller with no read on a table gets its 403.
- `allowed-parents` carries the credited `AddRecordRouteAccessAuthorizationFilter("read", ResolveFamilyAsync)` on `sprk_ipfamilies`: no read on the family, or an unknown family, is one 403 before any read (hosted test). The shape filter before it makes a malformed request a 400, not a 403.
- External plane: the group is `RequireAuthorization()` with no policy, which accepts the internal scheme only (the CIAM scheme is named only by `ExternalCollaboration`); an IP family is a `SecureChildLineage.NonGrantRoots` root, so no external grant can name one. Reference lists need the caller's own read on the reference tables (IP User holds Global read).
- **People data (NFR-04, ADR-015).** The inventor read selects `sprk_name`, employer and status only; none of the four column-secured columns is asked (a test pins the URL). The name is matched in memory and never goes into the Dataverse filter. Logs carry counts and ids (a test captures the logger and finds no name). Response `Cache-Control: no-store`.
- Ledger (`RouteAuthorizationGuardTests.Ledger.cs`, separate marked blocks): a `GovernedFile` for the new file, `HandlerDecision`s for offices, filing-types and inventor-matches (allowed-parents is credited by its filter, so a decision there would be a REDUNDANT violation), a `NotAuthorizationForm` for the shape filter, `ExpectedEndpointFileCount` 163 -> 164.

## Decisions and deviations

1. **The office on allowed-parents.** US-PAT-CON, EP-PAT-DIV and others carry "parent at the same office". The `office` parameter is optional when the filing type is valid at exactly one office (US-PAT-CON names "US"), so the acceptance case works without it; for a multi-office type (`XX-PAT-DIV`) it is required, a missing or unknown office is 400. The write path's `ParentRule` does the comparison.
2. **Closed rights are offered as parents.** The write path does not look at the parent's state, so the picker does not either (a stricter list would hide a parent a save accepts). Inactive inventors are not offered (a deactivated person is not reused).
3. **Unknown office code = empty list** (criterion); an unknown filing type on allowed-parents = 404 `ip_record_not_found`; a code of the wrong shape is treated as unknown and is never put in a filter.
4. **Error codes.** `IpErrorCodes` says "owned by task 021 only; escalate for a new code". The one new code, `ip_lookup_parameter_invalid` (400, missing or malformed parameter), is a private constant of `IpLookupEndpoints` so no shared file is edited in parallel with tasks 027/033/035/041; the coordinator may move it into `IpErrorCodes`. Everything else uses existing codes (`ip_check_failed`, `ip_record_not_found`).
5. **`IpModule.cs` not modified** (the POML lists it): `IpInventorMatcher` is static (ADR-010) and the endpoints need no registration, so there is nothing to register.
6. **Fail closed.** A live reference row the rules cannot parse, or a list that continues on another page, is 500 `ip_check_failed`, never a shorter list shown as complete.

## Placement Justification and component justification (CLAUDE.md §10, §11)

- BFF, request/response read routes; no background work (ADR-052 n/a). New surface: one endpoint file (4 routes), one static matcher; no DI registration, package, column or setting.
- **Existing**: `IpEndpoints` (typed IP writes), `IpClassificationRules` / `IpFilingTypeReader` (reused), `TimekeeperMatcher` / `TimekeeperNameParser` (reused for the name rules). **Extension**: the matcher is rate-card/AI-bound and instance-based; the lookups are a read group, kept out of the file task 027 edits. **Cost of doing nothing**: wizards show filing types and parents the BFF refuses (FR-25), duplicate inventors get created (FR-13).

## Verification

- Build: `Sprk.Bff.Api` 0 warnings, 0 errors.
- New tests: `tests/unit/Sprk.Bff.Api.Tests/Api/Ip/IpLookupEndpointsTests.cs`, 52 cases (handlers over the real seed + a fake caller client; hosted cases through `CustomWebAppFactory` for 401 on all four routes, the family filter's 403, the 400-before-403 order, group authorization metadata). Test scope justification is in the class remarks.
- Targeted run (this file, Domain.Ip, IpEndpointsContract, IpKeyFieldChange, IpLinkChange, IpStageChange, RecordCreationServiceIp*): 463 passed, 0 failed.
- **Fails before**: the files are new, so before the change the tests do not compile. Behavioural check by mutation (restored after): removing the generic-shadow rule from the list, removing the family filter, and dropping the employer check in the matcher made 4 tests fail (nine-types, hidden/firm names, 403 on the family, matcher employer scoping).
- ArchTests: see Results below.
- Review: self code-review + adr-check (ADR-001 minimal API and group authorization; ADR-008 as-caller reads plus the family filter; ADR-010 static, no DI; ADR-015 no names logged, test-pinned; ADR-019 ProblemDetails with errorCode and reasonCode; ADR-038 tests at the stated path, mocks only at the module boundary). One adversarial self-check, see below.

## Adversarial self-check

- Injection: filing type and office codes are regex-checked before they reach a filter; ids are formatted `D`; the inventor name is never sent upstream.
- Existence oracle on the family: denied and unknown family are the same 403 (hosted test compares reasonCode and detail).
- Shorter-list-as-complete: every list read is one page; nextLink or an unparseable live row is a 500 (tests).
- A hidden own-office filing type un-shadows its generic one at that office: this is the write path's own rule (a hidden filing type is never a replacement), so list and save agree.
- Found and fixed during the check: the first draft filtered parent candidates to active rights, stricter than the write path; removed (decision 2).

## Known limits (K-class)

- K2: an employer with more than one Dataverse page (5000) of active inventors gets 500 `ip_check_failed` on the match (fails closed, not a wrong answer). Following `@odata.nextLink` is a small change if it is ever needed.
- K2: a picker for a generic filing type with no route or filing kind (reference-data fault) omits it (it could not be saved either: `ip_check_failed`).
- K4: no per-request cache of reference rows; each call is 2 to 4 Dataverse GETs (reference rows are the same for every user, task 037 may cache them).

## Deferred items (owner / coordinator; no GitHub issues filed per the wave rules)

1. **Inventor name in the query string** - failure scenario: the matching name travels in `GET .../inventor-matches?name=...`, and request telemetry (App Insights request URL) and App Service HTTP logs record query strings, so inventor names reach those stores. The POML fixes the verb as GET and no telemetry scrubbing exists in the BFF. Options: accept (as every other BFF search term), scrub `name` from telemetry URLs, or switch the route to POST with a body (one handler change; the wizard callers are written against this contract, so decide before tasks 036/042 read it). Owner: owner/coordinator.
2. **`ip_lookup_parameter_invalid` is not in `IpErrorCodes`** - failure scenario: a client matching codes finds one not in the single list. Owner: coordinator (task 021's file).
3. **Lookups are pickers, not checks** - failure scenario: none if the wizard (036/042) relies on the save's rules; if a wizard treated a lookup answer as validation, a later reference-data change between the list and the save would be refused at save (correctly). Owner: wizard tasks 036/042.
4. **Parent picker for an existing right** (key-field change of a right's parent) does not exclude the right itself; the platform refuses loops. Add an `excludeRightId` only if that screen needs it. Owner: task 042/043.

## For uac-r2

`/api/ip/lookups/*`: three routes decide as the caller (no app-only read anywhere), `allowed-parents` uses the credited record filter on `sprk_ipfamilies`. No change to the secure-root lists. Ledger count +1.

## Results (2026-12-10)

- Targeted tests: 463 passed, 0 failed (Api.Ip incl. the 52 new cases, Domain.Ip, IpEndpointsContract, IpKeyFieldChange, IpLinkChange, IpStageChange, RecordCreationServiceIp*). `RouteAuthorizationGuardTests`: 117 passed.
- ArchTests (full): 3132 passed, 3 failed, the known three only: ISS-039 seed columns, Core User linking ratchet, 022b (#3954).
- **Publish size (BFF hygiene §10 / NFR-01).** Command `dotnet publish -c Release -r linux-x64 --no-self-contained src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/ -p:NuGetAudit=false`, framework-dependent linux-x64, Release, `Compress-Archive -CompressionLevel Optimal` over the output, PDBs included, each from a fresh short-path worktree (removed with `Remove-WorktreeSafe.ps1`):
  - fresh `origin/master` (ede929d09a): 44,287,661 B = 42.24 MB
  - task base (HEAD~1, edb49e586a^): 44,373,759 B = 42.32 MB
  - task 028 (edb49e586a): 44,390,091 B = 42.33 MB
  - **Delta this task: +16,332 B (+0.016 MB)**; vs master +102,430 B (+0.098 MB), which includes the earlier IP waves. Far under the +5 MB trigger.
  - `-p:NuGetAudit=false` was needed: see deferred item 5.
- New HIGH CVE: none introduced (no package change). `dotnet list package --vulnerable --include-transitive` shows `Microsoft.Bcl.Cryptography 10.0.2` High (GHSA-jhxf-6qff-p2jg), present on master too.

## Deferred item 5 (found, not caused by this task)

5. **Release publish fails on master and on this branch** - failure scenario: with the current NuGet advisory feed, `dotnet publish -c Release` of `Sprk.Bff.Api` stops on NU1903 (`Microsoft.Bcl.Cryptography 10.0.2`, High, GHSA-jhxf-6qff-p2jg) and, on the IP branch, NU1902 (`Microsoft.Identity.Web 4.14.2`, moderate, GHSA-699m-v2jh-245p) because audit warnings are errors; a fresh checkout cannot build a deploy package until the packages are bumped (or the advisories suppressed with a recorded reason). The existing dev worktree built only because its restore predates the advisories. Owner: coordinator / the BFF dependency owner (package bump in `Directory.Packages.props` or the csproj).

rework: none task 028
## Coordinator fix (2026-12-10): inventor-matches moved to POST

Deferred item 1 is resolved: inventor-matches is now `POST /api/ip/lookups/inventor-matches` with a JSON body `{ name, employerId }`, so the inventor's name never appears in a URL and so never in request telemetry or App Service logs (NFR-04, ADR-015; project CLAUDE.md logging rule). The decision logic moved unchanged into `MatchInventorsAsync`; the route handler only binds the body. Tests: 52/52 lookup tests (new hosted 401 for the POST, the route-shape test now pins POST for inventor-matches and GET for the other three); RouteAuthorizationGuardTests 117/117. Wizard tasks 036, 042 and 043 must call it with POST.
