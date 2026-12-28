/**
 * wizardLaunchers.ts
 *
 * Shared Xrm.Navigation.navigateTo launchers for the seven Get Started wizards
 * used by both LegalWorkspace and SpaarkeAi. Since task 112 (ontology-platform-r1,
 * D-26; task 113 added four more) the Create/Summarize/Upload/Find Similar/Workspace-layout
 * wizards open IN-APP instead when an `InAppWizardHost` supports them and is
 * mounted — see "In-app routing seam" below. Hoisted in Round 4 Fix 2 (task 085)
 * to STOP the parallel-implementation bug — previously SpaarkeAi had its own
 * `launchCodePagePopup` helper (Round 3 task 068) and `launchAssignWorkWizard`
 * (task 045) and widget-load dispatchers (tasks 043/044) that subtly diverged
 * from the proven LegalWorkspace WorkspaceGrid.tsx call shape, causing the
 * popups not to render reliably from the SpaarkeAi Context pane.
 *
 * Source of truth (verbatim navigateTo shape):
 *   `src/solutions/LegalWorkspace/src/components/Shell/WorkspaceGrid.tsx`
 *     - handleOpenWizard               → sprk_creatematterwizard
 *     - handleOpenProjectWizard        → sprk_createprojectwizard
 *     - handleOpenSummarize            → sprk_summarizefileswizard
 *     - handleOpenFindSimilar          → sprk_findsimilar
 *     - handleOpenWorkAssignmentWizard → sprk_createworkassignmentwizard
 *   `src/solutions/LegalWorkspace/src/components/GetStarted/ActionCardHandlers.ts`
 *     - openPlaybookIntent             → sprk_playbooklibrary (intent=...)
 *
 * Each launcher matches LegalWorkspace's call shape exactly:
 *   - pageType:        "webresource"
 *   - target:          2 (modal dialog)
 *   - width / height:  60% / 70%
 *   - data:            "bffBaseUrl=<encoded>" (plus call-specific params)
 *   - title:           per-wizard label (e.g. "Create New Matter")
 *
 * ADR-012: shared library — both LegalWorkspace and SpaarkeAi consume these.
 * ADR-028: `bffBaseUrl` is a base URL only (NOT a token). The wizard Code Page
 *          authenticates via `@spaarke/auth` after it loads.
 * FR-25 / NFR-10: LegalWorkspace's WorkspaceGrid.tsx may continue using its own
 *          local handlers — this module is OPT-IN so the standalone LegalWorkspace
 *          path remains byte-identical to the pre-fix baseline.
 *
 * Frame-walking Xrm resolution:
 *   The previous SpaarkeAi `launchCodePagePopup` only checked `window.Xrm`.
 *   The widgets that worked (CreateProjectWizardWidget, FindSimilarWizardWidget)
 *   used a frame-walking resolver. We adopt the frame-walking resolver here so
 *   the launcher works regardless of which iframe layer is calling — Code Page
 *   nested under Power Apps host, PCF nested under model-driven form, or any
 *   future deeper nesting.
 *
 * @see projects/spaarke-ai-platform-unification-r3/tasks/085-wizard-launcher-reuse.poml
 */

// ---------------------------------------------------------------------------
// OOB size scale (spaarke-modal-system P7 task 090 — FR-11/FR-18). ONE source
// of truth for Xrm.Navigation.navigateTo dialog dimensions — see
// utils/adapters/oobModalSizes.ts. Do NOT reintroduce inline width/height
// percentage literals in this file.
// ---------------------------------------------------------------------------

import { OOB_MODAL_SIZES, type OobModalSize } from '../../utils/adapters/oobModalSizes';
import { cleanGuid } from '../../utils/guid';
import { getXrm } from '../../utils/xrmContext';

// ---------------------------------------------------------------------------
// Internal: Xrm.Navigation feature detection (frame-walking)
// ---------------------------------------------------------------------------

/* eslint-disable @typescript-eslint/no-explicit-any */

/**
 * Resolve the host `Xrm.Navigation` (with `navigateTo`) via the shared
 * cross-frame `getXrm()` walker. Returns `null` in non-host environments
 * (Vite dev, jsdom).
 *
 * Kept as an exported thin wrapper (NOT a second frame walk — task 081 / C-8
 * converged this module's former window/parent/top loop onto
 * `utils/xrmContext.ts` `getXrm()`) because AI.Widgets widgets import this
 * name from `@spaarke/ui-components`.
 */
export function resolveXrmNavigation(): any | null {
  const nav: any = getXrm('navigation')?.Navigation;
  return nav?.navigateTo ? nav : null;
}

/* eslint-enable @typescript-eslint/no-explicit-any */

// ---------------------------------------------------------------------------
// In-app routing seam (spaarke-ontology-platform-r1 task 112; D-26; ADR-050 as
// amended 2026-10-07, launch rule (a)).
//
// When a Spaarke React surface has mounted `InAppWizardHost` (the Console /
// SpaarkeAi does, and LegalWorkspace runs inside it), these five Create wizards
// open IN-APP, in SprkModal, instead of in a `navigateTo(webresource)` dialog
// whose white title bar is platform chrome that cannot be themed. With no host
// mounted, every launcher below keeps calling `navigateTo` exactly as before.
// Task 113 adds Summarize Files, Upload Documents, Find Similar and the Workspace
// layout wizard to the same seam.
// The ribbon scripts (`sprk_wizard_commands.js`) and the VisualHost "+" do not
// import this module: they run in other bundles (form script frames, another
// PCF), so the module-level registration below is out of their reach. On a
// model-driven form they reach it through the form-level host's published opener
// (`publishInAppWizardOpener`, spaarke-mda-darkmode-theme-r3 task 060): the host
// PCF runs in the top window and publishes the opener there, and the script reads
// `window.top[IN_APP_WIZARD_OPENER_GLOBAL]`. With no opener, or an opener that
// reports `not-handled`, they keep calling `navigateTo` (launch rule (b)); the
// code pages stay deployable for them.
// ---------------------------------------------------------------------------

/** The web resources whose launches route to a mounted in-app host (task 112 + 113 scope). */
const IN_APP_WIZARD_NAMES = [
  // Task 112: the five Create wizards (all live in this library).
  'sprk_creatematterwizard',
  'sprk_createprojectwizard',
  'sprk_createeventwizard',
  'sprk_createtodowizard',
  'sprk_createworkassignmentwizard',
  // ebilling-r1 def071: the Create Invoice wizard (lives in this library) opens in the Console too.
  'sprk_createinvoicewizard',
  // spaarke-mda-darkmode-theme-r3 task 060 (FR-20): the Create Report Card wizard (lives in this library),
  // launched from a record form through the form-level host.
  'sprk_createreportcardwizard',
  // spaarke-ip-module-r1 task 042: the Create IP Right wizard (lives in this library), launched from the IP lists, the family
  // and right forms and the Console IP section.
  'sprk_createiprightwizard',
  // spaarke-ip-module-r1, right-actions slice: the Right actions dialog of an IP right (lives in this library), launched from
  // the right's main form through the form-level host.
  'sprk_iprightactions',
  // Task 113: Summarize Files lives in this library too ...
  'sprk_summarizefileswizard',
  // ... but these three are code-page solutions (`DocumentUploadWizard`, `FindSimilarCodePage`,
  // `WorkspaceLayoutWizard`) a shared library cannot import, so the mounting app supplies their
  // renderers to `InAppWizardHost` (`renderers` prop) and the host declares which names it can open.
  'sprk_documentuploadwizard',
  'sprk_findsimilar',
  'sprk_workspacelayoutwizard',
] as const;

/** A wizard web resource the in-app host can mount. */
export type InAppWizardName = (typeof IN_APP_WIZARD_NAMES)[number];

/** `true` when `name` is one of the wizards that open in-app while a host that supports it is mounted. */
export function isInAppWizardName(name: string): name is InAppWizardName {
  return (IN_APP_WIZARD_NAMES as readonly string[]).includes(name);
}

/** One in-app launch: the wizard and the launch `data` string its code page would receive. */
export interface InAppWizardRequest {
  readonly webresourceName: InAppWizardName;
  /** The `key=value&…` launch data (e.g. `handoffId=…&bffBaseUrl=…`). */
  readonly data: string;
}

/**
 * Opens a wizard in-app; the promise resolves when it closes (the `navigateTo` promise equivalent).
 * It resolves `{ busy: true }` at once, opening nothing, when another in-app wizard is already open.
 */
export type InAppWizardOpener = (request: InAppWizardRequest) => Promise<void | { readonly busy: true }>;

/** What a host with nothing but its built-in wizards can open (the task 112 five, Invoice, Report Card, Summarize Files). */
export const DEFAULT_IN_APP_WIZARD_NAMES: readonly InAppWizardName[] = [
  'sprk_creatematterwizard',
  'sprk_createprojectwizard',
  'sprk_createeventwizard',
  'sprk_createtodowizard',
  'sprk_createworkassignmentwizard',
  'sprk_createinvoicewizard',
  'sprk_createreportcardwizard',
  'sprk_createiprightwizard',
  'sprk_iprightactions',
  'sprk_summarizefileswizard',
];

let inAppWizardOpener: InAppWizardOpener | null = null;
let inAppSupportedNames: ReadonlySet<string> = new Set();

/**
 * Register the mounted in-app host and the wizards it can open. Called by `InAppWizardHost` on
 * mount; the returned function unregisters it (only if it is still the registered one). A launch of
 * any name the host did not declare keeps using `navigateTo`, so a host that was not given a
 * renderer for a code-page wizard never swallows that launch.
 */
export function registerInAppWizardHost(
  opener: InAppWizardOpener,
  supportedNames: readonly InAppWizardName[] = DEFAULT_IN_APP_WIZARD_NAMES
): () => void {
  inAppWizardOpener = opener;
  inAppSupportedNames = new Set(supportedNames);
  return () => {
    if (inAppWizardOpener === opener) {
      inAppWizardOpener = null;
      inAppSupportedNames = new Set();
    }
  };
}

/**
 * `true` when a mounted host would open `name` in-app right now. For callers that must keep their
 * own `navigateTo` shape (a bespoke size or option) byte-identical when no host is mounted.
 */
export function canOpenInApp(name: string): boolean {
  return inAppWizardOpener !== null && isInAppWizardName(name) && inAppSupportedNames.has(name);
}

/** Open in-app when a host is mounted and supports the wizard; `null` → use `navigateTo`. */
function tryOpenInApp(webresourceName: string, data: string): Promise<void | { readonly busy: true }> | null {
  if (inAppWizardOpener === null || !isInAppWizardName(webresourceName)) return null;
  if (!inAppSupportedNames.has(webresourceName)) return null;
  return inAppWizardOpener({ webresourceName, data });
}

// ---------------------------------------------------------------------------
// Form-level hand-off (spaarke-mda-darkmode-theme-r3 task 060; FR-20; spike A answer 1)
//
// A ribbon script or another PCF cannot import the registration above (another
// bundle, another script instance). The form-level host PCF therefore publishes
// ONE opener on its own window — the model-driven top window, where the PCF runs —
// and the script reads it from `window.top`. Spike A (2026-12-03) found that a
// form-OnLoad registration does not reach the command's script instance; the
// `window.top` read did, 4 of 4 times. Same-origin, undocumented platform
// behaviour: the script must fall back to `navigateTo` whenever the opener is
// absent or reports `not-handled`.
//
// The opener carries no token and adds none to the launch data (ADR-028): the
// hosted wizards call the BFF through the host's `authenticatedFetch`.
// ---------------------------------------------------------------------------

/** The `window` property the form-level host publishes its opener on (read it from `window.top`). */
export const IN_APP_WIZARD_OPENER_GLOBAL = '__sprkInAppWizardOpener';

/**
 * How a published-opener launch ended:
 * - `closed`: the wizard opened in-app and has closed (the `navigateTo` promise equivalent);
 * - `busy`: another in-app wizard is open, so this launch opened nothing (do NOT fall back to `navigateTo`);
 * - `not-handled`: the host cannot open this launch (unknown name, no renderer, host not ready, bad data); the
 *   caller opens it with `navigateTo` as before.
 */
export type InAppWizardOpenStatus = 'closed' | 'busy' | 'not-handled';

/**
 * The opener a form-level host publishes. Version 1: `open` plus the liveness check — no token, no other member.
 * `isAlive` was added after the first cut (task 060 review round 1); an opener published without it (an older bundle) is
 * treated as alive.
 */
export interface IPublishedInAppWizardOpener {
  readonly version: 1;
  /**
   * Opens `name` in-app with the launch `data` string its code page would receive (`key=value&…`, as the
   * `navigateTo` `data` would carry it). Resolves when the wizard closes; never rejects. Reports `not-handled` when
   * the publishing host is no longer alive.
   */
  readonly open: (name: string, data: string) => Promise<InAppWizardOpenStatus>;
  /**
   * Whether the publishing host can still render a wizard (its provider element is in the document, and it has not
   * crashed). A publisher replaces an existing opener whose `isAlive()` is false; `open` reports `not-handled` for it.
   */
  readonly isAlive: () => boolean;
}

/** Launches whose data this hand-off must leave to `navigateTo`: the in-app wizard does not do what the code page does. */
const NAVIGATE_TO_ONLY: ReadonlyArray<{ name: string; param: string }> = [
  // CreateInvoiceWizard/main.tsx turns `correctionInvoiceId` into the correction flow ("Submit corrected invoice"); the
  // in-app Invoice branch has no correction mode and would open a second, new invoice.
  { name: 'sprk_createinvoicewizard', param: 'correctionInvoiceId' },
];

function needsNavigateTo(name: string, data: string): boolean {
  const rule = NAVIGATE_TO_ONLY.find(r => r.name === name);
  if (!rule) return false;
  try {
    return new URLSearchParams(data).has(rule.param);
  } catch {
    return false;
  }
}

/** The host's liveness as seen by one published opener. */
interface IOpenerLiveness {
  /** Calls the host's `isAlive`; a throw counts as dead. */
  readonly isAlive: () => boolean;
  /** True once the host unpublished itself on purpose (its control was destroyed): not a crash. */
  readonly isRetired: () => boolean;
}

/** Routes one hand-off launch through the registered in-app host (`tryOpenInApp`). */
function openForHandOff(name: string, data: string, liveness: IOpenerLiveness): Promise<InAppWizardOpenStatus> {
  if (typeof name !== 'string' || typeof data !== 'string') return Promise.resolve('not-handled');
  // A dead host (a stale instance, a crashed render tree) would accept the launch and render nothing.
  if (!liveness.isAlive()) return Promise.resolve('not-handled');
  if (needsNavigateTo(name, data)) return Promise.resolve('not-handled');
  let inApp: ReturnType<typeof tryOpenInApp>;
  try {
    inApp = tryOpenInApp(name, data);
  } catch (err) {
    // A host that throws on open opened nothing: say so, so the caller falls back instead of losing the launch.
    console.error(`[wizardLaunchers] in-app open failed for ${name}:`, err);
    return Promise.resolve('not-handled');
  }
  if (inApp === null) return Promise.resolve('not-handled');
  return inApp.then(
    opened => {
      if (opened) return 'busy';
      // The launch ended because the host died under it (a render crash, its element removed), not because the wizard
      // closed: nothing was shown, so the caller opens it with `navigateTo`. A host that was destroyed on purpose
      // (retired) ends its launch as closed.
      return !liveness.isRetired() && !liveness.isAlive() ? 'not-handled' : 'closed';
    },
    (err: unknown) => {
      console.error(`[wizardLaunchers] in-app open failed for ${name}:`, err);
      return 'closed';
    }
  );
}

function safeIsAlive(opener: Partial<IPublishedInAppWizardOpener> | undefined): boolean {
  if (!opener) return false;
  if (typeof opener.isAlive !== 'function') return true; // published by an older bundle: no liveness to ask
  try {
    return opener.isAlive() !== false;
  } catch {
    return false;
  }
}

/**
 * Publishes the in-app opener on `target` (the form-level host's own window) for ribbon scripts and VisualHost.
 * Returns the function that removes it, or `null` when `target` already carries the opener of a LIVE host (another host
 * instance published first): that instance keeps it, and the caller must not mount a second `InAppWizardHost`, whose
 * registration would replace the first one's (task 060 step 4). An opener whose `isAlive()` is false is replaced, so a
 * stale or crashed instance cannot hold the window; an idle instance calls this again when it next renders.
 *
 * @param isAlive - the publishing host's liveness, e.g. `() => providerElement.isConnected`. Default: always alive.
 */
export function publishInAppWizardOpener(
  target: Window = window,
  isAlive: () => boolean = () => true
): (() => void) | null {
  const holder = target as unknown as Record<string, Partial<IPublishedInAppWizardOpener> | undefined>;
  if (safeIsAlive(holder[IN_APP_WIZARD_OPENER_GLOBAL])) return null;
  let retired = false;
  const alive = (): boolean => {
    try {
      return isAlive();
    } catch {
      return false;
    }
  };
  const liveness: IOpenerLiveness = { isAlive: alive, isRetired: () => retired };
  const published: IPublishedInAppWizardOpener = Object.freeze({
    version: 1 as const,
    open: (name: string, data: string) => openForHandOff(name, data, liveness),
    isAlive: alive,
  });
  holder[IN_APP_WIZARD_OPENER_GLOBAL] = published;
  return () => {
    retired = true;
    if (holder[IN_APP_WIZARD_OPENER_GLOBAL] === published) delete holder[IN_APP_WIZARD_OPENER_GLOBAL];
  };
}

// ---------------------------------------------------------------------------
// Common dialog options (matches LegalWorkspace WorkspaceGrid.tsx verbatim)
// ---------------------------------------------------------------------------

const DEFAULT_TARGET = 2 as const;
// `wizard` OOB size (60% × 70%) — sourced from oobModalSizes.ts, NOT an inline
// literal (spec FR-11/FR-18). Matches the seven Get-Started wizards below.
const DEFAULT_WIDTH = OOB_MODAL_SIZES.wizard.width;
const DEFAULT_HEIGHT = OOB_MODAL_SIZES.wizard.height;

// ---------------------------------------------------------------------------
// Public types
// ---------------------------------------------------------------------------

/**
 * Common option shape for all launchers. `bffBaseUrl` is REQUIRED — the wizard
 * Code Page needs it to resolve its own MSAL-authenticated BFF calls.
 */
export interface BaseLauncherOptions {
  /**
   * Spaarke BFF base URL (e.g. `https://spe-api-dev-67e2xz.azurewebsites.net`).
   * Sourced from the caller's runtime config (`getBffBaseUrl()` in
   * LegalWorkspace or SpaarkeAi's `src/config/runtimeConfig.ts`).
   *
   * Per ADR-028 this is a base URL only, NOT a token.
   */
  bffBaseUrl: string;
}

export interface SummarizeFilesLauncherOptions extends BaseLauncherOptions {
  /** Optional preselected document IDs to summarise. */
  documentIds?: string[];
}

export interface FindSimilarLauncherOptions extends BaseLauncherOptions {
  /** Optional preselected source document. */
  documentId?: string;
  /** Optional SharePoint Embedded container ID. */
  containerId?: string;
}

export interface PlaybookIntentLauncherOptions extends BaseLauncherOptions {
  /** Playbook Library intent identifier (e.g. `email-compose`, `meeting-schedule`). */
  intent: string;
  /** Optional dialog title override. Defaults to "Playbook Library". */
  title?: string;
}

// ---------------------------------------------------------------------------
// Internal helper — fire-and-forget navigateTo with swallowed cancel/error
// ---------------------------------------------------------------------------

interface NavigateToParams {
  webresourceName: string;
  data: string;
  /** Platform dialog title. Omitted → no `title` navOption (the dialog shows none). */
  title?: string;
}

/**
 * A `navigateTo` rejection that is NOT the user closing/cancelling the dialog (Dataverse errorCode 2)
 * is a real dialog failure: log it with the surface name (never a token or payload; ADR-019) instead
 * of swallowing it. Cancels stay silent. Returns `true` for a real failure.
 */
function logNavigateFailure(webresourceName: string, err: unknown): boolean {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  if ((err as any)?.errorCode === 2) return false;
  console.error(`[wizardLaunchers] navigateTo failed for ${webresourceName}:`, err);
  return true;
}

function fireNavigateTo({ webresourceName, data, title }: NavigateToParams): void {
  // Tasks 112/113: a mounted in-app host opens the wizards it supports itself.
  if (tryOpenInApp(webresourceName, data) !== null) return;
  const nav = resolveXrmNavigation();
  if (nav === null) {
    return; // Non-host environment (Vite dev, jsdom) — silent no-op.
  }
  try {
    nav
      .navigateTo(
        {
          pageType: 'webresource',
          webresourceName,
          data,
        },
        {
          target: DEFAULT_TARGET,
          width: DEFAULT_WIDTH,
          height: DEFAULT_HEIGHT,
          ...(title !== undefined ? { title } : {}),
        }
      )
      .catch((err: unknown) => {
        // User cancel is silent; a real dialog failure is logged (not thrown: fire-and-forget).
        logNavigateFailure(webresourceName, err);
      });
  } catch {
    /* xrm getter threw — silent */
  }
}

// ---------------------------------------------------------------------------
// Public launchers — one per wizard
// ---------------------------------------------------------------------------

/**
 * Launch the Create Matter wizard (`sprk_creatematterwizard`).
 *
 * Source: WorkspaceGrid.tsx `handleOpenWizard` (lines 213–238).
 */
export function launchCreateMatterWizard(options: BaseLauncherOptions): void {
  fireNavigateTo({
    webresourceName: 'sprk_creatematterwizard',
    data: `bffBaseUrl=${encodeURIComponent(options.bffBaseUrl)}`,
    title: 'Create New Matter',
  });
}

/**
 * Launch the Create Event wizard (`sprk_createeventwizard`).
 *
 * Added by spaarkeai-assistant-enhancements-r1 task 012 — this was the one
 * Get-Started surface `wizardLaunchers.ts` did NOT hoist (matter / project /
 * summarize / find-similar / work-assignment / playbook existed; event did not,
 * per surface-launch-mechanism §3 build-verify #2). The shared `CreateEventWizard`
 * component + `src/solutions/CreateEventWizard` Code Page (web resource
 * `sprk_createeventwizard`, confirmed against its `main.tsx`) already exist; this
 * is the missing direct-click launcher, matching the sibling call shape exactly.
 *
 * The `create-task` assistant hand-off routes here with a Task-subtype preset
 * carried in the envelope (see `surfaceLaunchRegistry.ts`), NOT on the URL.
 */
export function launchCreateEventWizard(options: BaseLauncherOptions): void {
  fireNavigateTo({
    webresourceName: 'sprk_createeventwizard',
    data: `bffBaseUrl=${encodeURIComponent(options.bffBaseUrl)}`,
    title: 'Create New Event',
  });
}

/**
 * Launch the Create Project wizard (`sprk_createprojectwizard`).
 *
 * Source: WorkspaceGrid.tsx `handleOpenProjectWizard` (lines 244–269).
 */
export function launchCreateProjectWizard(options: BaseLauncherOptions): void {
  fireNavigateTo({
    webresourceName: 'sprk_createprojectwizard',
    data: `bffBaseUrl=${encodeURIComponent(options.bffBaseUrl)}`,
    title: 'Create New Project',
  });
}

/**
 * Launch the Summarize Files wizard (`sprk_summarizefileswizard`).
 *
 * Source: WorkspaceGrid.tsx `handleOpenSummarize` (lines 275–287).
 */
export function launchSummarizeFilesWizard(options: SummarizeFilesLauncherOptions): void {
  const bffParam = `bffBaseUrl=${encodeURIComponent(options.bffBaseUrl)}`;
  const data =
    options.documentIds && options.documentIds.length > 0
      ? `documentIds=${options.documentIds.join(',')}&${bffParam}`
      : bffParam;
  fireNavigateTo({
    webresourceName: 'sprk_summarizefileswizard',
    data,
    title: 'Summarize Files',
  });
}

/**
 * Launch the Find Similar Documents dialog (`sprk_findsimilar`).
 *
 * Source: WorkspaceGrid.tsx `handleOpenFindSimilar` (lines 293–304).
 *
 * NOTE: LegalWorkspace's original handler emits empty `documentId=` and
 * `containerId=` params when nothing is preselected. We replicate that shape
 * exactly so the Find Similar Code Page's data-parsing path matches the
 * proven LegalWorkspace baseline.
 */
export function launchFindSimilarWizard(options: FindSimilarLauncherOptions): void {
  const documentIdPart = options.documentId ?? '';
  const containerIdPart = options.containerId ?? '';
  const data = `documentId=${documentIdPart}&containerId=${containerIdPart}&bffBaseUrl=${encodeURIComponent(options.bffBaseUrl)}`;
  fireNavigateTo({
    webresourceName: 'sprk_findsimilar',
    data,
    title: 'Find Similar Documents',
  });
}

/**
 * Launch the Create Work Assignment wizard (`sprk_createworkassignmentwizard`).
 *
 * Source: WorkspaceGrid.tsx `handleOpenWorkAssignmentWizard` (lines 342–351).
 *
 * Supersedes the package-local `launchAssignWorkWizard` from task 045 — that
 * helper is deleted in Round 4 Fix 2 because (a) its frame-detection only
 * looked at `window.Xrm`, missing nested iframe cases, and (b) keeping two
 * launchers is exactly the parallel-implementation issue this fix removes.
 */
export function launchAssignWorkWizard(options: BaseLauncherOptions): void {
  fireNavigateTo({
    webresourceName: 'sprk_createworkassignmentwizard',
    data: `bffBaseUrl=${encodeURIComponent(options.bffBaseUrl)}`,
    title: 'Create Work Assignment',
  });
}

/**
 * Launch the Create Invoice wizard (`sprk_createinvoicewizard`) with no record context (ebilling-r1 def071).
 *
 * The Console's Quick Start "Create Invoice" card calls this. A mounted `InAppWizardHost` opens the wizard in-app (the Record
 * step then lets the user pick the record, by Dataverse lookup or from the list); with no host mounted it falls back to the same
 * `navigateTo` dialog every other launcher uses. A launch from a record (the ribbon, Visual Host) does not use this: it passes the
 * record and locks it, through the ribbon script's own `navigateTo`.
 */
export function launchCreateInvoiceWizard(options: BaseLauncherOptions): void {
  fireNavigateTo({
    webresourceName: 'sprk_createinvoicewizard',
    data: `bffBaseUrl=${encodeURIComponent(options.bffBaseUrl)}`,
    title: 'Create New Invoice',
  });
}

/**
 * Launch the Playbook Library with a specific intent
 * (`sprk_playbooklibrary?intent=<intent>`).
 *
 * Source: ActionCardHandlers.ts `openPlaybookIntent` (lines 77–94).
 *
 * Used for the `email-compose` and `meeting-schedule` Get Started cards.
 */
export function launchPlaybookIntent(options: PlaybookIntentLauncherOptions): void {
  const bffParam = `bffBaseUrl=${encodeURIComponent(options.bffBaseUrl)}`;
  const data = `intent=${options.intent}&${bffParam}`;
  fireNavigateTo({
    webresourceName: 'sprk_playbooklibrary',
    data,
    title: options.title ?? 'Playbook Library',
  });
}

// ---------------------------------------------------------------------------
// Promise-returning navigate primitives (task 012 — the hand-off return path)
// ---------------------------------------------------------------------------
//
// The fire-and-forget `fireNavigateTo` above swallows the `navigateTo` promise
// (the shipped Get-Started launchers don't need an outcome). The Assistant →
// surface hand-off (task 012) DOES need it: the `navigateTo` promise resolving
// is the "surface is done" signal (design §1 step 8 / build-verify #2), at which
// point the Assistant reads the outcome the surface wrote to sessionStorage.
// These primitives expose that promise. They REUSE the same frame-walking
// `resolveXrmNavigation` + dialog options as the fire-and-forget path — no
// parallel launch mechanism (CLAUDE.md §11).

/** Common shape of a `navigateTo` result the hand-off cares about. */
export interface NavigateToOutcome {
  /**
   * `false` when no Xrm host was reachable (Vite dev / jsdom) — the caller
   * degrades to "draft shown, nothing opened" rather than treating it as a
   * committed launch. `true` once `navigateTo` was actually invoked.
   */
  readonly launched: boolean;
  /**
   * `true` when the modal was cancelled/dismissed (the `navigateTo` promise
   * rejected). Never carries the raw rejection detail (ADR-019).
   */
  readonly cancelled?: boolean;
  /**
   * `true` (with `cancelled`) when the `navigateTo` promise rejected for a reason that is NOT the
   * user closing the dialog - a real dialog failure (also logged with the surface name). Carries no
   * rejection detail (ADR-019).
   */
  readonly failed?: boolean;
  /**
   * `true` (with `launched: false`) when an in-app host is mounted but another in-app wizard is
   * already open, so this launch opened nothing. Distinct from "no Xrm host".
   */
  readonly busy?: boolean;
  /**
   * The saved-entity reference returned by an `entityrecord` navigation when a
   * record was created/saved (OOB-form return path). Absent for web resources
   * (those return their outcome via the sessionStorage result envelope instead).
   */
  readonly savedEntityReference?: { readonly id: string; readonly entityType?: string; readonly name?: string };
}

/* eslint-disable @typescript-eslint/no-explicit-any */

/**
 * Launch a web-resource surface (a Create*Wizard Code Page) and RESOLVE when the
 * modal closes. Used by the hand-off orchestrator so it can read the surface's
 * outcome from sessionStorage after close. `data` carries the hand-off id +
 * bffBaseUrl (the payload rides sessionStorage, not the URL — design §2).
 */
export async function navigateToWebResourceSurfaceAsync(params: NavigateToParams): Promise<NavigateToOutcome> {
  // Tasks 112/113: a mounted in-app host opens the wizards it supports itself; the
  // promise resolves when the wizard closes, exactly like the `navigateTo` one.
  const inApp = tryOpenInApp(params.webresourceName, params.data);
  if (inApp !== null) {
    const opened = await inApp;
    // Another in-app wizard is open: nothing opened. Say so (callers must not report "opened").
    if (opened) return { launched: false, busy: true };
    return { launched: true };
  }
  const nav = resolveXrmNavigation();
  if (nav === null) {
    return { launched: false };
  }
  try {
    await nav.navigateTo(
      { pageType: 'webresource', webresourceName: params.webresourceName, data: params.data },
      {
        target: DEFAULT_TARGET,
        width: DEFAULT_WIDTH,
        height: DEFAULT_HEIGHT,
        ...(params.title !== undefined ? { title: params.title } : {}),
      }
    );
    return { launched: true };
  } catch (err) {
    // The outcome (if any) is in sessionStorage; a real dialog failure is logged, a cancel is silent.
    const failed = logNavigateFailure(params.webresourceName, err);
    return failed ? { launched: true, cancelled: true, failed: true } : { launched: true, cancelled: true };
  }
}

/**
 * Options for launching an OOB entity record surface in a modal (design §3 /
 * MODAL-DECISION-CRITERIA — the To Do route).
 *
 * Consolidated by smart-todo-r5 task 031 (spec FR-11 — "one code path for
 * create + open"): this is now the SOLE OOB `sprk_todo` main-form launcher,
 * serving BOTH the CREATE surface (`entityId` absent, task 030) and the OPEN
 * surface (`entityId` present, task 031). Only sizing/position/outcome-shape
 * differ per branch — see `navigateToEntityRecordSurfaceAsync` below.
 */
export interface EntityRecordSurfaceParams {
  /** Entity logical name (e.g. `sprk_todo`). */
  entityName: string;
  /**
   * Existing record ID to OPEN (present = open at the `fullCover` OOB size,
   * 100%×100%, centered — task 032 / FR-13, was `record` 85%×85% pre-032).
   * Absent = CREATE a new record at the `fullCover` OOB size (100%×100% —
   * task 032 / FR-13, was `createForm` 70%×80% pre-032). Braces are stripped
   * internally (`{...}` registry-format GUIDs are accepted).
   */
  entityId?: string;
  /**
   * Dialog title. Optional — when omitted, no `title` navOption is sent
   * (matches the pre-consolidation OPEN call sites, which never set a title;
   * the CREATE call site always supplies one).
   */
  title?: string;
  /**
   * Default field values to pre-populate the create form (thinner OOB pre-seed —
   * OOB forms accept default-value params only, design §3). Attribute-logical-name
   * keyed. Optional. Only meaningful on the CREATE branch (no current caller
   * combines this with `entityId`).
   */
  defaultValues?: Record<string, unknown>;
  /**
   * Optional parent EntityReference to pre-associate the newly-created record
   * to via Dataverse relationship attribute-mapping — the documented
   * `navigateTo`/`openForm` "create from parent" seam (MS Learn: "Designates a
   * record that provides default values based on mapped column values"). This
   * is the same mechanism a subgrid "+ New" uses to auto-set the relationship
   * lookup on the child. Set on the `pageInput` for the CREATE branch only
   * (ignored when `entityId` is present). Braces are stripped from `id`.
   *
   * NOTE (per the 2026-08-17 researcher finding): `createFromEntity` is
   * INDIRECT — it copies whatever attribute mappings exist on the parent→child
   * relationship and cannot target a named field directly, so it silently
   * pre-fills nothing when no mapping is configured. Callers that need a
   * SPECIFIC named lookup pre-populated deterministically should ALSO pass that
   * lookup via `defaultValues` using the flat three-key convention
   * (`{field}` = id, `{field}name` = name, `{field}type` = target logical
   * name). Passing both is safe and maximizes pre-fill reliability.
   */
  createFromEntity?: { entityType: string; id: string; name?: string };
  /**
   * Optional `navigateTo` `pageInput.formId` override — selects a specific
   * System Form instance instead of the entity's default-ordered main form.
   * Added by task 032 (FR-12, header-hide investigation) as the wiring seam
   * for a header-hidden modal-variant `sprk_todo` form: MS Learn confirms
   * `Xrm.Navigation.navigateTo` has NO `navigationOptions` property that
   * suppresses the form's own header/command-bar chrome (verified 2026-08-16
   * against the `ms.date: 2026-04-09` reference), so hiding it requires a
   * FORM-LEVEL change (an OnLoad handler calling
   * `formContext.ui.headerSection.setBodyVisible/setCommandBarVisible/
   * setTabNavigatorVisible(false)`) scoped to a DEDICATED form via `formId`
   * — NOT applied to the live "To Do main form" directly, because that form
   * is also opened full-page from native parent-record "To Dos" subgrids,
   * where the header must stay visible. See
   * `projects/smart-todo-r5/notes/task-032-fullcover-header.md` for the full
   * investigation + the exact form-clone recipe the orchestrator deploys.
   * Currently UNUSED by any call site (no clone form exists yet) — passing
   * it is a no-op until a real form GUID is supplied.
   */
  formId?: string;
  /**
   * Optional dialog size override (both branches). When omitted, defaults to
   * `fullCover` (100%×100%) — the pre-existing behavior every current caller
   * relied on (task 032). Pass a named size (e.g. `getOobModalSize('record')`,
   * 85%×85%) to open smaller. smart-todo-r5 UAT 2026-08-18 (item: "next size
   * down") uses `record` for the To Do surfaces, without changing the default
   * for the other generic consumers (surfaceHandoff / Communication launchers).
   */
  size?: OobModalSize;
}

/**
 * Launch an OOB entity record surface (`pageType:'entityrecord'`) in a modal —
 * CREATE mode when `params.entityId` is absent, OPEN-EXISTING mode when
 * present (`position: 1` centered on the OPEN branch only, unchanged since
 * pre-031). REUSES the same frame-walking resolver + modal-option shape for
 * both branches — the ONE `sprk_todo` OOB main-form launcher (task 031, spec
 * FR-11).
 *
 * **Sizing (task 032, spec FR-13 / F-7)**: BOTH branches use the `fullCover`
 * OOB size (100%×100%) instead of the generic `record` (85%×85%) /
 * `createForm` (70%×80%) sizes every other consumer of those constants keeps.
 * Rationale — this launcher can be invoked from WITHIN an already-modal
 * SmartTodo Code Page (LegalWorkspace's zero-selection Open path opens the
 * Code Page itself at a hardcoded 85%×85% in `todo.registration.ts`); at the
 * pre-032 sizes, the inner dialog was SMALLER than that outer modal (a
 * `record`-sized 85%×85% open roughly matches it, but the 70%×80% create was
 * visibly inset), reading as "nested" rather than "replace". `fullCover`
 * (100%×100%) always covers any possible outer frame regardless of dialog
 * nesting depth — Dataverse dialogs render relative to the TOP browsing
 * context's viewport (see `resolveXrmNavigation`'s frame-walking rationale
 * above), not the calling iframe's bounds, so 100%×100% is the same absolute
 * size whether this launcher fires from a bare embedded pane (single-modal
 * case) or from inside the Code-Page-as-modal (modal-in-modal case) — full
 * investigation + the single-modal/modal-in-modal reasoning in
 * `projects/smart-todo-r5/notes/task-032-fullcover-header.md`. This is a
 * scoped exception to the `record` "MUST NOT vary by entity" invariant
 * (`.claude/patterns/ui/record-modal-selection.md`) — CLAUDE.md §6.5 Path A,
 * cited in that notes file — limited to this ONE dedicated `sprk_todo`
 * launcher; no other `record`/`createForm` consumer changes.
 *
 * Outcome-shape parity (task 031 step 2 research — Microsoft Learn
 * `Xrm.Navigation.navigateTo` reference, "Return value" section, verified
 * 2026-08-16): "An object is passed only if the `pageType` = `entityRecord`
 * and you opened the form in CREATE mode." An existing-record OPEN always
 * resolves with NO result object on dialog close, whether the user saved or
 * cancelled — there is no `savedEntityReference` to inspect and no reliable
 * way to distinguish save-vs-cancel from the resolve value alone. So the two
 * branches populate `NavigateToOutcome` differently:
 *   - CREATE: `savedEntityReference` present on save; `cancelled: true` when
 *     the resolve carries no reference (unchanged from pre-031 behavior).
 *   - OPEN: a successful resolve (dialog closed, no error) returns a plain
 *     `{ launched: true }` — no `cancelled` flag, no `savedEntityReference`.
 *     Callers that need a post-open refresh signal (task 033) MUST refresh
 *     unconditionally on `launched: true` rather than gating on `cancelled`.
 *   - Both branches: a rejected/erroring promise still returns
 *     `{ launched: true, cancelled: true }` (dialog error, not a normal
 *     save/cancel close).
 */
export async function navigateToEntityRecordSurfaceAsync(
  params: EntityRecordSurfaceParams
): Promise<NavigateToOutcome> {
  const nav = resolveXrmNavigation();
  if (nav === null) {
    return { launched: false };
  }
  const isOpenExisting = typeof params.entityId === 'string' && params.entityId.length > 0;
  const pageInput: Record<string, unknown> = {
    pageType: 'entityrecord',
    entityName: params.entityName,
  };
  if (isOpenExisting) {
    // Strip braces per the pre-031 SmartTodoApp.tsx convention — registry
    // format `{...}` GUIDs are accepted by callers, `entityId` wants bare.
    pageInput.entityId = cleanGuid(params.entityId as string);
  }
  // OOB pre-seed: `data` on an entityrecord pageInput is a FLAT
  // attribute-name → default-value dictionary (same rules as `openForm`'s
  // `formParameters` — MS Learn "Set column values using parameters passed to
  // a form"). Lookups use the three-key convention `{field}` / `{field}name` /
  // `{field}type`; the CALLER builds that shape (see SmartTodo newTaskLauncher).
  if (params.defaultValues && Object.keys(params.defaultValues).length > 0) {
    pageInput.data = params.defaultValues;
  }
  // OOB pre-associate: `createFromEntity` is the relationship-attribute-mapping
  // "create from parent" seam (sibling of `data` on the pageInput). CREATE
  // branch only — pre-populating a parent lookup on an existing record is
  // meaningless. See `EntityRecordSurfaceParams.createFromEntity` doc comment.
  if (
    !isOpenExisting &&
    params.createFromEntity &&
    typeof params.createFromEntity.id === 'string' &&
    params.createFromEntity.id.length > 0 &&
    typeof params.createFromEntity.entityType === 'string' &&
    params.createFromEntity.entityType.length > 0
  ) {
    pageInput.createFromEntity = {
      entityType: params.createFromEntity.entityType,
      id: cleanGuid(params.createFromEntity.id),
      name: params.createFromEntity.name ?? '',
    };
  }
  // Task 032 (FR-12) header-hide seam — see `EntityRecordSurfaceParams.formId`
  // doc comment. No-op today (no caller passes it; no clone form exists yet).
  if (params.formId) {
    pageInput.formId = params.formId;
  }
  // Dialog size — `params.size` when the caller overrides (smart-todo-r5 UAT
  // 2026-08-18: To Do surfaces pass `record` 85%×85%), else the `fullCover`
  // (100%×100%) default every pre-existing caller relied on (task 032).
  const modalSize = params.size ?? OOB_MODAL_SIZES.fullCover;
  const navOptions: Record<string, unknown> = isOpenExisting
    ? {
        target: DEFAULT_TARGET,
        position: 1,
        width: modalSize.width,
        height: modalSize.height,
      }
    : {
        // OOB entity CREATE form (`pageType: 'entityrecord'`, no existing entityId).
        target: DEFAULT_TARGET,
        width: modalSize.width,
        height: modalSize.height,
      };
  if (params.title !== undefined) {
    navOptions.title = params.title;
  }
  try {
    const result: any = await nav.navigateTo(pageInput, navOptions);
    if (isOpenExisting) {
      // See outcome-shape-parity note above — an existing-record open never
      // carries savedEntityReference; a clean resolve just means "closed".
      return { launched: true };
    }
    // entityrecord CREATE resolves with `{ savedEntityReference: [{ id, entityType, name }] }`
    // when the user saved; undefined/empty when they cancelled.
    const ref = Array.isArray(result?.savedEntityReference) ? result.savedEntityReference[0] : undefined;
    if (ref?.id) {
      return {
        launched: true,
        // C-7 escalation (spaarke-ontology-platform-r1 reuse audit): deliberately
        // brace-strip ONLY, not the canonical `cleanGuid` — `launchSurface.test.ts`
        // pins case preservation here (`{TODO-42}` → `TODO-42`), because this id
        // comes from `Xrm.Navigation.navigateTo`'s `savedEntityReference` and is
        // not guaranteed to be a canonical lowercase Dataverse GUID in every path.
        savedEntityReference: { id: String(ref.id).replace(/[{}]/g, ''), entityType: ref.entityType, name: ref.name },
      };
    }
    return { launched: true, cancelled: true };
  } catch {
    return { launched: true, cancelled: true };
  }
}

/* eslint-enable @typescript-eslint/no-explicit-any */
