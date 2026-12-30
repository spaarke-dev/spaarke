# Task 027: IP admin endpoints (FR-04, FR-15, FR-27) - final state (2026-12-10)

Rigor FULL, sonnet @ high. Branch `ip-r1/task-027` (worktree `C:\wt\ip027`), cut from `work/spaarke-ip-module-r1` at 49da173069. BFF code on the branch only. Nothing deployed, no live Dataverse write, nothing pushed. Only read-only metadata queries were made against DEV (`spaarkedev1`).

## What was built

Routes (own group `/api/ip/admin`, `.RequireRateLimiting("dataverse-query").RequireAuthorization()` then the administrator filter), file `Api/Ip/IpAdminEndpoints.cs`, mapped from `IpEndpoints.MapIpEndpoints` with one line (`app.MapIpAdminEndpoints()`):

| Route | Does |
|---|---|
| `PATCH /api/ip/admin/filing-types/{id:guid}` | Sets `sprk_firmnameoverride`, `sprk_ishidden`, `sprk_firmsuffixoverride` (blank name or suffix clears). Any other column named is 400 `ip_reference_row_protected` before any read, even beside a valid firm column. No route creates, replaces or deletes a filing type. Read and written as the caller, version-conditional |
| `GET /api/ip/admin/numbering` | The family pattern and scope (default when none set); a stored value that does not parse is returned in `problem` |
| `PUT /api/ip/admin/numbering` | Validates with `IpNumberPattern.Parse` (unknown token, no or two `{seq:n}`, client/type scope without its token, bad scope word = 400 `ip_key_change_invalid`), then upserts the `sprk_IpFamilyNumbering` value row (creates the definition on first use). App-only |
| `POST /api/ip/admin/families/{id:guid}/renumber`, `.../rights/{id:guid}/renumber` | Body `{ "number": "..." }`. Checks the number's shape, then that no other row of the table holds its key copy (`IpReferenceNumberAllocator.HoldsAsync`, app-only, so a row the administrator cannot read still counts: 409 `ip_number_collision`), appends the old number to `sprk_referencenumberalias` (`AppendAlias`), writes number + key copy + alias in ONE version-conditional PATCH as the caller. A 412 at the write is re-read: version unchanged = the key refused it = `ip_number_collision`; version moved = `ip_change_conflict`. Same number again is a 200 no-op; a number that differs only in separators/case (same key copy) is the row's own key, not a collision |

Gate: `Api/Filters/IpAdministratorAuthorizationFilter.cs` (filter + `IpAdministratorAuthority` + `IpAdminOptions`). Caller from `WhoAmI()` over their own token (`CallerRecordAccessProbe`), then one app-only `roles` query: a role named `Ip:AdministratorRoleName` (default `Spaarke IP Administrator`, **never hard-coded in the filter**) assigned to the caller directly. Direct only: `Set-IpPartySchema.ps1` gives IP Administrator to users directly, never to a team (uac-r2 K-1). Any fault, blank role name, unresolved caller or timeout is the one 403 `ip_administrator_required` (fails closed, no cache). The decision is left on the request so the handler's audit log line names the acting systemuserid.

Services: `Services/Ip/IpAdminService.cs` (static, ADR-010; operations take their clients as parameters). `IpModule.AddIpModule` registers `IpAdminOptions` bound to section `Ip` (no ValidateOnStart, so no key is demanded of a stamp; `IOptionsDriftTests` unaffected).

Small edits to task-021/024 files, visibility only: `IpKeyFieldChange.VersionOf` and `IpReferenceNumberAllocator.SuppliedProblem` went from `private` to `internal`. No signature of `PlanAsync` / `WriteAsync` / `HoldsAsync`, no change to `ip_number_collision`, `IpNumberNormalizer` untouched (the onboarding contract holds).

## Audit mechanism (the task's escalation trigger did NOT fire)

Verified read-only on DEV: organisation auditing ON; table auditing ON for `sprk_ipfamily` and `sprk_ipright`; `sprk_referencenumber`, `sprk_referencenumbernorm` and `sprk_referencenumberalias` audit-enabled on both. The renumber PATCH is the administrator's own (OBO), so the Dataverse audit row names them with the time and old/new values. No audit table was added. Recorded in `notes/decisions.md`.

Two gaps, both live changes that need the owner (see Owner actions): table auditing is OFF on `sprk_ipfilingtype_ref` (its three firm columns have the column flag on, the table switch is off) and on `environmentvariablevalue`. Until then those two changes are recorded only by the structured `[IP-ADMIN]` log line (actor systemuserid, record id, columns; never a name or a number). The numbering set is app-only, so even with audit on, Dataverse would name the BFF identity; the log line carries the administrator.

## Owner actions (live; NOT done here)

1. **Enable table auditing** on `sprk_ipfilingtype_ref` and `environmentvariablevalue` in DEV and in the SpaarkeMaster solution source (task 046 syncs solution source).
2. **Add `Ip:AdministratorRoleName`** only if a stamp names the role differently; the default is `Spaarke IP Administrator`. Nothing to set in DEV.
3. **`sprk_IpFamilyNumbering` definition**: task 024's decision said the set creates it; the code does (display name "IP family numbering", type String, no default value). Preferred instead: ship the definition in SpaarkeMaster (ADR-027) so the first set only writes the value row. Until the definition exists everything works (default pattern; the first PUT creates it). The BFF application user must be allowed to create `environmentvariabledefinition` and `environmentvariablevalue` rows (it is a System Administrator in the customer unit per provisioning H10); the first live PUT proves it, and a privilege fault returns 503 `ip_check_failed` with nothing known to have changed.
4. **Assign the IP Administrator role** to the people who need it: assign it to each user directly (not to a team) AND add each of them to the team "Spaarke IP Users" (task 038, F1-2: the team gives the IP User depth and the inventor-data profile; `Set-IpPartySchema -Verify` fails on an administrator who is not a member). 8 role rows named `Spaarke IP Administrator` exist in DEV (one per business unit).

## Tests (tests/unit/Sprk.Bff.Api.Tests/Api/Ip/IpAdminEndpointsTests.cs, 86 cases)

Role gate (admitted; four refusals = one 403 each and the handler never runs; role name read from configuration; the role query is the direct leg and escapes the name), filing type (set all three, one conditional write; blank clears; 16 protected columns refused before any read; protected beside a firm column refuses the whole change; wrong shapes; missing row 404 and never created; 412 = 409 conflict; log line names the actor and no name), numbering (default read; set creates definition + value and reads back; second set updates, no second definition; 7 invalid patterns and 4 bad bodies write nothing; stored garbage reported), renumber (right and family; existing alias appended; collision with a row the caller cannot read; other table is no collision; lost race at the write; concurrent edit; same number no-op; own-key separators; 404 for unreadable and missing; blank/letterless/over-long numbers; unknown property; alias overflow; log line has the actor and no numbers), HTTP (all five routes 401 without a token and 403 `ip_administrator_required` for a caller whose role cannot be established; the route set is exactly the five and no filing-type route but PATCH).

Fail-before proof: the new tests cannot compile against the previous tree (new types), so each behaviour was broken in turn on the committed code and the tests run (all six mutations at once: 57 failures, each group caught by its own tests; code restored with `git checkout`):

| Mutation | Tests that failed |
|---|---|
| Protected-column refusal removed | 17 (`ANonFirmColumn...` x16, `AProtectedColumn_BesideAFirmColumn...`) |
| Gate always admits | 4 (`TheFilter_RefusesEveryNonAdministrator...`) + 5 (`EveryAdminRoute_...403`) |
| Role name hard-coded | `TheRoleName_IsReadFromConfiguration_NotHardCoded` |
| Alias not appended | `RenumberingAFamily_...Alias`, `TheRenumber_IsAuditedBy...`, `AnAliasThatWouldPassItsLength...`, `ANumberThatDiffersOnlyInSeparators...` |
| Collision check removed | `ARenumberToANumberAnotherRowHolds...`, `ARaceLostAtTheWrite...`, `ACollisionOnlyInAnotherTable...`, `AConcurrentEditAtTheWrite...` |
| Pattern validation removed | 7 `AnInvalidPattern_...`, `AnAdministrator_CanSetThePatternAndScope...`, `ASecondSet_...` |

## Route guard and writer censuses (ArchTests)

A new admin mechanism and new run-as-user writers need entries in the guards (edited with data only, no rule code): `RouteAuthorizationGuardTests.Ledger.cs` (`GovernedFile` for `Api/Ip/IpAdminEndpoints.cs`; `AdminMechanisms` +1; `AdminOnlyGroup` with the 5 routes; `ExpectedEndpointFileCount` 163 to 164), `RouteAuthorizationGuardTests.cs` (the seven-mechanism pin, method renamed `...OnlySevenMechanismsCount`), `CoreRecordPairUpdateCheckGuardTests`, `InvoiceFamilyFieldLockGuardTests`, `RecordOwnerAssignmentCensusTests` (one entry each for `IpAdminService`). **Merge note:** task 028 and PR #3971 (rules engine) also edit `RouteAuthorizationGuardTests.Ledger.cs`; the endpoint file count must be recounted at merge, and the seven-mechanism pin moves if another task adds a mechanism.

## Placement (CLAUDE.md §10, §11)

Placement: in the BFF, `Api/Ip` + `Api/Filters` + `Services/Ip` (the IP module folders task 021 created); no new project or package; the one DI line is an options binding in `IpModule`. §11: Existing = `IpEndpoints` (ordinary-user typed changes), `ExternalAccessAdministratorAuthority` (profile-membership gate; copied in shape, not generalised because an ArchTest pins its profile name), `IpNumberSettings` / `IpReferenceNumberAllocator` (the seam task 024 left). Extension = the key-field change refuses the number columns by design and the filing type is not a key-field table. Cost of nothing = firms cannot rename or re-suffix a filing type, set numbering, or correct a number.

## Known limits (K)

1. The collision check (`HoldsAsync`) is read-then-write; the alternate key closes the window and the 412 is re-read to say which of key or version refused it.
2. A first numbering PUT by two administrators at once can race on creating the definition (`schemaname` is unique, the loser gets 503 and retries). Rare, fails closed.
3. A renumber collision tells an administrator that a number is held, even by a record they cannot read (a walled family). It names no record. Accepted: the key would refuse it anyway.
4. A new number is not checked against other rows' aliases (an old number reused). Search by alias could then match two rows. Not in the acceptance criteria; the spec's alias is for search and intake matching (task 033 owns the matcher).
5. The filing-type table has no table auditing today (Owner action 1).

## Deferred items (not filed as GitHub issues here; the main session files them)

1. **Title:** Enable Dataverse table auditing on `sprk_ipfilingtype_ref` and `environmentvariablevalue`. **Scenario:** a firm's filing-type rename or numbering-pattern change has no Dataverse audit row, only an App Insights log line, so "who changed the numbering pattern last month" is answered from logs that expire. **Owner:** product owner (live metadata change in DEV + SpaarkeMaster; task 046 for the solution source).
2. **Title:** Ship the `sprk_IpFamilyNumbering` environment variable definition in SpaarkeMaster. **Scenario:** until it ships (or the first PUT creates it as an unmanaged row) the definition is not part of the managed solution and a customer environment re-created from the solution has none. **Owner:** task 046.
3. **Title:** First live check of the env-var write. **Scenario:** the BFF app user's create right on the environment-variable tables is untested against a live Dataverse (unit doubles stand in; no precedent in the BFF for creating these rows). The filter's role query WAS run read-only against DEV with the caller's own id and was accepted (200, 0 rows for the running user), so its OData syntax is proven. A fault fails closed (403 for every administrator, or 503 on set). **Owner:** uac-r2 gate session at the next DEV deploy.
4. **Title:** Bump `Microsoft.Bcl.Cryptography` (HIGH advisory GHSA-jhxf-6qff-p2jg, 10.0.2) on master. **Scenario:** NU1903 is an error, so a clean restore of master or any branch fails; CI or a fresh worktree cannot build the BFF until it is bumped or the audit is relaxed. **Owner:** uac-r2 / the BFF owner (pre-existing; found while measuring publish size).

## BFF hygiene measurements (CLAUDE.md §10; NFR-01)

Convention: `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -r linux-x64 --self-contained false -p:NuGetAudit=false -o deploy/api-publish/`, framework-dependent linux-x64, Release, `Compress-Archive -CompressionLevel Optimal` over `deploy/api-publish/*`, PDBs included. Each from a fresh detached worktree at a short path (`C:\wt\i27m` = `origin/master` ede929d09a; `C:\wt\i27t` = this branch 54677b6f61), both removed with `Remove-WorktreeSafe.ps1`.

| | files | compressed |
|---|---|---|
| fresh `origin/master` | 185 | 44,289,915 B (42.24 MB) |
| this branch | 186 | 44,388,850 B (42.33 MB) |
| delta | +1 | +98,935 B (+0.09 MB) |

The delta is branch-vs-master, so it includes the other merged IP waves (the branch is not a pure task-027 diff); task 027's own share is at most that. Far under the +5 MB gate; total far under 55 MB. No package added.

**CVE finding (pre-existing, not from this task):** `dotnet restore` of fresh `origin/master` fails with `NU1903` (Warning As Error): `Microsoft.Bcl.Cryptography 10.0.2` has a known HIGH advisory (GHSA-jhxf-6qff-p2jg). I published with `-p:NuGetAudit=false` to measure. Any clean checkout without a cached restore fails to build until the package is bumped. Reported as deferred item 4.

## Not done / skipped

- `/conflict-check` as a skill was not run; the equivalent was done by hand: open PRs touching `Api/Ip`, `Services/Ip`, `Filters` or the route-guard ledger were listed with `gh api .../pulls/<n>/files`; only #3971 (rules engine; `RouteAuthorizationGuardTests.Ledger.cs`, `Program.cs`) overlaps, on the ledger. No hard overlap.
- The `IpEndpoints.cs` edit is one line; task 028 adds routes to the same file in its own block.
- Step 4 of the POML (TASK-INDEX) was not done: the wave rules say the main session owns `tasks/TASK-INDEX.md` and `current-task.md`. The POML status is set.

rework: none task 027
