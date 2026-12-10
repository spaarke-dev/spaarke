# Billing Administrator role step in L2: agreed design (2026-12-07)

The owner decided on 2026-12-07: "Yes, automate it". L2 runs the Billing Administrator role step itself after every
SpaarkeMaster import on eBilling stamps. Today that step is the manual script
`scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1` (ebilling-r1 task 121). The L2 main site cannot run pwsh, so the step
is ported to C#. This design was agreed with uac-r2 and ebilling-r1 on the same day.

**Status:** not built. Building pieces P2 and P3 needs the owner's OK first, because they add two new automatic behaviours
on stamps.

## Pieces (three PRs, each through uac-r2's PR gate)

| PR | What | Review |
|---|---|---|
| P1 | One shared grants data file, read by the script, by `ProcedureRolePrivilegeGuardTests.AgreedGrants` and by the Worker, with a guard test that fails when any of the three grants something the file does not list. ebilling-r1 owns the file's content. | ebilling-r1 reviews the script edit. Before merge, a dev `-WhatIf` must show "would change: 0" and `-Verify PASS` (both read-only). uac-r2 reviews file changes. |
| P2 | (A) H4b writes the 191 settings family. (B) A new L2 Model 1 external-flag step. | uac-r2 gate. A separate PR (or a clearly separate commit). Two adversarial passes on the flag step. |
| P3 | The Billing Administrator role step, with checks 1 to 5. | uac-r2 gate. Two adversarial passes (access work). |

## P2 (A): the 191 settings family in H4b (uac-r2)

Source: the "Owner-go list" in `projects/unified-access-control-r2/notes/task-191c-external-team-share-job.md`.

- **Settings H4b writes together:**
  - `ExternalAccess__CustomerBusinessUnitId` (the stamp's customer child business unit; placement needs it);
  - `ExternalAccess__ExternalTeamShare__WritesEnabled`;
  - `ExternalAccess__ExternalTeamShare__ReownWritesEnabled`;
  - `ExternalAccess__FlaggedUserPlacement__WritesEnabled`.
- **Unit first:** the External Collaborators unit, its team and its role (`config/external-collaborator-role.json`) must exist
  before placement writes; until then placement is inert (191e D-3). If H7b or H7c does not create them, add an L2 step that
  does, and check it in P3's check 5.
- **A fresh stamp gets the switches ON by default.** "Fresh" means no flagged users and no shares to convert, so the switches
  write nothing on day one.
- **A re-run on an existing stamp never turns them on silently.** It follows the 191i order:
  1. report-only first;
  2. then refuse at a named manual gate that shows the planned counts `teamGrants`, `teamRevokes`, `flaggedUserRevokes`,
     `reowns` and the placement `wouldMove`;
  3. each switch is then turned on with the owner's go for that stamp.
- Print setting names only, never values. Read every value back.

## P2 (B): the L2 external-flag step, Model 1 mode (uac-r2)

This ports the Model 1 mode of `scripts/Set-ExternalFlagForB2BGuests.ps1`.

1. **Who is flagged.** It writes `sprk_isexternal = true` only for a guest whose home directory resolves AND is not in the
   stamp's `WorkforceIdentity:CustomerTenantIds`.
   - A guest of a listed directory is never written: these are the customer's licensed core users (ADR-028 A8/A9).
   - A guest whose home directory does not resolve is never flagged automatically. It is reported, and the run stops at a
     manual gate for a person's review.
2. **Never clears.** It never clears a stored true; clearing loosens access, so only a person does it.
3. **No `-AllGuestsExternal` path.** L2 has none, and a guard test fails if one appears.
4. **Empty tenant list.** If `CustomerTenantIds` is empty on a Model 1 stamp, it refuses rather than treat every guest as
   foreign.
5. **Order.** It runs after H11 creates the guests, and before both the role step and the placement switch.

## P3: the role step (uac-r2 condition 6 for L2)

The step passes only if ALL of these hold. Nothing is ever confirmed by a person.

1. **External Collaborators default team.** The unit's default team, and every role it holds:
   - is not the Billing Administrator or Core User;
   - holds no privilege on `sprk_procedure`, `sprk_procedureversion`, `sprk_procedureassignment` or `sprk_storedfile`.
2. **Group teams.** Refuse when any group team (type 2 or 3) holds a granted role or such a privilege.
3. **Flagged users.** The flagged-user walk passes; a failed read refuses.
4. **Placement automation is on.**
   - The stamp BFF has `ExternalAccess:FlaggedUserPlacement:WritesEnabled` = true, read back (print the setting name only).
   - The deployed BFF build contains #3786 (191e, the placement job): uac-r2 candidate 65 or later, checked against #3786's
     merge commit.
   - If either fails, refuse with a named remedy.
5. **Order.** It runs after:
   - H9 and the setting in check 4;
   - the External Collaborators unit and team setup (H7b / 191);
   - the Model 1 external-flag step (P2 B).

On a fresh stamp, checks 4 and 5 stand in for "the census shows 0 placement findings"; on a re-run, check 3 covers it.

**Carry exactly what the script and its guards enforce, and nothing new:**

| Item | Rule |
|---|---|
| Core User O-6 | Read at Global on `sprk_procedure` and `sprk_procedureversion`. O-6 is applied only by the script or this step, never by the role source. |
| External Collaborator role, and any role 191 marks external | Holds nothing on the three Procedure tables or `sprk_storedfile`. This is a must-fire refusal. |
| `sprk_procedureassignment` | No privilege added. The Billing Administrator's existing Read at Deep is the only allowance. |
| `sprk_storedfile` | Stays dark. |

**Script behaviour kept in the port (ebilling-r1):**
- the read-compare-write idempotency (a second run is a no-op);
- the `-Verify` equivalent;
- step P runs first;
- fail closed.

uac-r2 condition 5 (dev run order) is dev only; for L2 it is replaced by check 4.

## Release coupling

The next SpaarkeMaster release (1.3.8.0) must carry the Billing Administrator's 121 grants in its role-privilege
expectations file (ebilling G5).

## Build findings (mapping of master, 2026-12-08)

The owner approved building all three pieces ("Yes, build all three"). Mapping master before the build found the following.

1. **No L2 step creates the External Collaborators unit, its team or its role.** H7b `SecureRecordSetupProcedure` only
   finds the unit by name and refuses a wrong shape ("None" is normal on most stamps). Creation exists only in
   `scripts/Set-ExternalCollaboratorRole.ps1`, from `config/external-collaborator-role.json`. P2 therefore also ports
   creation into L2 (probably in H7b). uac-r2 ruling 1 is pending: every stamp or only eBilling stamps.
2. **The flag script resolves a guest's home directory by domain.** It reads `#EXT#` systemusers in Dataverse, takes the
   domain from `internalemailaddress` or the UPN, and calls Graph `findTenantInformationByDomainName`.
   - That needs `CrossTenantInformation.ReadBasic.All`, which the L2 Worker does not hold (it has 7 roles, including
     `Directory.Read.All`).
   - P2 adds that role to `ControlPlaneGraphAppRoles`, with a least-privilege evidence row. Granting it is a live Entra
     step and needs the owner's OK.
   - uac-r2 ruling 2 is pending: port the same classification and refusals.
3. **The 191 planned counts exist only as BFF heartbeat log lines**; no endpoint returns them.
   - Proposal: on a re-run of an existing stamp, L2 never turns the switches on. It stops at a named manual gate that
     points to the report-only heartbeats; the owner gives the go per switch. Only a fresh stamp (intake has no
     `provisionedOn`) gets them on.
   - uac-r2 ruling 3 is pending.
   - The switches are `ExternalAccess:ExternalTeamShare:WritesEnabled`,
     `ExternalAccess:ExternalTeamShare:ReownWritesEnabled` and `ExternalAccess:FlaggedUserPlacement:WritesEnabled`. Each
     is off when absent, empty or unparsable.
4. **Already done:** H4b already writes `ExternalAccess__CustomerBusinessUnitId` (required, from H10's customer BU, and
   verified by H13 T7).
5. **The "BFF contains #3786" check:** #3786 merged as `e92d589816`, but L2 records only `BffBuildId` (the CI build id),
   not a commit. Next: check whether the artifact manifest carries the SHA, and if not, add it to the publish manifest
   and to H9's InterStepState.
6. **Fresh or re-run:** H4b detects a fresh stamp by the absence of the intake key `provisionedOn`.
   `upgradeOfProvisionedOn` switches no handler.
7. **P2 PR #3973 OPEN** (2026-12-08, branch `feat/l2-p2-external-collaborators` at `5c28ab7476`; waits on uac-r2's gate
   and the owner). Two adversarial reviews → fixes A–H → re-check → one defect fixed (`24f0fb1aff`, flag recorded before
   the write). The PR body lists the known limits and the three pre-merge flags (owner-go blocks existing-stamp upgrade
   runs, the fresh-stamp field-security gate until #3940, the Worker Graph grant before any Worker deploy).
   **P1 MERGED** (#3925, merge `d2b48b089e`, 2026-12-08, owner "Yes, merge #3925"; P3 is now unblocked and builds on
   the P2 branch because it runs after H11b): the file is
   `config/billing-admin-role-grants.json`, read by the script and the ArchTests, with a new guard test.

## uac-r2 gate rulings (2026-12-08)

uac-r2 points out that defaults changing what every customer stamp gets remain the owner's decision.

1. **External Collaborators unit, team and role: create them on EVERY stamp.**
   - Why: placement belongs to 191 (any flagged user), not to eBilling. On a stamp without the unit the placement job
     fails closed; on a stamp with no flagged users the unit is inert.
   - Port from `scripts/Set-ExternalCollaboratorRole.ps1` with its must-fire guards.
   - The role's privileges are read from `config/external-collaborator-role.json` as the single source, never a copy
     (OQ-2, the 28 MDA privileges, is still open with the owner).
   - Idempotent: create what is missing; refuse a wrong shape at a manual gate, never repair it in place.
   - The unit is never the Secure Record business unit or under it, and is never the customer business unit.
   - The same must-fire and must-not-fire tests as the script.
2. **Model 1 flag step: OK to port.**
   - Same classification (customer / other / unresolved).
   - Same refusals: empty GUID, the stamp's own tenant, and `-Apply` with zero customer matches.
   - Never clears a stored true. Unresolved guests stop the run at a manual gate.
   - Added: when the domain from `internalemailaddress` and the domain from the UPN disagree, or either is missing, the
     guest is UNRESOLVED (manual gate), never "customer". A resolved tenant that is not in `CustomerTenantIds` is
     "other" (flagged).
   - The Worker's `CrossTenantInformation.ReadBasic.All` is acceptable as least privilege. It is an Entra grant, so it
     needs the owner's OK as a live step, with an evidence row.
   - Two adversarial passes.
3. **The 191 counts: no census endpoint.**
   - A re-run of an existing stamp never turns the switches on. It stops at a named manual gate (read the report-only
     heartbeats from the 191i list, then the owner's go per switch).
   - "Fresh" must be PROVEN: no `provisionedOn` AND no existing business records in the environment. If either is
     unclear, the stamp is treated as existing.
4. `ExternalAccess__CustomerBusinessUnitId` is agreed; no change.
5. **"The BFF contains #3786" is an ANCESTRY check:** `e92d589816` must be an ancestor of the commit the BFF was built
   from. The SHA in the publish manifest is acceptable, recorded in H9's InterStepState. A missing or unknown SHA fails
   closed to a manual gate.
   - Implementation note: the Worker cannot run git, so CI computes the ancestry at publish time and writes it into the
     artifact manifest (the commit SHA plus a `requiredAncestors` map). L2 reads that.

**Owner decision 2026-12-08:** L2 creates the External Collaborators unit, team and role on **every** stamp, not only on
eBilling stamps (the owner answered "Yes follow recommendation" to the every-stamp recommendation). With "Yes, build all
three", this approves automatic guest flagging and switches on for proven-fresh stamps. P2 and P3 are cleared to build;
the Worker's `CrossTenantInformation.ReadBasic.All` grant and every live run are still separate owner OKs.

## P3 build decisions (2026-12-10)

P2 merged as `0d7242556a`; the owner said "Yes, start P3". P3 is built from master on branch
`feat/l2-p3-billing-admin-role` (worktree `C:\tmp\wt-p3`). Master mapping, 2026-12-10:
- The manifest already carries the build commit (`manifest.json` `sha`), but H9 stores only `BffBuildId`.
- No C# reads the grants file yet; it is meant to be embedded like `config/secure-record-owner-role.json`.
- No L2 query reads group teams (`teamtype` 2/3) or filters flagged users.

1. **A new dispatchable handler, H11c** (folder `Handlers/BillingAdminRole`), wired like H11b.
   - DAG edge: H11c depends on H9, H7b and H11b.
   - H13 waits on H11c directly.
2. **It runs only when `InterStepState.EbillingDeployed` is true** (set by H2a). Otherwise it succeeds with a logged
   skip. A Model 2 run is skipped, as in H11b.
3. **The grants file is the single source.** `config/billing-admin-role-grants.json` is embedded as an
   EmbeddedResource, linked, not copied. A test checks the embedded bytes equal the repo file.
4. **Required ancestors (uac-r2 ruling 5).**
   - A new `config/bff-required-ancestors.json` lists named required commits; first entry: the placement job #3786,
     `e92d589816`, as the full SHA.
   - `publish-bff-artifact.yml` checks out full history and writes a `requiredAncestors` map into `manifest.json`:
     name → `{ sha, isAncestor }`, computed with `git merge-base --is-ancestor`.
   - H9 saves the manifest `sha` and `requiredAncestors` in InterStepState.
   - H11c refuses at a named gate when the map is missing, the entry is missing, or `isAncestor` is false. Remedy:
     republish the BFF from a master SHA containing #3786 and move the stamp to it.
   - Builds published before P3 (ACME's 2026.12.09-256 included) have no map, so they fail closed until republished.
5. **The role itself is never created by L2.** On a stamp it arrives with the managed SpaarkeMaster import (H6). A
   missing role, or a name/id mismatch, refuses with the remedy "import a SpaarkeMaster carrying the role".
   - The script's AddSolutionComponent step is not ported.
6. **`-FlaggedUserPlacementConfirmed` has no L2 equivalent;** checks 1–4 replace it.
   - A group team holding a granted role or a covered privilege refuses (check 2).
   - Zero flagged users is fine once check 4 passes.
7. **Ported in the script's order,** with read-compare-write idempotency, so a second run writes nothing:
   - step 0 (privilege metadata and depth);
   - step P (placement pre-check, plus checks 1–2);
   - check 4;
   - the Core User pre-check;
   - step 3 (role privileges, including the Global→Deep Read lowering);
   - step 4 (D-185 `sprk_ruleset` strip);
   - step 4b (O-6);
   - step 6 (verify).
   Every write is read back.
8. **Failure handling:** a failed read or a wrong shape is a Resumable failure with a named remedy, or a manual gate,
   following the H11b pattern. Nothing is repaired in place except the script's own planned changes.
9. **Review:** two adversarial passes (access work), then uac-r2's gate, then the owner's merge go.

## P2 build decisions (2026-12-08)

uac-r2's added rules: L2 writes only the three switches; `ExternalAccess__FlaggedOfficeEdit__Enabled` is never written
by L2 (held until #3861), pinned by a test; placement turns on only after the flag step completes with no unresolved
row. Mapping master then settled where things live:

1. **All three switches are written by the flag step, not H4b.** H4b has no Dataverse client and runs before H6, so
   the package tables do not exist there and "no business records" cannot be proven. The flag step runs after H11
   (after H6/H7), so it can. Placement has to follow the flag step anyway (uac-r2), so this adds no extra restart.
   H4b only gains the `FlaggedOfficeEdit` pin.
2. **The flag step is a new dispatchable handler, H11b** (after H11; named directly in H13's edge, like H7b/H7c).
3. **A guest in H11's invite list with no Dataverse user stops the run at a manual gate**; the script would never see
   such a guest, because it starts from the `#EXT#` users.
4. **Build split:** P2-A (H7b creates the unit, team and role), P2-B (H11b), P2-C (the switches on a clean H11b pass
   on a proven-fresh stamp; a re-run stops at a gate). One PR.
5. **Access-marker field security** is not in L2 today: filed as ISS-079 (#3940), not part of P2.
6. **uac-r2 condition (2026-12-08), built in P2-C:** until #3940 lands, the switch write first makes a READ-ONLY check
   that the three access-marker columns (`sprk_accesspermission`, `sprk_isinternalonly`, `sprk_privacystate`) are
   secured on every table that carries them, using the same check as `Set-AccessMarkerFieldSecurity.ps1 -Verify`. An
   unsecured column or an unreadable state stops at a named manual gate (run the script `-Apply` then `-Verify`,
   deployment guide §7.7 step 5, then resume), and no switch is written. Tests: unsecured → gate, no write; secured →
   written; unreadable → gate. uac-r2's per-environment checklist is §7.7 of the deployment guide (their PR #3939); the
   H-steps cite it.
7. **§7.7 step 8 (uac-r2, 2026-12-08; #3939 merged as `616e73475f`).** `ExternalAccess__FlaggedOfficeEdit__Enabled`
   also switches on the membership sync's removal of every container role a flagged user holds on a secure container
   (#3943 will separate the two). An environment that existed before the checklist needs it ON after step 6, with the
   owner's go; a fresh stamp (no Office-edit grant ever made) may leave it off. For L2:
   - L2 still never writes it (decision above).
   - H11b writes the switches only on a proven-fresh stamp. "No business records" implies no secure container and so no
     Office-edit grant, which is what makes leaving step 8 off safe there.
   - The re-run gate's remedy names §7.7 steps 6–8, so an existing environment gets step 8 from a person.
8. **`EmailDocumentFilingAlignment__WritesEnabled`** (word-add-in-r1 task 158, #3907 merged as `77481bba14`): L2 never
   writes it, the same as FlaggedOfficeEdit. A first draft added it to the H4b catalog as a literal `false`, but H4b
   re-merges catalog literals on every run, so that would reset a person's owner-approved `true` on the next run. It was
   reverted (P2 branch `6772bc9f54`) and replaced by a guard test that fails if either person-set key appears in the
   catalog or in any L2 settings write (`40ee1cd753`, `FlaggedOfficeEditNeverWrittenGuardTests`). Absent already means
   report-only in the BFF; turning it on is a separate owner go per environment, set by a person.
