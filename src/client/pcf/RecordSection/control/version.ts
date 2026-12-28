/**
 * RecordSection PCF - single source of truth for the control version.
 *
 * Keep in sync (ADR-020; pcf-deploy also reads pack.ps1):
 *   1. control/ControlManifest.Input.xml                (version="X.Y.Z")
 *   2. control/version.ts                               (CONTROL_VERSION - this file)
 *   3. Solution/solution.xml                            (<Version>X.Y.Z.0</Version>)
 *   4. Solution/Controls/sprk_Spaarke.Records.RecordSection/ControlManifest.xml
 *      (build artifact - do NOT hand-edit; it is copied from out/ after build)
 *   5. Solution/pack.ps1                                ($version = "X.Y.Z.0")
 *
 * 1.0.5 (2026-12-28) - rebuild from master for the SpaarkeMaster package (the first package that contains this control).
 *   No new behaviour: it picks up the shared-library changes since 1.0.4, among them the shared theme hook (#4327).
 *   A new number because the bundle differs from the 1.0.4 one on dev.
 * 1.0.4 (2026-12-12) - ebilling-r1 task 207: a timeline layout may name stacked series (timeline.series: stored row
 *   keys; timeline.fieldSeries: a record value placed in the month of a record date) and an emptyText; it then draws
 *   @spaarke/visuals StackedBarChart with a legend. Any timeline with nothing above 0 to plot shows its empty text
 *   instead of an empty chart. A layout without series draws one series as before.
 * 1.0.3 (2026-12-11) - ebilling-r1 task 206: version-only bump. The 1.0.2 import on dev updated the bundle but left the
 *   stored control definition at 1.0.1 (no reloadOnChange); re-imported under a new version.
 * 1.0.2 (2026-12-11) - ebilling-r1 task 206: new OPTIONAL bound property reloadOnChange (DateAndTime). When its value
 *   changes from one non-null value to another (bind it to Modified On: every form save changes it) the section re-reads
 *   its values in place, through the same reload path as a successful Refresh. No reload at mount, none while the value
 *   is unchanged, and an unbound property keeps the 1.0.1 behaviour exactly.
 *
 * 1.0.1 (2026-12-10) - rebuild for the D-046 color-scheme deploy (spaarke-mda-darkmode-theme-r3), no change to
 *   this control's behaviour: picks up the shared-library changes since 1.0.0 (@spaarke/ui-components).
 *
 * 1.0.0 (2026-12-07) - initial release (ebilling-r1 task 200). A READ-ONLY
 *   record section for any Dataverse form: a titled grid of stored values
 *   (text, number, currency, percent, date, boolean, option set, lookup and a
 *   timeline bar chart), with optional collapse, an optional Refresh button
 *   that POSTs a BFF route, subgrid-triggered refresh and the shared toolbar
 *   slots. A separate control from RecordHeader (owner decision 2026-12-07):
 *   RecordHeader is unchanged.
 */
export const CONTROL_VERSION = '1.0.5';
