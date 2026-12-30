# Task 033 notes — delete AutoEnqueueAi and AutoIndexToRag (#3654, FR-17)

Date: 2026-12-08. Status: **DONE after the owner's decision (below).** The earlier "blocked" sections are kept as the record of why it stopped.

## Stamp-check answer (owner decision, 2026-12-08, relayed by the coordinator)

owner: delete regardless; demo app settings left in place (ignored keys); no customer-stamp read performed by the session

## What changed

- `src/server/api/Sprk.Bff.Api/Configuration/EmailProcessingOptions.cs`: removed `AutoEnqueueAi` and `AutoIndexToRag` with their doc comments; every other member, the section name and validation are untouched.
- `src/server/api/Sprk.Bff.Api/appsettings.template.json`: removed the two keys under `EmailProcessing`.
- `docs/guides/AI-DEPLOYMENT-GUIDE.md`: removed the §7.2 row and the §1014 row; removed §7.3 "RAG Integration" (it described only the `true` case of the removed setting) and renumbered "Verify Email Processing" 7.3 (no link or anchor referenced 7.3/7.4). Edits limited to rows/sections naming the setting.
- `docs/guides/COMMUNICATION-DEPLOYMENT-GUIDE.md`, `docs/guides/CONFIGURATION-MATRIX.md`: removed the rows.
- `docs/architecture/sdap-document-processing-architecture.md`: removed the two keys from the JSON sample (fixed the trailing comma) and the two feature-flag rows.
- `docs/notes/rag-indexing-configuration.md`: removed the table row and the "Currently ... was enabled" sentence.
- Deviation note: the COMMUNICATION guide's closing sentence still says "All 17 settings were discovered during Phase 5" (a historical statement about the demo cutover); left unchanged.
- Placement Justification (for the PR): deletion only, in the existing BFF `EmailProcessingOptions`; no new BFF code, no new DI registration; publish-size delta about 0 MB (two properties removed), well within 60 MB.

## Why it stopped (superseded)

The POML (constraint, step 1, escalation) requires the owner's answer on whether `EmailProcessing__AutoEnqueueAi` or `EmailProcessing__AutoIndexToRag` is set on any customer stamp's BFF App Service, and to stop if either is `false`. The live App Service settings are not in the repo, and no repo file records the answer (`notes/pipeline-findings.md:34` already lists it as an owner item; `decisions.md`, `current-task.md`, `coordination/` hold no stamp answer). This session may not sign in or read settings (project CLAUDE.md §5). So the check cannot be settled from the repo.

## Repo evidence gathered (read-only)

- Declarations: `EmailProcessingOptions.cs:177` (`AutoEnqueueAi`, default true) and `:184` (`AutoIndexToRag`, default false). Template: `appsettings.template.json:379-380` (`"AutoEnqueueAi": true`, `"AutoIndexToRag": false`).
- Readers: none. A search of `src/server`, `tests`, `scripts`, `config` and `infrastructure` finds the two names only in the declarations above (and the template). Escalation trigger 2 (a reader exists) does not fire. A repo-wide `git grep` was started but did not finish in this slow shared checkout; the targeted searches above are the evidence.
- Deploy sources: the only `EmailProcessing__*` settings any script or config sets is `EmailProcessing__DefaultContainerId` (`config/spaarke-resources.yaml:492`, `scripts/Configure-ProductionAppSettings.ps1:128`, `scripts/Set-ContainerId.ps1`, `scripts/canonical-secret-catalog/manifest.yaml:1156` and its generated script). None sets either target setting. The `.github` tree has no match.
- Docs naming them (to edit once cleared): `AI-DEPLOYMENT-GUIDE.md:682,686,1014`; `COMMUNICATION-DEPLOYMENT-GUIDE.md:269-270`; `CONFIGURATION-MATRIX.md:267-268`; `sdap-document-processing-architecture.md:724-736`; `docs/notes/rag-indexing-configuration.md:19,70`.
- **Repo evidence that a stamp sets both to false (escalation trigger 1 likely fires):** `projects/sdap-bff-api-remediation-fix/EXECUTION-LOG.md:673-674` records the demo environment (Key Vault `sprk-demo-kv`) being configured with `EmailProcessing__AutoEnqueueAi = false` and `EmailProcessing__AutoIndexToRag = false`. `projects/spaarke-auth-v4-dataverse-MI/notes/appsettings-baseline-pre-033.md:148-149 and :365-366` (captured 2026-08-24, names only) shows both setting names present in the default slot and a second slot of some BFF App Service. That is historical evidence only; whether those values are still `false` today, and whether the demo counts as a "customer stamp", is for the owner. Because the POML says stop and escalate on any `false`, the task stops here rather than treating "unread, so harmless" as the deciding argument.
- Other repo mentions are historical (`projects/x-ai-RAG-pipeline/**`, `x-email-to-document-automation-r2`, `x-ai-summary-and-analysis-enhancements`): they describe a past reader of `AutoIndexToRag` (`DocumentEventHandler.EnqueueRagIndexingJobAsync`); no such reader exists in the current tree (confirmed by the search above). The project/history files also name the settings, so the "grep returns nothing" acceptance criterion, as worded (src, docs, scripts, config, infrastructure), excludes `projects/**`; leave those historical notes alone.
- One doc hint, not proof: `docs/notes/rag-indexing-configuration.md:19,70` says `AutoIndexToRag=true` was enabled on a stamp at some point (a true, not a false). The template itself carries `AutoIndexToRag: false`, so a template-built stamp would have `false` in its appsettings; since nothing reads it that has no effect, but the POML's rule is explicit, so the owner's answer is still needed.

## Owner action owed (names only, no values)

For each customer stamp's BFF App Service, state by name only whether either of these app settings exists, and if so whether its value is `false`:

- `EmailProcessing__AutoEnqueueAi`
- `EmailProcessing__AutoIndexToRag`

(The owner, or uac-r2 with the owner's go, does this; this session reads nothing from any tenant.) Expected outcomes: neither is set / set only to `true` → proceed with the deletion; either set to `false` → stop, owner decides. Given the demo evidence above, the owner should expect `false` on demo and either (a) say "delete anyway, nothing reads it" (the setting has no effect, so removing it only drops two dead app-setting names) or (b) hold. The POML escalation is "owner decides"; the main session should relay that question. If (a), the owner should also say whether the dead app settings on demo are to be removed by the owner (tenant action) or left (harmless; unknown keys are ignored).

## Remaining plan once the answer is "none sets false"

1. Delete the two properties (with their XML doc comments) from `EmailProcessingOptions.cs`; delete the two template lines (keep the commas valid).
2. Remove the rows/sentences in the five docs (AI-DEPLOYMENT-GUIDE edits limited to the rows naming these; rebase on task 015 if open); run `pwsh scripts/validate-markdown-links.ps1` on them.
3. Build and run the BFF tests that bind `EmailProcessingOptions`; confirm the BFF still starts with old keys in appsettings (unknown keys ignored; ValidateOnStart). Final `tests/Spaarke.ArchTests` run in-repo.
4. Record the stamp answer, the Placement Justification (config-only deletion; no new BFF code, publish-size delta about 0 MB, ≤ 60 MB) in the PR description.
5. Main session: TASK-INDEX status cell and the POML status.

## Checks run (2026-12-08)

- `git grep -E "AutoEnqueueAi|AutoIndexToRag"` over src, docs, scripts, config, infrastructure, tests, .github (excluding bin/obj): no matches. `projects/**` history notes still name them (outside the acceptance scope).
- `scripts/validate-markdown-links.ps1 -NoNetwork` on docs/guides, docs/architecture, docs/notes: 0 broken links.
- Template still parses as JSON after the placeholders are replaced.
- `dotnet build tests/unit/Sprk.Bff.Api.Tests` (builds the BFF): 0 warnings, 0 errors.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests` filtered to Services.Email, OptionsValidation, OfficeEmailClientContent and EmailProcessing, in-repo: 225 passed, 0 failed. (With `--artifacts-path` outside the repo, three `SystemSenderMailboxConfigurationTests` fail because they walk up from the test bin folder to find repo files; that is a path artifact, not a regression.)
- Old keys in an appsettings file: `ConfigurationBinder` ignores unknown keys and no `ErrorOnUnknownConfiguration` is set in src or tests, so the old demo app settings do not fail ValidateOnStart.
- `tests/Spaarke.ArchTests` final run in-repo (Debug, no --artifacts-path): 3139 passed, 0 failed, 0 skipped (with task 043 edits present on disk).

## Deviations

The stamp check was answered by the owner decision above rather than by a per-stamp setting list. The docs edit in `docs/data-model/sprk_document-search-index-lifecycle.md` and the `UnindexedDocumentCatchUp` block in `appsettings.template.json` belong to task 043 and are not part of this commit.

## Owed notices

None to other sessions. Owed from the owner: the stamp check above.
