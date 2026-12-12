# Task 065 notes — Deploy phase 6 to dev and verify

In progress (2026-12-09). Owner decisions: 063 option (a) keep navigateTo; the host goes on all 12 main forms (`decisions.md#form-host-forms`).

## Local builds (step 2)
| Artifact | Result |
|---|---|
| FormWizardHost 1.0.0 (new on dev) | build:prod OK, bundle 1,548,911 B; `Solution/bin/SpaarkeFormWizardHost_v1.0.0.zip` 411,720 B |
| VisualHost 1.4.44 (dev 1.4.42) | build:prod OK, bundle 791,376 B; fresh `out/` copied into `Solution/Controls/` (task 061 left it for deploy); `VisualHostSolution_v1.4.44.zip` 253,064 B; pack guard OK |
| 9 wizard pages | Build-AllClientComponents 9/9 PASS, `dist/index.html` 1.04–1.61 MB |
| Ribbon scripts | live `sprk_wizard_commands` and `sprk_/scripts/secure_child_ribbon.js` = repo at 4f2530b9b6^ (CRLF only), so the upload delta is task 061 only |

Code pages deploy one by one with `scripts/Deploy-WebResourceInline.ps1`, not `Deploy-WizardCodePages.ps1` (it uploads ~19 resources, several not rebuilt in this worktree).

## Form placement script
New `scripts/Add-FormWizardHostToForms.ps1` (justification: no script places FormWizardHost; `Add-RegardingFilingPickerToForms.ps1` is RegardingResolver-specific; without it FR-20 fails on every form). Derived from spike A `spikeA-go2.ps1`.

First dry run picked `sprk_filing_picker` / `sprk_access_permission` sections on 4 forms (other scripts own them; can be hidden at run time) → sprk_* sections are skipped.

Adversarial review (opus, one full pass), all F fixed:
1. F1 `-Verify` threw on a one-host form (one-item array unwrap) → callers wrap in `@()`.
2. F1 published form read, draft written → edits start from `RetrieveUnpublished`; `DRAFT_PENDING` refusal unless the draft differs only by our host; part-way failure lists written drafts, exit 3, resume or roll back.
3. F2 own PublishXml without the repo safeguards → `lib/Publish-SolutionComponents.ps1` (`Get-EntityPublishCollateral` → `PENDING_CHANGES`, `Invoke-PublishXml` timeout).
4. F1 `-Remove` deleted the whole row → removes only the host cell; the row only when empty; `HOST_NOT_IN_CELL`.
5. F2 parse check could not fail → compares the original text with the re-parsed text that is sent (must-fire test).
6. F1 (low) `-Verify` passed without the PCF → FAIL; control `disabled="true"`.
Re-check (fix scope): offline test against the spike's Matter form XML (add, one-host index, parse check + must-fire, exact restore on remove, maker cell kept) 8/8 PASS; dry run on dev: 12 forms, 11 tables, no other pending changes.

Known limits to check live (step 8): K4 required name column whose only other control is hidden (Analysis, Invoice): test a New-record save; K4 first tab `expanded="false"` (Analysis, both Event forms, Report Card): confirm the host starts; K4 EventFormController on Event Assign Work may hide sections per type; K2 404-only catch now narrowed; K4 no FORM_CHANGED check between read and PATCH (window is seconds).

## uac-r2 gate (2026-12-09)
Access OK for all four steps in order (access side only, not the owner's go). Item 3: theme-r3 uploads only `sprk_/scripts/secure_child_ribbon.js` with `Deploy-WebResourceInline.ps1` (type 3, publish); never `Deploy-SecureChildNewCommands.ps1 -Apply` (ribbon XML unchanged; a re-import brings the ribbon cache lag). Re-check live = pre-061 before uploading. No pending uac-r2 work on the 11 tables. Smoke check owed to uac-r2 after steps 3 and 4: subgrid New of a child (Event or Work Assignment) on a SECURE Matter/Project through the in-app host → record created, stamped secure, owned by the Secure Record Owners team (same as navigateTo); a non-secure parent → normal create. Report record ids only.

## Deploy log
| Go | Owner words | Write |
|---|---|---|
| 2026-12-09T20:31Z | "Go, import them" | PCF import: SpaarkeFormWizardHost 1.0.0, VisualHostSolution 1.4.44 (Import-SolutionScoped.ps1) |
| 20:32Z | (same go) | RESULT: Dataverse refused BOTH imports ("another [EntityCustomization] running"; solution history 20:32:14 and 20:32:26, result False). Nothing imported; dev still VisualHost 1.4.42, no SpaarkeFormWizardHost. The 20:32:37 scoped publish of VisualHost's 2 web resources changed nothing (no pending draft). |

**Defect found and fixed (scripts/lib/Publish-SolutionComponents.ps1):** `pac solution import` exits 0 on a refused import, and `Invoke-ScopedSolutionImport` trusted it: VisualHost was reported "Imported and scoped-published" (exit 0), FormWizardHost "IS imported … publish failed". New `Assert-SolutionImported` (after pac, before any publish) requires the solution at the ZIP's version, else throws "NOT imported" with the solution-history reason. Token renewal moved to before it (still once). Tests: 4 new (must-not-fire, two must-fire, refused import publishes nothing and never says "IS imported"); Pester 5.7.1 suite 107/107. Known limit (K4): re-importing the SAME version that is already installed cannot be told apart from a refusal by version; the import job is the evidence there.

**Write 1 retry, ~20:42Z (same go): DONE.** SpaarkeFormWizardHost 1.0.0 and VisualHostSolution 1.4.44 installed; import jobs progress 100, succeeded; scoped publish only (1 and 2 web resources). Read-back: `cc_Spaarke.Wizards.FormWizardHost/bundle.js` present; the published `cc_Spaarke.Visuals.VisualHost/bundle.js` carries the v1.4.44 badge. The `customcontrols.version` column still says 1.4.42 (row modifiedon 2026-12-02): that column does not follow the manifest on an unmanaged update, so the bundle badge is the evidence.
| 22:01Z | "Go, place the host" | Forms: Add-FormWizardHostToForms.ps1 -Apply (12 forms, 11 tables) |

**Write 2, 22:01Z: DONE.** 12 drafts written, 11 tables published (no other pending changes), read-back 13/13 PASS (PCF + 12 forms, host in the planned section). Rollback if needed: `-Remove -Apply`.
Pre-write-3 check (uac-r2 condition): live `sprk_wizard_commands` and `sprk_/scripts/secure_child_ribbon.js` still equal the repo at 4f2530b9b6^ (LF-normalised, byte-equal); the upload delta is task 061 only.
| 22:10Z | "Go, upload them" | Web resources: sprk_wizard_commands (Deploy-WizardCommandsJs.ps1), sprk_/scripts/secure_child_ribbon.js (Deploy-WebResourceInline.ps1, type 3) |

**Write 3, 22:10Z: DONE.** Both uploaded and published (secure_child display name kept: "Secure-record child New commands"; no ribbon import). Read-back: published content == repo HEAD and == unpublished draft for both; both carry the `__sprkInAppWizardOpener` hand-off.
| 02:05Z | "Go, upload the pages" | Code pages: 9 wizard pages via Deploy-WebResourceInline.ps1 (type 1) |

**Write 4, ~02:10Z 2026-12-10: DONE.** Pre-check: no master change to the 9 pages or shared UI since the build base (7ec565ee5d); 5 live pages last changed 2026-12-08 22:46Z differ from these builds only by minifier renames (+~95 B = the fd869e1cae lint fix), so nothing on dev was lost. All 9 uploaded one by one with Deploy-WebResourceInline.ps1 (type 1, existing display names kept) and published. Read-back 9/9: published == build and == draft.

All four writes done. Remaining: UI checks in dark mode (creates test records on dev → owner go), uac-r2 secure-child smoke (ids only), verification-phase-6.md, close.
| 04:11Z | "Go, run the checks" | UI checks on dev (creates test records), incl. uac-r2 secure-child smoke |

## UI checks on dev (2026-12-10 ~04:10–04:40Z, in-app browser at 1440x900, dark: spaarke-theme=dark + flags=themeOption=darkmode)
| # | Check | Result |
|---|---|---|
| 1 | Host publishes the opener (Matter, Event Assign Work, Analysis, Report Card) | PASS, within ~3 s of load. Earlier misses were the hidden browser pane (background page); a full reload or a visible pane fixes them. Not a defect. |
| 2 | Secure Matter PAT-908068 → Projects subgrid New → in-app SprkModal (no platform dialog, no iframe), dark, one header "Create New Project" | PASS |
| 3 | uac-r2 smoke, secure parent | Project 6321b0e9-cb5c-4075-b9a0-92002fe45c6f: sprk_issecure=true, owner Secure Record Owners team, own container. Wizard warned "could not be filed under that matter: a project cannot be filed under a secure matter here yet" (BFF POST child-records → 409). Server rule, same page and data as navigateTo; reported to uac-r2. |
| 4 | uac-r2 smoke, non-secure parent COM-2026-0137 | Project b95739fb-65b4-4cbb-bde0-5783c9db4934: not secure, normal owner, linked (N:N) to the matter; "Project created!" |
| 5 | Close → subgrid refresh | PASS (both) |
| 6 | Required name on new Invoice / Analysis forms (K4) | Host is the only visible control of the required sprk_name (the normal control is in a hidden section, pre-existing). Save not blocked (test save created empty Analysis 5f066340-51f4-f111-a5ee-000d3a9c9c16). No regression. |
| 7 | List-view New (Matters) | Unchanged: platform dialog + iframe, wizard shows only its step heading (one header). Decision 063 (a). |
| 8 | Document Upload via the opener | "not-handled" → navigateTo. Known limit. |
| 9 | Possible tab dependence (host started only after Overview was shown on one Matter) | Seen once with the pane hidden; not reproduced with a visible pane. Unconfirmed; K4. |

Test records to clean up (delete needs owner OK): projects 6321b0e9…, b95739fb…; analysis 5f066340….
Not yet done: VisualHost "+" in-app; Summarize Files stacking; launch from a form opened in a platform dialog; lookup yield; Matter pre-link; auth error state.
