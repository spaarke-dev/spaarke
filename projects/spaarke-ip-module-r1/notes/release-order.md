# IP module: what each environment needs, and in which order

Agreed with uac-r2, provisioning-r1 and rules-engine-r1, 2026-12-25. This text goes into the description of the PR that brings the IP branch to master. Only the Release coordinator deploys; every live step has the owner's go.

## Every environment, DEV included
1. **Preparatory build first.** A build from master that contains c76d5cd3de (#4487), 4e04483487 (#4490) and 2700b36dac (#4660) has run in the environment before the first build with the IP module; that holds for every build of this branch, too.
2. **Rollback of the BFF.** After a build with the IP module has run, a rollback goes only to a build that contains those three commits. Once people hold the IP roles, the BFF stays at or above the first build with the IP module; to go below it, the IP roles are taken from people first. The package is not rolled back.
3. **`sprk_ipright.sprk_familyvalues` exists before the BFF with the IP module starts.** On DEV since 2026-12-24; customers get it with the package.
4. **The Ontology writer's identity is configured and resolves** before engine jobs run on contract 1.9.0 or later.
5. **`Rules:IpRenewals:Enabled` stays off** until the conditions of the switch-on list hold.

## Releases
- The release with the IP features is planned as **SpaarkeMaster 1.6.0.0**.
- **No release of any number is cut from master** between the landing of the IP branch and the PR with the column security of `sprk_stageid` and `sprk_closedreasonid` (DEF-40, #4405).

## DEV
1. The build with the IP module.
2. The BFF's application users are members of the field-security profiles; read back.
3. Only then the columns are secured. A live step in uac-r2's session, on the owner's go.

## Customers (a BFF without the IP module today)
Steps 1 to 5 in one maintenance window.
0. Before the import: the control plane contains #4559. Find who already holds one of the two IP roles, and settle that.
1. Import SpaarkeMaster 1.6.0.0: the columns, the column security, the profiles' permissions.
2. Profile memberships: the BFF's application users, and the Ontology writer in its own profile.
3. The release's field-security check (`-Verify`, every secured target) passes, and the memberships are read back, not only set.
4. The BFF with the IP module, and its web pages.
5. Read-back of the live BFF.
6. Only then people get Spaarke IP User and Spaarke IP Administrator.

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
