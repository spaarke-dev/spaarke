# Task 121: Procedure-table role grants after uac-r2 task 191

> Status 2026-12-06: source steps 2–4 are done on `feat/ebilling-121-procedure-role-grants` (worktree `C:\wt121`, from master f17c580edf). The PR goes to uac-r2 for the access gate. The live step 5 has NOT run.
>
> This repo is public. This note cites the access agreement by commit and condition number only. The grants themselves are in the role files, in `ProcedureRolePrivilegeGuardTests.AgreedGrants` and in the script.

## 1. Gate (step 1)

- **uac-r2 task 191:** 191i steps 5–7 passed on dev on 2026-12-06 (uac-r2 `notes/task-191i-migration-and-live-gate.md`).
- **uac-r2's written agreement:** uac-r2 `notes/decisions.md`:
  - commit **e876f5b6ff**, conditions 1–6;
  - **ca894866e3**: condition 3 is option (a). 121 adds nothing on the assignment table, and the 084f allowance there stays;
  - **e0d6279d0a**: Q1 = option A (below, with two additions), Q2 = (a) (below), and "go ahead and open the PR".
- **Gate result:** met for the source steps 2–4. Step 5 waits for condition 5 and the owner's OK.
- **Escalation trigger 2 (K-1):** it does not fire, per uac-r2's agreement (condition 1, and its 191i live gate).

## 2. What changed (steps 2–3)

| Where | Change |
|---|---|
| Role files (SpaarkeMaster) | Billing Administrator only: the D-76 grants (see the diff). Its 089e/084f Reads on the Procedure and the Procedure Version go from Deep to Global. Its assignment Read is unchanged (condition 3). **Spaarke Core User's role file is unchanged** (option A, 2.3). |
| `ProcedureRolePrivilegeGuardTests` | `UntilTask191` and its allowance list are removed (2.1). |
| `RuleSetRolePrivilegeGuardTests` | The Billing Administrator exact set now includes the D-76 Procedure grants. The must-fire covers each one missing, each at another depth, and the extras. |
| `config/feature-role-privileges.json` | Entry G5 (the 089e Read) is declared at its new depth. The 046b guard pins role files to it. |
| `FeatureRolePrivilegeGuardTests.PendingNextReleaseChangeGaps` | + `G5`, raised against 1.3.6.0. Published expectations files are not edited, so the **next SpaarkeMaster release's** `role-privilege-expectations` file must carry the Billing Administrator's 121 grants. The ratchet fails until it does, then G5 leaves the list. Core User's Read is not in the expectations (option A). provisioning-r1 is told at PR time. |
| `Deploy-EbillingBillingAdminRole.ps1` | See 2.2. |
| `DATAVERSE-WRITE-PATH-ARCHITECTURE.md` I-22 | Points at the guard's agreed list; the live half is task 080's `Deploy-EbillingProcedureSchema.ps1 -Verify` plus this script's `-Verify`; the O-6 Read is script-applied only, behind the pre-check; restates K1. |
| `SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md` | uac-r2 addition (2): on eBilling stamps, run the script after every SpaarkeMaster import. |

### 2.1 The guard after the flip

- **Kept: the never-rule.** No role gets Create or Write on the version or assignment table.
- **New: `AgreedGrants` is the whole list** of what a source role may hold on the three Procedure tables. Any other privilege, depth or role is reported. It replaces the until-191 rule.
  - **Deviation (stricter than the POML).** The POML said to remove `UntilTask191` "and its control". The const and its gate are gone, but an exact list replaces them rather than nothing, so an unagreed grant (for example a Delete that cascades to versions) is still reported. uac-r2 sees this at the PR gate.
  - **Option A must-fire:** a Core User role file holding the O-6 Reads is reported.
- **Kept, renamed: the Stored File rule** (condition 4).
- **New: external roles** (condition 2). A role file carrying the External Collaborator name is reported for any Procedure grant; `ExternalRoleGrants` scans `config/external-collaborator-role.json` (lineage, catalogs, platform), with must-fire, must-not-fire and fail-closed controls.
- **Scope (Q2 = (a)):** the other script-applied `config/*-role.json` roles are outside the guard; the runtime placement check covers every role a flagged user holds. The guard summary says so.

### 2.2 The script

- **Step P (new): placement pre-check**, before anything is written. It reads the flagged-external users and every role they hold (direct, team, business-unit default team). A problem is: a role that is one of the two roles this script grants to, or any privilege on the three Procedure tables or the Stored File, or a read that fails (fail closed). A plain run stops with exit 2 and writes nothing; under `-Verify` it is a gap. It prints counts and role names only.
- **Step 3:** the D-76 grants. A Deep Read is raised by AddPrivilegesRole and read back.
- **Fix found in passing.** The EB-D-162 "lower a Global Read" step matched every wanted Read held at Global. With a Read now wanted at Global, it would have removed and re-added that privilege on every run, so the second run would not have been a no-op. It now skips Reads wanted at Global.
- **Step 4b: Core User (condition 1, option A).** The only place the O-6 Read is applied. It adds the Reads, reads them back, checks that exactly those changed and checks the business-unit copies. Any other privilege of the role on these tables or on the Stored File stops a plain run (exit 2) and is a gap under `-Verify`. **Addition (1):** a missing O-6 Read is a `-Verify` gap (drift).
- **Condition 6:** a plain run outside dev needs `-FlaggedUserPlacementConfirmed`, or it exits 2 before reading anything. `-WhatIf` outside dev says so.

### 2.3 Option A (uac-r2 e0d6279d0a, Q1)

Adversarial pass 1 found that a Core User grant in the role source would reach every environment through a SpaarkeMaster release import, with no placement check (F1). Option A: Core User's O-6 Read is not in the role source; the script applies it per environment after the mechanical pre-check, and must be re-run after every release import (deployment guide).

## 3. Verification (step 4)

- **Filtered ArchTests:** 299 passed after option A. Filter: `RolePrivilege|RoleGuard|CoreUserWizardLinking|ContactOrganizationMembershipWriter|ScriptMetadataStrongConsistency|ReadRole|Expectation`. The first run caught 046b and 046c (the feature-role config and the release expectations); both are fixed as above.
- **Seeding proof (2026-12-06).** A Procedure entry seeded into the External Collaborator definition: the new fact failed (1 failed / 7 passed); after a `git checkout` restore, 8/8 passed.
- **`-WhatIf` on dev (2026-12-06, read-only, after option A).** Step P passed. 6 would change: the Billing Administrator's 4 and Core User's 2. Nothing else; no escalation.
- **Unit filter `Procedure|RuleSet` (Sprk.Bff.Api.Tests):** 2834 passed.
- **Adversarial review:** pass 1 (Opus) findings fixed as above; pass 2 in the PR.

## 4. Known limits

- **K1. Native writes on the Procedure row.** D-76's Create and Write on the Procedure are at Global, because the BFF's record-level Write check asks for them on app-owned rows. So a holder's native write to the Procedure row is not checked: I-P3 and I-P4 hold through the BFF only. The version and assignment tables stay closed (the never-rule). Restated in I-22.
- **K2. A stale BFF comment, found in passing.** `ProcedureAssignmentService.cs:320` says no role holds a privilege on the assignment table, which has been inaccurate since 084f. Comment only; left alone so this PR stays out of the BFF; reported to the owner.
- **K3. Between a release import and the script's re-run**, Core User may lack the O-6 Read (fails closed: users lose a read, nobody gains one). `-Verify` reports it.

## 5. Live step 5 (not run)

1. Gate: candidate 65 (191e #3786) is live on dev, and the owner's OK is typed in ebilling-r1.
2. Send notices to ontology-r1 and uac-r2.
3. Plain run (step P must pass).
4. `-Verify` exits 0, `Deploy-EbillingProcedureSchema.ps1 -Verify` exits 0, and a second plain run writes nothing.
5. Send the after-notices.
