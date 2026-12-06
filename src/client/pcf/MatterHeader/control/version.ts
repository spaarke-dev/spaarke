/**
 * MatterHeader PCF - Single source of truth for control version.
 *
 * Version MUST be kept in sync across 5 locations (src/client/pcf/CLAUDE.md says
 * 4 — that count is stale; `pcf-deploy` adds pack.ps1, which is what actually
 * names the emitted ZIP):
 *   1. control/ControlManifest.Input.xml                (version="X.Y.Z")
 *   2. control/version.ts                               (CONTROL_VERSION — this file)
 *   3. Solution/solution.xml                            (<Version>X.Y.Z.0</Version>)
 *   4. Solution/Controls/sprk_Spaarke.Records.MatterHeader/ControlManifest.xml
 *      (build artifact — do NOT hand-edit; it is copied from out/ after build)
 *   5. Solution/pack.ps1                                ($version = "X.Y.Z.0")
 *
 * See docs/guides/PCF-DEPLOYMENT-GUIDE.md and .claude/skills/pcf-deploy/SKILL.md
 * for the update workflow.
 *
 * 1.0.25 (2026-12-05) - rebuild for SpaarkeMaster 1.3.6.0, no change to this control's behaviour: picks up
 *   the shared-library changes since 1.0.24 (@spaarke/ui-components).
 *
 * 1.0.24 (2026-12-01) - one build carrying both 1.0.23 changes below. spaarke-mda-darkmode-theme-r3 and
 *   spaarkeai-mcp-bff-api-r2 each bumped to 1.0.23 independently; neither 1.0.23 build holds both.
 *
 * 1.0.23 (2026-11-30, theme-r3 build) - picks up the shared theme resolution (stored choice only, no OS
 *   theme) from @spaarke/ui-components. No change to this control's behaviour.
 *
 * 1.0.23 (2026-11-30, r2 build) - the AI summary popover renders the WorkProductEnvelope the matter-summary
 *   Binding writes into sprk_recordsummary (spaarkeai-mcp-bff-api-r2 task 032d). The column held plain text
 *   until now; once a summary is generated it holds envelope JSON, which the card would have shown raw.
 *   `parseRecordSummary` (shared lib) yields the summary, the joined TL;DR bullets and the generated date;
 *   plain text and malformed JSON still show as text.
 *
 * 1.0.22 (2026-10-10) - redeploy from master, no change to this control's behaviour: picks up
 *   what merged since 1.0.21 (the RecordHeader refactor #843, the build baseline repair #1123 and the
 *   shared-library updates). Dev was still serving the August build.
 *
 * 1.0.21 (2026-08-25) — RS-1 hotfix: the $select named a Matter-specific summary
 * column deleted in the 2026-08-25 standardization, so Dataverse 400'd and the
 * whole header failed to load. Now reads the shared RECORDSUMMARY_FIELD.
 */
export const CONTROL_VERSION = '1.0.25';
