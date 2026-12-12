# Task 191i: dev migration and live gate (#2179, #3721)

> Owner go 2026-12-05 in uac-r2: "Yes, start 191i". The go covers starting the task and step 1, the read-only inventory.
> Each live write step (2, 3, 5, 6, 7, 8, 10, and the test-user writes in 11) needs its own owner go in uac-r2.
> Evidence holds ids and counts only. No names, emails, UPNs, or a named identity's role holdings.

## Gate (dependencies)

- 191c to 191h are merged. Dev BFF `82100e5dfb` (live 2026-12-04) carries them.
- On dev, the External-team share job and the placement job both run in report-only mode (App Insights, 24 h to 2026-12-05):
  - External team share: `writes=False`, `flaggedUserRevokes=0`.
  - Placement: `REPORT-ONLY`, `would move 0`, `1 cannot be placed (unit=missing, role=not-read)`.
- None of the new write switches is set on dev: `ExternalAccess:ExternalTeamShare:WritesEnabled`, `...:ReownWritesEnabled` and `ExternalAccess:FlaggedUserPlacement:WritesEnabled` are all absent (names checked only).

## Step 1: read-only inventory (dev, 2026-12-05, GET only)

Script and raw output are outside the repo (session scratchpad `inv191i.ps1`, `inv191i/`).

| Item | Result |
|---|---|
| Hierarchy security | off (`ishierarchicalsecuritymodelenabled = false`, 0 configurations) |
| Matrix business units | `EnableOwnershipAcrossBusinessUnits = true`. `DoNotRemoveRolesOnChangeBusinessUnit` and `AlwaysMoveRecordToOwnerBusinessUnit` are unset (defaults: a move removes the user's roles; owned rows do not move, spike F4). |
| Business units | 7, 1 root. No `External Collaborators` unit and no `Spaarke External Collaborator` role yet. |
| Flagged users (`sprk_isexternal = true`) | **1**: `e44317a0-bb2e-f111-88b5-7ced8d1dc988`. Enabled, not an application user, not a System Administrator, no manager. |
| Its business unit | `cb15f587-baa0-f111-aaac-000d3a99d1d7`: a direct child of the root, with no child units. |
| Its roles | 3 direct roles, all assigned from its own unit (none from another unit). Its unit's default team holds 1 role. Names are kept privately. |
| Its teams | 1, its unit's default team. No other team, so no team role survives a move. |
| Its direct shares (POA) | 3 rows, none on a lineage table (activitypointer 1, systemuser 1, usersettings 1). |
| Rows it owns | 0 on every lineage table checked (matter, project, work assignment, document, communication, thread, event, to-do, memo, invoice, procedure, procedure version, stored file). |
| Users whose manager is a flagged user | 0 |
| Enabled non-application users with a blank flag | 7 (blank counts as internal by design; for information) |

**What it reaches today.** Its unit owns matter 52, project 30, document 713, communication 411, event 137 and to-do 130 rows, through the unit's default team. Its roles' depth and that team give it Read on those rows, Restricted and internal-only included (design §1.2). This is the gap steps 2 to 8 close.

**Escalation triggers checked.** Hierarchy security is off, and no Deep role is assigned from another unit that a move would leave in place. Neither stop condition fired.

## Step 2: External Collaborators unit and role (dev, 2026-12-06)

Owner go in uac-r2 on 2026-12-06 ("yes proceed", in answer to "the go for 191i step 2"). Script `scripts/Set-ExternalCollaboratorRole.ps1` and `config/external-collaborator-role.json` from master 389364da16 (unchanged at origin/master f816144132), run from the master checkout `C:/wtrib`.

| Run (UTC) | Mode | Result |
|---|---|---|
| ~00:20 | dry run | Plan: create the unit as a direct child of the root; create the role in it (isinherited 1); 105 declared privileges (51 lineage at Basic, 10 catalog at Global, 44 platform); 17 never tables. Gaps now: BU MISSING, ROLE MISSING. No user, team, share or profile in the plan. |
| 00:22:03 | `-Apply` | CREATED the unit `External Collaborators` (`cc8d322f-0bf1-f111-a5ed-002248359bb2`) under the root. CREATED the role `Spaarke External Collaborator` (`c40baa44-0bf1-f111-a5ed-3833c5eb8024`) in it. REMOVED 2 platform-injected privileges outside the file (`prvCreateSharePointData`, `prvWriteSharePointData`). GAP AFTER: none. Exit 0. |
| 00:26:48 | `-Verify` | PASS. Unit parent = root, no container. Role isinherited 1, 0 copies, 0 user holders, 0 team holders, 105 privileges. Exit 0. |
| 00:28:23 | `-Verify` | PASS, same read-back (re-run for the privilege cache lag). Exit 0. |

Nothing else changed: no user moved, no role assigned, no share or field-security profile touched (that is steps 3 onward).

## Step 3: reader column profiles for the new unit's default team (dev, 2026-12-06): a no-op by owner decision

The owner gave the go for step 3 in uac-r2 (2026-12-06), then decided 191d OQ-1 = **(a)**: the External Collaborators default team holds NO field-security profile (`notes/decisions.md`, 2026-12-06). On dev the only reader profile, "Spaarke BFF-Managed Field Readers", also reads 15 `sprk_storedfile` columns, which ebilling's rule keeps from this team. Flagged external users use only the partner SPA, which reads through the BFF app-only.

So step 3 writes nothing. Evidence: `Set-ExternalCollaboratorRole.ps1 -Verify` at 04:32:16Z from master 389364da16 found default team `ce8d322f-0bf1-f111-a5ed-002248359bb2` with roles 0, profiles 0, no gaps: PASS.

Code follow-up, needed before step 6: the every-default-team scripts must skip this unit (shared helper `scripts/common/OntologyWriterUnit.ps1`), and the access-marker target's (p2) check must expect the team OFF the reader profile. Branch `fix/uac-191-external-team-no-reader-profile`. Until it merges, no every-default-team `-Apply` runs on dev.

## Step 4: External-team share, report-only (dev, 2026-12-06, App Insights, read-only)

The job runs every 2 minutes with `writes=False reownWrites=False`. Its full catch-up sweep runs at instance start and then hourly, in two runs of about 3,500 rows plus the rest. Results of the `[EXTERNAL-TEAM-SHARE] heartbeat` sweep runs since the unit was created (00:22Z):

| Sweep (UTC) | swept | examined | teamGrants (planned) | undecided | flaggedUserRevokes | pass complete |
|---|---|---|---|---|---|---|
| 01:05 + 01:06 | 3,500 + 2,435 | 3,500 + 2,453 | 1,421 + 615 | 1,492 + 791 | 0 | yes |
| 02:07 + 02:08 | 3,500 + 2,436 | 3,500 + 2,454 | 1,421 + 615 | 1,492 + 792 | 0 | yes |
| 03:07 + 03:09 | 3,000 + 2,938 | 3,000 + 2,947 | 1,138 + 900 | 1,329 + 946 | 0 | yes |
| 04:07 + 04:09 | 3,500 + 2,438 | 3,500 + 2,456 | 1,421 + 617 | 1,492 + 792 | 0 | yes |

Per full pass: about **5,950 lineage rows examined, about 2,040 External-team shares planned, about 2,280 rows undecided** (no share; fail closed), and 0 flagged-user per-user shares to revoke. The passes are stable (±2). Between sweeps the recent-changes pass planned 1–2 grants. No `[EXTERNAL-TEAM-SHARE]` warnings.

Gap: the job logs only these totals, not a per-table split or the undecided reasons. The reasons are the structural ones (no root, chain too long, unreadable link) or transient ones (`ExternalTeamShareSynchronizer.IsTransient`). An unfiled document or communication is undecided by design. A per-table breakdown would need a read-only Dataverse count per lineage table. Recommended before step 5, so the owner sees what the ~2,040 shares cover.

## Step 5: External-team share writes on (dev, 2026-12-06)

Owner go in uac-r2 on 2026-12-06 ("Run 191i steps 5–7"). The setting `ExternalAccess__ExternalTeamShare__WritesEnabled` was set to true on `spaarke-bff-dev` at 17:25:33Z. Live build unchanged (candidate 64, `4ade5f9186`); the BFF restarted and `/healthz` answered 200. Re-own writes (`ReownWritesEnabled`) stay off (step 8). BEFORE notices went to the deploy list.

Baseline before the change: 0 share rows with a mask above 0 for the External Collaborators default team `ce8d322f-0bf1-f111-a5ed-002248359bb2`.

First write sweep (App Insights `[EXTERNAL-TEAM-SHARE] heartbeat`, `writes=True`):

| Run (UTC) | swept | teamGrants written | undecided | teamRevokes | flaggedUserRevokes | pass complete |
|---|---|---|---|---|---|---|
| 17:29 | 500 | 283 | 178 | 0 | 0 | no |
| 17:31 | 1,500 | 382 | 743 | 0 | 0 | no |
| 17:33 | 1,000 | 477 | 418 | 0 | 0 | no |
| 17:35 | 500 | 282 | 172 | 0 | 0 | no |
| 17:37 | 1,000 | 225 | 375 | 0 | 0 | no |
| 17:39 | 1,000 | 242 | 193 | 0 | 0 | no |
| 17:40 | 448 | 157 | 402 | 0 | 0 | **yes** |
| 17:42 (recent changes) | 0 | 3 | 322 | 0 | 0 | — |

Total written: 2,051, in line with the ~2,040 planned in step 4. No `failure`, no re-owns, no changes or revokes. The only warnings are the expected `status=incomplete` while the sweep pages, and rows carried past five runs that are left to the hourly sweep.

Dataverse read-back at ~17:45Z (`principalobjectaccess`, principal = the team, mask > 0): **2,051 rows**, equal to the grants written.
- Masks: 1,376 at Read (1) and 675 at Read + AppendTo (17). None carries Write, Delete, Assign or Share.
- Tables: analysis, analysis output, budget (and bucket, revision), communication (and attachment, participant, thread), decision record, document, event, event log, file version, KPI assessment, matter, memo, project, report card, signal.
- **None on the never tables:** `sprk_procedure` (11026), `sprk_procedureversion` (11027), `sprk_procedureassignment` (11028), `sprk_storedfile` (11029) have 0 rows.

Step 5: PASS.

**Next (done below):** step 6.

## Step 6: access-marker field security (dev, 2026-12-06)

Owner go in uac-r2 on 2026-12-06 ("Run 191i steps 5–7"). Script `scripts/Set-AccessMarkerFieldSecurity.ps1` from origin/master `f17c580edf`, run from the master checkout `C:/wtsz`, with `-BffApplicationIds 5967251e-171c-46fe-a6c2-ef843c90309d,1e40baad-e065-4aea-a8d4-4b7ab273458c`.

- Dry run (~17:40Z): no FAIL. (p2) the External Collaborators default team is not on the reader profile; (p3) it does not hold the writer profile; (p4) INFO: 1 flagged user outside the unit (placed in step 7); (p5) no field-mapping rule, AI topic-registry row or email update field targets the columns; (p9) all 8 tables that carry `sprk_accesspermission` are in the target; (p10) both BFF app users read unmasked.
- R1 prerequisite: `309659fde5` (#2719, email draft omits the marker on caller-written creates) is an ancestor of the live build `4ade5f9186`, so `-BffOmitsMarkersFromCallerCreates` was passed.
- `-Apply` 17:45:25Z–17:49:11Z, exit 0. It created the profile "Spaarke Access Marker Writers" in SpaarkeMaster, added the 7 internal default teams and the 2 BFF app users, secured 10 columns (Access Permission on matter, project, work assignment, document, communication, event, to-do, agreement; `sprk_communication.sprk_isinternalonly`; `sprk_communicationthread.sprk_privacystate`) and granted both profiles on each. The masked windows were 11.3–18.5 s per column. It published the 9 tables.
- `-Verify`: exit 0, PASS. `/healthz` 200.

Step 6: PASS.

## Step 7: flagged-user placement writes on (dev, 2026-12-06)

Owner go in uac-r2 on 2026-12-06 ("Run 191i steps 5–7").

Readiness, before the change:
- The placement job's report-only heartbeat at 17:48Z and 17:50Z: `unit=found role=found flagged=1 wouldMove=1 unplaceable=0 otherRoles=0`.
- The 191e guard (task 191e, merged as #3786, not yet in the live build) checks four conditions. Dev met all four, so turning placement on with the live build was safe: one business unit named "External Collaborators"; it is not `ExternalAccess:CustomerBusinessUnitId` (compared without printing the value); it has exactly one default owner team; that team holds 0 roles.
- The user's before-state was recorded in the session's private notes, for rollback.

The setting `ExternalAccess__FlaggedUserPlacement__WritesEnabled` was set to true at 17:54:05Z. The BFF restarted; `/healthz` answered 200. BEFORE notices went to the deploy list.

Result:
- The flagged user's systemuser row was modified at 17:56:03Z by the BFF's managed identity. The 17:58Z and 18:00Z heartbeats read `mode=writes flagged=1 placed=1 moved=0 otherRoles=0 failed=0 unverified=0`. The 17:56Z run's own heartbeat is not in App Insights (information-level traces are likely sampled); the Dataverse read-back below is the evidence.
- Dataverse read-back: the user is in business unit `cc8d322f-0bf1-f111-a5ed-002248359bb2` (External Collaborators). Its only direct role is "Spaarke External Collaborator" (`c40baa44-0bf1-f111-a5ed-3833c5eb8024`), assigned from that unit. Its only team is the unit's default team `ce8d322f-0bf1-f111-a5ed-002248359bb2`.
- Secure census: the 17:15, 17:30 and 17:45Z runs each reported 9 Placement findings for this user (outside the unit, 3 roles from another unit, lineage depth above Basic ×4, another owner team). The 18:00:08Z run reports **0 Placement findings**. Its other 24 findings are the known pre-existing `HumanPrincipalReachesSecureBusinessUnit` lines for the same two internal users since candidate 58.
- Field-lock check (read-only, impersonated GET of a Standard matter the External team share reaches): admin reads `sprk_accesspermission` = 100000000; the internal non-admin test user reads 100000000; the placed flagged user reads `null` (masked) while it can read the row.
- Exceptions since the restart: one burst of 9 `RedisTimeoutException` (scheduler lease) at 17:55:05Z, during the restart; none after.

Step 7: PASS.

**Next (after step 7):** ebilling-r1 task 121's written agreement (sent 2026-12-06; `notes/decisions.md`).

## Step 8: re-own writes on (dev, 2026-12-06)

The owner gave the go in uac-r2 on 2026-12-06 ("yes run step 8").

Before the change:
- The share job ran a full sweep after mcp-r2's unrelated restart. It reported `sweepPassComplete=True` at 19:19:01Z with `reowns=0 externalTeamOwned=0 directOwnedFlaggedShares=0` in report-only re-own mode, so no record was due to be re-owned.
- BEFORE notices went to the deploy list.

`ExternalAccess__ExternalTeamShare__ReownWritesEnabled` was set to true at 19:37:59Z, which restarted the BFF; `/healthz` answered 200 at 19:38:59Z. This was a setting change only; the build is still candidate 64 (`4ade5f9186`).

Result:
- The first heartbeat with the new setting, at 19:41:10Z, reported `writes=True reownWrites=True reowns=0 reowned=0 externalTeamOwned=0 failure=(null)`, with `status=incomplete`: a 3,500-row sweep slice, continuing hourly.
- Flagged-user placement is unchanged: the 19:38Z and 19:40Z heartbeats show `placed=1 moved=0 failed=0`.
- As expected, nothing was re-owned, because dev has no record owned by an External team or by a flagged user directly. The setting now keeps it that way going forward.

Step 8: PASS.

**Next (after step 8):** step 9 (done below), step 10 (Office item grants, marker gate first) and step 11 (the AC-1..AC-10 live gate), then 191j. Each needs an owner go.

## Step 9: first-sweep check (dev, 2026-12-06, read-only)

The owner gave the go in uac-r2 on 2026-12-06 ("Yes, run step 9"). No writes. Checked at ~20:20Z.

What this step confirms: internal-only per-user shares that came from the secure mirror and from Direct messages are revoked for flagged users.

- **The share sweeps.** Two full passes ran with share writes on: `sweepPassComplete=True` at 17:40:48Z and at 19:19:01Z. One partial pass ran with re-own writes on (19:41:10Z). Every heartbeat since writes went on reports:
  - `flaggedUserRevokes=0`
  - `directOwnedFlaggedShares=0`
  - `failure=(null)`
- **The flagged user's per-user shares (Dataverse read-back, mask > 0).** There are 3 rows, the same 3 as in step 1: activitypointer 1, systemuser 1, usersettings 1. None is on a lineage table, a secure-mirror child or a Direct-message record. Step 1 found no such share on dev, so the sweep had nothing to revoke. That is why the revoke count is 0, not a missed revoke.
- **The External team never holds an internal-only row.** The External Collaborators default team holds 2,054 shares with mask > 0: the 2,051 from step 5 plus 3 analysis grants at 19:18Z. None of them is on a Restricted row (`sprk_accesspermission` = 100000002):

| Table | Restricted rows | Shared with the External team |
|---|---|---|
| matter | 2 | 0 |
| project | 1 | 0 |
| work assignment | 5 | 0 |
| document | 35 | 0 |
| communication | 16 | 0 |
| event | 18 | 0 |

  Communication threads carry no `sprk_accesspermission` column, so they were not part of this check. Their visibility follows their messages and filing.

Step 9: PASS. On dev the revoke path had no candidates; the live gate (step 11, AC-1..AC-10) exercises it with seeded shares.

**Next (after step 9):** step 10 (done below), then step 11 (the live gate AC-1..AC-10), then 191j. Each needs an owner go.

## Step 10: Office item grants (dev, 2026-12-06)

The owner gave the go in uac-r2 on 2026-12-06 ("Yes, run step 10").

**Marker gate (task-191g note §4).** The deployment (Kudu) console cannot see the managed-identity endpoint (a read-only probe answered absent), so the owner pasted the gate script into the spaarke-bff-dev SSH console (Route A). Every property the script writes is a throwaway `SprkPrb…` key that it removes again; it prints no ids, tokens or setting values.

| Run | Result |
|---|---|
| v1, gate | write 200, delete 200, gone, UNDO-VERIFIED; "read-back=no" |
| v2, gate and 5-case probe | the key was present on every case written; "read-back=no" again. P2 (71-character key): **400 invalidRequest, "Property name cannot have more than 64 characters"**. P3 (39-character key, 125-character value containing `\|`): write 200 |
| v3, gate | **PASS**: write 200; the exact 100-character value read back on the first try through both the container read (`$select=customProperties`) and `/customProperties`; delete 200; UNDO-VERIFIED |

v1 and v2 "failed" only because of the script's own check. Graph returns each property as `{"@odata.type": …, "value": …}`, and the check expected `value` first. The BFF reads markers through the Graph SDK (`SpeContainerMembershipService`, container read), which parses that shape. The 191g live failure (2026-11-12) is now explained by P2: its 71-character key was over Graph's 64-character name limit. The code writes 39-character keys.

**Setting on.** BEFORE notices went to the deploy list. `ExternalAccess__FlaggedOfficeEdit__Enabled` was set to true at 21:05:46Z, which restarted the BFF; `/healthz` answered 200 at 21:06:52Z. The build is unchanged: candidate 64 (`4ade5f9186`), which contains the 191g code.

Result:
- The 21:10:07Z `[SPE-MEMBERSHIP-SYNC]` heartbeat shows `flaggedRoleSweep=True`; it was False in every run before. It also shows `flaggedRolesRemoved=0 itemGrants=0 failed=0 unknown=0`: no flagged user held a container role, and none has opened a file through Office yet.
- Placement and the share job are unchanged (21:06–21:11Z: `placed=1 failed=0`, `reownWrites=True failure=(null)`).
- No exceptions since the restart.

Step 10: PASS. An item grant is first exercised by the live gate (step 11).
**Next:** step 11 (below), then 191j.

## Step 11: live gate AC-1..AC-10 (dev, 2026-12-06), part A: Dataverse plane

The owner gave the go in uac-r2 on 2026-12-06 ("Yes, run step 11").

**Identities.**
- Flagged user: the placed flagged user from step 7 (`e44317a0…`). It is read and written through impersonation (`MSCRMCallerID`) with an administrator token; never WhoAmI (F5).
- Unflagged control: the internal non-admin test user (`8d7bad7a…`, Spaarke Business Unit 1). It uses its own token.

Part A needs no change to either identity. Part B (AC-7, AC-8, the BFF routes of AC-3, and the chat tools of AC-10) needs a flagged user whose token is available. It waits for its own owner decision (below).

### AC-1: hidden kinds (PASS)

Each row is one sample on dev. "Flagged" is an impersonated GET by id; "control" is the control's own GET. Run at ~21:45Z and again at 22:02Z.

| Kind | Sample | Flagged | Control | External-team share |
|---|---|---|---|---|
| Restricted root: matter, project, work assignment | `232852f8…`, `b12496d1…`, `cd7a4c2b…` | 403 `0x80048306` | 200 | 0 |
| Child of a Restricted root: document, event, to-do | `b01b7ffe…`, `b0278ff6…`, `dc011e7f…` | 403 | 200 | 0 |
| Internal-only communication | `4243815e…` | 403 | 200 | 0 |
| Document derived from it, 1 hop | `4843815e…` | 403 (run 1) | 200 | 0 |
| Derived, 2 and 3 hops (test rows created for the gate: `sprk_parentdocument` chain) | `259bb184…`, `07017688…` | 403 | 200 | 0 |
| To-do regarding the internal-only communication (test row) | `7f821985…` | 403 | 200 | 0 |
| Event regarding an internal-only communication | `e57d5105…` | 403 | 200 | 0 |
| Communication in a Private thread | `1e6db095…` | 403 | 200 | 0 |
| Procedure, Procedure Version, Stored File tables | entity-set GET | 403 `0x80040220` (no privilege) | 403 (the control's roles hold none either) | — |
| Legacy Procedure Library document | — | not applicable: retired by ebilling-r1 task 124 (EB-D-163); `ExternalVisibility` has no such step | — | — |

In the 22:02Z run, the 1-hop and 2-hop documents read 200 for the flagged user. That came only from the per-user Write shares seeded for AC-3 (below), which the job had not yet revoked. See "Finding" below.

### AC-2: a visible matter (PASS)

- Matter `3a785f76…` (not secure, team-shared). The flagged user reads the root and every child the External team holds: documents 28 of 28, events 3 of 3, memos 1 of 1, to-dos 0 (none exist). It reads 0 rows that the team does not hold.
- Spend rows: matter `a95d1835…`, budgets 3 of 3. On dev, 23 of 25 budgets with a matter are team-shared.

### AC-3: no lowering, unlinking or re-filing, Web API (PASS on the Dataverse plane)

Write shares (Read, Write, Append) were seeded to the flagged user at 21:47:19Z on the visible matter, a test document in it (`ede8fc6d…`), the Private-thread communication and its thread, and the 1-hop and 2-hop derived documents. Each control write was restored straight away and read back.

| Attempt | Flagged user | Control |
|---|---|---|
| Lower a document's Access Permission, Limited to Standard (test document) | refused 403 `0x8004f507` (field security), value unchanged | OK (test row) |
| Set the root matter's Access Permission | refused 403 `0x8004f507`, unchanged | not run (real matter); the control path is shown on the document |
| Clear internal-only (communication in a Private thread) | refused 403 `0x8004f507`, unchanged | OK, then restored to true |
| Set a Private thread Open | refused 403 `0x80040220` (the external role has no Write on threads) | OK with a Write share given for the test; restored to Private; that share removed (0 left) |
| Clear `sprk_relatedcommunication` | refused 403 `0x8004f507` | **also refused**, by design: task 188 lets only the BFF app users write the link columns; internal users re-link through the BFF |
| Clear `sprk_parentdocument` | refused 403 `0x8004f507` | also refused (task 188), as above |
| Re-file a visible document under a Restricted matter | refused 403 `0x80048306` (no AppendTo on the target) | OK, then moved back |
| Re-file a document out of a Restricted matter | refused 403 `0x80048306` | not run (real row) |

Not covered in part A: the form (it uses the same Web API, so the same field security applies), the OBO write tool and the BFF re-file route. These need the flagged user's own token (part B).

### AC-4 and AC-5: revoke and regrant (PASS)

Changes made out of product with an administrator token, then polled every 15 s for the External team's share:

| Row | Change (UTC) | Team share | Window |
|---|---|---|---|
| Test document `ede8fc6d…` | own Access Permission set to Restricted, 21:54:04 | revoked | 22 s |
| same | set back to Standard, 21:54:30 | regranted | 108 s |
| Visible communication `5e87ab6a…` (Open thread) | internal-only set true, 21:56:25 | revoked | 100 s |
| same | set back to false (its original value), 21:58:28 | regranted | 104 s |

The unrelated visible matter kept its share throughout. Heartbeats: 21:54Z `teamRevokes=1 flaggedUserRevokes=1`, 21:58Z `teamRevokes=2` (the communication and one record about it), and regrants at 21:56Z and 22:00Z. There were no failures.

### Revoke of per-user shares to the flagged user

- The shares seeded on rows that changed afterwards were revoked by the recent-changes pass. The Private-thread communication and thread: `flaggedUserRevokes=2` at 21:48Z. The test document: `flaggedUserRevokes=1` at 21:54Z.
- **Finding:** a per-user share on a hidden row that does not itself change is not seen by the 2-minute pass. Sharing a row (for example the form's Share) does not change the row. Such a share stays until the hourly sweep: the 1-hop and 2-hop documents were still readable at 22:02Z. The design's windows (§3.7) do not list this case. The hourly sweep at 22:11:10Z (`sweepPassComplete=True`) revoked both (`flaggedUserRevokes=2`), 24 minutes after they were seeded; the worst case is about 60 minutes. Filed as #3836 (suggested fix: the 2-minute pass also reads share rows changed since its watermark whose principal is a flagged user).

### AC-10, Dataverse search part (PASS)

`searchquery` with impersonation; the search term is each row's number or subject.

| Row | Admin | Control | Flagged |
|---|---|---|---|
| Restricted matter `232852f8…` | found | found | not found |
| Visible matter `3a785f76…` | found | found | found |
| Internal-only communication `4243815e…` | found (13 hits) | found (13) | 0 hits |

The 24-hour search re-check (F3) ran on 2026-12-08 at 03:25Z: PASS, the same answers as above (Restricted matter: admin and control find it, flagged 0 hits; visible matter: found by all three; internal-only communication: admin and control 13 hits, flagged 0). The 4 rows deleted at undo no longer appear in search (`"UAC 191i"`: 0 document and 0 to-do hits, admin).

### Undo (done ~22:13Z, read back)

- Deleted the 4 rows created for the gate: documents `259bb184…`, `07017688…`, `ede8fc6d…` and to-do `7f821985…`. Each read back 404.
- Revoked the flagged user's seeded share on the visible matter; the sweep had removed the rest. The flagged user holds 0 lineage shares, as before the gate.
- Read back the restored values: communication `5e87ab6a…` internal-only false; communication `1e6db095…` internal-only true; thread `246db095…` Private. The control holds no share on the thread.

## Step 11, part B: a flagged user with its own token (dev, 2026-12-07)

The owner gave the go in uac-r2 ("Yes, run part B"). The only test identity on dev with a usable token is testuser1 (`8d7bad7a…`), so it was flagged for the run and restored afterwards. Its full before-state is saved privately. BEFORE and AFTER notices went to the peer sessions that use testuser1; specialist-legal-agents-r1 holds cross-session messages, and its notice expired.

Timeline: flagged at 03:18:57Z; unflagged at ~03:36Z; restored and read back by 03:45Z.

### AC-7: placement (PASS)

The placement run at 03:20:08Z moved testuser1 to the External Collaborators unit with only the External Collaborator role. Heartbeat: `flagged=2 placed=1 moved=1`, then `placed=2` from 03:22Z. Business Unit 1 kept its 15 unflagged users; the External unit held 0 unflagged users.

### AC-8: Office edit of a secure document (FAIL, filed #3861)

- Read and Write on the secure matter were granted to testuser1 at 03:24:23Z. The secure mirror shared the matter's 2 documents with it by 03:26:19Z.
- `GET /api/documents/{id}/office` as testuser1 answered 503 `edit_access_unavailable`. The flagged path asks SharePoint Embedded for a per-item writer invite, and Graph refused it: "This sharing scenario is not supported on CSP Container site". A second try gave the same answer.
- It failed closed: no grant and no container role were made.
- The 191g spike passed on 2026-11-12 with a B2B guest; testuser1 is a member account. The cause is not established: it may be the recipient kind or a container-type setting.
- The sibling-refused and removal checks could not run, because no grant was ever made.
- The 503 text says "try again shortly", which is wrong for a refusal that will not change. Both points are in #3861.

### AC-3, BFF re-file (PASS)

- testuser1 created a test to-do under the secure matter through `POST /api/v1/child-records/sprk_todo` at 03:33:14Z. The mirror gave it Read and Write on the to-do by 03:34:52Z.
- At 03:35:21Z testuser1 tried to re-file it under a Restricted matter with `PATCH /api/v1/child-records/sprk_todo/{id}`. The BFF refused it with 404 `child_record.not_found` ("A record this to-do is filed under was not found. The to-do was not saved."). An unreadable parent gets the same answer as an unknown one (NFR-01). Read-back: still filed under the secure matter, unmodified.
- The OBO write tool was not run live. It writes through the same Dataverse field security that refused every lowering in part A.

### AC-10, with testuser1's own token (PASS)

| Row | Own-token read | Dataverse search |
|---|---|---|
| Restricted matter `232852f8…` | 403 `0x80048306` | not found (0 hits) |
| Visible matter `3a785f76…` | 200 | found (1 hit) |
| Internal-only communication `4243815e…` | 403 `0x80048306` | not found (0 hits) |
| Communication in a Private thread `1e6db095…` | 403 `0x80048306` | not found (0 hits) |

The Dataverse MCP tools (grid overview, read query) as a flagged user are on the owner's browser checklist.

### Undo (done 03:36–03:45Z, read back)

- Deleted the test to-do (read-back 404). Revoked the secure-matter share (03:36:56Z; rights None).
- Unflagged testuser1, moved it back to Business Unit 1 and re-added its 3 roles. Its default-team membership is restored.
- Ownership of its matter and memo was restored to testuser1.
- The run had removed some of its per-user shares on hidden rows. These were re-granted with their original masks: all 161 share rows now match the before-state exactly, with no extras.
  - The first re-grant gave Write where the original was Read (a flag-mapping slip in the undo script). It was corrected with `ModifyAccess` and compared for equality.
- Heartbeats from 03:38Z are back to baseline: placement `flagged=1 placed=1 unflaggedInUnit=0`. The SPE standing-membership counters stayed at 0 the whole time, so there was nothing to restore there.

### Result

Step 11 passes AC-1 to AC-7, AC-3 (both planes) and AC-10. AC-8 is not met on dev (#3861): the flagged-user Office edit fails closed. The owner's browser checks (Word edit, the Dataverse MCP tools) wait on #3861 and stay on the checklist.
