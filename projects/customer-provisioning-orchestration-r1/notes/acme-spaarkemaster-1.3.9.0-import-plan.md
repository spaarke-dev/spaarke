# ACME: SpaarkeMaster 1.3.9.0 import plan (2026-12-12)

Owner asked for this plan on 2026-12-12 ("Yes, plan the import"). Each live step below needs its own owner OK.

## Facts (read-only, 2026-12-12)

| Item | Finding |
|---|---|
| Published release | SpaarkeMaster 1.3.9.0, publish run 48928533482, `dataverse-solutions-latest.json` = 1.3.9.0 |
| ACME today | SpaarkeMaster 1.3.8.0 managed, with no leftover holding solution. BFF 2026.12.09-256 (`e5c2fe84e9`). Registry `provisionedOn` 2026-12-09T20:53:51Z |
| Import path | H6 sees an older managed package, so it runs `StageAndUpgradeAsync` (managed stage-and-upgrade), as the role removals in 1.3.9.0 require |
| Deployed control plane | API from 2026-12-05 and Worker from 2026-12-07, built from master before P2/P3/S31. So no H11b, H11c or S31 runs, and no `h11b-*`/`h11c-*` gate can stop the run |
| BFF H9 would deploy | `latest.json` = 2026.12.09-256, which is ACME's current BFF. The intake `buildId` reads `2026.12.09-256`, so H9 refuses anything else. H9 re-deploys 256 with a slot swap (expect the earlier CPU spike) |
| Release step 6a | 0 ACME users hold Office Add In User, AI Analysis User or Console User, so none lacks Core User. Nothing to do |
| Release step 6 (access markers) | §7.7 step 5 never ran on ACME; the access-marker columns are unsecured today. The step does not apply to this import. The missing lock is a separate, already-known item (P2 flags §7.7 steps 5–8; ISS-085 #4175) |
| Forms/ribbons | 1.3.9.0 changes no existing form. ACME has no unmanaged layer on the 9 affected tables |
| H7c | The deployed Worker and master declare the same 5 tables, all in the package. The 413a-2b config (`sprk_rulesimulation`) is not on master yet |
| Not verified | (1) A managed stage-and-upgrade of the package's first formula column (`sprk_totalincurredspend`); dev holds it only unmanaged. (2) The new `sprk_event_intentkey` alternate key builds asynchronously over ACME's existing events |

## Steps

1. **Intake (local file only).**
   - Set `upgradeOfProvisionedOn` = `2026-12-09T20:53:51Z`, re-read from the registry immediately before dispatch.
   - Keep `buildId` = `2026.12.09-256`.
   - The owner types "proceed with provisioning" for the dispatch only; remove it afterwards.
2. **Upgrade run via `/provision-environment acme` (owner OK).**
   - Expect H6 to import 1.3.9.0 by stage-and-upgrade, H9 to re-deploy 256, and H7b and H7c to make no writes.
   - H13 may hit the Cost Management 429 again. That failure is Resumable, but resume only on the owner's go.
   - Never auto-retry a failed run; on quarantine, stop and report.
3. **After the run (all read-only; always pass `-EnvironmentUrl`; evidence outside any repo):**
   - `Test-RolePrivilegeExpectations.ps1` with `spaarkemaster-1.3.9.0.json` must exit 0. This proves the #4013/#4025 removals are in place.
   - `Remove-AppOnlyAiTableEndUserPrivileges.ps1 -Verify -EvidencePath <outside repo>` (#4013) and plain `Set-FeatureRolePrivileges.ps1 -Verify`.
   - `Remove-ProcessingJobEndUserWritePrivileges.ps1 -Verify -EvidencePath <outside repo>` (#4025).
   - `Deploy-EbillingBillingAdminRole.ps1 -SolutionUniqueName SpaarkeMaster -Verify`. If it reports drift, run `-Apply` only on the owner's OK, as after every ACME run. On ACME it also needs `-FlaggedUserPlacementConfirmed`, which uac-r2 confirmed for run 126857ae only, so ask again.
   - Check that `sprk_event_intentkey` reaches Active, and that a matter and a project read `sprk_totalincurredspend`.
   - Confirm that the registry row reads 1.3.9.0.
4. **Then, separately (owner OK):** move ACME's BFF to a uac-r2-gated master build. Candidate 79 `b2414faad9` passed the dev gate, and candidate 80 is in progress.
   - Before the move, re-check the rules-engine hold (now satisfied by 1.3.9.0) and the data-onboarding import-batch hold (`sprk_importbatch` is not in 1.3.9.0).
   - Re-run the #3722 unknown-access count.

## uac-r2 rulings (2026-12-12)

1. **`-FlaggedUserPlacementConfirmed`:** confirmed for this run's read-only billing-admin `-Verify` only, and only if that verify itself reports 0 flagged users. If it finds any, stop and take the list to uac-r2, keeping the ids outside the repo. The confirmation does not cover any apply.
2. **§7.7 step 5 (access-marker field security):** run it AFTER the import, in the same window: `Set-AccessMarkerFieldSecurity.ps1` dry run, then `-Apply`, then `-Verify`. It is a live change and needs its own owner go for the exact command.
3. **`-BffApplicationIds`:** list exactly the application users the ACME BFF authenticates as for app-only Dataverse calls. Establish them read-only, from the BFF's Dataverse auth setting NAMES and ACME's application users (never the values). If unclear, send uac-r2 the candidate app-user ids and the configuration names. `-Verify` must then show the writer set equal to that list.