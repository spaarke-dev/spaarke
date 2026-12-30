/**
 * sectionMetadataCatalog.ts — Single source of truth for workspace section
 * METADATA (no factories).
 *
 * Why this file exists (R4 W-3 / task 040, 2026-05-26):
 *   - `LegalWorkspace/src/sectionRegistry.ts` aggregates 7 `SectionRegistration`s
 *     (id, label, description, icon, category, defaultHeight, FACTORY).
 *   - `WorkspaceLayoutWizard/src/App.tsx` previously hardcoded a 5-entry
 *     `SECTION_CATALOG` constant — drifted from `SECTION_REGISTRY` (Calendar +
 *     Daily Briefing were not pickable in the wizard).
 *   - The wizard cannot directly import `SECTION_REGISTRY` because each
 *     registration's `factory` pulls heavy dependencies into the wizard bundle
 *     (`@spaarke/events-components`, `ActivityFeed`, `SmartToDo`, etc.) and
 *     `@spaarke/events-components` isn't even in the wizard's `package.json`.
 *
 * Resolution:
 *   - This file holds ONLY the static, lightweight metadata fields needed by
 *     both the wizard (for picker UI) AND the dashboard (for rendering).
 *   - LegalWorkspace's `sectionRegistry.ts` validates against this catalog at
 *     module load (dev mode) to detect drift early.
 *   - Adding a new section requires (1) a new entry HERE and (2) a new
 *     registration with matching `id`. Forgetting either trips the dev guard.
 *
 * Spec reference: R4 FR-01 (W-3). Establishes a single source of truth and
 * eliminates the "hardcoded SECTION_CATALOG" anti-pattern (R4 spec MUST NOT).
 *
 * Standards: ADR-012 (shared components), ADR-021 (Fluent v9 icons).
 */

import type { FluentIcon } from '@fluentui/react-icons';
import {
  RocketRegular,
  DataBarVerticalRegular,
  ClockRegular,
  CheckmarkCircleRegular,
  DocumentRegular,
  SparkleRegular,
  CalendarLtr24Regular,
  FolderRegular,
  ReceiptRegular,
  BriefcaseRegular,
  BriefcaseSearchRegular,
  EditRegular,
  MailRegular,
  DocumentSearchRegular,
  TaskListSquareLtrRegular,
  DocumentBulletListClockRegular,
  CertificateRegular,
  CalendarClockRegular,
} from '@fluentui/react-icons';
import type { SectionCategory } from './types';

/**
 * Lightweight metadata for a workspace section. Strict subset of
 * `SectionRegistration` — id/label/description/icon/category/defaultHeight only.
 * NO factory. NO React node. Safe to import from any context (wizard, dashboard,
 * tests, docs tooling).
 */
export interface SectionMetadata {
  /** Unique section identifier — MUST match the corresponding `SectionRegistration.id`. */
  readonly id: string;
  /** Display name shown in wizard Step 2 + dashboard section header. */
  readonly label: string;
  /** One-line description shown in wizard Step 2. */
  readonly description: string;
  /** Fluent v9 icon component (ADR-021). */
  readonly icon: FluentIcon;
  /** Category for grouping in wizard Step 2. */
  readonly category: SectionCategory;
  /** Suggested default height (e.g. "560px"). Undefined = auto. */
  readonly defaultHeight?: string;
  /**
   * How `defaultHeight` should be applied by `buildDynamicWorkspaceConfig`.
   *
   * - `'grow'` (default when omitted) — applies `defaultHeight` as `min-height` (a
   *   floor). The section can grow taller than `defaultHeight` to fit its intrinsic
   *   content. Suitable for card-context / narrative widgets that should never clip.
   *
   * - `'clamped'` — applies `defaultHeight` as `max-height` and adds
   *   `overflow: hidden` + `display: flex` so the SectionPanel becomes a fixed-size
   *   viewport. Content taller than `defaultHeight` scrolls inside the widget
   *   (widget must supply its own inner scroll surface — see
   *   `.claude/patterns/ui/embedded-widget-sizing.md`). Required for dense grids
   *   (Communications, Documents, etc.) so the framework produces visible Fluent
   *   scrollbars + lazy-load-on-scroll behavior.
   *
   * Spec ref: FR-01, spaarke-dataset-grid-framework-r2.
   */
  readonly contentSizing?: 'grow' | 'clamped';
  /**
   * Optional. Signals to the WorkspaceLayoutWizard whether this section renders
   * best at 'full' row width, 'half' width, or is flexible ('any').
   *
   * - `'any'` (default when omitted) — no wizard warnings; section can be placed
   *   in any row slot configuration.
   * - `'full'` — wizard warns/blocks placement in multi-slot rows. Suitable for
   *   dense grids (Communications, Documents, Invoices, Matters, Projects, Work
   *   Assignments) whose columns read best at full row width without truncation.
   * - `'half'` — wizard warns on single-slot placement (too much whitespace).
   *
   * Runtime dev-guard + wizard warnings implemented in FR-04 companion task 015.
   *
   * Spec ref: FR-04, spaarke-dataset-grid-framework-r2.
   */
  readonly widthPreference?: 'full' | 'half' | 'any';
  /**
   * Optional. Logical name of the Dataverse entity this section renders. Used by
   * the WorkspaceLayoutWizard "Advanced" panel to filter `sprk_gridconfiguration`
   * records + savedqueries to those matching the entity.
   *
   * Populate on entity-list sections (communications, documents, invoices,
   * matters, projects, work-assignments). Non-entity-list sections (dailyBriefing,
   * quickSummary, getStarted, latestUpdates, composeEditor, todo, calendar) may
   * omit this field.
   *
   * Spec ref: FR-03 DEF-002/003 wiring, spaarke-dataset-grid-framework-r2.
   */
  readonly entityName?: string;
}

/**
 * Canonical, ordered metadata catalog for ALL workspace sections.
 *
 * Update protocol:
 *   1. Add a new entry to this array (in desired display order).
 *   2. Create a corresponding `SectionRegistration` in LegalWorkspace's
 *      `sections/{id}.registration.ts` with a matching `id`.
 *   3. Add the registration to `LegalWorkspace/src/sectionRegistry.ts`'s
 *      `SECTION_REGISTRY` array.
 *
 * The dev-mode guard in `sectionRegistry.ts` will warn if the two lists drift.
 *
 * NOTE on icons: each entry references the icon used by its registration. If
 * registrations change icons, update them here too. (A future refactor could
 * have registrations spread `...SECTION_METADATA[id]` to eliminate even this
 * duplication; deferred to keep this task surgical.)
 */
export const SECTION_METADATA_CATALOG: readonly SectionMetadata[] = [
  {
    id: 'get-started',
    label: 'Get Started',
    description: 'Quick-action cards for common workflows',
    category: 'overview',
    icon: RocketRegular,
    defaultHeight: '200px',
  },
  {
    id: 'quick-summary',
    label: 'Quick Summary',
    description: 'Key metrics at a glance',
    category: 'overview',
    icon: DataBarVerticalRegular,
  },
  {
    id: 'latest-updates',
    label: 'Latest Updates',
    description: 'Recent activity feed with flagging',
    category: 'data',
    icon: ClockRegular,
    defaultHeight: '325px',
  },
  {
    id: 'todo',
    label: 'My To Do List',
    description: 'Embedded smart to-do list with flag sync',
    category: 'productivity',
    icon: CheckmarkCircleRegular,
    defaultHeight: '560px',
  },
  {
    id: 'documents',
    label: 'Documents',
    description: 'Your documents',
    category: 'data',
    icon: DocumentRegular,
    defaultHeight: '480px',
    contentSizing: 'clamped',
    widthPreference: 'full',
    entityName: 'sprk_document',
  },
  // ai-spaarke-ai-workspace-UI-r1 #4 (2026-06-08): three new entity-view
  // sections sharing <DataverseEntityViewWidget>. Each needs an operator-
  // created sprk_gridconfiguration row (see each registration file's
  // DEPLOYMENT REQUIREMENT note).
  {
    id: 'matters',
    label: 'Matters',
    description: 'Your matters',
    category: 'data',
    icon: BriefcaseSearchRegular,
    defaultHeight: '480px',
    contentSizing: 'clamped',
    widthPreference: 'full',
    entityName: 'sprk_matter',
  },
  {
    id: 'projects',
    label: 'Projects',
    description: 'Your projects',
    category: 'data',
    icon: FolderRegular,
    defaultHeight: '480px',
    contentSizing: 'clamped',
    widthPreference: 'full',
    entityName: 'sprk_project',
  },
  {
    id: 'invoices',
    label: 'Invoices',
    description: 'Your invoices',
    category: 'data',
    icon: ReceiptRegular,
    defaultHeight: '480px',
    contentSizing: 'clamped',
    widthPreference: 'full',
    entityName: 'sprk_invoice',
  },
  {
    id: 'work-assignments',
    label: 'Work Assignments',
    description: 'Work assignments routed to you',
    category: 'data',
    icon: BriefcaseRegular,
    defaultHeight: '480px',
    contentSizing: 'clamped',
    widthPreference: 'full',
    entityName: 'sprk_workassignment',
  },
  // ai-spaarke-ai-workspace-UI-r2 FR-09 (2026-07-01): Communications section —
  // fifth Dataverse-entity-view section sharing <DataverseEntityViewWidget>.
  // Config record 'Active Communications (Workspace)' (task 010, GUID
  // e1826c4c-…) points at the OOB 'Active Communications' savedquery. Opens
  // rows via Layout 1 per the Phase-1 framework unification (FR-03/FR-20).
  {
    id: 'communications',
    // Human-facing label (§B UAT 2026-07-28 item 1). Section `id` stays "communications".
    label: 'Messages',
    description: 'Email, Teams, SMS, and notifications related to your work',
    category: 'data',
    icon: MailRegular,
    defaultHeight: '480px',
    contentSizing: 'clamped',
    widthPreference: 'full',
    entityName: 'sprk_communication',
  },
  {
    id: 'daily-briefing',
    label: 'Daily Briefing',
    description: 'AI-curated highlights from your day',
    category: 'ai',
    icon: SparkleRegular,
    defaultHeight: '325px',
  },
  {
    id: 'calendar',
    label: 'Calendar',
    description: 'All events + tasks you have access to',
    category: 'data',
    icon: CalendarLtr24Regular,
    defaultHeight: '720px',
  },
  // spaarkeai-compose-r1 task 040 (2026-06-29): Compose editor section type.
  // Mounted by the "Compose" system workspace layout (sprk_workspacelayout row
  // c09d26be-e173-f111-ab0e-7ced8ddc4a05, task 010). Registration lives in
  // LegalWorkspace's sections/composeEditor.registration.ts. R1 placeholder
  // skeleton; task 042 (Phase 4) wires the TipTap editor widget.
  {
    id: 'compose-editor',
    label: 'Compose',
    description: 'TipTap editor for drafting and revising documents',
    category: 'productivity',
    icon: EditRegular,
    defaultHeight: '720px',
  },
  // email-communication-solution-r5 task 041 (FR-01, 2026-07-28): Email
  // section — Outlook-style two-pane reading surface over sprk_communication
  // (`EmailWorkspace`, task 040). Pattern D dual-use with the `email` direct
  // widget in `@spaarke/ai-widgets/register-workspace-widgets.ts`. Distinct
  // from the existing `communications` (dense list) section — see
  // `email.registration.ts` module docblock + task 041 justification.
  {
    id: 'email',
    label: 'Email',
    description: 'Outlook-style reading pane for your email communications',
    category: 'data',
    icon: MailRegular,
    defaultHeight: '720px',
    entityName: 'sprk_communication',
  },
  // email-communication-intelligence-r2 UAT Fix #6 (2026-08-13): Reconciliation
  // section — email-association review/triage/follow-up surface over
  // sprk_communication (`ReconciliationWorkspace`). Pattern D dual-use with the
  // `communications-reconciliation` direct widget; surfaced as a system widget in
  // the workspace dropdown via a "Reconciliation" sprk_workspacelayout row. See
  // `reconciliation.registration.ts`.
  {
    id: 'reconciliation',
    label: 'Reconciliation',
    description: 'Review and reconcile inbound email associations, triage, and follow-ups',
    category: 'data',
    icon: TaskListSquareLtrRegular,
    defaultHeight: '720px',
    entityName: 'sprk_communication',
  },
  // spaarke-ontology-platform-r1 task 156 (2026-10-16): Worklist section - the Console worklist
  // (Decide / Do lanes over the Signal read route, `WorklistWidget`). Section shim for the
  // `worklist` direct widget; surfaced as a system widget in the workspace dropdown via a
  // "Worklist" sprk_workspacelayout row. Reads the BFF route, not an entity, so no `entityName`.
  // See `worklist.registration.ts`.
  {
    id: 'worklist',
    label: 'Worklist',
    description: 'Your Decide and Do lanes - open a line to decide or act on it',
    category: 'data',
    icon: TaskListSquareLtrRegular,
    defaultHeight: '720px',
  },
  // spaarke-ontology-platform-r1 task 045 (D-47): Decision Records section - the Console's Decision Record
  // tab (decided items + their record, class filter, Open = wizard read-only). Reads the Signal read route
  // (`?set=decided`), not an entity, so no `entityName`. See `decisionRecords.registration.ts`.
  {
    id: 'decisionRecords',
    label: 'Decision Records',
    description: 'Decisions made on worklist items - open one to see it as it was recorded',
    category: 'data',
    icon: DocumentBulletListClockRegular,
    defaultHeight: '720px',
  },
  // ai-advanced-capabilities-analysis-hub-r1 (front door, 2026-07-29): Analysis
  // section — the Analysis platform home/launcher (create-by-type cards + grid of
  // sprk_analysis). Pattern D dual-use with the `analysis-hub` direct widget in
  // `@spaarke/ai-widgets/register-workspace-widgets.ts`. NOT an entity-list grid
  // section (the grid is nested inside the hub widget, which owns its own
  // sprk_gridconfiguration), so `entityName` is omitted and `contentSizing` stays
  // 'grow' (the hub is a bounded flex column that fills its section).
  {
    id: 'analysis',
    label: 'Analysis',
    description: 'Create and reopen AI analyses — Agreement Review, Legal Research, Patent Application',
    category: 'ai',
    icon: DocumentSearchRegular,
    defaultHeight: '640px',
  },
  // spaarke-ip-module-r1 task 041 (FR-25, 2026-12-10): IP section — one grid of sprk_ipright across every IP type with a
  // type filter chip; the shared DataverseEntityViewWidget (Pattern D, as matters). New opens the IP create wizard.
  {
    id: 'ip',
    label: 'IP',
    description: 'Your patents, trademarks, designs and other IP rights',
    category: 'data',
    icon: CertificateRegular,
    defaultHeight: '480px',
    contentSizing: 'clamped',
    widthPreference: 'full',
    entityName: 'sprk_ipright',
  },
  // spaarke-rules-engine-r1 task 609: Docketing section - the person's rules notices and the suggested Actions (Pattern D dual-use
  // with the `docketing` direct widget).
  {
    id: 'docketing',
    label: 'Docketing',
    description: 'Your docketing notices and the suggested Actions that wait for a review',
    category: 'data',
    icon: CalendarClockRegular,
    defaultHeight: '480px',
  },
] as const;

/** Look up section metadata by ID. Returns `undefined` if not found. */
export function getSectionMetadata(id: string): SectionMetadata | undefined {
  return SECTION_METADATA_CATALOG.find(m => m.id === id);
}

/** Stable set of all registered section IDs (derived). */
export const SECTION_METADATA_IDS: ReadonlySet<string> = new Set(SECTION_METADATA_CATALOG.map(m => m.id));
