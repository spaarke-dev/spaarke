# IP module: what each environment needs, and in which order

Agreed with uac-r2, provisioning-r1 and rules-engine-r1, 2026-12-25. This text goes into the description of the PR that brings the IP branch to master. Only the Release coordinator deploys; every live step has the owner's go.

## Every environment, DEV included
1. **Preparatory build first.** A build from master that contains c76d5cd3de (#4487), 4e04483487 (#4490) and 2700b36dac (#4660) has run in the environment before the first build with the IP module; that holds for every build of this branch, too.
2. **Rollback of the BFF.** After a build with the IP module has run, a rollback goes only to a build that contains those three commits. Once people hold the IP roles, the BFF stays at or above the first build with the IP module; to go below it, the IP roles are taken from people first. The package is not rolled back. The floor can rise: a later release may set a higher one. The next one known is rules task 405ad: once a rules release with a rule for several Action types is published in an environment, no rollback goes below the build that reads such rules.
   - **A new environment needs no preparatory build**, because the first build with the IP module contains the three commits. That build is its rollback floor. New means: no BFF and no rules job older than that build has ever run against its Dataverse or its job queue; a copy or a restore of an existing environment is not new. A rules job that is deployed there comes from the same commit as the BFF.
3. **`sprk_ipright.sprk_familyvalues` exists before the BFF with the IP module starts.** On DEV since 2026-12-24; customers get it with the package.
4. **The Ontology writer's identity is configured and resolves** before engine jobs run on contract 1.9.0 or later.
5. **`Rules:IpRenewals:Enabled` stays off** until the conditions of the switch-on list hold.
6. **Before the first BFF with the IP module: the code of the creating Action** (`sprk_ipfilingtype_ref.sprk_creatingactioncode`), the column and a code on every filing type (`NONE` for EP-PAT-UP).
   - Column: it comes with the package; on DEV with `Set-IpReferenceSchema.ps1 -Apply`. Check: `Set-IpReferenceSchema.ps1 -Verify`, exit 0. It covers the column, not the codes.
   - Codes: a new environment gets them with the reference seed. The seeder never updates an existing row, so an environment whose filing types were seeded before the column gets them with `Set-IpFilingTypeCreatingActions.ps1` (dry run, then `-Apply`), after the column.
   - Read-only check of the codes, in every environment, new ones included: `Set-IpFilingTypeCreatingActions.ps1 -EnvironmentUrl <url> -Verify`, exit 0 and "PASS: 50 of 50" with the seed of today. It compares every filing type with the seed file, so an empty code fails. A filing type that is only in that environment and has no code fails it too: its rights can't leave Planned, so its code is decided first. `-Apply` fills empty codes only; a filled code that differs is listed and changed only with `-OverwriteDifferent`.
7. **No family number pattern with the client in it** in an environment without `sprk_organization.sprk_organization_number`, until #4738 is settled. The default pattern does not use the client, so this is no condition for the build.
8. **The creating Action's id carries its Action type code** (contract §2.1). Before the first build with it goes to an environment that already runs the IP module: count the rights that have a creating Action, read-only, right before the deploy. More than 0: stop; the owner decides what happens to those Actions first.
9. **`sprk_ipright.sprk_priorityclaim` exists before the first build with fact contract 1.14.0 (PR #5137, 308ee96cd4): the solution release with the column comes first, in every environment.** Every read of a right's facts asks for the column.

## Releases
- The release with the IP features is planned as **SpaarkeMaster 1.6.0.0**.
- **The IP columns and their column security come in the same release.** `sprk_stageid`, `sprk_lifecycle` and `sprk_closedreasonid` of `sprk_ipright` are field-secured in the SpaarkeMaster source, with their rows in three profiles (DEF-40, #4405). They land with the IP branch.
- The other targets of `scripts/Set-IpFieldSecurity.ps1` (the renewal row, the renewal instruction, the person who last changed a right, the two base dates of a right, its filing type and its parent) are not in the source yet. DEF-51 requires them there before a customer environment uses the IP module.

### Required before the import of that release, where the IP module is in use
1. **Build:** the running BFF contains 7be44e7caf (stage, lifecycle and closed reason are written as the application). The first build with the IP module does; the preparatory build above does not.
2. **Spaarke BFF-Managed Field Readers:** every business unit's default team is a member, except the reserved units' (the Ontology writer's and External Collaborators), which hold no profile.
3. **Spaarke BFF-Managed Field Writers:** the BFF's application users are members, all of them and nobody else.
4. **Spaarke Ontology Writer IP Right Writers:** the Ontology writer's application user is the one member. The profile is in SpaarkeMaster since 1.5.0.0. An environment that holds SpaarkeMaster unmanaged (DEV) imports nothing: there `Set-OntologyWriterIpRightProfile.ps1` creates it without permissions, with its member, before `Set-IpFieldSecurity.ps1`.
5. The memberships are read back before the import starts; after it, `Set-IpFieldSecurity.ps1 -Target IpRightStatus -Verify` exits 0. Exit 3 ("NOT CHECKED: no holder") is accepted for a release run while nobody but a System Administrator holds the role that it names, and the run's record names it; "Customers", step 6, then applies. A FAIL on one of the two questions about every enabled user (everyone who can read a right reads the columns; nobody of a reserved business unit can read a right, except the Ontology writer) is exit 1, also while a role has no holder: the accepted exit 3 never covers it.

An environment without the IP module follows "Customers" below: all steps in one maintenance window, and the IP roles are given last.

## DEV
1. The build with the IP module.
2. The BFF's application users are members of the field-security profiles, and every business unit's default team, except the reserved units', is on the reader profile; read back.
3. Only then the columns are secured. A live step in uac-r2's session, on the owner's go.

## Customers (a BFF without the IP module today)
Steps 1 to 5 in one maintenance window. **Exception:** steps 1 to 3 may come in an earlier window than steps 4 and 5, where nobody (person or team) holds an IP role and the IP tables are empty. Until step 5 is done, nobody gets an IP role and no IP record is created or imported. The later window starts with step 0 and the read-back of steps 2 and 3 again.
0. Before the import: the control plane contains #4559. Find who already holds one of the two IP roles, and settle that.
1. Import SpaarkeMaster 1.6.0.0: the columns, the column security, the profiles' permissions.
2. Profile memberships: the BFF's application users, the Ontology writer in its own profile, and every business unit's default team, except the reserved units', is on the reader profile. Read back.
3. The release's field-security check (`-Verify`, every secured target) exits 0 or 3, and the memberships are read back, not only set. Exit 3 ("NOT CHECKED: no holder") is accepted for a release run until step 6, and the run's record names it. A FAIL on one of the two questions about every enabled user (everyone who can read a right reads the columns; nobody of a reserved business unit can read a right, except the Ontology writer) is exit 1, also while a role has no holder: the accepted exit 3 never covers it.
4. The BFF with the IP module, and its web pages.
5. Read-back of the live BFF.
6. Only then people get Spaarke IP User and Spaarke IP Administrator. Required:
   - **A release with all targets.** SpaarkeMaster 1.6.0.0 alone does not make an environment ready for the IP module. Nobody gets either role in a customer environment until a release holds all targets of `scripts/Set-IpFieldSecurity.ps1` and `-Verify` passes for each: no FAIL before the first role is given, exit 0 right after, as follows.
   - **The SpaarkeMaster release that contains PR 4765 is imported:** the IP tables that Spaarke's own routes write hide the platform's New, Add Existing and Delete. The sub-lists of `sprk_ipright` offer no platform Add Existing either (`sprk_ipright/RibbonDiff.xml`), from the release that carries that ribbon.
   - **The renewal row's lock and the IP roles' rights on `sprk_iprenewal` (Read, Write, Append, AppendTo, Deep) come in the same release, or the rights later.** The lock is on and `Set-IpFieldSecurity.ps1 -Target IpRenewalRow -Verify` passes before the first renewal row exists in the environment and before those rights go into the IP roles: exit 0, or 3 where "no holder" is the only thing not checked. On DEV the same order: the lock and its `-Verify` first, then `Set-IpPartySchema.ps1 -ApplyRoles`; each has its own go.
   - **The team "Spaarke IP Users" exists.** `Set-IpPartySchema.ps1 -ApplyRoles` makes it, after that release is imported; its dry-run list is read by uac-r2 first. Afterwards `Set-IpPartySchema.ps1 -Verify` exits 0. **Joining this team counts as giving the IP role**, so the points below hold for the first member too.
   - **Before the first IP role is given:** `-Verify` again for each target, `IpRenewalRow` included: exit 0, or 3 where "NOT CHECKED: no holder" is the only thing not checked. Any other "NOT CHECKED" or "NOT FULLY CHECKED" (something that could not be read, an identity not found, an Entra group team) stops, also beside "no holder".
   - **The first holders of both roles are assigned together, and `-Verify` runs for every target directly afterwards.** Only when each exits 0 are the people told that they can work. It gives 0 only when each role has a holder to ask, so one role alone is not enough. Anything else: the roles, or the team memberships that give them, are taken back at once, and the cause is looked for after that. The first holders, and all later ones, get the role directly or through an owner team, not through an Entra group team.
   - **After an IP role has been given,** exit 3 is not accepted for a release run. That includes a role that is given to a team while no person is counted: the run names the number of teams.
   - **Exit 3 also when an Entra group team has an IP role** ("NOT FULLY CHECKED"): its members who never signed in to the environment are not asked. Exit 0 needs each IP role held directly or through an owner team only.

Notes:
- The platform's customizer and administrator roles reach every table in any environment. That is no reason to wait with a step.
- A write that names a secured column is refused as a whole for people and application users without the profile's permission; that does not apply to a system administrator.
- Between steps 1 and 4 the IP buttons and the IP Administration page answer with an error and create nothing.

## Also before a build of this branch runs in an environment
- The engine seal (rules task 405h): the seal column and the writer profile are live there first.
- The person who last changed a right (`sprk_keychangebyid`): the column and its audit exist there first (`Set-IpRecordSchema.ps1`), and both writer identities can write it. Customers get the column with the package.
- The closing role: stage and closed reason are secured first, then the roles.

## Before customers work with emails or Messages filed under IP records
- #4023 is done. Until then a reply, email included, that takes its records from a communication filed under a right or family is refused.

## Before the IP branch goes to master
- #4663 and #4666 are on the branch, with uac-r2's review. field-mapping-r1 gets the head of the PR and its difference from 3be5bbe089.

## Added 2026-12-25

- **Field mapping from an IP right.** Before an environment gets the first BFF build with this branch: a read-only look that no active field-mapping profile runs from `sprk_ipright` there. Profiles from a right are added only once the build with `AccessModelSourceColumns.NeverCopied` for `sprk_ipright` is live in that environment. (DEV, 2026-12-25: none.)
- **Closing a renewal period by hand.** `Set-IpFieldSecurity.ps1 -Verify` passes in an environment before the routes for it open there.
- **Contract 1.10.0** is a condition for `Rules:IpRenewals:Enabled`: the build that runs in the environment gives the fact document in that version (from task 064, slice S8, on).
- **Reinstatement and rules task 405d.** The reinstatement routes answer "not available" until 405d is complete in the same build. Until then a right closed as lapsed by mistake is not reopened in the app, while its closed reason can be corrected when its renewals show no lapse.
- **Before an environment's first build with the IP branch:**
  - The count of reinstatement Decision Records there is 0 (DEV: 0 on 2026-12-25). Another count stops that build, and it is settled with uac-r2 first.
  - The Ontology writer's identity resolves.
  - The held renewal items made by planner 2 and 3 are counted, and counted again after they have been calculated again (DEV: 0 on 2026-12-25).
  - `sprk_fieldmappingprofile.sprk_purposekey` exists, as `sprk_ipright.sprk_familyvalues` does: the BFF filters on it when it reads the mapping of a pair.
- **Control plane.** It deploys apart from the BFF. The build whose seeder looks a pair up with `sprk_purposekey eq null` needs SpaarkeMaster 1.3.7.0 or later in the environment first. In a provisioning run H6 brings the published SpaarkeMaster before H7b, H7c, H9 (the BFF) and H12b (provisioning-r1, 2026-12-25). A run whose H6 completed before this control plane was deployed is not resumed: start a new run. The same control plane has H7b procedure version 19, which needs SpaarkeMaster 1.5.0.0; H7b then makes the Ontology writer the one member of its IP profile. Once a run has done that, no control plane below version 19 is deployed.
- **Job type 10 of `sprk_processingjob` ("IP facts changed").** The option exists before the first build that writes such rows runs in an environment: `Set-IpFactsChangedJobType.ps1 -EnvironmentUrl <url> -Verify` passes (dry run, then `-Apply`). Without the option every change of a right's dates, parent or filing type is refused.
- **`Ip:PctFilingDateCorrection:Enabled`** (App Service `Ip__PctFilingDateCorrection__Enabled`) stays off until it is switched on together with the scheduled job `ip-facts-changed`, or after it (the job also runs for the renewals setting, see `Rules:IpRenewals:Enabled` below). Off, a PCT application or a European patent (`EP-PAT-APP`, `EP-PAT-EPCT`, `EP-PAT-DIV`) that holds no filing date gets its first one, and nothing below it is changed; a stored one can't be replaced or cleared (503 `ip_pct_filing_date_not_available`). Every other right is as before, and a change request that owes a date copy waits. While it is off, administrators look at the same list (`GET /api/ip/admin/unfinished`) from time to time: a right whose date was recorded before the date of the application it comes from is there with its reason, and so is a right still without a date. A national phase right or a validation can be corrected by hand; a Euro-PCT right (`EP-PAT-EPCT`) that already holds another date only once the setting is on, so the PCT application gets its date first. On, the phase rights of a PCT application and the validations and the unitary patent of a European patent follow its date. Condition for both: the option above, and an engine that takes changed rights (`FactsChangedAsync`, which gets the start of the pass with each right). Without such an engine the rows stay open. The setting goes on in an environment only when every build that runs there copies the date to the validations and the unitary patent too. Before switching on, count the waiting change requests in that environment, read only (`sprk_processingjob`, job type 10, status Pending): the first runs go through all of them, at most 200 copied dates and 1000 rights told to the engine in one run. After the first run, look at the administrators' list (`GET /api/ip/admin/unfinished`): it has the rights that hold another date than the one they take it from, and the requests that are still open. Where the job already ran for the renewals setting, waiting requests follow at their own daily pass, within a day; look at the list again after that. Once the job has run, a rollback to an earlier build leaves the rows that hold `notCopied` open until the newer build is back.
- **`Rules:IpRenewals:Enabled`** (App Service `Rules__IpRenewals__Enabled`): the follow-up job `ip-facts-changed` also runs for this setting; copying dates stays behind `Ip:PctFilingDateCorrection:Enabled`. In each environment, before the setting goes on:
  1. The locks are set: `Set-IpFieldSecurity.ps1 -Verify` ends with exit 0 for `IpRightTypeAndParent` and `IpRightBaseDates`, and the lock of a right's family and its stamp is set and verified too.
  2. The engine that takes changed rights (`FactsChangedAsync`) is live there. Without it the requests stay open.
  3. The open change requests are counted per kind (`kinds` in `sprk_payload`), read only (`sprk_processingjob`, job type 10, status Pending), and so are the rights that have more than one open `DATE` request. Both counts go to uac-r2; with more than 0 such rights, the setting waits for its answer.
  4. The owner's go.
  - **Rollback.** Before a rollback to a build older than PR #5003, count the open change requests of kind `FAMILY`, read only (`sprk_processingjob`, job type 10, status Pending; `kinds` in `sprk_payload`). If there is any, the rollback waits for uac-r2's answer.
  - **The job is enabled as its own step, in the same window as the setting.** Proof: one heartbeat of the job (`[IP-FACTS-CHANGED] heartbeat`, event 9497) with `renewalsSetting=True`.
  - **With `Ip:PctFilingDateCorrection:Enabled` off, a request that owes a date copy stays open by design.** The engine is told about its rights, nothing is copied and no Action is moved. The administrators' list (`GET /api/ip/admin/unfinished`) has it with the code `ip_date_copy.setting_off`: no fault, and nothing to correct on the right. After that setting goes on, the request is copied and closed by its next daily pass. A request that owes no copy closes as usual.
- **Everyone who can read a right reads its columns: targets `IpRightStatus`, `IpRightBaseDates` and `IpRightTypeAndParent` of `Set-IpFieldSecurity.ps1`.** `-Verify` of each asks that of every enabled user, not of the holders of the IP roles only, and also that nobody of a reserved business unit can read a right, except the Ontology writer. The platform's own Support User account is not asked about the columns; it is asked about the reserved business units. Neither question depends on a holder of an IP role: exit 3 means that both were answered and passed. The same holds for all three:
  - **When:** in any environment outside DEV, before the first IP role is given and directly after it, as under "Customers", step 6.
  - **Again** when users, roles, team memberships or business units change.
  - **A new business unit:** its default team needs the reader profile (`Set-RecordCreatorPersonSchema.ps1`) before its people work with rights; then `-Verify`.
- **The lock of the two base dates of a right (`sprk_filingdate`, `sprk_nationalphaseentrydate`), target `IpRightBaseDates` of `Set-IpFieldSecurity.ps1`.** It comes after every build that runs in the environment writes both dates as the application, and before `Ip:PctFilingDateCorrection:Enabled` goes on there.
  - **DEV:** dry run, then `-Apply -BffWritesBaseDatesAsApp`, then `-Verify` (with `-OntologyWriterApplicationId`), as a live step on the owner's go.
  - **Every other environment:** the lock comes from the SpaarkeMaster release that holds it (DEF-51), together with the target for the filing type and the parent of a right. `-Verify` of both targets passes before anybody can write rights there. `-Apply` is for repair only.
  - **What `-Verify` must answer:** exit 0, or 3 ("NOT CHECKED: no holder") while nobody but a System Administrator holds an IP role, as under "Customers", steps 3 and 6. Exit 0 before the first holders of the IP roles work. Before the setting above goes on, in every environment, `-Verify` of both targets ends with exit 0. `-Verify` runs again after every SpaarkeMaster import.
  - **A new business unit:** its default team goes on the reader profile (`Set-RecordCreatorPersonSchema.ps1`) before its people work with rights; then `-Verify`.
  - **Import window:** none is open when `-Verify` runs, and an import window ends with a `-Verify` that passes.
  - **Rollback** to a build that writes a date as the person: the lock is taken back first (`-Revert`).
- **The lock of the filing type and the parent of a right (`sprk_filingtypeid`, `sprk_parentrightid`), target `IpRightTypeAndParent` of `Set-IpFieldSecurity.ps1`.** It comes after every build that runs in the environment writes both as the application.
  - **Set together with the base dates:** in each environment this target is set in the same step as `IpRightBaseDates`. On DEV it may follow later.
  - **DEV:** dry run, then `-Apply -BffWritesTypeAndParentAsApp`, then `-Verify`, each with `-OntologyWriterApplicationId`, as a live step on the owner's go. `-Apply` needs an access token with at least 30 minutes left (with less, wait until it has expired and start again: az then fetches a fresh one; `az logout` signs out every session on the computer), and System Administrator on every BFF application user, or a stopped BFF (`-BffStoppedDuringApply`) whose application users are members of the writer profile. Every other environment gets the lock from the SpaarkeMaster release, as above.
  - **`-Verify` of both targets ends with exit 0 before anybody edits rights in the environment.** A new business unit, an import and an import window are treated as for the base dates.
  - **The filing types (`sprk_ipfilingtype_ref`).** Before the first IP role is given in an environment, in this order:
    1. The build that writes the filing type names as the application is live there.
    2. The role change: Spaarke IP Administrator holds no Write on `sprk_ipfilingtype_ref`. It comes with the SpaarkeMaster release, imported as a managed stage-and-upgrade. An environment that holds SpaarkeMaster unmanaged (DEV) removes `prvWritesprk_ipfilingtype_ref` from the role and from each business-unit copy (`RemovePrivilegeRole`), on the owner's go; `Set-IpPartySchema.ps1 -ApplyRoles` only adds. Then `Set-IpPartySchema.ps1 -Verify` exits 0.
    3. `Set-IpFieldSecurity.ps1 -Target IpRightTypeAndParent -Verify`, which also requires that nobody holds Create, Write or Delete on that table but System Administrators, the application users that the run names, and application users whose every such right comes from the platform's own roles Service Writer, Service Deleter or System Customizer. The output counts these per role. No Entra group team (security or Office group) may hold a role that gives one of these rights, the System Administrator role excepted.
    - After step 2, a BFF from before step 1 can't change the filing type names.
  - **The count in its output** (rights that hold another filing date than the PCT application or European patent above them) is written in the run's record. More than 0: those rights are looked at first; the script changes none.
  - **Rollback** to a build without this change: `-Revert` of both targets comes first.
- **Every filing type has a filing route (`sprk_ipfilingtype_ref.sprk_route`).** The seed gives all 50 one. A filing type added or changed by an administrator needs one of the known routes: a right is not saved with a type without one, and while a right below a PCT application or a European patent has such a type, the filing date of that parent can't be corrected. Check read only before the build goes to an environment, and set the missing route on the filing type.
- **Contract 1.12.0 (the filing date of a validation and of a unitary patent).** Before the release that carries it, count in each environment, read only, the rights with the filing type `XX-PAT-VAL` or `EP-PAT-UP` whose filing date differs from their parent's. The count is 0, or what happens to those rights is agreed first; nothing corrects them by itself.
- **A load of rights** (the bulk writer) opens for `sprk_ipright` once its write keeps the limit the create keeps: a right on a national or regional phase route, a validation or a unitary patent, with a parent, is sent within 5 minutes after its parent was read (`IpInternationalFilingDateRule.MaxParentAge`), one send with its repeats takes at most 2 minutes (`WriteTimeLimit.MaxCommitTime`), and a row past the limit is read and judged again.
- **Rules releases.** One with a list of triggers or a notPayableAction is published in an environment only when every instance there runs a build with 5546d40522, and the new rules browser is live there.
- **A BFF deployed outside a provisioning run, as on DEV:** the columns named here are in the environment before that BFF goes live (`sprk_purposekey` is on DEV, read 2026-12-25).
- **The preparatory builds on DEV:** #4487, #4490 and #4660 are live there since build 101 (421a7378f5, 2026-12-25; Release coordinator). Once a build with the IP branch has written plan content on DEV, build 101 is the oldest server to roll back to. The Release coordinator reads the live commit again at the gate of the first IP build.

## Added 2026-12-27

- **IP checks outside DEV.** `Deploy-IpMatterManagementUi.ps1 -Verify` runs in any environment; its other modes are for DEV only. `Set-IpRegardingSchema.ps1 -Verify` needs the two record type rows, which the provisioning or upgrade run seeds, so it is run after that run; its check of the seeder list needs a full checkout of the repository.
- **Before `IpRulesEngineCapabilities.TakesClosedByMistake` goes true:** the Ontology writer's identity in an environment is not changed while renewal period records exist there, unless a way to carry the earlier records over has been agreed with uac-r2 first.
- **Until the first build in which the creating Action has its id from the right, the trigger and the code:** no IP right is created or imported in a customer environment, test records included. Right before that build, the number of creating Actions there is 0.
- **Before IP is opened to users in an environment:** its SpaarkeMaster release has the IP forms, views and menu entries that `Deploy-IpMatterManagementUi.ps1` specifies, and that script's `-Verify` passes there.
- **Renewal outcome `CANCELLED`:** no code writes it. Before anything does, its meaning is agreed in the fact contract, and the next period never follows it by itself. An import of renewal rows (OQ-7) refuses or translates it.

## Added 2026-12-29

- **Stamps of Signals and Decision Records**, in every environment, before its first renewal row and before moving a right to another family is offered there: look at the report of the stamp reconciliation job for these two tables, then set `CoreAncestor:StampReconciliation:ReportOnlyTables` so that the job also repairs them. With the owner's go for that environment.
- **DEF-66 (#4925)**, changing the decision on a renewal period, is a condition for `Rules:IpRenewals:Enabled`.
- **`Set-IpPartySchema.ps1 -Verify`**, where the IP tables are installed: a "NOT YET" line in the row census is not a pass. Run it again; if it stays, uac-r2 looks at it.

## Added 2026-12-30

- **The renewal routes follow the caller's rights on the renewal rows (#4943, PR #5019).** In every environment, in this order: `Set-IpFieldSecurity.ps1 -Target IpRenewalRow -Verify` exits 0; the renewal lines of the IP roles; then the first holder of an IP role on a build with this change. Where people already hold an IP role, the renewal lines come before that build.
- **Before `IpRulesEngineCapabilities.TakesClosedByMistake` or `TakesReinstatement` goes true:** the screens show the server's own sentences on the renewal routes, and the administrators' list speaks of renewals as well as rights (screens slice, DEF-55).

## Added 2026-12-31

- **First filing right of a family (#4958, PR #5089).** The count per environment runs before the choice is offered on a screen.
- **Log category.** With #5048 (on DEV by build 120), the reinstatement reader logs under `Spaarke.Rules.Data.IpReinstatementReader`. A log filter or alert that names the old category is changed with the release.
- **Before `IpRulesEngineCapabilities.TakesReinstatement` goes true:** DEF-73 (#5101) is live.
- **Before the first IP role in an environment:** a check that the BFF application user has organisation-wide Read on `sprk_decisionrecord`, and can read `sprk_confirmedby` and `sprk_actioncode` where a column profile covers them (PR #5100).

## Added 2027-01-01

- **Before `CoreAncestor:StampReconciliation:ReportOnlyTables` is changed in an environment:** read `notInstalledTables` in the stamp reconciliation job's report as well. A table that the environment has must not be named there (PR #5149, #5160).
- **Before `sprk_ipright.sprk_priorityclaim` is locked by field security in an environment:** a build is live there in which both the fact `priorityClaim` and the kind `PRIORITY_STATEMENT` of the administrators' list answer for a person without Read on the column.
- **Before `sprk_torightid`, `sprk_fromrightid`, `sprk_linktypeid` or `sprk_claimed` of `sprk_iprightlink` is locked by field security in an environment:** uac-r2 agrees first, with a proof that the BFF application user reads the column.
- **Target `IpRightFamily` of `Set-IpFieldSecurity.ps1` (#5167), per environment:** the family of a right changes only through its own route. After `IpRightTypeAndParent`; needs a BFF build with e81be54b7c (DEV: build 116 or later) and with PRs #5169 (8b3aec102e) and #5170 (5dd8bd0ff8). `-Verify` ends 0 right before and right after `-Apply`, and again after a change of profiles or application users. While it is set, a way back to an older build needs `-Revert` of this target first; the Release coordinator is told before `-Apply`. Before the first IP role, before a family move is offered and before `Rules:IpRenewals:Enabled` there. uac-r2 names the builds it needs besides, and asks the owner.
- **Before `Rules:IpRenewals:Enabled` in any environment:** DEF-79 (#5168, PR #5175) is live there, and so is the rules engine's part that follows it: the daily check starts such a period again by itself once the right's family is known.
