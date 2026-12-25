# Verification — phase 6 (form-level wizard host) on dev

Task 065. Environment: spaarkedev1. Owner go recorded per write in `task-065-notes.md` (deploy log).

## Deployed
| Write | Go (UTC) | What | Read-back |
|---|---|---|---|
| 1 | 2026-12-09 20:31 | SpaarkeFormWizardHost 1.0.0 (new), VisualHostSolution 1.4.42 → 1.4.44 (Import-SolutionScoped) | First try refused by Dataverse (another customization running); import-check defect fixed (33c72d66a2); retry 20:42 OK, jobs 100 %, bundle badge v1.4.44 |
| 2 | 22:01 | Host on 12 main forms (Add-FormWizardHostToForms.ps1 -Apply) | 13/13 PASS |
| 3 | 22:10 | sprk_wizard_commands, sprk_/scripts/secure_child_ribbon.js (no ribbon import) | published == repo == draft |
| 4 | 2026-12-10 02:05 | 9 wizard code pages (Deploy-WebResourceInline, one by one) | 9/9 published == build == draft |

## UI checks (dark mode, 1440×900)
| Check | Result |
|---|---|
| Host starts on Matter, Event Assign Work, Analysis, Report Card | PASS (~3 s) |
| Ribbon subgrid New (Projects) on a form → in-app SprkModal, dark, one header, no iframe | PASS |
| VisualHost "+" (Matter Tasks & Events) → in-app Create New Event | PASS |
| Matter pre-link (event via "+") | PASS: regarding matter, name and number set (event 178d7168-2097-45aa-abdc-9003040940ae) |
| Close → subgrid refresh | PASS |
| Secure parent child create (uac-r2 smoke) | Project secure, Secure Record Owners team, own container; BFF child-records filing 409 "cannot be filed under a secure matter here yet" (server rule, same as navigateTo path). uac-r2 confirmed: intended until #1506 (ProjectMatterFiling, project_filing.secure_matter_unsupported); the stray secure unfiled project it leaves is filed as #4036 (wizard should refuse up front); not caused by the host |
| Non-secure parent child create | PASS, normal record, linked |
| List-view New | Unchanged (navigateTo), decision 063 (a) |
| Document Upload | not-handled → navigateTo (known limit) |
| Required name on new Invoice/Analysis | Save not blocked; no regression |
| Launch from a form opened in a platform dialog (Matter via navigateTo target 2 → Projects New) | PASS: in-app wizard above the platform dialog (z-index 1000000) and takes clicks; Cancel leaves the platform dialog open, which then closes normally |
| Lookup yield (Create New Event → Assigned To) | PASS: lookup pane above the wizard and takes clicks; Cancel → wizard open and clickable again |
| Summarize Files stacking (Work on Analysis → Playbook Library, platform dialog) | PASS: library on top and clickable, wizard yields (pointer-events none); library closed → wizard clickable again. Created document ef91ed1b-1cb0-455f-89e4-904123ac2f78 |
| Auth error state (simulated in the browser tab only: sign-in network blocked, cached access tokens set aside, BFF answering 401) | PASS: the wizard's own error state with Retry ("No access token could be acquired; the request was not sent"); no unhandled rejection; after restoring, Retry succeeds |

## Test records on dev (cleanup needs owner OK; uac-r2 does not need them; the secure project has its own container)
Projects 6321b0e9-cb5c-4075-b9a0-92002fe45c6f, b95739fb-65b4-4cbb-bde0-5783c9db4934; analysis 5f066340-51f4-f111-a5ee-000d3a9c9c16; event 178d7168-2097-45aa-abdc-9003040940ae; document ef91ed1b-1cb0-455f-89e4-904123ac2f78 (test-065-memo.pdf, file in the matter container).

Not live-checked: a second launch while a wizard is open ("busy"), unit-tested in task 061.

Owner decision 2026-12-10: keep the five test records on dev (not deleted).
