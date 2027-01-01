# 043: Don't Monitor lock and the Monitoring administrators team

Column: `sprk_dontmonitor`. Tables: `sprk_matter`, `sprk_project`, `sprk_communication`, `sprk_event`, `sprk_todo`, `sprk_workassignment`, `sprk_invoice`, `sprk_servicerequest`, `sprk_budget`, `sprk_budgetrevision`. All ten are field-secured (branch a).

The refusal of generic writes and mappings came with task 041. This task adds the team, the membership check and two source scans. No route and no filter: task 046.

## Criterion -> test

| Criterion | Test |
|---|---|
| Update refused on each of the ten tables, nothing written | `MonitoringFlagWriteRefusalTests`: `AGenericWrite_IsRefused_ForEveryIdentity`, `TheUpdateRecordNode_IsRefused`, `AConfirmedProposalWrittenAsItsPerson_IsRefused`, `TheOutputMapping_IsRefused` |
| Create refused on each of the ten, nothing written | `MonitoringFlagWriteRefusalTests.ACreate_IsRefused`; `RecordCreationServicePipelineSeamTests.SystemCreate_NamingTheMonitoringFlag_IsRefused_AndNothingIsCreated` |
| `sprk_budgetrevision` | In both lists above. Its generic create is refused as a whole; `ACreate_IsRefused` proves the flag's own refusal |
| No entry for `sprk_memo` | `MonitoringFlagWriteRefusalTests`: `TheRefusedTables_AreExactlyTheTen`, `ATableOutsideTheTen_IsUnaffected` |
| Mapping target dropped at create and repair, refused by a push | `MonitoringFlagWriteRefusalTests.AFieldMappingRule_IsRefused` |
| Mapping source | `AccessModelSourceColumnsGuardTests.TheAccessModelList_IsExactlyThePinnedSet` (the flag is on the list). What the list does is proven with other columns of it: repair in `RecordRepairColumnMetadataTests`, push in `FieldMappingPushAuthorizationContractTests.FieldSecuredSource`, send in `SendTimeFieldMappingTests`. See Deviations |
| `IsMemberAsync`: a member; every refusal | `MonitoringAdministratorsTests` (new) |
| No eBilling read path names the flag; no server-side external projection or allow-list does | `SignalGuardTermsGuardTests.OnlyTheAllowedFilesNameTheFlagOrUseTheTerms`: all of `src/server`, four allowed files, none of them in eBilling or external access |
| The external SPA and its grid configurations do not name it | `SignalGuardTermsGuardTests.NothingOfTheExternalSpaNamesTheFlag` (new), control `TheExternalScanFires` |
| `sprk_billingevent` has no such column | `DontMonitorFlagColumnGuardTests.NoOtherTableDeclaresTheColumn` (new), control `TheOtherTablesCheck_Fires`; `EveryTableASignalRuleReads_CarriesTheColumn` pins the schema script's list |
| Script: dry run, `-Apply` twice, `-Verify`, membership untouched | `Setup-MonitoringAdministratorsTeam.Tests.ps1` (new) |

## Rules of the team check

- The team is configured by its id (`MonitoringAdmin:TeamId`). A name and a business unit may stand beside the id and narrow it; without the id they are refused.
- It is never the batch approver team: the same id refuses everyone.
- It is one non-default owner team in the customer's business-unit subtree: `ConfiguredOwnerTeam.ResolveInCustomerUnitAsync`, as for the batch approver team.
- Membership is read on every call, app-only, direct members only. No cache.
- Anything that cannot be told is a refusal. Only the caller's own cancellation is thrown.
- The log holds the user's id and a code.

For task 046: the check has no time limit of its own. The filter sets one around WhoAmI and this check, as `OnboardingCapabilityAuthority` does, and answers a timeout with its refusal.

## Placement

In the BFF (`Services/Monitoring`): the check guards a BFF route and uses the BFF's own team resolution. No background work, no package, no endpoint. Registered in `OnboardingAdminModule` until task 046 moves it.

Settings: the approver team's settings are declared in the deployment guide only; no appsettings template, Bicep or provisioning manifest has them. The new ones are in the same place (section 7.6 of `SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md`).

## Component justification (CLAUDE.md section 11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `MonitoringAdministrators` | `OnboardingCapabilityAuthority` decides the onboarding capabilities | It resolves the caller itself, knows import batches and is bound to the approver team's settings; the team resolution is reused and the membership read is now shared (`ConfiguredOwnerTeam.HasMemberAsync`) | Task 046 has no duty to check |
| `MonitoringAdminOptions` and its validator | `OnboardingAdminOptions` | Another duty with its own section; task 046 moves it out of the onboarding module | A malformed id is found at the first refusal, not at start |
| `Setup-MonitoringAdministratorsTeam.ps1` | `Set-CustomerOwnerTeams.ps1`, `Deploy-RulesProductContentOwnerTeam.ps1` | Both create teams that must stay without members, each with a role | The team is made by hand in every environment, with nothing to verify it |

## Deviations from the POML

1. The flag is not in `InheritedAccessPermission.AccessColumns`. It is server-owned (create, mapping) and writer-only (update), as `041-signals-baseline.md` agreed. The codes are therefore those of these two lists, `RecordCreationRefusal.BlockedColumnCode` and `RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode`, not `sdap.access.access_column_server_only`. The criterion of task 046 that names the old code needs the same change.
2. As a mapping source the flag is dropped at repair. At create, at send and by a push it is read as the caller, never past the caller's own view, and the rule is named in a warning; the rule itself is not dropped.
3. The team is found by its id only, as the approver team is. The POML also allowed a name with a business unit.
4. No `DontMonitorAccessColumnTests.cs`: the tests of task 041 cover it.

## Known limit

- Dataverse makes the caller a member of a team at its create. The script changes no membership: `-Apply` then ends with exit 1, and every later run by that account says that it is still a member (no name, no id); a run by another account shows the count only. The order in the guide holds in any case: create, the owner sets the membership, then the setting.
- A wrong owner team in the customer's subtree is told apart only by the optional name. The batch approver team is always refused.
- `-Verify` checks the team, not whether the unit is in the customer's subtree; the BFF refuses such a team.

## Seeding proofs

Each rule was broken once and restored; the named tests failed.

| Broken | Failed tests |
|---|---|
| `MonitoringAdministratorsTests` (35 tests) | |
| The batch approver team not refused | 1 |
| Empty user id not refused | 1 |
| Id not required | 4 |
| Customer unit not asked | 4 |
| Unresolved team not refused | 11 |
| Membership ignored | 2 |
| A fault grants | 4 |
| The text of a fault logged | 3 |
| The caller's cancellation swallowed | 1 |
| Another cancellation thrown | 1 |
| `teamtype` condition dropped | 3 |
| `isdefault` condition dropped | 1 |
| The first of two teams taken | 1 |
| Malformed unit setting ignored | 1 |
| Membership read without the user | 4 |
| Start-up accepts a team without its id | 2 |
| `Setup-MonitoringAdministratorsTeam.Tests.ps1` (26 tests) | |
| The dry run writes | 1 |
| Missing, duplicated, wrong type, default team not a problem | 1, 2, 4, 2 |
| `-Apply` ignores a team that is there | 7 |
| Only the first page read | 3 |
| A member after the create not reported | 1 |
| The members' names read | 6 |
| The root unit accepted | 1 |
| The caller's membership not named | 1 |
| `TheStartUpValidation_RefusesANameOnlyTeam`: the new validator not registered | 1 |
| Guards | |
| The flag in a column list of the external SPA | 1 (`NothingOfTheExternalSpaNamesTheFlag`) |
| The column on `sprk_billingevent` in the solution source | 1 (`NoOtherTableDeclaresTheColumn`) |
