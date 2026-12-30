# Task 081 — native-create New buttons: "New X", the + icon, first after Save (#3643)

Owner direction 2026-12-04: "yes proceed with the fix". A text "+" in the label was never intended.

## Defect

`Merge-NativeCreateRibbon.ps1` wrote the labels "+New {label}" and set the icon `CommandBarNewIcon`, so the 8 buttons showed the + icon and the text "+New X".

The form button also sat on `MainTab.Actions` at sequence 1. That group is the last form group, so New came after every other group, not after Save.

## Change (task/fm-081, f07ae17916; PR #3704)

- **Label:** Alt and LabelText are "New {label}"; the tooltip is unchanged and the icon stays `CommandBarNewIcon`.
- **Form button:** `Mscrm.Form.{t}.MainTab.Save` at sequence 11. Save is at 10, SaveAndClose at 30, and the next control at 15 or more (theme r3 ribbon feed, 2026-12-04).
- **Grid button** (To Do and Email only): `Mscrm.HomepageGrid.{t}.MainTab.Management` at sequence 5, first. The platform New is at 10.
- **Collisions:** none.
- **Idempotent:** the generator drops every earlier `sprk.NativeCreate.*` node first.
- **`-Verify`** now judges the label, the group and the sequence.
- **Pester tests and ArchTest:** extended.
- **Theme r3:** removed its rows for these buttons from `command-bar-standard.json`, so this generator owns them alone.

## Gates

- Pester 5.7.1: 47/47 (Pester 6.2 breaks this file on an earlier error).
- ArchTests (`NativeCreate|SecureChildNewCommand`): 19/19.
- Negative control: against the old generator, 4 new tests fail.

## Not done

- **Dev:** not applied. Applying it means re-running the generator on a fresh export and importing (owner's go). Then Publish All, Regenerate ribbon metadata, check the app feed, and commit the re-exported SpaarkeMaster copies. Wait until theme r3 reports its import done.
- **Out of scope (owner question):** the wizard list buttons in `src/dataverse/solutions/SpaarkeMaster/Entities/*/RibbonDiff.xml` carry a text "+": Matter, Project, Event, Document ("+New X") and Work Assignment ("+Assign Work"). The SecureChild subgrid already reads "New {label}".

## Wizard list buttons: owned by theme r3 (2026-12-04)

Theme r3 reported that its `command-bar-standard.json` already holds rows for the five wizard list buttons, setting the label with no text "+", the add icon and `MainTab.Management` at sequence 5. The rows are held until an agreement comment is recorded on their owner issues: #3642 (the wizard ribbon family: Matter, Project, Event, Work Assignment) and #3644 (Document management, Document).

So #3704 does not touch them; each button keeps one writer.

There is no collision on `sprk_document`: this generator adds only the Form New there. Its grid New is added for To Do and Email only.

## Merge

Owner, 2026-12-04: "Merge when green". GitHub auto-merge is on for #3704 (merge commit). Not applied on dev.
Merged 2026-12-05 as a383ab6c36.

## Dev apply (owner go 2026-12-05: "Yes, import 081")

- **Order (agreed with theme r3):**
  1. Theme r3's second pass (11 tables) is imported and published.
  2. Then this import.
  3. Then ONE owner Regenerate ribbon metadata, covering both.
- **Slot check (theme r3, 2026-12-05):** none of theme r3's buttons sit at `MainTab.Save` sequence 11 on the 8 tables. Nothing of theme r3's is in `MainTab.Management` on sprk_todo or sprk_communication.
- **Method (051's "merge into a fresh export" route):**
  1. Export dev SpaarkeMaster unmanaged; the export is also the rollback.
  2. Run `Merge-NativeCreateRibbon.ps1` (master a383ab6c36) on the `RibbonDiffXml` of the 8 redirected tables inside customizations.xml.
  3. Check that nothing else changed.
  4. Import async.
  5. `PublishXml` for the 8 tables.
  6. Run `Test-NativeCreateSurfaces.ps1 -Verify`.
- **Offline dry run** (on the pre-051 dev export):
  - all 8 tables merged, with 0 "+New" labels;
  - only the 8 `RibbonDiffXml` changed;
  - the zip has 683 entries, the same names as the export.

## Follow-up fix: #3736 (task/fm-081b, 58d382ed65)

A read-only baseline `-Verify` against dev, taken before the import, found two faults in the merged script.

1. **Labels unreadable live.** `RetrieveEntityRibbon` keeps labels as `$LocLabels:` references and carries no LocLabels section, so no label could ever be read on an environment.
   - Fix: read the label from `ribbondiffs` (entity = table, diffid starting `sprk.NativeCreate.`, `rdx` LocLabel, language 1033).
   - On dev it reads "+New To Do".
2. **15 tables never judged.** `Get-ButtonPlacement -Ids` was mandatory and rejected an empty list, so every table without an owned New button read as UNKNOWN.

Tests:
- Pester: 52/52 pass.
- Negative control: the 5 new tests fail against the old script.
- Live (read-only): all 23 tables are judged. Only the 8 redirected tables fail, as expected before the import.

For the post-import verify, use the fixed script: `C:\tmp\fm081\fixed-verify.ps1 -Config C:\tmp\fm081\merge\native-create-surfaces.json`.

## Dev import (2026-12-05, owner go "Yes, import 081")

- **Export:** dev SpaarkeMaster, unmanaged, at 16:31Z, after theme r3's second pass was published at 16:28Z. This is the rollback copy: `C:\tmp\fm081\live\SpaarkeMaster_dev_pre081.zip`.
- **Merge:** the 8 redirected tables only.
  - Every table kept every existing id (the same ids before and after).
  - The only changes are the `sprk.NativeCreate.*` locations, sequences and labels.
  - No other part of customizations.xml changed.
- **Import:** async op ae880d5a-c9f0-f111-a5ed-002248359bb2, succeeded 16:32–17:19Z (47 min). No Publish All.
- **Publish:** `PublishXml` for the 8 tables, 17:20:35Z.
- **Verify** (read-only, fixed script from #3736, run at 17:20Z and 17:21Z): PASS, 23 tables.
  - Form New: `MainTab.Save` at 11 on all 8.
  - Grid New: `MainTab.Management` at 5 on To Do and Email.
  - Labels read "New X".
- **Next:**
  1. The owner runs ONE Regenerate ribbon metadata, covering theme r3 and 081.
  2. Then check the app feed and the forms in the UI.
  3. Commit the re-exported SpaarkeMaster RibbonDiff copies of the 8 tables.

## After Regenerate (20:51Z): puzzle icon, so #3736 extended

- **What the owner saw:** the Matter form New is in the right place, but shows the fallback puzzle icon. `ModernImage="CommandBarNewIcon"` is not a modern icon name; theme r3 saw the same on the wizard grid buttons.
- **Fix** (#3736, commit 5764757de0):
  - the generator writes `ModernImage="Add"` (the Create menu's +);
  - `-Verify` fails on any other icon name, or on an icon it could not read;
  - the ArchTest fails on `CommandBarNewIcon`.
- **Gates:** Pester 54/54; the 4 icon tests fail against the previous scripts. ArchTests 19/19.
- **To apply on dev:** after #3736 merges, re-import the 8 tables (same method), publish them, run `-Verify`, then Regenerate. This needs the owner's go.
- **uac-r2's SecureChild check failure** (sprk_billingevent, secure_child_ribbon.js), facts sent to uac-r2:
  - On dev, `secure_child_ribbon.js` is byte-identical to the 16:31Z export and to master. Our import rewrote it with the same content at 16:50:57Z.
  - sprk_billingevent's RibbonDiff in the 16:31Z export held only theme r3's ThemeSwitch ids. Our import wrote that back unchanged and did not publish the table.

## Add-icon dev import (owner go 2026-12-05: "Yes, merge and import")

- **#3736:** merged 2026-12-05 as 4dd3153167. Master's generator and config equal 5764757de0, the version imported.
- **Generator:** the import used the #3736 generator at 5764757de0 (sha256 7B142FC279B17289…).
- **Export:** dev SpaarkeMaster at 21:10Z. Theme r3 confirmed it had no import in the window. This export is the rollback copy: `C:\tmp\fm081\live2\SpaarkeMaster_dev_pre081b.zip`.
- **Merge:** across the 8 tables, node by node, the only change is ModernImage CommandBarNewIcon → Add on the `sprk.NativeCreate.*` buttons.
- **Import:** async op 3a19a6c3-f0f0-f111-a5ed-00224829aef9, 21:13–22:16Z.
- **Publish:** `PublishXml` for the 8 tables at 22:17:21Z.
- **Verify** (read-only, #3736 script, run twice): PASS, 23 tables; 10/10 New buttons have the Add icon.
- **Next:**
  1. Theme r3 imports its icon pass.
  2. uac-r2 imports its Access icon pass.
  3. The owner runs ONE Regenerate ribbon metadata.
  4. Then the UI check, and commit the re-exported SpaarkeMaster RibbonDiff copies.

## Side effect: a whole-SpaarkeMaster import carries every web resource

- intake-pipeline-r1 found `sprk_spaarkeai` overwritten on dev at about 22:50Z by an older build (6,574,757 bytes). CI had uploaded master 582fa06fa7 at 21:21Z.
- **Confirmed by intake-pipeline-r1:** our import caused it. The live copy is exactly our 21:10Z export copy (6,581,077 bytes). The order was: CI uploaded at 21:21Z, our import (ending 22:16Z) put the older copy back, and intake's own 22:50Z publish pushed that copy live. intake-pipeline-r1 is redeploying from master; nothing is needed from us.
- But our 21:13–22:16Z import carried `sprk_spaarkeai` from the 21:10Z export (6,581,077 bytes, the pre-21:21Z build). It was still running at 21:21Z, so it may have rewritten that content after CI's upload. It published no web resources. Facts sent to intake-pipeline-r1.
- **Rule for later imports:** before a SpaarkeMaster import on dev, tell the sessions that deploy web resources (intake-pipeline-r1, CI's `deploy-spaarke-ai.yml`). Or import a narrower solution that holds only the tables' ribbons.

## New after Refresh (owner 2026-12-06: "After Refresh on all"; import go "Yes, import it")

- **Decision:** after the live walk-through (`command-bar-walkthrough-2026-12-06.md`), the form New moves from `MainTab.Save` at 11 (after Save) to `MainTab.ModernClient` at 18 (after Refresh), on the 8 redirected tables. The grid New is unchanged. Evidence: RetrieveEntityRibbon, all 23 tables; `RefreshModernButton` sits at 17, alone in `MainTab.ModernClient`, the group right after `MainTab.Save`.
- **PR #3820** (`task/fm-081-new-after-refresh`, 2ac530c2e3): generator, `-Verify` (ModernClient 18–99), Pester 57/57, ArchTests 3031/3031. Reverting the generator to Save/11 fails both checks.
- **Command-bar ownership:** agreed with theme r3 (`decisions.md`, 2026-12-06). Theme r3 now owns layout questions and walk-throughs; this project stays the only writer of `sprk.NativeCreate.*`.
- **Route:** the two ribbon-only solutions that hold the 8 tables, not SpaarkeMaster, so no web resource is carried:
  - `SpaarkeAccessRibbons`: matter, project, workassignment;
  - `SpaarkeSecureChildRibbons`: event, communication, invoice, reportcard, document, budget, kpiassessment, todo, billingevent.

  Both hold entities with no subcomponents.
- **Dev import (after theme r3's ts8, whose -Verify passed at 21:59Z):**
  - Export at 22:00:49Z; `Test-RibbonExportCurrent` OK on both. Rollback copies: `C:\tmp\fm081c\live\*.pre.zip`.
  - Merge with `C:\tmp\fm081c\Apply-081c.ps1`, using the generator at 2ac530c2e3 (hash checked). Normalised node check: only `sprk.NativeCreate.<t>.Form.New`'s CustomAction and Button changed. The raw diff also shows empty elements written as `/>` (formatting only).
  - Import: SpaarkeAccessRibbons, async op f9df21f9-c0f1-f111-a5ed-000d3a9c9c16, 22:04–22:06Z; SpaarkeSecureChildRibbons, async op 4fb4c758-c1f1-f111-a5ed-7c1e528151de, 22:06–22:08Z.
  - `PublishXml` for the 8 tables with a fresh token (theme r3's lesson: a long import can outlast the token), 22:09:19–22:09:50Z.
  - `-Verify` (#3820 script): PASS, 23 tables, 22:10–22:11Z.
- **Next:**
  1. Theme r3 asks the owner for ONE Regenerate.
  2. Re-run `-Verify` and read the bars.
  3. uac-r2's Access verify.
  4. Theme r3's re-export commits the RibbonDiffs.
  5. Merge #3820.
