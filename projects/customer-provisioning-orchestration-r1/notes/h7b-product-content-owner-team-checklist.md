# H7b step: product content owner team — build checklist

Source: uac-r2's review conditions (2026-12-10) for rules-engine-r1's Q-700-1 ("Official rules releases are Spaarke product content, owned in the root business unit"). uac-r2 checks the diff against this list. Build after P2 (#3973) merges and after uac-r2's reviews of `scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1` come back (owner scheduled it 2026-12-10: "Yes, after P2").

Definition: `config/product-content-owner-role.json` (rules-engine branch, ad658bb682): team "Spaarke Product Content Owners", role "Product Content Owner", Read at Basic on `sprk_ruleset` (`prvReadsprk_ruleset`) and `sprk_storedfile` (`prvReadsprk_StoredFile`) only. Never reuse "Spaarke Restricted Content Owners".

## Conditions (uac-r2)

1. Root = exactly one business unit with no parent; refuse on 0 or several.
2. Look up the team name in EVERY business unit and every team type; refuse if one is outside the root or there are duplicates.
3. Create the team, then immediately read its members and remove all of them (the platform adds the creator), BEFORE any role is associated. If that fails, stop and never associate the role.
4. Never strip members or privileges from a team or role that already existed; refuse instead.
5. Resolve each Read privilege id from metadata (PrivilegeType Read) and match the name case-sensitively against the config file.
6. After creating the role and after each AddPrivilegesRole, re-read the role and remove every privilege outside the CONFIG set (the config set, not a list of known injected privileges).
7. Put the root role on this team only, as the LAST write. Then read everything back: team in root, teamtype 0, not default, 0 members; role holds exactly the config set; the root role and all its BU copies are assigned to 0 users and only this team.
8. Read the config file itself, keep `ProductContent:OwnerTeamName` equal to its `teamName`, read every page of each collection, and stop on any failed read.

Also document rollback: role off the team, delete the root role, delete the team; once releases exist, reassign the rows they own first.

Additions after uac-r2's two review passes (rules-engine fixes at fdb17f31a3, 2026-12-10; step sequence unchanged):

- Verify also checks role assignment: the root role and every BU copy (`_parentrootroleid_value`) has 0 users and exactly this one team; any other holder is drift and fails closed.
- A run interrupted after the role is created but before the injected-privilege strip is refused until repaired (see the hand-off note's recovery section).
- Rollback order: role off the team, delete the root role, delete the team; reassign owned rows first.
- DEV already has the team and role (created by rules-engine-r1's script; verify clean).

## Implementation notes (this project)

- Dependency: `config/product-content-owner-role.json` is not on master yet (it arrives with rules-engine PR #3971). The step cannot embed it until it is; never copy the file.
- A stamp whose installed SpaarkeMaster lacks `sprk_ruleset` has no `prvReadsprk_ruleset` in metadata: the step reports Deferred (as H12b does for an absent schema), never Failed, and never creates a partial role.

- Placement: a new H7b step, reusing the Secure Record Owners machinery in `SecureRecordSetupProcedure.cs` (root resolution, named-team lookup, creator strip, role association, verify), adapted to conditions 2, 4 and 6.
- Condition 8 vs the Worker publish (no `config/` folder at runtime): link the config file into the L2 Core project as an EmbeddedResource, so the handler reads the file itself with no copy, plus a test that the embedded file is byte-identical to `config/product-content-owner-role.json`.
- Failure classes follow H7b: unresolved or ambiguous state is Resumable; a pre-existing team or role with members or extra privileges is QuarantineRequired (condition 4: refuse, never strip).
- Live effect on any environment is a separate owner go per environment. ACME: nothing until its rules release import.
