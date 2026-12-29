/**
 * InAppWizardHost — the ONE in-app host for the Create wizards (spaarke-ontology-platform-r1
 * task 112; D-26; ADR-050 as amended 2026-10-07, launch rule (a)).
 *
 * A Spaarke React surface (the Console / SpaarkeAi, and LegalWorkspace running inside it) mounts
 * this component once. While it is mounted, the shared launchers in `wizardLaunchers.ts`
 * (`launchCreate*Wizard`, `launchAssignWorkWizard`, `navigateToWebResourceSurfaceAsync` and so
 * `launchSurface`) open these five wizards HERE, in `SprkModal`, instead of in an
 * `Xrm.Navigation.navigateTo(webresource, { target: 2 })` dialog — whose white title bar is
 * platform chrome that cannot be themed:
 *
 *   sprk_creatematterwizard · sprk_createprojectwizard · sprk_createeventwizard ·
 *   sprk_createtodowizard · sprk_createworkassignmentwizard · sprk_summarizefileswizard
 *
 * ebilling-r1 def071 adds `sprk_createinvoicewizard` (the Console's Create Invoice card); spaarke-mda-darkmode-theme-r3
 * task 060 adds `sprk_createreportcardwizard` (launched from record forms).
 * spaarke-ip-module-r1 task 042 adds `sprk_createiprightwizard` (IP lists, family and right forms); the right-actions slice adds
 * `sprk_iprightactions` (the Right actions dialog of an IP right, from its main form).
 *
 * Task 113 (D-26) adds three more that live in code-page solutions this library cannot import
 * (`DocumentUploadWizard`, `FindSimilarCodePage`, `WorkspaceLayoutWizard`):
 *
 *   sprk_documentuploadwizard · sprk_findsimilar · sprk_workspacelayoutwizard
 *
 * The mounting app passes their `renderers`; the host registers only the names it can actually open,
 * so a launch it has no renderer for keeps using `navigateTo`.
 *
 * Without a mounted host the launchers keep calling `navigateTo` exactly as before. The ribbon
 * scripts (`sprk_wizard_commands.js`, `sprk_secure_child_ribbon.js`) and the VisualHost "+" reach
 * this code only through a form-level host's published opener (below; task 061): they offer the
 * launch to it first and call `navigateTo` when there is none or it reports `not-handled`, so the
 * wizard code pages (embedded, hideTitle) stay deployable for them (launch rule (b)).
 *
 * The wizard renders NON-embedded: `WizardShell` inside `SprkModal`, named size `wizard`, dismiss
 * `explicit` (both the shell's defaults — Escape and the backdrop do not close it), `uiScale`
 * forwarded. Each wizard gets the same Xrm adapters and props its code page `main.tsx` builds; the
 * one difference is closing: the host unmounts the wizard (`onClose`), it never calls
 * `navigationService.closeDialog()`, which clicks the platform close button of the dialog the
 * Console itself may be running in.
 *
 * Hand-off: when the launch `data` carries a `handoffId` (an Assistant `launchSurface` create), the
 * host reads the envelope, pre-seeds the wizard exactly as the code page does, and on a successful
 * create writes the committed result before closing, so `launchSurface` reads the same outcome it
 * reads after a `navigateTo` close.
 *
 * Theme: no FluentProvider of its own — the modal inherits the host's (ADR-021, light and dark).
 *
 * Form-level host (spaarke-mda-darkmode-theme-r3 task 060, FR-20): the FormWizardHost PCF mounts this component in
 * the model-driven top document and publishes the opener ribbon scripts call (`publishInAppWizardOpener`). Two things
 * differ there, both owner-scoped from spike A (2026-12-03):
 *   - Record pre-link: a launch from a record carries `entityType` / `entityId` / `recordName` in its data. Each
 *     wizard gets the association its code page `main.tsx` builds from them (`launchPrelink` below), so Event Details
 *     shows the Matter pre-selected and locked. Console launches carry no record, so nothing changes there.
 *   - Lookup side pane: the Dataverse lookup pane (`Xrm.Utility.lookupObjects`) and any platform dialog a wizard
 *     opens through `navigationService.openDialog` (Summarize Files' Playbook Library) open in the SAME document as the
 *     wizard, under the dialog backdrop. When this host runs in the top window, every lookup and dialog it hands a wizard
 *     is tracked and, while one is pending, the wizard's SprkModal yields (`SidePaneYieldContext`): non-modal, inert,
 *     layered under the pane; its values stay. In the Console (a code-page iframe) the pane opens in the parent
 *     page above the iframe, so nothing is tracked and the modal behaves as before.
 *
 * @see wizardLaunchers.ts — `registerInAppWizardHost`, the routing seam
 * @see CreateAnalysisWizardWidget — the in-app modal-mode reference (WorkspacePane hosts it)
 */

import * as React from 'react';

import { CreateMatterWizard } from '../CreateMatterWizard/CreateMatterWizard';
import { mapMatterHandoffSeed } from '../CreateMatterWizard/handoffSeedMapping';
import { CreateProjectWizard } from '../CreateProjectWizard/CreateProjectWizard';
import { mapProjectHandoffSeed } from '../CreateProjectWizard/handoffSeedMapping';
import { CreateEventWizard } from '../CreateEventWizard/CreateEventWizard';
import { mapEventHandoffSeed } from '../CreateEventWizard/handoffSeedMapping';
import TodoWizardDialog from '../CreateTodoWizard/TodoWizardDialog';
import { resolveCurrentUserContact, withTodoCreatedBroadcast } from '../CreateTodoWizard/todoWizardHostSupport';
import WorkAssignmentWizardDialog from '../CreateWorkAssignmentWizard/WorkAssignmentWizardDialog';
import { SummarizeFilesDialog } from '../SummarizeFilesWizard/SummarizeFilesDialog';
import { CreateInvoiceWizard } from '../CreateInvoiceWizard/CreateInvoiceWizard';
import { CreateReportCardWizard } from '../CreateReportCardWizard/CreateReportCardWizard';
import { CreateIpRightWizard } from '../CreateIpRightWizard/CreateIpRightWizard';
import { readIpLaunchSeed } from '../CreateIpRightWizard/ipRightRules';
import { IpRightActionsDialog } from '../IpRightActions/IpRightActionsDialog';
import { readIpRightActionsLaunch } from '../IpRightActions/ipRightActionsService';
import type { AssociationResult } from '../AssociateToStep/types';
import { SidePaneYieldContext } from '../SprkModal/sidePaneLayering';
import { isFramedWindow } from '../../utils/focusReturn';
import { launchAssociationFromParams } from '../../utils/launchAssociation';
import { parseDataParams } from '../../utils/parseDataParams';
import {
  DEFAULT_IN_APP_WIZARD_NAMES,
  registerInAppWizardHost,
  type InAppWizardName,
  type InAppWizardRequest,
} from '../WorkspaceShell/wizardLaunchers';
import { createXrmDataService } from '../../utils/adapters/xrmDataServiceAdapter';
import { createXrmNavigationService } from '../../utils/adapters/xrmNavigationServiceAdapter';
import { createXrmEmailComposeHandlers } from '../EmailComposer/createXrmEmailComposeHandlers';
import type { IEmailComposeHandlers } from '../EmailComposer/composeOnlySend';
import { withBffChildWrites } from '../../utils/adapters/bffChildWriteAdapter';
import { getXrm } from '../../utils/xrmContext';
import { cleanGuid, normalizeRecordRef } from '../../utils/guid';
import { EntityCreationService, type IUserBuCascadeDefaults } from '../../services/EntityCreationService';
import type { AuthenticatedFetchFn } from '../../utils/fetchTypes';
import type { IDataService, INavigationService } from '../../types/serviceInterfaces';
import { completeHandoff, handoffSeed, readHandoffFromUrl } from '../../services/surfaceHandoff/readHandoff';

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

/** The wizards a mounting app renders itself (they live in code-page solutions, not this library). */
export type InAppHostedWizardName = 'sprk_documentuploadwizard' | 'sprk_findsimilar' | 'sprk_workspacelayoutwizard';

/** Everything a supplied renderer needs to mount its wizard non-embedded inside the host's modal. */
export interface IInAppWizardRenderContext {
  /** The launch `data` string exactly as the wizard's `navigateTo` call would carry it. */
  readonly data: string;
  /** Close the wizard (resolves the launcher's promise). The ONLY way a hosted wizard may close. */
  readonly onClose: () => void;
  readonly authenticatedFetch: AuthenticatedFetchFn;
  readonly bffBaseUrl: string;
  readonly tenantId?: string;
  readonly uiScale?: number;
  readonly dataService: IDataService;
  readonly navigationService: INavigationService;
  /** The Assistant hand-off file refs when `data` carries a `handoffId` (else `undefined`). */
  readonly initialFileRefs?: { sessionId: string; fileIds: readonly string[]; fileNames?: readonly string[] };
}

/** Renders one hosted wizard. Called on every render of the open wizard; keep it pure. */
export type InAppWizardRenderer = (context: IInAppWizardRenderContext) => React.ReactNode;

export type InAppWizardRenderers = Partial<Record<InAppHostedWizardName, InAppWizardRenderer>>;

export interface IInAppWizardHostProps {
  /** `@spaarke/auth` authenticated fetch (ADR-028: a function, never a token). */
  authenticatedFetch: AuthenticatedFetchFn;
  /** Spaarke BFF base URL from the host's runtime config (a base URL, not a token). */
  bffBaseUrl: string;
  /** AAD tenant id, forwarded to the wizards' file-indexing step. Omitted → indexing skipped. */
  tenantId?: string;
  /** The app-shell `--sprk-ui-scale` (`useUiScale()`), forwarded to the wizard's SprkModal. */
  uiScale?: number;
  /**
   * Renderers for the wizards that live in code-page solutions (Upload Documents, Find Similar,
   * Workspace layout). The host opens a name only if it has a renderer for it; the rest keep
   * using `navigateTo`.
   */
  renderers?: InAppWizardRenderers;
}

// ---------------------------------------------------------------------------
// Xrm-host resolvers — the same user → business-unit chain the Create code pages use
// ---------------------------------------------------------------------------

async function resolveUserBuDefaults(): Promise<IUserBuCascadeDefaults> {
  // Shared cross-frame walker (task 081 / C-8).
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const xrm: any = getXrm(['webApi', 'utility']);
  if (!xrm?.WebApi?.retrieveRecord) throw new Error('Xrm.WebApi not available');
  const userId = cleanGuid(xrm.Utility.getGlobalContext().userSettings.userId);
  return EntityCreationService.resolveUserBuDefaults(xrm.WebApi, userId);
}

async function resolveSpeContainerId(): Promise<string> {
  return (await resolveUserBuDefaults()).containerId ?? '';
}

// ---------------------------------------------------------------------------
// Record pre-link (task 060 step 4.2) — the association each code page `main.tsx` builds from its launch data
// ---------------------------------------------------------------------------

interface ILaunchPrelink {
  /** Event / Report Card / Invoice (`useWizardPageBootstrap`) and Matter / Project (`launchAssociationFromParams`). */
  initialAssociation?: AssociationResult;
  lockAssociation: boolean;
  /** To Do (`CreateTodoWizard/main.tsx` `initialRegarding`): pre-filled, not locked. */
  initialRegarding?: AssociationResult;
}

const NO_PRELINK: ILaunchPrelink = { initialAssociation: undefined, lockAssociation: false };

/**
 * Parses the launch `data` exactly as the code page does (`parseDataParams` of `?data=<encoded data>`, which decodes
 * each value once), then applies that wizard's own `main.tsx` rule. Work Assignment and Summarize Files take no record from their launch.
 */
function launchPrelink(name: InAppWizardName, data: string): ILaunchPrelink {
  const params = parseDataParams(`?data=${encodeURIComponent(data)}`);
  // parseDataParams types every key as present; a launch without a record name has none.
  const recordName = (params.recordName as string | undefined) ?? '';
  switch (name) {
    case 'sprk_createeventwizard':
    case 'sprk_createreportcardwizard':
    case 'sprk_createinvoicewizard': {
      // useWizardPageBootstrap: any launch record (entityType + entityId), id normalised, locked. The launch data is
      // untrusted text, so the record is pre-linked only when both parts have the right shape; otherwise the wizard opens
      // unlinked.
      const record = normalizeRecordRef(params.entityType, params.entityId);
      if (!record) return NO_PRELINK;
      return {
        initialAssociation: { entityType: record.entityType, recordId: record.id, recordName },
        lockAssociation: true,
      };
    }
    case 'sprk_creatematterwizard':
      // CreateMatterWizard/main.tsx: only a project launch record is taken.
      return launchAssociationFromParams(params, 'sprk_project');
    case 'sprk_createprojectwizard':
      // CreateProjectWizard/main.tsx: only a matter launch record is taken.
      return launchAssociationFromParams(params, 'sprk_matter');
    case 'sprk_createtodowizard': {
      // CreateTodoWizard/main.tsx: the launch record pre-fills Regarding; the user may change it.
      const record = normalizeRecordRef(params.entityType, params.entityId);
      if (!record) return NO_PRELINK;
      return {
        ...NO_PRELINK,
        initialRegarding: { entityType: record.entityType, recordId: record.id, recordName },
      };
    }
    default:
      return NO_PRELINK;
  }
}

// ---------------------------------------------------------------------------
// Host
// ---------------------------------------------------------------------------

interface IActiveWizard {
  readonly key: number;
  readonly name: InAppWizardName;
  readonly data: string;
  /** Resolves the launcher's promise (the `navigateTo`-promise equivalent: "the modal closed"). */
  readonly settle: () => void;
}

export const InAppWizardHost: React.FC<IInAppWizardHostProps> = ({
  authenticatedFetch,
  bffBaseUrl,
  tenantId,
  uiScale,
  renderers,
}) => {
  const [active, setActive] = React.useState<IActiveWizard | null>(null);
  const activeRef = React.useRef<IActiveWizard | null>(null);
  const sequenceRef = React.useRef(0);

  // Renderers are read at render time (a ref), but the names the host can open are part of the
  // registration — so the registration is keyed by the renderer NAMES, not the object identity.
  const renderersRef = React.useRef<InAppWizardRenderers | undefined>(renderers);
  renderersRef.current = renderers;
  const rendererNamesKey = Object.keys(renderers ?? {})
    .filter(name => typeof renderers?.[name as InAppHostedWizardName] === 'function')
    .sort()
    .join(',');

  React.useEffect(() => {
    const supported: InAppWizardName[] = [
      ...DEFAULT_IN_APP_WIZARD_NAMES,
      ...(rendererNamesKey ? (rendererNamesKey.split(',') as InAppHostedWizardName[]) : []),
    ];
    const unregister = registerInAppWizardHost((request: InAppWizardRequest) => {
      // One wizard at a time: a second launch while one is open is ignored rather than replacing -
      // and losing - the open one. It resolves at once, flagged busy, so the launcher reports
      // "opened nothing" instead of "opened and closed".
      if (activeRef.current) return Promise.resolve({ busy: true as const });
      return new Promise<void>(resolve => {
        sequenceRef.current += 1;
        const next: IActiveWizard = {
          key: sequenceRef.current,
          name: request.webresourceName,
          data: request.data,
          settle: resolve,
        };
        activeRef.current = next;
        setActive(next);
      });
    }, supported);
    return () => {
      unregister();
      // Never leave a launcher awaiting a wizard that can no longer close.
      activeRef.current?.settle();
      activeRef.current = null;
      setActive(null);
    };
  }, [rendererNamesKey]);

  const close = React.useCallback(() => {
    const current = activeRef.current;
    activeRef.current = null;
    setActive(null);
    current?.settle();
  }, []);

  // Side-pane yield (task 060 step 4.1): only in the top window, where the lookup pane opens in this document under
  // the dialog backdrop. Framed (the Console's code page), the pane opens above the frame: nothing is tracked.
  const lookupPaneInThisDocument = React.useMemo(() => typeof window !== 'undefined' && !isFramedWindow(window), []);
  const [pendingLookups, setPendingLookups] = React.useState(0);
  const mountedRef = React.useRef(true);
  React.useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);
  const trackLookup = React.useCallback(
    function <A extends unknown[], R>(fn: ((...args: A) => Promise<R>) | undefined) {
      if (!fn || !lookupPaneInThisDocument) return fn;
      return async (...args: A): Promise<R> => {
        setPendingLookups(n => n + 1);
        try {
          return await fn(...args);
        } finally {
          if (mountedRef.current) setPendingLookups(n => Math.max(0, n - 1));
        }
      };
    },
    [lookupPaneInThisDocument]
  );

  // Services, built once per host — the adapters the code pages build (createXrm*), resolved
  // lazily against the cross-frame Xrm at call time.
  const dataService = React.useMemo(() => createXrmDataService(), []);
  const navigationService = React.useMemo(() => {
    const base = createXrmNavigationService();
    // `openDialog` is tracked too: Summarize Files' "Work on Analysis" step opens the Playbook Library with it
    // (`navigateTo`, target 2), a platform dialog in this same document that would sit under the wizard's backdrop.
    const openLookup = trackLookup(base.openLookup) ?? base.openLookup;
    const openDialog = trackLookup(base.openDialog) ?? base.openDialog;
    return openLookup !== base.openLookup || openDialog !== base.openDialog
      ? { ...base, openLookup, openDialog }
      : base;
  }, [trackLookup]);
  // The wizards' Send Email step (task 182, D-219): recipient pane, record lookup, upload, templates, AI draft.
  const emailComposeHandlers = React.useMemo<IEmailComposeHandlers>(() => {
    const handlers = createXrmEmailComposeHandlers({ authenticatedFetch, bffBaseUrl: bffBaseUrl || undefined });
    if (!lookupPaneInThisDocument) return handlers;
    return {
      ...handlers,
      onLookupRecipients: trackLookup(handlers.onLookupRecipients),
      onLookupRecord: trackLookup(handlers.onLookupRecord),
    };
  }, [authenticatedFetch, bffBaseUrl, lookupPaneInThisDocument, trackLookup]);
  // The To Do code page's data service: child writes through the BFF (UAC-r2 G5), and a successful
  // sprk_todo create broadcasts `sprk_todo:created` so the To Do widget refetches (todo.registration).
  const todoDataService = React.useMemo(
    () =>
      withTodoCreatedBroadcast(withBffChildWrites(createXrmDataService(), authenticatedFetch, bffBaseUrl || undefined)),
    [authenticatedFetch, bffBaseUrl]
  );

  if (!active) return null;

  return (
    <SidePaneYieldContext.Provider value={pendingLookups > 0}>
      <InAppWizard
        key={active.key}
        active={active}
        onClose={close}
        authenticatedFetch={authenticatedFetch}
        bffBaseUrl={bffBaseUrl}
        tenantId={tenantId}
        uiScale={uiScale}
        renderers={renderersRef.current}
        dataService={dataService}
        todoDataService={todoDataService}
        navigationService={navigationService}
        emailComposeHandlers={emailComposeHandlers}
      />
    </SidePaneYieldContext.Provider>
  );
};

// ---------------------------------------------------------------------------
// One open wizard (keyed per launch, so every open starts from a fresh state)
// ---------------------------------------------------------------------------

interface IInAppWizardProps extends IInAppWizardHostProps {
  active: IActiveWizard;
  onClose: () => void;
  dataService: ReturnType<typeof createXrmDataService>;
  todoDataService: ReturnType<typeof createXrmDataService>;
  navigationService: ReturnType<typeof createXrmNavigationService>;
  emailComposeHandlers: IEmailComposeHandlers;
}

const InAppWizard: React.FC<IInAppWizardProps> = ({
  active,
  onClose,
  authenticatedFetch,
  bffBaseUrl,
  tenantId,
  uiScale,
  renderers,
  dataService,
  todoDataService,
  navigationService,
  emailComposeHandlers,
}) => {
  // The launch `data` is the same `key=value&…` string the code page would receive on its URL.
  const handoff = React.useMemo(() => readHandoffFromUrl(`?${active.data}`), [active.data]);
  const seed = React.useMemo(() => handoffSeed(handoff), [handoff]);
  const initialFileRefs = React.useMemo(
    () =>
      seed?.sessionId && seed.fileIds.length > 0
        ? { sessionId: seed.sessionId, fileIds: seed.fileIds, fileNames: seed.fileNames }
        : undefined,
    [seed]
  );
  const matterValues = React.useMemo(() => mapMatterHandoffSeed(seed), [seed]);
  const projectValues = React.useMemo(() => mapProjectHandoffSeed(seed), [seed]);
  const eventValues = React.useMemo(() => mapEventHandoffSeed(seed), [seed]);
  // A launch from a record (the form-level host, task 060) pre-links it as the wizard's code page does.
  const prelink = React.useMemo(() => launchPrelink(active.name, active.data), [active.name, active.data]);
  // IP create wizard (spaarke-ip-module-r1 task 042): a launch may preset the type, family, parent and matter. The data is
  // untrusted text; `readIpLaunchSeed` keeps only well-formed values.
  const ipLaunchSeed = React.useMemo(
    () =>
      active.name === 'sprk_createiprightwizard'
        ? readIpLaunchSeed(parseDataParams(`?data=${encodeURIComponent(active.data)}`))
        : undefined,
    [active.name, active.data]
  );
  // Right actions (spaarke-ip-module-r1, right-actions slice): the right the launch names; '' when it names none (the dialog says so).
  const ipRightActionsId = React.useMemo(
    () =>
      active.name === 'sprk_iprightactions'
        ? readIpRightActionsLaunch(parseDataParams(`?data=${encodeURIComponent(active.data)}`))
        : '',
    [active.name, active.data]
  );

  // A successful create writes the committed hand-off result (honest ack), then closes. Cancel
  // closes without writing — `launchSurface` infers cancellation from the absent result.
  const onComplete = React.useCallback(
    (recordId?: string) => {
      if (handoff?.handoffId) completeHandoff(handoff.handoffId, recordId);
      onClose();
    },
    [handoff, onClose]
  );

  // To Do: default "Assigned To" to the current user's contact, as the code page does.
  const [defaultAssignedTo, setDefaultAssignedTo] = React.useState<
    { contactId: string; contactName?: string } | undefined
  >(undefined);
  React.useEffect(() => {
    if (active.name !== 'sprk_createtodowizard') return undefined;
    let cancelled = false;
    void resolveCurrentUserContact(todoDataService).then(contact => {
      if (!cancelled && contact) setDefaultAssignedTo(contact);
    });
    return () => {
      cancelled = true;
    };
  }, [active.name, todoDataService]);

  const common = { open: true, embedded: false, uiScale, onClose, navigationService, bffBaseUrl, emailComposeHandlers };
  // CreateProjectWizard / CreateEventWizard / SummarizeFilesDialog type the prop as `typeof fetch`; the `@spaarke/auth`
  // function their code pages pass is the same `(url, init)` shape (string URLs only).
  const fetchForFetchTyped = authenticatedFetch as typeof fetch;

  switch (active.name) {
    case 'sprk_creatematterwizard':
      return (
        <CreateMatterWizard
          {...common}
          authenticatedFetch={authenticatedFetch}
          dataService={dataService}
          onComplete={onComplete}
          resolveSpeContainerId={resolveSpeContainerId}
          tenantId={tenantId}
          initialFormValues={matterValues}
          initialAssociation={prelink.initialAssociation}
          lockAssociation={prelink.lockAssociation}
          initialFileRefs={initialFileRefs}
        />
      );
    case 'sprk_createprojectwizard':
      return (
        <CreateProjectWizard
          {...common}
          authenticatedFetch={fetchForFetchTyped}
          dataService={dataService}
          onComplete={onComplete}
          resolveSpeContainerId={resolveSpeContainerId}
          tenantId={tenantId}
          initialFormValues={projectValues}
          initialAssociation={prelink.initialAssociation}
          lockAssociation={prelink.lockAssociation}
          initialFileRefs={initialFileRefs}
        />
      );
    case 'sprk_createeventwizard':
      return (
        <CreateEventWizard
          {...common}
          authenticatedFetch={fetchForFetchTyped}
          dataService={dataService}
          onComplete={onComplete}
          resolveSpeContainerId={resolveSpeContainerId}
          tenantId={tenantId}
          initialFormValues={eventValues}
          initialAssociation={prelink.initialAssociation}
          lockAssociation={prelink.lockAssociation}
          initialFileRefs={initialFileRefs}
        />
      );
    case 'sprk_createtodowizard':
      return (
        <TodoWizardDialog
          {...common}
          authenticatedFetch={authenticatedFetch}
          dataService={todoDataService}
          resolveSpeContainerId={resolveSpeContainerId}
          defaultAssignedTo={defaultAssignedTo}
          initialRegarding={prelink.initialRegarding}
        />
      );
    case 'sprk_createworkassignmentwizard':
      return (
        <WorkAssignmentWizardDialog
          {...common}
          authenticatedFetch={authenticatedFetch}
          dataService={dataService}
          // #1420: a successful create writes the committed hand-off result (the new record id) and
          // closes, so `launchSurface` resolves committed and Quick Start's `onRecordCreated` fires.
          onComplete={onComplete}
          resolveSpeContainerId={resolveSpeContainerId}
          tenantId={tenantId}
          initialFileRefs={initialFileRefs}
        />
      );
    case 'sprk_createinvoicewizard':
      // ebilling-r1 def071: the Console's "Create Invoice" card. A Console launch carries no record context, so the
      // Record step lets the user choose the record: by Dataverse lookup (the host's navigation service) with the list as the
      // fallback. A launch from a record (the form-level host, task 060) passes and locks it, as the code page does.
      // The wizard writes no Dataverse record itself, so it has no hand-off result to write and cancels like Summarize Files.
      return (
        <CreateInvoiceWizard
          open
          embedded={false}
          uiScale={uiScale}
          onClose={onClose}
          authenticatedFetch={fetchForFetchTyped}
          bffBaseUrl={bffBaseUrl}
          dataService={dataService}
          // Only a frame that can open `Xrm.Utility.lookupObjects` gets the lookup; otherwise the Record step is the list alone.
          navigationService={getXrm('lookupObjects')?.Utility?.lookupObjects ? navigationService : undefined}
          initialAssociation={prelink.initialAssociation}
          lockAssociation={prelink.lockAssociation}
        />
      );
    case 'sprk_createreportcardwizard':
      // spaarke-mda-darkmode-theme-r3 task 060 (FR-20): built as `CreateReportCardWizard/main.tsx` builds it, non-embedded.
      // Like Invoice it takes no `onComplete` (the code page has none), so a hand-off launch reads back as cancelled.
      return (
        <CreateReportCardWizard
          open
          embedded={false}
          uiScale={uiScale}
          onClose={onClose}
          dataService={dataService}
          navigationService={navigationService}
          emailComposeHandlers={emailComposeHandlers}
          authenticatedFetch={fetchForFetchTyped}
          bffBaseUrl={bffBaseUrl}
          initialAssociation={prelink.initialAssociation}
          lockAssociation={prelink.lockAssociation}
        />
      );
    case 'sprk_createiprightwizard':
      // spaarke-ip-module-r1 task 042: built as `CreateIpRightWizard/main.tsx` builds it, non-embedded. Like Report Card it has
      // no `onComplete` (nothing to hand off); the caller refreshes its grid when the launcher's promise resolves.
      return (
        <CreateIpRightWizard
          open
          embedded={false}
          uiScale={uiScale}
          onClose={onClose}
          dataService={dataService}
          navigationService={navigationService}
          authenticatedFetch={authenticatedFetch}
          bffBaseUrl={bffBaseUrl}
          seed={ipLaunchSeed}
        />
      );
    case 'sprk_iprightactions':
      // spaarke-ip-module-r1, right-actions slice: built as `IpRightActions/main.tsx` builds it, non-embedded (FormModal, the
      // SprkModal light-edit preset). No hand-off; the launcher refreshes the form when the promise resolves.
      return (
        <IpRightActionsDialog
          open
          embedded={false}
          uiScale={uiScale}
          onClose={onClose}
          rightId={ipRightActionsId}
          dataService={dataService}
          authenticatedFetch={authenticatedFetch}
          bffBaseUrl={bffBaseUrl}
        />
      );
    case 'sprk_summarizefileswizard':
      // Parity with the code page (`SummarizeFilesWizard/main.tsx`): it writes no hand-off result
      // (the wizard commits no single record), so a hand-off launch reads back as cancelled there too.
      return (
        <SummarizeFilesDialog
          {...common}
          authenticatedFetch={fetchForFetchTyped}
          dataService={dataService}
          initialFileRefs={initialFileRefs}
        />
      );
    case 'sprk_documentuploadwizard':
    case 'sprk_findsimilar':
    case 'sprk_workspacelayoutwizard': {
      // Supplied by the mounting app (these wizards live in code-page solutions). The registration
      // only declares names that have a renderer, so a missing one is a defensive no-op.
      const render = renderers?.[active.name];
      if (!render) return null;
      return (
        <>
          {render({
            data: active.data,
            onClose,
            authenticatedFetch,
            bffBaseUrl,
            tenantId,
            uiScale,
            dataService,
            navigationService,
            initialFileRefs,
          })}
        </>
      );
    }
    default: {
      const exhaustive: never = active.name;
      void exhaustive;
      return null;
    }
  }
};

export default InAppWizardHost;
