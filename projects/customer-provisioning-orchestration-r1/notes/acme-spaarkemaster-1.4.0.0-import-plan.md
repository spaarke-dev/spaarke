# ACME: SpaarkeMaster 1.4.0.0 import plan (2026-12-16)

> **Amended 2026-12-17: the package is now 1.4.0.1. 1.4.0.0 will not be imported.**
>
> - **Why:** the owner decided that Core User keeps outbox Read at Deep, so it reads its unit's notices ("We do want core users to be able to read and reply to messages (and all records) in their business unit/team"; uac-r2 session: "Notices too"). 1.4.0.1 (PR #4388, `7f24de205b`, uac-r2 ACCEPT) changes only that line from 1.4.0.0.
> - **Package identity:** `dataverse-solutions-latest.json` must read SpaarkeMaster **1.4.0.1**, buildId **2026.12.17-538** (PR #4388 merged as `353d811eb2`; publish run 50066827416; managed SHA-256 `31fc2d40…5f85a0`). The dispatch script checks both and refuses anything else. The BFF stays at intake `buildId` 2026.12.09-256.
> - **Expectations file:** `spaarkemaster-1.4.0.1.json`, wherever this plan says 1.4.0.0's.
> - **Expected diff from the baseline (replaces step 3's):**
>   - Core User loses the 6 non-Read outbox privileges, and its outbox **Read stays at Deep, unchanged**;
>   - Basic User gains outbox Read at Basic;
>   - Ontology Service gains AppendTo on `sprk_ipfamily` and `sprk_ipright` at Global;
>   - nothing else changes.
> - **Step 6a:** no change, since nobody loses Read.
> - **The Active-layer fallback stays:** if Core User keeps the 6 privileges, stop and report to uac-r2.
> - **Everything else below still applies:** pre-checks, rollback script, conditions and after-run checks.

The owner asked for this plan on 2026-12-16 ("Yes, plan it"). uac-r2 reviews it. Each live step below needs its own owner OK. This session runs every step; uac-r2 runs none.

Evidence files (member ids, role snapshots) stay in the session scratchpad, never in git. This file records counts and role names only.

## Facts (read-only, 2026-12-16)

| Item | Finding |
|---|---|
| Published release | SpaarkeMaster 1.4.0.0, PR #4378 → `383e428ca1`, publish run 49845174473; `dataverse-solutions-latest.json` buildId 2026.12.16-535 |
| ACME today | SpaarkeMaster 1.3.9.0 managed, no holding solution. BFF 2026.12.09-256. Registry `provisionedOn` 2026-12-12T22:43:57Z (re-read before dispatch) |
| Import path | H6 sees an older managed package and runs a managed stage-and-upgrade. That is the only import that takes Core User's 6 outbox privileges off |
| BFF manifest | `latest.json` (sprkcpartifactsdev) still 2026.12.09-256, last written 2026-12-09. Intake `buildId` = `2026.12.09-256`, so H9 re-deploys 256 (slot swap; expect the earlier CPU spike) and refuses anything else. No BFF change in this run |
| Changes 1.4.0.0 makes | Core User: loses Append, AppendTo, Create, Delete, Share and Write on `sprk_notificationoutbox`, and Read on it drops from Deep to Basic (#4168). Basic User: gains Read on `sprk_notificationoutbox` at Basic (#4177). Ontology Service: gains AppendTo on `sprk_ipfamily` and `sprk_ipright` at Global (#4227). New tables for the IP module; new roles Spaarke IP User and Spaarke IP Administrator. The only removal is the Theme Enforcer icon web resource and its site map entry |
| Known limits | #4379: the Procedure form's "Manage in Procedures page" button opens a page the package doesn't carry. #4228: the access-marker profile is not in the package, so the lock `-Verify` p1 check stays FAIL |

## Pre-import checks (uac-r2 items 1–4; done 2026-12-16, read-only)

1. **Release step 6a.** 0 people hold an add-on role (Office Add In User, AI Analysis User, Console User) without Core User or Basic User. 0 hold any other Spaarke role without them either.
   - Effective holders, counting direct and team roles: Core User 0 people, Basic User 2 people, both 0.
   - So after the import nobody loses outbox Read: the 2 Basic User holders gain Read at Basic, and no person holds Core User. No Basic User assignment is needed.
2. **Baseline snapshot.** Full privilege sets of Core User (756), Basic User (578) and Ontology Service (58), taken from the root copy of each role.
   - Saved to the scratchpad as `evidence/acme-baseline-1.3.9.0-roles.json`.
   - Today Core User holds all 7 `sprk_notificationoutbox` privileges at Deep. Basic User holds none.
   - Ontology Service holds nothing on the IP tables, which don't exist yet.
3. **Ontology Service holders.** Two application users hold it directly. 0 people hold it, directly or through a team, and 0 teams hold it. So the new AppendTo reaches no person.
   - The first pass printed "teams: 1": a PowerShell count of `@($null)`. A recount found 0 team rows.
4. **Layers.** Core User and Basic User each have an `Active` layer above `SpaarkeMaster`. Ontology Service has only `SpaarkeMaster`.
   - Both Active layers carry no attribute changes. They come from direct privilege edits after the 1.3.9.0 import:
     - Core User was last modified 2026-12-12 22:54:59Z;
     - Basic User was last modified 22:03:58Z.
   - Risk: a stage-and-upgrade removes only privileges the managed layer owns. The 6 outbox privileges came from the managed package, so they should go.
   - Check: step 5's exact diff catches it if they don't. A leftover is not fixed by a second import.
   - Fallback: `Set-FeatureRolePrivileges.ps1`, which carries #4168 (dry run, then `-Apply` on the owner's go). uac-r2 decides whether to use it.
5. **Rollback script ready.**
   - Script: `rollback140.ps1` in the scratchpad.
   - What it does: compares the 3 roles with the baseline and puts back any privilege that was removed or changed in depth. It also removes any privilege the baseline doesn't have. It runs as a dry run by default; `-Apply` writes, re-reads and fails unless each role equals its baseline.
   - Dry run today: 0/0/0 differences, exit 0.
   - Scope: it does not uninstall the package. A managed downgrade isn't a clean rollback, and the IP tables and roles would stay.
6. **Event due date (rules-engine-r1).** `sprk_event.sprk_duedate` is Format=DateOnly, DateTimeBehavior=DateOnly on ACME today. The 1.4.0.0 source matches: `Format=date`, `Behavior=2`.

## Package identity (uac-r2 condition 1)

- H6 does not take the solution from the BFF build. It reads `dataverse-solutions-latest.json` (`SolutionImportOptions.SolutionArtifactManifestBlobName`), and the Worker has no setting that overrides it.
- Live on 2026-12-16 in `sprkcpartifactsdev/provisioning-artifacts` that manifest reads:
  - buildId 2026.12.16-535;
  - SpaarkeMaster 1.4.0.0;
  - managed SHA-256 `6f062da8…31df7`.
- So the run imports SpaarkeMaster 1.4.0.0 from the 535 publish. Only the BFF stays at buildId 2026.12.09-256, the intake `buildId`, which pins H9 only.
- Right before dispatch: re-read the manifest. Stop if it no longer reads 1.4.0.0. After the run, the registry and the solution row must read 1.4.0.0; anything else is a stop.

## Steps

1. **Intake (local, ignored file).**
   - Set `upgradeOfProvisionedOn` from the registry, re-read immediately before dispatch.
   - Set `buildId` = `2026.12.09-256`.
   - The owner types "proceed with provisioning" for the dispatch only. Remove it afterwards.
2. **Upgrade run via `/provision-environment acme` (owner OK).**
   - Expected:
     - H6 imports 1.4.0.0 by stage-and-upgrade;
     - H9 re-deploys 256;
     - H7b and H7c make no unexpected writes;
     - H13 may hit the Cost Management 429. That failure is Resumable; resume only on the owner's go.
   - Never auto-retry. On quarantine, stop and report.
3. **Right after the run (read-only).**
   - Re-run the pre-check script and the rollback dry run. The rollback dry run lists exactly the difference from the baseline.
   - It must equal: Core User −6 outbox privileges and Read Deep→Basic; Basic User +Read outbox at Basic; Ontology Service +AppendTo `sprk_ipfamily` and `sprk_ipright` at Global.
   - Anything else is a stop: report it to uac-r2 before any further step.
4. **Expectations.**
   - `Test-RolePrivilegeExpectations.ps1` with `spaarkemaster-1.4.0.0.json` must exit 0.
   - The 2 IP roles must exist with 0 members.
   - The Theme Enforcer icon must be gone, and no other web resource may disappear.
5. **Other checks (read-only):**
   - `Remove-AppOnlyAiTableEndUserPrivileges.ps1 -Verify` (#4013);
   - `Remove-ProcessingJobEndUserWritePrivileges.ps1 -Verify` (#4025);
   - `Set-FeatureRolePrivileges.ps1 -Verify` (expected to PASS now, with no pending removals);
   - `Set-AccessMarkerFieldSecurity.ps1 -Verify` (p1 FAIL known, #4228);
   - the `sprk_duedate` metadata check;
   - the registry row reads 1.4.0.0.
6. **O-6 re-apply.** `Deploy-EbillingBillingAdminRole.ps1 -Verify`. If it reports drift, run `-Apply` only on the owner's OK. `-FlaggedUserPlacementConfirmed` follows uac-r2's ruling from 2026-12-12: read-only verify only, and only with 0 flagged users.
7. **If step 3 or 4 fails on a role:** `rollback140.ps1` (dry run, then `-Apply` on the owner's go), or the `Set-FeatureRolePrivileges.ps1` fallback. uac-r2 chooses.

## uac-r2 ACCEPT (2026-12-16), conditions

1. Package identity: see the section above.
2. If step 3 shows Core User still holding the outbox privileges, I stop and report counts to uac-r2.
   - uac-r2 reviews the `Set-FeatureRolePrivileges.ps1` dry-run diff.
   - The owner then chooses, in this session, between that fallback and the rollback.
   - Nothing is applied without that go.
3. Rollback `-Apply` needs the owner's go. uac-r2 asked for one exception: if a role is left in a state that matches neither the baseline nor the expected result, restore at once and report.
   - This project's standing rule needs the owner's OK per live action, so the exception applies only if the owner pre-authorizes it when giving the dispatch go.
   - Otherwise I stop and ask.
4. Counts and role names only in git. The privilege snapshots stay in the scratchpad, and the application users' ids or names never go in git.
5. After the run, send uac-r2:
   - the step 3 diff (counts per role);
   - the expectations exit code;
   - the IP role member counts;
   - the `-Verify` results;
   - the `sprk_duedate` result.
6. Dev: keep Core User's outbox Read out of any dev export, or check it in the export diff, until uac-r2's owner go lowers it on dev.

## Not in this run

- The ACME BFF move to a build from 90 or later. It needs `Set-AccessInheritanceSchema.ps1 -Apply` on ACME first (#4311), and a separate plan and go.
- Report B: on hold until the owner signs in with the BFF scope.

## For uac-r2, about dev

Dev holds SpaarkeMaster 1.3.7.0 **unmanaged**. Dev is the authoring environment. Every Spaarke role there has only an `Active` layer, and no managed import ever runs there. So Core User's outbox Read at Deep (the 6 other privileges are already absent) is not caused by an unmanaged layer blocking a managed change. Nobody lowered it on dev.

The 1.4.0.0 source carries Basic. If the next release exports from dev, it would bring Deep back. So before the next export, lower it on dev (uac-r2's owner go), or exclude it from the export.
