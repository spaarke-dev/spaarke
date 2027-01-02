# IpRibbons - the IP "New" and the subgrid writes (spaarke-ip-module-r1 task 042)

> **Live state**: NOT applied to any environment. `Merge-IpCreateRibbon.ps1` is a pure file transformation and a dry run by default.

## What it does

- **New goes to the wizard** (`sprk_ipright`, `sprk_ipfamily`): the platform New on the home grid, the form (New and Save & New) and
  the subgrid is hidden, and "New IP Right" opens the Create IP Right wizard (`sprk_createiprightwizard`). The BFF does the write
  (FR-07): the platform's blank right form cannot save (`sprk_familyid` is required and disabled), and a blank family would be an
  empty family. On a form or subgrid the launcher (`Spaarke.Commands.Wizards.openCreateIpRightFromForm`) seeds the wizard from the
  record it sits on: a family form starts on that family, a right form on its family with the right as the parent, a matter form on that matter.
- **Add Existing is hidden on the right's sub-lists** (`sprk_ipright`, `hideAddExisting`; no replacement): a right is filed under a family or a parent right
  only through Spaarke's own dialogs.
- **Subgrid Add / Delete are hidden** (`sprk_iprightlink`, `sprk_ipinventorlink`, `sprk_ipinventor`, `sprk_ipownership`; DEF-19 #4021; and, from task 054, `sprk_iptrademarkclass` and `sprk_ipdesignitem`, whose read-only subgrids sit on the trademark and design forms; a class row or a design item is created only through its BFF route, task 051; and, from task 060, `sprk_iprenewal`, whose read-only subgrid sits on the right form; a renewal row is written only by the engine-output and decision routes, tasks 063 and 064):
  Add New, Add Existing, New and every Delete write straight to Dataverse and skip the BFF link and party rules. No replacement yet;
  task 043 builds the wizard that creates links, inventors and owners, and the typed BFF route deletes a link.

- **New is hidden on the same seven tables' own list page and form** (New, Save & New): a row is created only through its BFF route.

- **Right actions** (`sprk_ipright` main form; right-actions slice, owner 2026-12-20): a "Right actions" button opens the
  `sprk_iprightactions` dialog (`Spaarke.Commands.Wizards.openIpRightActionsFromForm`), which changes the right's stage, base dates
  and key fields through their typed BFF routes. Shown only on a saved right (`FormStateRule Existing`) to a user with Write on
  `sprk_ipright`. The command lives in `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_ipright/RibbonDiff.xml`, not in
  `ip-create-surfaces.json`: `Merge-IpCreateRibbon.ps1` does not add it, so a ribbon-only import must carry it from that file
  (see `projects/spaarke-ip-module-r1/notes/right-actions-notes.md`).

- **Renewal period by hand** (`sprk_iprenewal` main form): "Close period", "Closed by mistake", "Record true outcome" and "Change decision" open the
  `sprk_iprightactions` page with `renewalId` and `action`; the page makes the change through the BFF. Shown on a saved renewal to a
  user with Write on `sprk_ipright` (the BFF asks for Read and Write on the renewal's right), and enabled only when the BFF says that
  the command is available (`Spaarke.IpRight.canClosePeriod`, `canReportMistake`, `canRecordTrueOutcome`, `canChangeDecision` in `sprk_ipright_form.js`).
  Each command and enable rule loads `sprk_/scripts/bff_auth.js` and `sprk_/scripts/assignedaccess_postsave.js` first. The commands live
  in `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_iprenewal/RibbonDiff.xml`: `Merge-IpCreateRibbon.ps1` does not add them, so a
  ribbon-only import must carry them from that file. Deploy the page, the form script and the two libraries before the ribbon.

## Files

| File | Role |
|---|---|
| `ip-create-surfaces.json` | The ONE list of the tables and what each does. Separate from `NativeCreateRibbons/native-create-surfaces.json` (that file is pinned to `RecordTableRules.cs` by a guard). |
| `Merge-IpCreateRibbon.ps1` | Merges one table into a FRESH export of its `RibbonDiff.xml`. Dry run unless `-Apply`; idempotent; throws if an existing command would be lost. Pester: `tests/scripts/Merge-IpCreateRibbon.Tests.ps1` (Pester 5). |
| `src/client/webresources/js/sprk_wizard_commands.js` | The launchers `openCreateIpRightStandalone` and `openCreateIpRightFromForm`. |

## Live step (owner OK needed; not run by task 042)

Follow the `ribbon-edit` skill: export a ribbon-only solution of the tables in `ip-create-surfaces.json` (eight since task 054; the live DEV import of task 042 covered the first six, so the two new tables need one more import of the `IpRibbons` solution), unpack, run the merge per table with `-Apply`, pack,
import, publish. Before the import confirm each `Location` id against `RetrieveEntityRibbon` for the table (the subgrid Delete ids
`Mscrm.SubGrid.<t>.Delete`, `.BulkDelete`, `Mscrm.HomepageGrid.<t>.DeleteMenu` and the form `Mscrm.Form.<t>.Delete` were confirmed against RetrieveEntityRibbon on DEV 2026-12-10; the subgrid id is `.Delete`, not `.DeleteMenu`). The
web resources `sprk_wizard_commands` (new launchers) and `sprk_createiprightwizard` (new code page) must be deployed first
(`scripts/Deploy-WizardCodePages.ps1`, then `sprk_wizard_commands`). After a ribbon import the command bar can stay stale until the
owner regenerates the ribbon metadata (reference: Dataverse ribbon command cache lag).
