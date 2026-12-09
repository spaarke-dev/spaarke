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
