# Task 304: provisioning seeders include Docketing (notes)

Date: 2026-12-09. Status: written and tested; **no live provisioning run, nothing applied anywhere, nothing committed** (dispatch). Rigor FULL, sonnet @ high.

## Delivered

| File | What |
|---|---|
| `src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/DataverseWebApiDocketingSettingsSeeder.cs` (new) | H12b scope `docketing-settings`: seeds the `DK-SETTINGS` policy (`sprk_domain` Docketing 100000002) and its version 1 (`sprk_ruletype` DocketingSettings 100000022) whose rule body is the embedded `content/docketing/settings/default-settings.json`. |
| `.../AppConfigSeed/IAppConfigSeeder.cs` | `AppConfigSeedScopes.DocketingSettings = "docketing-settings"`. |
| `.../AppConfigSeed/AppConfigSeedModule.cs` | Registers the seeder **last** (eleventh), so no existing scope's order moves; "ten" comments now say eleven. |
| `src/server/services/Sprk.Provisioning.ControlPlane.Core/Sprk.Provisioning.ControlPlane.Core.csproj` | One `EmbeddedResource` for `content/docketing/settings/default-settings.json` (one source of truth, the file of task 303). |
| `src/server/services/Sprk.Provisioning.ControlPlane.Tests/Handlers/DataverseWebApiDocketingSettingsSeederTests.cs` (new) | 45 tests over a stateful fake Dataverse. |
| `DataverseWebApiPolicySeederTests.cs`, `DataverseWebApiSearchIndexCatalogSeederTests.cs` | The two exact "10 seeders" assertions are now 11 (one line each). |

## Behaviour

- No `DK-SETTINGS` policy: create the policy, version 1, then the pointer (the product's publish order), read all back (code, domain, enabled, pointer, owner; version policy, number, rule type, owner, body equal to the default file).
- A policy with a current version (an administrator's newer version, a retired policy, a policy the settings service created under another id): **nothing written**. A tenant that has settings is never overwritten.
- Our own policy row with no pointer (an interrupted earlier run): complete it (version 1 if absent, then the pointer), never a second policy.
- Another domain's row holding the code, two matching rows, a reserved id with another code, or a no-pointer row that is not ours: Failed, nothing written.
- Fixed ids (version-5 UUIDs in the rules engine's own namespace `ReleaseManifestRow.RowIdNamespace`, recomputed by a test): policy `f9fef3b6-bc7b-55f6-a4de-15d0988ed373` (`docketing-settings-policy`), version 1 `69164621-23d0-5508-a764-03766cce15ff` (`docketing-settings-policy-v1`).
- Preconditions, all before the first write: default settings lint (JSON object, `schemaVersion`, `manualValuesWin` true, at most 100,000 characters); `InterStepState.RestrictedContentOwnerTeamId` a GUID.
- **Schema presence (coordinator decision on Q3, 2026-12-09).** Both live options absent (domain 100000002 and rule type 100000022 = a stamp that predates the rules-engine schema): the scope is **skipped, not failed**. It returns `AppConfigSeederStatus.Deferred` with a logged warning and a diagnostic naming `scripts/rules/Deploy-RulesPolicyStoreSchema.ps1`; this is H12b's existing pattern (the handler counts Deferred as success and records each scope's status and diagnostic in the step evidence, `H12bAppConfigSeedHandlerTests` pins it), so no new mechanism was added. Exactly one option present (half-applied schema), or a `DK-SETTINGS` row present while both are absent: **Failed**, nothing written. Both present: the owner team is re-read (exists, Owner team, not default, no member), then the rows are judged and written as above. A skipped stamp gets its row on a later H12b run with a new idempotency key or from task 418.
- Columns per `docs/data-model/sprk_rulesimulation.md`: the six domain-conditional columns and every "never set" column are not sent (asserted); no `sprk_procedureassignment` request.

## Deviations and decisions to confirm

1. **A new scope, not an extension.** The POML says "extends an existing seed; no new surface". `DataverseWebApiPolicySeeder` seeds Ontology policies only: it fails any row whose domain is not empty or Ontology, requires lane/subject/severity labels and read-backs every row against them, and its tests pin exact request lists. A Docketing branch would run through every step. So: one new seeder on the existing scope seam (section 11 answers are in its header: Existing / Extension / Cost of doing nothing). Cost: two DI count assertions, one `AppConfigSeedScopes` constant, one registration, one csproj item.
2. **Owner team = `RestrictedContentOwnerTeamId`** (the no-member team that owns every other `sprk_policy` row), not the Customer Configuration Owners team. Reason: members of a configuration team could edit the row directly and bypass the settings service's validations (mandatory rules, lowering-only gates). Needs the owner's or ontology-r1's confirmation.
3. **`sprk_enabled` = true** on the created policy (the value of a policy in force; the Docketing domain filter keeps it away from every Ontology and Billing reader). Task 418 may want otherwise.
4. **`sprk_inforcefrom` of version 1 = `2026-01-01T00:00:00Z`**, a fixed past instant so the row is identical on every run and "version in force now" finds it.
5. **Always seeded, no request flag.** The acceptance criterion "a customer seed without Docketing enabled in the request still seeds other domains unchanged" assumes a request switch. None exists (the eBilling switch `ebillingEnabled` is a separate intake parameter with its own rule). A docketing opt-in would be a new intake parameter in `IntakeParameterCatalog` (shared with provisioning-r1; PR 3973 edits it). Not added. What is proved instead: the other ten scopes keep their order and results (DI test), and other domains' policy rows are never touched or taken for the settings (test). Question for the owner below.
6. **Ratchet.** `CurrentVersionReaderRatchetTests` (model 7.2) requires every reader of `sprk_currentversion` to apply `RuleDomains`. The seeder applies `RuleDomains.IsOntologyPolicy` (an empty or Ontology row is never ours); its test file calls it on its fixtures. ArchTests re-run with `--no-build` (the BFF does not compile now because of task 210 in progress): 360 passed. Re-run with a build once 210 compiles.
7. POML step 4 (TASK-INDEX.md and the drift check) **not done**: the dispatch forbids editing TASK-INDEX.md and current-task.md; the main session applies it.

## /conflict-check (read-only, `gh pr list` + paginated `pulls/<n>/files`, 44 open PRs besides this branch's own #3971)

- **PR 3973** (`feat/l2-p2-external-collaborators`, provisioning L2 P2, H7b/H11b): edits `Sprk.Provisioning.ControlPlane.Core.csproj` (this task adds one `EmbeddedResource` item in the policies block; a merge conflict is possible only if both touch the same lines), `Worker/Program.cs` and `Models/InterStepState.cs` / `IntakeParameterCatalog.cs` (not touched here). It does **not** edit `Handlers/AppConfigSeed/*`.
- Dependabot PRs 876-881, 883, 947 edit the same csproj (package versions only, a different region).
- No open PR edits `Handlers/AppConfigSeed/**`, `scripts/seed-data/**` or `content/docketing/**`. `src/server/api/Sprk.Bff.Api/Services/Signals/RuleDomain.cs` is edited by no open PR.
- Local worktree `customer-provisioning-orchestration-r1` not inspected (dispatch: gh only).

## Hand-offs

| To | What |
|---|---|
| 418 (settings service) | `DK-SETTINGS` already exists after a provisioned stamp's H12b, with version 1 = `default-settings.json` and the pointer set. Its own "seed idempotently" step must treat an existing DK-SETTINGS (found by **code**) as seeded, never create a second row; it may use the fixed ids above. It owns every later version, `sprk_currentversion` and `sprk_inforceto` (Q5 condition (a)); the seed writes the pointer once, at creation only. |
| 700 (live apply) | (a) The seeder needs the schema of 302 on the target (domain option 100000002, rule type option 100000022); on a stamp without either it is skipped (Deferred) naming the script, with one but not the other it fails. SpaarkeMaster source carries both. (b) H12b's idempotency key is `h12b-{customer}-{manifestHash}` of `scripts/seed-data/manifest.yaml`: an environment whose H12b already completed is **not** re-driven by this seeder (the manifest did not change). Existing environments get DK-SETTINGS from 418's own seed or an explicit re-run with a new key. (c) The Worker/BFF release must carry the new embedded resource (control-plane publish, not BFF). |
| provisioning-r1 | New scope `docketing-settings` in H12b (11 seeders, last). A failure of this scope fails H12b like any scope; an absent 302 schema only skips it. PR 3973 touches the same csproj. |
| CI owner | `.github/workflows/ci-router.yml` `dotnet_tests` paths do not include `content/docketing/**`, so a change to `default-settings.json` alone does not trigger the ControlPlane tests that read it. Add `content/docketing/settings/**` (outside this task's scope, not done). |

## Questions

1. Owner team: keep `RestrictedContentOwnerTeamId` (decision 2)? 
2. Is an opt-in request flag wanted (decision 5), like `ebillingEnabled`? If yes it is an intake change coordinated with provisioning-r1.
3. ~~Fail or defer on a stamp without the 302 options?~~ Decided by the coordinator: defer (skip, logged); partial presence still fails.

## Verification

- New tests: 45 passed. Control-plane suite: 4599 passed, 0 failed, 1 skipped (pre-existing `T5SlotMiKvRbacTrapProbeTests` theory row).
- Seeding proofs (mutations, then restored): removing the existing-pointer return fails 5 tests; removing the domain refusal fails 3; removing the `manualValuesWin` lint fails 1; removing the option check fails 2 (before the skip change); disabling the skip branch fails 3.
- `dotnet format whitespace . --folder --verify-no-changes --include <changed .cs>`: clean.
- Out-of-scope defects found: none.

rework: none task 304
