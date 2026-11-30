# Task 002 notes: dev ApplicationRibbon export into source

Date: 2026-11-29. Rigor STANDARD. Read-only on dev throughout.

## Result

- `infrastructure/dataverse/ribbon/ApplicationRibbon/` holds the unpacked dev solution `ApplicationRibbon`.
- Solution version at export: **1.3.0.1** (dev `modifiedon` 2026-08-14T02:04:43Z; export taken 2026-11-29). The committed `Other/Solution.xml` says `<Version>1.3.0.1</Version>`, equal to what dev reports.
- `scripts/Export-ThemeRibbon.ps1` gained `-SolutionName` (default `ThemeMenuRibbons`) and `-OutputDir` (default `$PSScriptRoot\..\infrastructure\dataverse\ribbon\temp`). Nothing else in its behaviour changed.

## Layout deviation (not a content change)

`pac solution unpack` (PAC CLI 1.46.1) splits the application `RibbonDiffXml` out of `customizations.xml` into its own file. So the global action is in
`ApplicationRibbon/Other/RibbonCustomization.xml`, **not** `Other/Customizations.xml` as the POML output line expects. `Other/Customizations.xml` is the empty shell (`<RibbonDiffXml />`).
Kept as pac produced it: `pac solution pack` of the folder round-trips to an identical `RibbonDiffXml` (whitespace-normalised compare = equal), so tasks 004 and 040 can pack it directly. Not hand-edited.

The file holds three custom actions, all in the application ribbon:

| CustomAction id | Location | Sequence |
|---|---|---|
| `sprk.Global.SidePaneManager.CustomAction` | `Mscrm.GlobalTab.ApplicationCommon.Controls._children` | 1 |
| `sprk.Global.SprkChat.OpenButton.CustomAction` | `Mscrm.GlobalTab.MainTab.Actions.Controls._children` | 500 |
| `sprk.Global.ThemeMenu.FlyoutAnchor.CustomAction` | `Mscrm.GlobalTab.ApplicationCommon.Controls._children` | 900 |

Tasks 004 and 040 must keep the SidePaneManager and SprkChat actions when they replace the Theme one (an application ribbon import replaces it as a whole).

## Verification against dev

- `grep` of the folder finds `sprk.Global.ThemeMenu.FlyoutAnchor.CustomAction` with Location `Mscrm.GlobalTab.ApplicationCommon.Controls._children`, label "Auto (follows system)" (unchanged, tasks 020/040 fix it).
- `ribbondiffs` GET (difftype 0, diffid contains `sprk.Global`) returns the same three CustomAction ids; the Theme row's `rdx` carries the same Location and Sequence 900.
- `RetrieveApplicationRibbon()` (merged published ribbon): it contains the `sprk.Global.ThemeMenu.*` **CommandDefinitions and rules** (FlyoutCommand, SetAuto/Light/Dark, EnableRule) but **no `sprk.Global.ThemeMenu.FlyoutAnchor` element, and no `sprk.Global.SprkChat.OpenButton` element**. The base ribbon tree has no `Mscrm.GlobalTab.ApplicationCommon.Controls` node (0 matches), so a CustomAction at that Location has nothing to attach to and renders nowhere. This turns review-B finding F5's "SUSPECTED" into a read-only-evidenced fact for the ribbon tree. The SprkChat button (`Mscrm.GlobalTab.MainTab.Actions.Controls._children`) is also absent from the merged tree, which is a separate matter for the owner of that feature (see defer note below).
  - So the acceptance wording "the same CustomAction id and Location appear in the live application ribbon" is met via the stored customization (`ribbondiffs`), not the merged tree, since a custom action is consumed into the tree only where its location exists.

## Commands run against dev (all read-only)

1. `az account get-access-token --resource https://spaarkedev1.crm.dynamics.com/` (existing login, no new credentials).
2. `pwsh scripts/Export-ThemeRibbon.ps1 -SolutionName ApplicationRibbon -DataverseUrl https://spaarkedev1.crm.dynamics.com` : `POST ExportSolution` (Managed=false). Export call, no change to dev.
3. `GET RetrieveApplicationRibbon()`.
4. `GET solutions?$filter=uniquename eq 'ApplicationRibbon'` (version, modifiedon).
5. `GET ribbondiffs?$filter=contains(diffid,'sprk.Global') and difftype eq 0` and `...diffid eq 'sprk.Global.ThemeMenu.FlyoutAnchor.CustomAction'`.
6. `DATAVERSE_URL=... pwsh scripts/Export-ThemeRibbon.ps1` (no new args) : `POST ExportSolution` for `ThemeMenuRibbons`, to prove the default run still targets it and writes under this worktree.

No ImportSolution, PublishXml, PublishAllXml or Delete call was made. Local only: `pac solution unpack` / `pac solution pack` (the pack went to the session temp folder, not the repo).

## Acceptance trace

- Global action present with the expected Location: met (file + `ribbondiffs`).
- Version equals dev version: met, 1.3.0.1.
- Default run unchanged: met. A no-argument run exported `ThemeMenuRibbons` to `<worktree>/infrastructure/dataverse/ribbon/temp/ThemeMenuRibbons_current.zip`; nothing was written under `C:\code_files\spaarke\` by this task.
- Negative, temp not staged: `git check-ignore` matches `.gitignore:65 temp/`; `git status --ignored` shows `ribbon/temp/` as ignored (`!!`).
- Negative, no dev writes: see command list.
- Negative, no existing ribbon folder changed: `git status` shows only `README.md` and `Export-ThemeRibbon.ps1` modified plus the new `ApplicationRibbon/` folder.

## Other notes

- PSScriptAnalyzer: 15 `PSAvoidUsingWriteHost` warnings, all pre-existing lines (the script already used Write-Host throughout); none added.
- `Get-Help -Parameter` finds no help for the new parameters because the script has no comment-based help block (it had none before); `Get-Command` confirms `DataverseUrl, SolutionName, OutputDir` parse. Adding a help block was outside scope.
- Script line endings preserved as CRLF so the diff is 11 insertions, 5 deletions.
- Defer / report to operator (out of scope here): the `sprk.Global.SprkChat.OpenButton` action sits at `Mscrm.GlobalTab.MainTab.Actions.Controls._children`, which is absent from the merged application ribbon, so that button is probably not rendering either. Owner of SprkChat should confirm; not filed as an issue by this task (parallel wave, no tracker writes).

rework: none task 002
