# DEV synthetic IP portfolio (rules evaluation before IP 061)

Status: built and tested, not committed, not deployed. Nothing on DEV is changed by this code until the settings below are set.

## Why

DEV's BFF runs `ASPNETCORE_ENVIRONMENT=Production` (task 700 B4). With `Rules:Facts:IpAdapterEnabled=false` the fixture reader serves only Development/Testing, so the selector cannot be built and every `rules.evaluate` run ends Failed `rules.facts.not_configured`. With the flag on, the only `IIpFactSource` is `UnavailableIpFactSource` (every right not found). The IP tables on DEV exist but are empty. The owner's direction (2026-12-09) is to have the full process working on DEV, through a synthetic IP portfolio behind an explicit setting that only a development environment can turn on.

## What it is

- **Portfolio:** `content/docketing/synthetic/dev-portfolio/` has three IP fact documents (contract 1.3.0, the golden fixture format). Each is marked `_fixture.synthetic: true`, and every name and number in it is `SYNTHETIC-...`. They are embedded in `Sprk.Bff.Api.dll` as `Sprk.Bff.Api.Rules.SyntheticPortfolio.<file>` (csproj `EmbeddedResource`, linked). A Release publish was checked: the three resources are in the DLL and no loose file is added.
- **Reader:** the existing `FixtureFactResolver`, built by `FixtureFactResolver.ForSyntheticPortfolio` over the embedded files. There is no second reader. Its snapshots say `FactSource.Synthetic`. It refuses every read unless the gate holds, and it refuses a document that is not marked synthetic.
- **Gate:** `SyntheticPortfolio` (`Services/Rules/Facts/SyntheticPortfolio.cs`, singleton) decides once at startup. Synthetic facts are served only when both conditions hold:
  1. `Rules:Facts:SyntheticPortfolio:Enabled` is `true`;
  2. the BFF's own `Dataverse:ServiceUrl` is on `Rules:Facts:SyntheticPortfolio:AllowedEnvironmentUrls`. Every app-only Dataverse client of the BFF connects through `Dataverse:ServiceUrl`. If `Dataverse:EnvironmentUrl` is set, it must also be on the list.

  The URL comparison is `RegistrationDataverseService.IsSameEnvironment`: scheme, host and port must match, so a prefix, a bare domain or an unusable URL never matches. Any other state (switch off, empty list, URL missing or not listed) leaves the fact source exactly as before. `Rules:Facts:IpAdapterEnabled=true` always wins over the portfolio.
- **Visible:**
  - At startup the BFF logs a Warning: `Rules facts: SYNTHETIC PORTFOLIO mode - {RightCount} synthetic rights, {AllowedUrlCount} allowed Dataverse environment(s)...`. If the switch is on but refused, it logs `...switched on but REFUSED ({Decision}...)`. Both lines give counts only.
  - Every run that used the portfolio records `factSource: "Synthetic"` and the run-level diagnostic `rules.facts.synthetic` (21 characters) first in its list, as a review item. Such a run is therefore always `CompletedWithDiagnostics`, never a plain `Completed`. A right the portfolio does not hold gets `[rules.facts.synthetic, FactsUnavailable]`.

## Settings to set on DEV (`spaarke-bff-dev`, through the uac-r2 gate; no secrets)

| App Service setting | Value |
|---|---|
| `Rules__Facts__SyntheticPortfolio__Enabled` | `true` |
| `Rules__Facts__SyntheticPortfolio__AllowedEnvironmentUrls__0` | `https://spaarkedev1.crm.dynamics.com` |
| `Rules__Facts__IpAdapterEnabled` | leave unset (or `false`); `true` bypasses the portfolio |

Before setting them, confirm three things:
- the BFF's `Dataverse:ServiceUrl` (Key Vault reference `Dataverse-ServiceUrl`) resolves to `https://spaarkedev1.crm.dynamics.com`;
- `Dataverse__EnvironmentUrl`, if set, names the same org;
- the BFF build carries this change.

After the restart, look for the startup Warning. If you see "REFUSED (EnvironmentNotAllowed)", the URL on the list is not the BFF's own. Never add a customer, demo or production org to the list.

## Smoke-test Actions (release `2027.Q1-full-draft`)

| Synthetic right | `rightId` | Action type code (`sprk_eventtypecode`) | `sprk_basedate` | Rule that must plan a Task |
|---|---|---|---|---|
| SYNTHETIC-US-PAT-0001 (US utility application, priority 2025-03-03, filed 2026-03-02, published 2026-09-03) | `5e7e71c0-0000-4000-8000-000000000101` | `ASSET.FILING.RECORDED` | 2026-03-02 | `US-PAT-IDS-FILING`, `US-PAT-PRIORITY-CLAIM` |
| SYNTHETIC-US-TM-0001 (US trademark application, filed 2026-01-15, published 2026-08-11) | `5e7e71c0-0000-4000-8000-000000000102` | `US.TM.OA.ISSUED` | 2026-05-04 | `US-TM-OA-RESPONSE` |
| SYNTHETIC-US-TM-0001 | `5e7e71c0-0000-4000-8000-000000000102` | `US.TM.PUBLISHED` | 2026-08-11 | `US-TM-OPPOSITION-PERIOD` |
| SYNTHETIC-EP-PAT-0001 (EP direct application, priority 2025-06-02, filed 2026-06-01, published 2026-12-03) | `5e7e71c0-0000-4000-8000-000000000103` | `ASSET.PUBLICATION.RECORDED` | 2026-12-03 | `EP-PAT-L1403` |
| SYNTHETIC-EP-PAT-0001 | `5e7e71c0-0000-4000-8000-000000000103` | `EP.PAT.EXAM.ART94_3.P2M.RECEIVED` | 2026-12-01 | `EP-PAT-ART94-3-P2M` |

`tests/unit/Spaarke.Rules.Cli.Tests/Bundle/SyntheticPortfolioSmokeTests.cs` evaluates each row against the committed full-draft bundle. It fails if a row stops planning its rule's Task.

**How an Action names its synthetic right.** In this tree the `sprk_event` Action row has no lookup to an IP right. The right is named by the job, not by the row. The smoke test proceeds in four steps:
1. Create the Action (`sprk_eventtypecode` and `sprk_basedate` from the table; a name such as "SMOKE SYNTHETIC-US-PAT-0001 filing" is recommended).
2. Enqueue `rules.evaluate` with the payload `EvaluateActionPayload(ActionEventId = <the Action's id>, RightId = <the rightId above>)` (`EvaluateActionJobHandler.CreateJob`). Optionally add `AsOfDate` and a `PassKey` per re-run.
3. The run reads that right's facts from the portfolio.
4. The engine Tasks are filed under the Action (`sprk_regardingevent`). No lookup to `sprk_ipright` is written, so the empty DEV IP tables do not block the run.

IP 050 is to verify the Action's right against the payload later (task 401 hand-off). The Action type codes must exist in DEV's `sprk_eventtype_ref` once the full-draft catalog is synced (step 10/702).

## Removal (hand-off to task 405, or whichever task wires IP 061's `IIpFactSource`)

When IP 061's real `IIpFactSource` is merged and `Rules__Facts__IpAdapterEnabled=true` is set on DEV:
1. Remove the DEV app settings `Rules__Facts__SyntheticPortfolio__Enabled` and `Rules__Facts__SyntheticPortfolio__AllowedEnvironmentUrls__0` (uac-r2 gate).
2. Delete the code and content:
   - `Services/Rules/Facts/SyntheticPortfolio.cs`;
   - `FactSource.Synthetic`;
   - `SyntheticPortfolioOptions` and `FactResolverOptions.SyntheticPortfolio`;
   - `FixtureFactResolver.ForSyntheticPortfolio`, its gate field and the `requireSynthetic` branch;
   - the selector's synthetic branch and its 4-argument constructor;
   - `RunDiagnostics.SyntheticFacts`/`SyntheticFactsKind` and the `synthetic` blocks in `EvaluateActionJobHandler`;
   - the `AddSingleton<SyntheticPortfolio>()` line and comment in `RulesModule.Evaluation.cs`;
   - the synthetic block in `StartupDiagnostics.cs`;
   - the csproj `EmbeddedResource` item group;
   - `content/docketing/synthetic/dev-portfolio/` and its two rows in `content/docketing/README.md` (folder map and layout table; `LayoutTests` checks them);
   - the tests `SyntheticPortfolioTests`, `EvaluateActionJobHandlerSyntheticTests` and `SyntheticPortfolioSmokeTests`.
3. Delete the DEV smoke-test rows: the smoke Actions, their engine Tasks (filed under them; `sprk_regardingevent`) and their run rows (`sprk_processingjob`, job type 9, `sprk_result` with `"factSource":"Synthetic"`). Run history must not keep fake facts beside real ones (owner rule: delete obsolete test artifacts).
4. Search for anything left: `grep -rn "SyntheticPortfolio\|rules.facts.synthetic\|FactSource.Synthetic" src tests`.

## Section 11 (component justification)

- **Existing:** `FixtureFactResolver` (golden fixtures, Development/Testing only), `UnavailableIpFactSource`, `FactResolverSelector`.
- **Extension:** extended, not duplicated. The fixture reader gained a second file source and gate. `SyntheticPortfolio` holds only the gate decision and the embedded files. The URL test reuses `IsSameEnvironment`.
- **Cost of doing nothing:** every `rules.evaluate` run on DEV ends Failed `rules.facts.not_configured`, so the evaluate, execute and Task path cannot be shown end to end until IP 061 merges.
- **BFF hygiene (CLAUDE.md section 10, NFR-01):** measured 2026-12-09 from fresh detached worktrees. Command `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/`, framework-dependent linux-x64, Release, `Compress-Archive -CompressionLevel Optimal`, PDBs included.
  - master `7547a2a13d`: 42.229 MB.
  - branch HEAD `47ad77c62c`: 42.917 MB.
  - branch HEAD plus this change: 42.923 MB.
  - Delta of this change: +5.7 KB. Delta against master: +0.694 MB, almost all from earlier rules-engine tasks.
  - Ceiling: 60 MB.
  - No package change. `dotnet list package --vulnerable --include-transitive` shows no HIGH (one pre-existing Moderate, Microsoft.Identity.Web 4.14.2).
  - There is no new endpoint and no new background work. The new DI registration is one singleton in `RulesModule.Evaluation.cs`.

## Known limits (from the adversarial review, 2026-12-09)

- **K1 (owner-accepted design):** the gate is configuration only, and the three documents ship in every BFF build. An operator who sets both settings and lists a customer org's own URL would get synthetic facts there; the switch alone never does. Optional hardening: hard-code the allowed hosts, or embed the resources only in a DEV build. Not done, because the brief asks for an allowlist setting.
- **K2:** the engine Tasks created from synthetic facts carry no synthetic marker of their own. Only the run row does (`factSource: "Synthetic"`, `rules.facts.synthetic`). Cleanup step 3 above covers them.
- **K4:** no test drives more than 100 plan diagnostics or a size trim together with the synthetic diagnostic. It is kept first by construction: it is added first, as a review item, and `ReviewFirst`, `Capped` and the halving in `Serialize` all keep index 0.
