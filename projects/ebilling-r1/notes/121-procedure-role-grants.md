# Task 121: Procedure-table role grants after uac-r2 task 191

> Status 2026-12-06: source steps 2–4 are done on `feat/ebilling-121-procedure-role-grants` (worktree `C:\wt121`, from master f17c580edf). The PR goes to uac-r2 for the access gate. The live step 5 has NOT run.
>
> This repo is public. This note cites the access agreement by commit and condition number only. The grants themselves are in the role files and in `ProcedureRolePrivilegeGuardTests.AgreedGrants`.

## 1. Gate (step 1)

- **uac-r2 task 191:** 191i steps 5–7 passed on dev on 2026-12-06 (uac-r2 `notes/task-191i-migration-and-live-gate.md`).
- **uac-r2's written agreement:** uac-r2 `notes/decisions.md`, commit **e876f5b6ff**, conditions 1–6. Condition 3 is clarified in **ca894866e3**: option (a), 121 adds nothing on the assignment table, and the 084f allowance there stays.
- **Gate result:** met for the source steps 2–4 (uac-r2: "You can do the source work (steps 2–4) now. Send me the PR for the access gate."). Step 5 waits for condition 5 and the owner's OK.
- **Escalation trigger 2 (K-1):** it does not fire, per uac-r2's agreement (condition 1, and its 191i live gate).

## 2. What changed (steps 2–3)

| Where | Change |
|---|---|
| Role files (SpaarkeMaster) | The grants of conditions 1 and D-76 (see the diff). The Billing Administrator's 089e/084f Reads on the Procedure and the Procedure Version go from Deep to Global. Its assignment Read is unchanged (condition 3, ca894866e3). |
| `ProcedureRolePrivilegeGuardTests` | `UntilTask191` and its allowance list are removed (2.1). |
| `RuleSetRolePrivilegeGuardTests` | The Billing Administrator exact set now includes the D-76 Procedure grants. The must-fire covers each one missing, each at another depth, and the extras. |
| `config/feature-role-privileges.json` | Entry G5 (the 089e Read) is declared at its new depth. The 046b guard pins role files to it. |
| `FeatureRolePrivilegeGuardTests.PendingNextReleaseChangeGaps` | + `G5`, raised against 1.3.6.0. Published expectations files are not edited, so the **next SpaarkeMaster release's** `role-privilege-expectations` file must carry 121's grants. The ratchet fails until it does, then G5 leaves the list. Tell provisioning-r1 / the release owner at merge. |
| `Deploy-EbillingBillingAdminRole.ps1` | See 2.2. |
| `DATAVERSE-WRITE-PATH-ARCHITECTURE.md` I-22 | Points at the guard's agreed list and the live half; restates the known limit K1. |

### 2.1 The guard after the flip

- **Kept: the never-rule.** No role gets Create or Write on the version or assignment table.
- **New: `AgreedGrants` is the whole list.** It lists what any source role may hold on the three Procedure tables. Any other privilege, depth or role is reported. It replaces the until-191 rule.
  - **Deviation (stricter than the POML).** The POML said to remove `UntilTask191` "and its control". The const and its gate are gone, but an exact list replaces them rather than nothing, so an unagreed grant (for example a Delete that cascades to versions) is still reported. uac-r2 sees this at the PR gate.
- **Kept, renamed: the Stored File rule** (condition 4).
- **New: external roles** (condition 2).
  - A role file carrying the External Collaborator name is reported for any Procedure grant.
  - `ExternalRoleGrants` scans `config/external-collaborator-role.json` (lineage, catalogs, platform).
  - It has a must-fire, a must-not-fire and fail-closed controls.

### 2.2 The script

- **Step 3:** the D-76 grants. A Deep Read is raised by AddPrivilegesRole and read back.
- **Fix found in passing.** The EB-D-162 "lower a Global Read" step matched every wanted Read held at Global. With a Read now wanted at Global, it would have removed and re-added that privilege on every run, so the second run would not have been a no-op. It now skips Reads wanted at Global.
- **New step 4b: Core User (condition 1).**
  - It adds the Reads, reads them back, and checks that exactly those changed.
  - It checks the business-unit copies.
  - Any other privilege of the role on these tables or on the Stored File stops a plain run (exit 2) and is a gap under -Verify.
- **Condition 6:** a plain run outside dev needs `-FlaggedUserPlacementConfirmed`, or it exits 2 before reading anything.

## 3. Verification (step 4)

- **Filtered ArchTests:** 299 passed. Filter: `RolePrivilege|RoleGuard|CoreUserWizardLinking|ContactOrganizationMembershipWriter|ScriptMetadataStrongConsistency|ReadRole|Expectation`. The first run caught 046b and 046c (the feature-role config and the release expectations); both are fixed as above.
- **Seeding proof (2026-12-06).** A Procedure entry was seeded into the External Collaborator definition.
  - With the seed, the new fact failed (1 failed / 7 passed).
  - After a `git checkout` restore, 8/8 passed.
- **`-WhatIf` on dev (2026-12-06, read-only).** 6 would change, all of them the grants above. Nothing else; no escalation.
- **Unit filter `Procedure|RuleSet`:** the result is in the PR.

## 4. Known limits

- **K1. Native writes on the Procedure row.** D-76's Create and Write on the Procedure are at Global, because the BFF's record-level Write check asks for them on app-owned rows. So a holder's native write to the Procedure row is not checked: I-P3 and I-P4 hold through the BFF only. The version and assignment tables stay closed (the never-rule). This is restated in I-22.
- **K2. A stale BFF comment, found in passing.** `ProcedureAssignmentService.cs:320` says no role holds a privilege on the assignment table. That has been inaccurate since 084f. It is a comment only and is left alone so that this PR stays out of the BFF.

## 5. Live step 5 (not run)

1. Gate: candidate 65 (191e #3786) is live on dev, and the owner's OK is typed in ebilling-r1.
2. Send notices to ontology-r1 and uac-r2.
3. Plain run.
4. `-Verify` exits 0, and a second plain run writes nothing.
5. Send the after-notices.
