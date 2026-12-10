# Dataverse Ribbon Customizations

This folder contains all Ribbon XML customizations for Spaarke entity forms and grids.

## Folder Structure

```
ribbon/
├── README.md                          # This file
├── ThemeSwitch/                       # The ONE Light/Dark Theme switch definition, its table list, the merge script and tests' fixtures
├── ApplicationRibbon/                 # dev ApplicationRibbon export, FR-02 (holds the other global actions; the global Theme action is removed by ThemeSwitch/)
│   └── Other/
│       ├── Customizations.xml
│       ├── RibbonCustomization.xml    # pac unpack puts the application RibbonDiffXml here
│       └── Solution.xml
├── AnalysisRibbons/                   # sprk_analysis entity ribbons
│   ├── Entities/sprk_analysis/
│   │   ├── Entity.xml
│   │   └── RibbonDiff.xml
│   └── Other/
│       ├── Customizations.xml
│       └── Solution.xml
├── CommunicationRibbons/              # sprk_communication entity ribbons
│   ├── Entities/sprk_communication/
│   ├── Other/
│   └── [Content_Types].xml
├── DocumentRibbons/                   # sprk_document entity ribbons
│   ├── Entities/sprk_Document/
│   │   ├── Entity.xml
│   │   └── RibbonDiff.xml             # Check in/out, delete, download, send to index
│   ├── Other/
│   ├── customizations.xml
│   ├── solution.xml
│   └── [Content_Types].xml
├── EmailRibbons/                      # email entity ribbons
│   ├── Entities/email/
│   └── Other/
├── EventRibbons/                      # sprk_event entity ribbons
│   ├── README.md                      # Event-specific documentation
│   ├── RibbonDiffXml_sprk_event.xml   # Update Related button
│   └── customizations.xml             # Wizard launcher buttons (UDSS-043)
├── MatterRibbons/                     # sprk_matter entity ribbons
│   ├── Entities/sprk_Matter/
│   │   ├── Entity.xml
│   │   └── RibbonDiff.xml             # Push Updates (the Theme switch is merged in by ThemeSwitch/)
│   ├── Other/
│   │   ├── Customizations.xml
│   │   └── Solution.xml
│   └── customizations.xml             # Wizard launcher buttons (UDSS-041)
├── CreatePrivilegeRibbons/            # Create-privilege rule on every create/wizard button (task 180)
└── ProjectRibbons/                    # sprk_project entity ribbons
    └── customizations.xml             # Wizard launcher buttons (UDSS-042)
```

## Wizard Ribbon Buttons (UDSS-041/042/043)

The `customizations.xml` files in MatterRibbons, ProjectRibbons, and EventRibbons add wizard launcher buttons to entity form command bars. All buttons call functions from `sprk_wizard_commands.js`.

### Button Inventory

| Entity | Button | Function | Sequence |
|--------|--------|----------|----------|
| **Matter** | Create Project | `openCreateProjectWizard` | 200 |
| **Matter** | Create Event | `openCreateEventWizard` | 210 |
| **Matter** | Create To Do | `openCreateTodoWizard` | 220 |
| **Matter** | Upload Documents | `openDocumentUploadWizard` | 230 |
| **Matter** | Summarize Files | `openSummarizeFilesWizard` | 240 |
| **Matter** | Find Similar | `openFindSimilarDialog` | 250 |
| **Matter** | Playbook Library | `openPlaybookLibrary` | 260 |
| **Project** | Upload Documents | `openDocumentUploadWizard` | 200 |
| **Project** | Summarize Files | `openSummarizeFilesWizard` | 210 |
| **Project** | Find Similar | `openFindSimilarDialog` | 220 |
| **Project** | Playbook Library | `openPlaybookLibrary` | 230 |
| **Event** | Upload Documents | `openDocumentUploadWizard` | 200 |
| **Event** | Summarize Files | `openSummarizeFilesWizard` | 210 |
| **Event** | Find Similar | `openFindSimilarDialog` | 220 |
| **Event** | Playbook Library | `openPlaybookLibrary` | 230 |

### Prerequisites

| Web Resource | Description |
|-------------|-------------|
| `sprk_wizard_commands.js` | Wizard launcher JavaScript - contains all `Spaarke.Commands.Wizards.*` functions |

### Display Rules

All wizard buttons use these rules:
- **DisplayRule**: `FormStateRule State="Existing"` -- buttons only appear on saved records (not new/create forms)
- **EnableRule**: `FormStateRule State="Existing"` -- buttons are enabled only on existing records

Every button that creates a record or opens a create wizard (Create Project / Event / To Do, Upload Documents, Playbook
Library, the grid "New ..." wizards, Add Multiple, New Analysis, Save to Document) ALSO carries
`sprk.CreatePrivilege.<table>.DisplayRule` (`EntityPrivilegeRule` Create, depth Basic, on the table it creates), so a user
without the Create privilege does not see it (unified-access-control-r2 task 180, owner round 89 item 2). Summarize Files
and Find Similar create nothing and are not ruled. See [`CreatePrivilegeRibbons/`](CreatePrivilegeRibbons/README.md):
`create-launchers.json` (launcher function -> table), `Merge-CreatePrivilegeRule.ps1`, and
`Set-CreatePrivilegeRibbon.ps1` (dry run / -Apply / -Verify). A new create button calling a launcher listed there is ruled
by the merge; a new launcher is added to that file.

### Naming Convention

All wizard ribbon IDs follow the pattern:
```
sprk.Wizard.{Entity}.{Action}.{Type}
```

Examples:
- `sprk.Wizard.Matter.CreateProject.CustomAction`
- `sprk.Wizard.Matter.CreateProject.Button`
- `sprk.Wizard.Matter.CreateProject.Command`
- `sprk.Wizard.Matter.Form.DisplayRule`
- `sprk.Wizard.Matter.Form.EnableRule`

## Theme switch (Light / Dark)

One definition, `ThemeSwitch/theme-switch.template.xml`, gives each listed table a "Dark Mode" flyout with Light and Dark on its
home grid and main form command bar (Actions group). The table list is `ThemeSwitch/theme-switch.tables.json`; adding a table is
one line. `ThemeSwitch/Set-ThemeSwitchRibbon.ps1` merges the definition (and the per-table command-bar standard) into a fresh
export of each table's own ribbon. Never hand-copy the switch into a table's RibbonDiff, and never edit a per-table copy: the
script removes and re-adds its own nodes. See `ThemeSwitch/README.md` for how to run it.

### Theme switch prerequisites

| Web Resource | Source File | Description |
|-------------|-------------|-------------|
| `sprk_ThemeMenu.js` | `src/client/webresources/js/sprk_ThemeMenu.js` | Command and enable-rule functions |
| `sprk_ThemeMenu16.svg` | `src/client/assets/icons/sprk_ThemeMenu16.svg` | Flyout icon (16x16) |
| `sprk_ThemeMenu32.svg` | `src/client/assets/icons/sprk_ThemeMenu32.svg` | Flyout icon (32x32) |
| `sprk_ThemeLight16.svg` | `src/client/assets/icons/sprk_ThemeLight16.svg` | Light option icon |
| `sprk_ThemeDark16.svg` | `src/client/assets/icons/sprk_ThemeDark16.svg` | Dark option icon |

## Deployment

### Using Ribbon Workbench (Recommended)

1. Open **XrmToolBox** and connect to your Dataverse environment
2. Launch **Ribbon Workbench**
3. Load the target solution (e.g., SpaarkeCore)
4. Select the target entity from the entity dropdown
5. Import the RibbonDiffXml from the appropriate `customizations.xml`
6. **Publish** the customizations

### Using Solution Import

1. Package the ribbon folder contents as an unmanaged solution ZIP
2. Import via **Settings > Solutions > Import**
3. Publish only the imported components (`scripts/Import-SolutionScoped.ps1` does this)

### Using ribbon-edit Skill

```bash
/ribbon-edit
```

The `ribbon-edit` skill automates solution export, XML modification, and re-import. See `.claude/skills/ribbon-edit/SKILL.md` for details.

## Troubleshooting

| Issue | Solution |
|-------|----------|
| Buttons not appearing | Verify `sprk_wizard_commands.js` web resource is published |
| Buttons appear on new record forms | Check DisplayRule uses `FormStateRule State="Existing"` |
| JavaScript error on click | Check browser console; verify web resource name matches |
| Button ordering wrong | Adjust Sequence values in CustomAction elements |
| Conflicts with existing buttons | Ensure Sequence values do not overlap with OOTB buttons |

## Related Files

- Wizard commands JS: `src/client/webresources/js/sprk_wizard_commands.js`
- Theme switch: `infrastructure/dataverse/ribbon/ThemeSwitch/` (script, definition, table list, README)
- Theme Menu JS: `src/client/webresources/js/sprk_ThemeMenu.js`
- SVG Icons: `src/client/assets/icons/`
- Ribbon Edit Skill: `.claude/skills/ribbon-edit/SKILL.md`
