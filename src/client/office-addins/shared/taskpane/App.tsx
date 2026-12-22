import React, { Suspense, lazy, useEffect, useMemo, useRef, useState, useCallback } from 'react';
import {
  Button,
  FluentProvider,
  Spinner,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { authService } from '@shared/services';
import type { IHostAdapter, IHostContext } from '@shared/adapters';
import { useTheme } from './hooks/useTheme';
import { useLinkedTodosForCommunication } from './hooks';
import { useAnnounce } from './hooks/useAnnounce';
import { TaskPaneShell, type NavigationTab, type HostType } from './components/TaskPaneShell';
import { getAvailableTabs } from './components/TaskPaneNavigation';
import { LinkedTodosBanner } from './components/LinkedTodosBanner';
import { SaveView } from './components/views/SaveView';
import { DEFAULT_SAVED_DOCUMENT_PANE_STATE, type SavedDocumentPaneState } from './components/SaveFlow';
import { ShareView } from './components/views/ShareView';
import { StatusView } from './components/views/StatusView';
import { SignInView } from './components/views/SignInView';
import { CreateTodoView } from './components/views/CreateTodoView';
import { InvoiceView } from './components/views/InvoiceView';
import {
  addFirmToRecord,
  createInvoiceSubmitHandler,
  createPreviousSubmissionFollower,
  createPreviousSubmissionLoader,
  hostAdapterInvoiceEmailSource,
  listLawFirms,
  loadCorrectionPrefill,
  loadInvoiceFirms,
} from './services/invoiceSubmissionService';
import {
  invoiceFiledRecord,
  type InvoiceSubmissionTarget,
  type ListLawFirmsArgs,
} from './services/invoiceSubmissionSeam';
import type { InitialAction } from './initialAction';
import { FindView, type FindItemNoun } from './components/views/FindView';
import type {
  SavedTodoContext,
  CreateTodoInput,
  CreateTodoResult,
  ContactOption,
} from './components/views/CreateTodoView';
import type { EntitySearchResult } from './hooks/useEntitySearch';
import {
  resolveDocumentIdentity,
  applyDocumentIdentityOutcome,
  applyFiledRecord,
  type ResolvedRelatedRecord,
  applyStampPrecedence,
  completeStampIdentity,
  resolveEmailIdentity,
  EMAIL_LOOKUP_FAILED,
  identityOfSavedDocument,
  type DocumentIdentityContext,
  type DocumentIdentityOutcome,
  type DocumentIdentityState,
  type EmailLookupResult,
} from './services/documentIdentityService';
import {
  prepareSendEmail,
  resolveSendEmailAffordance,
  type SendEmailRelatedRecordInput,
} from './services/sendEmailService';
import { fileNameFromWebUrl } from './services/quickSaveHelpers';
import type { SavedAttachmentCounts, SavedAttachmentFile } from './services/savedEmailAttachments';
import { canOpenSpaarkeRecords } from './services/openRecordLauncher';
import { cleanGuid } from '@spaarke/ui-components/guid';
import { describeFetchFailure, describeStartupFailure, type StartupFailure } from './utils/errorMessages';
import { authenticatedJsonFetch } from '@shared/services/authenticatedJsonFetch';

/**
 * #1571: the pane's own BFF calls retry once on 401 through the auth service, like every other call. A 401 that
 * survives the retry means the session cannot be renewed silently, and the only interactive sign-in is the Sign in
 * click: the pane shows the sign-in prompt with this text, never a server error.
 */
const SIGN_IN_EXPIRED_MESSAGE = 'Your Spaarke sign-in has expired. Sign in again to continue.';

/** #1571 review F3: a contact search that failed (not "no contacts match"). */
const CONTACT_SEARCH_FAILED_MESSAGE = 'Could not search contacts.';

/** A failed contact search; its message is what the picker shows. */
class ContactSearchError extends Error {}

/**
 * The single-retry-on-401 config for the pane's own calls: re-acquire silently. `authenticatedJsonFetch` clears the
 * token cache first, which makes the re-acquire ask Entra for a new token (#1571 review F1).
 */
const paneRetry = {
  getRetryToken: async () => (await authService.getAccessToken()) ?? '',
};

// Loaded on first open of the Email tab, never at startup: the view carries the shared compose engine and its
// rich-text editor, which Outlook (no Email tab) and Word with the tab held off would otherwise download and parse
// for nothing.
// Task 113: the dev-only sign-in Diagnostics view, loaded only when opened (and compiled in only when the build
// flag is on — the `DIAGNOSTICS_ENABLED` check below is a build-time constant).
const DiagnosticsView = lazy(() =>
  import('./components/views/DiagnosticsView').then(module => ({ default: module.DiagnosticsView }))
);
const DIAGNOSTICS_ENABLED = process.env.ADDIN_DIAGNOSTICS_ENABLED === 'true';

/** The Office host/platform/version for the Diagnostics view, or "unknown" outside Office. Never throws. */
function describeOfficeHostSafe(): string {
  try {
    const d = Office.context.diagnostics;
    return [d.host, d.platform, d.version].filter(Boolean).join(' · ') || 'unknown';
  } catch {
    return 'unknown';
  }
}

const EmailView = lazy(() => import('./components/views/EmailView').then(module => ({ default: module.EmailView })));

/**
 * Logical → friendly regarding type (the BFF expects "Matter"/"Project"/"Invoice"). The saved context may
 * carry either the friendly type or the Dataverse logical name depending on the Save-flow wiring; normalize
 * defensively so both work. Module-scoped (pure) so the identity-resolution callback can depend on it
 * without re-creating itself every render.
 */
function toFriendlyRegardingType(entity: string): string {
  const map: Record<string, string> = { sprk_matter: 'Matter', sprk_project: 'Project', sprk_invoice: 'Invoice' };
  return map[entity] ?? entity;
}

/**
 * Builds the `relatedRecord` half of an email from `savedContext` — shared by the Outlook-native path
 * (`handleSendEmail`, task 036) and Word's Email tab (`EmailView`, task 096) so the label-building rule
 * (`regardingEntity`'s FRIENDLY type, e.g. "Matter", over the Dataverse logical name) has exactly one definition.
 */
function buildSendEmailRelatedRecordInput(
  savedContext: AppSavedContext | undefined
): SendEmailRelatedRecordInput | null {
  return savedContext?.relatedRecord
    ? {
        entityType: savedContext.relatedRecord.entityType,
        id: savedContext.relatedRecord.id,
        // `regardingEntity` is the FRIENDLY type ("Matter") set alongside `relatedRecord` by both
        // producers (documentIdentityService's applyDocumentIdentityOutcome and handleSaved below) —
        // reused here so the email link label reads "Matter: ..." rather than "sprk_matter: ...".
        typeLabel: savedContext.regardingEntity ?? null,
        displayName: savedContext.relatedRecord.displayName ?? savedContext.relatedRecord.name,
        number: savedContext.relatedRecord.number ?? null,
      }
    : null;
}

/**
 * `App.savedContext`'s actual shape (spaarkeai-word-add-in-r1 FR-01 / task 013). Extends the
 * Create-To-Do "filed to" shape (`SavedTodoContext`, still populated by `SaveView.onSaved`) with
 * the resolved document identity from task 012's resolver (`DocumentIdentityContext`) — the SAME
 * state, not a parallel store (task 013 step 6). `Partial<SavedTodoContext>` is deliberate: a
 * resolved Word document may have no related record at all (unassociated), in which case only the
 * document fields are known and the Create-To-Do "regarding" fields stay unset.
 */
type AppSavedContext = Partial<SavedTodoContext> & DocumentIdentityContext;

/**
 * Main App shell for Office Add-in taskpane.
 *
 * Uses Fluent UI v9 exclusively per ADR-021.
 * Supports dark mode based on Office theme detection and user preference.
 * Features:
 * - NAA authentication with fallback
 * - Host-specific adapters (Outlook/Word)
 * - Tab-based navigation
 * - Responsive layout
 * - Error boundary
 * - Loading skeleton
 */

const useStyles = makeStyles({
  loadingContainer: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    height: '100%',
    width: '100%',
    backgroundColor: tokens.colorNeutralBackground1,
  },
  sendEmailRow: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
    marginBottom: tokens.spacingVerticalS,
  },
  signInBanner: {
    marginBottom: tokens.spacingVerticalS,
  },
  startupFailure: {
    padding: tokens.spacingVerticalM,
  },
});

export interface AppProps {
  /** Host adapter for Outlook/Word operations */
  hostAdapter: IHostAdapter;
  /** Title displayed in header (optional, derived from host if not provided) */
  title?: string;
  /** Initial navigation tab */
  initialTab?: NavigationTab;
  /** Application version */
  version?: string;
  /** Build date string */
  buildDate?: string;
  /** Whether to show error details (development mode) */
  showErrorDetails?: boolean;
  /**
   * `sprk_communicationid` of the saved Spaarke communication record for the
   * current email, when known. When provided AND the host is Outlook, the
   * LinkedTodosBanner queries the BFF for linked sprk_todo records and renders
   * a pinned indicator (FR-28 / A-1).
   *
   * Source: task 070 (Outlook ribbon "Create To Do") is responsible for
   * wiring email → communication lookup and threading the resulting id into
   * this prop. When task 070 hasn't run yet (or the email is not saved to
   * Spaarke), leave this undefined — the banner stays hidden.
   */
  communicationId?: string;
  /**
   * Optional callback when the user clicks "View list" on the LinkedTodosBanner.
   * Host-supplied so the URL (SmartTodo Code Page filtered by communicationId)
   * stays config-driven — keeps `LinkedTodosBanner` free of hardcoded org URLs.
   */
  onViewLinkedTodos?: (communicationId: string) => void;
  /**
   * The record this email is filed to (from the Save flow) — seeds the inline
   * "Create To Do" tool's regarding + communication. In production this is set when
   * the SaveView completes (wiring pending); the browser test harness passes a demo
   * value so the Create To Do form is fully interactive without a real save.
   */
  initialSavedContext?: SavedTodoContext;
  /**
   * Initial action discriminator read from the host's URL / launch context.
   * 'createTodo' (from the ribbon `?action=createTodo` deep-link) selects the
   * Create To Do tab on open. 'submitInvoice' (task 133, the Outlook ribbon's
   * `?action=submitInvoice`) opens the Invoice tab. Package 1.1.4 removed both ribbon
   * buttons (owner UAT 2026-11-03); these stay for a cached older manifest.
   * Default: undefined → the default `initialTab`.
   */
  initialAction?: InitialAction;
}

export const App: React.FC<AppProps> = ({
  hostAdapter,
  title,
  initialTab = 'save',
  version = '1.0.1',
  buildDate,
  showErrorDetails = process.env.NODE_ENV === 'development',
  communicationId,
  onViewLinkedTodos,
  initialSavedContext,
  initialAction,
}) => {
  const styles = useStyles();

  // Theme management - combines Office detection with user preference
  const { theme, preference, setPreference } = useTheme();

  // State
  const [isInitializing, setIsInitializing] = useState(true);
  const [error, setError] = useState<string | null>(null);
  // Task 139: why the pane could not start (host adapter failure, no email selected). Its own state — a start-up
  // failure is not a sign-in failure, so it is never handed to the Sign in screen.
  const [startupFailure, setStartupFailure] = useState<StartupFailure | null>(null);
  const [isAuthenticated, setIsAuthenticated] = useState(false);
  // #1571 review F2/F1: the session ended mid-use. The sign-in prompt shows as a banner ABOVE the signed-in tabs,
  // which stay mounted, so a half-filled To Do (#2607) or Save survives the sign-in.
  const [signInRequired, setSignInRequired] = useState(false);
  // #1571 review F2: a Sign in click is in progress (the button is disabled; a second click does nothing).
  const [isSigningIn, setIsSigningIn] = useState(false);
  const [, setHostContext] = useState<IHostContext | null>(null);
  // Task 133: true while the Invoice view runs a submission or shows a result that carries a tracking number. The tab
  // bar is hidden then, so a tab press cannot unmount the view and lose either. Only the Invoice tab sets it.
  const [invoiceBusy, setInvoiceBusy] = useState(false);
  const [currentTab, setCurrentTab] = useState<NavigationTab>(
    initialAction === 'createTodo' ? 'createTodo' : initialAction === 'submitInvoice' ? 'invoice' : initialTab
  );

  // The record this email is filed to — drives the inline "Create To Do" tool. Seeded from
  // initialSavedContext (browser-test demo) and set live when a real save completes (§C — the
  // SaveView's onSaved hands us the selected "Related to" record). Also carries the FR-01 resolved
  // document identity (task 013) — see AppSavedContext.
  const [savedContext, setSavedContext] = useState<AppSavedContext | undefined>(initialSavedContext);

  // §C — a successful save makes the email "filed to" the selected record; seed the Create To Do
  // regarding from it so the To Do tab goes live (no more "file this email first" prompt). Merges
  // into the existing savedContext (rather than replacing it) so a document identity already
  // resolved by task 013 for this pane session survives an explicit Save.
  const handleSaved = useCallback((entity: EntitySearchResult) => {
    setSavedContext(prev => ({
      ...prev,
      regardingEntity: entity.entityType,
      regardingRecordId: entity.id,
      ...(entity.name ? { regardingName: entity.name } : {}),
      // task 036 / FR-15: Send Email's record link needs the Dataverse LOGICAL name (`entity.logicalName`,
      // e.g. `sprk_matter`) — `regardingEntity` above is the FRIENDLY type ("Matter") and cannot build a
      // `main.aspx?etn=...` URL. `relatedRecord` is the same field task 013's document-identity resolver
      // already populates for a resolved Word document (`ResolvedRelatedRecord`); populating it here too
      // makes it the single source Send Email reads regardless of which path (URL resolution vs an
      // explicit Save) produced the association, on either host.
      relatedRecord: {
        entityType: entity.logicalName,
        id: cleanGuid(entity.id),
        name: entity.name,
        displayName: entity.name,
        number: null,
      },
    }));
  }, []);

  // Guards the FR-01 document-identity resolution (below) to run at most once per pane session —
  // "do not resolve on every render" (task 013 step 6). A user-initiated retry bypasses it on purpose.
  const identityResolutionAttempted = useRef(false);

  // FR-11 (task 024): the open document's identity as the Save tab consumes it. Seeded 'checking' for a
  // host that CAN resolve identity, so Save can never be pressed in the window before resolution starts —
  // a create in that window could mint a duplicate record. `undefined` = identity does not apply (or, for an
  // email, the lookup found nothing / failed — the ordinary save form).
  // Task 120: an Outlook email in read mode (`canResolveEmailIdentity`) is looked up too, so the pane can say it is
  // already saved; it is seeded 'checking' for the same reason (the Save tab shows the brief "checking" line).
  // Task 143: for an email NOT saved as an .eml, the names of its attachments saved on their own (from the email lookup's
  // `not_saved` answer). Undefined = nothing can be said: no saved/unsaved marks in the first save (task 141's rule).
  const [unsavedEmailSavedAttachmentNames, setUnsavedEmailSavedAttachmentNames] = useState<string[] | undefined>(
    undefined
  );
  // Task 145: the per-name counts of those attachments (two same-name attachments are told apart by count). Undefined = the
  // server sent none: the marks stay by name.
  const [unsavedEmailSavedAttachmentCounts, setUnsavedEmailSavedAttachmentCounts] = useState<
    SavedAttachmentCounts | undefined
  >(undefined);
  // Task 157c: those attachments with their sizes (S17), and the C-only answer (the email's Communication exists and is
  // filed, no readable .eml — 157a). Both only for an email NOT saved as an .eml; cleared with the names.
  const [unsavedEmailSavedAttachmentFiles, setUnsavedEmailSavedAttachmentFiles] = useState<
    SavedAttachmentFile[] | undefined
  >(undefined);
  const [unsavedEmailCommunication, setUnsavedEmailCommunication] = useState<
    { communicationId: string; record: ResolvedRelatedRecord } | undefined
  >(undefined);
  const [documentIdentity, setDocumentIdentity] = useState<DocumentIdentityState | undefined>(() => {
    try {
      const capabilities = hostAdapter.getCapabilities();
      return capabilities.canGetDocumentUrl || capabilities.canResolveEmailIdentity ? 'checking' : undefined;
    } catch {
      return undefined;
    }
  });
  // Monotonic attempt counter: a resolution result is applied only if no newer attempt has started.
  const identityAttemptRef = useRef(0);

  // Task 164: the last saved-email identity the pane knew, and the email (RFC Message-ID) it belongs to, so a failed
  // re-check does not turn a known saved email back into an unsaved one. Never applied to another Message-ID.
  const identityEmailRef = useRef<string | undefined>(undefined);
  const knownEmailIdentityRef = useRef<
    { messageId: string; identity: Extract<DocumentIdentityOutcome, { kind: 'resolved' }> } | undefined
  >(undefined);
  // Whatever set the identity (the lookup, the read after a save, "File to record"). Word never sets the email ref.
  useEffect(() => {
    const messageId = identityEmailRef.current;
    if (messageId && typeof documentIdentity === 'object' && documentIdentity.kind === 'resolved') {
      knownEmailIdentityRef.current = { messageId, identity: documentIdentity };
    }
  }, [documentIdentity]);

  // Task 094 (owner, 2026-10-04: "yes save should survive tab switch"): the Save tab's saved-state
  // bundle, lifted here so switching to To Do/Find and back does not remount it away. `SaveView`/
  // `SaveFlow` own reading and updating it; `App` only holds the value across the tab switch.
  const [saveFlowState, setSaveFlowState] = useState<SavedDocumentPaneState>(DEFAULT_SAVED_DOCUMENT_PANE_STATE);

  // Connection status
  const [connectionStatus, setConnectionStatus] = useState<'connected' | 'disconnected' | 'connecting'>('connecting');

  // Initialize the application
  const initializeApp = useCallback(async () => {
    try {
      setIsInitializing(true);
      setError(null);
      setStartupFailure(null);
      setConnectionStatus('connecting');

      // Task 139: the sign-in state does not depend on the item. Read it first, so a failure reading the item can
      // never turn a signed-in user into the Sign in screen. It is applied below, at the point it always was.
      const authenticated = authService.isAuthenticated();

      // Initialize host adapter (may already be initialized in index.tsx)
      if (!hostAdapter.isInitialized()) {
        await hostAdapter.initialize();
      }

      // Build host context from new adapter methods. Task 139 (review F2): these reads only feed `hostContext`, so
      // their failure is not a reason to refuse to start (a new unsaved compose draft has no item id; an older
      // client has no getItemIdAsync). The one exception is NO_ITEM_SELECTED: with no email there is nothing to
      // work on, and the pane says so with Retry.
      let itemId = '';
      let subject = '';
      try {
        itemId = await hostAdapter.getItemId();
        subject = await hostAdapter.getSubject();
      } catch (itemError) {
        if ((itemError as { code?: unknown } | null | undefined)?.code === 'NO_ITEM_SELECTED') {
          throw itemError;
        }
        console.warn('[Spaarke] Could not read the item id / subject at start-up; continuing', itemError);
      }
      const itemType = hostAdapter.getItemType();

      const context: IHostContext = {
        itemId,
        itemType,
        displayName: subject || 'No Subject',
        metadata: {
          hostType: hostAdapter.getHostType(),
        },
      };
      setHostContext(context);

      // Authentication status (read before the item, above)
      setIsAuthenticated(authenticated);
      setConnectionStatus('connected');

      setIsInitializing(false);
    } catch (err) {
      // Task 139: keep the failure's own text (adapter errors are plain `{ code, message }` objects, not `Error`s)
      // and keep the sign-in state true to the session, whatever failed. The failure view offers Retry.
      setStartupFailure(describeStartupFailure(err));
      try {
        setIsAuthenticated(authService.isAuthenticated());
      } catch {
        /* sign-in state unknown: leave it as it was */
      }
      setConnectionStatus('disconnected');
      setIsInitializing(false);
    }
  }, [hostAdapter]);

  useEffect(() => {
    initializeApp();
  }, [initializeApp]);

  // Sign in handler — the one interactive sign-in (#1571). A click while one is running does nothing.
  const signingInRef = useRef(false);
  const handleSignIn = async () => {
    if (signingInRef.current) return;
    signingInRef.current = true;
    setIsSigningIn(true);
    try {
      setError(null);
      await authService.signIn();
      setIsAuthenticated(authService.isAuthenticated());
      setSignInRequired(false);
    } catch (err) {
      // #1571 review F2: a click that did not sign in says so (AuthService explains a blocked pop-up).
      setError(err instanceof Error ? err.message : 'Sign in failed');
    } finally {
      signingInRef.current = false;
      setIsSigningIn(false);
    }
  };

  // #1571: the session cannot be renewed silently (a 401 that survived the single retry, or no token at all) — show
  // the sign-in prompt, whose click is the interactive sign-in. It never unmounts the signed-in tabs (review F1).
  const showSignInPrompt = useCallback(() => {
    setSignInRequired(true);
  }, []);

  // #1571 review F2: ONE route to the sign-in prompt for every request the pane makes (Save, Find, Invoice, Email,
  // the save stream): the auth service raises it when it has no token, or when a request is refused after its retry.
  useEffect(() => authService.onSignInRequired?.(showSignInPrompt), [showSignInPrompt]);

  // Sign out handler
  const handleSignOut = async () => {
    await authService.signOut();
    setIsAuthenticated(false);
    setSignInRequired(false);
    setCurrentTab('save'); // Reset to default tab
  };

  // Inline "Create To Do" — POST the human-authored form to the BFF `POST /api/office/todo`
  // endpoint, creating a first-class sprk_todo regarding the filed record (owner 2026-09-02:
  // "we are not using the sprk-event type 'to do' anymore"; "the To Do should be created Related
  // to the record that the email has been Related to"). Returns a plain ok/error the view renders.
  const apiBaseUrl = process.env.BFF_API_BASE_URL || 'https://spaarke-bff-dev.azurewebsites.net';

  // FR-01 document-identity resolution (task 013), now also the input to the Save tab's FR-11 save mode
  // (task 024). Capability-gated (NFR-10) — no `hostType` conditional: Outlook's `canGetDocumentUrl` /
  // `canReadDocumentStamp` are always false, so this is a no-op there without needing to know which
  // host it's running in. FR-02 client half (task 051): the URL outcome and the custom XML stamp
  // (014) are combined via `applyStampPrecedence` at the owner's binding precedence — resolved URL
  // wins, stamp is the fallback, a disagreement is `identity_conflict` — see that function's doc
  // comment for the full rule.
  //
  // Every attempt ends in a DEFINED outcome in `documentIdentity`, which the Save tab acts on:
  // 'resolved' defaults Save to a new version; 'new' is a plain create; 'conflict' / 'indeterminate' /
  // 'denied' / 'error' never silently create — the user retries (`retryDocumentIdentity`) or explicitly
  // chooses "a new document" (SaveModeSection). A superseded attempt (a retry started before an earlier
  // one returned) is ignored, so a stale answer can never overwrite a newer one.
  const resolveOpenDocumentIdentity = useCallback(async () => {
    const attempt = ++identityAttemptRef.current;
    const settle = (outcome: DocumentIdentityOutcome) => {
      if (attempt !== identityAttemptRef.current) {
        return;
      }
      setDocumentIdentity(outcome);
      // applyDocumentIdentityOutcome is pure + independently unit-tested (documentIdentityService test
      // suite) — it merges into the existing state (never replaces) and returns `prev` by reference,
      // unchanged, for every non-'resolved' outcome.
      setSavedContext(prev => applyDocumentIdentityOutcome(prev, outcome, toFriendlyRegardingType));
      if (outcome.kind !== 'resolved' && outcome.kind !== 'new') {
        console.warn(`[Spaarke] Document identity ${outcome.kind}`, outcome);
      }
    };

    setDocumentIdentity('checking');
    try {
      const url = await hostAdapter.getDocumentUrl();
      // Unsaved document (no URL yet) — a defined, expected "new document" case. No network call,
      // per task 012's notes §2 rule 3. The ternary's RHS (the network call) never runs when `url`
      // is falsy, so this branch alone stays a zero-Graph-round-trip path (task 051 AC1).
      const urlOutcome: DocumentIdentityOutcome = url
        ? await resolveDocumentIdentity(url)
        : { kind: 'new', reason: 'not_cloud_document' };

      // FR-02 client half (task 051): the custom XML stamp task 014 writes, consulted at the
      // owner's binding precedence (documentIdentityService.applyStampPrecedence) — a resolved URL
      // still wins; the stamp is the fallback that lets a downloaded/edited/re-uploaded document
      // self-identify. Capability-gated (NFR-10): on a host without CustomXmlParts, the reader is
      // never even called, mirroring the canGetDocumentUrl gate this effect already runs under.
      const stampDocumentId = hostAdapter.getCapabilities().canReadDocumentStamp
        ? await hostAdapter.readDocumentStamp()
        : null;

      // Task 112: a stamp-only match carries no record; read the stamped document's identity from the server.
      settle(await completeStampIdentity(applyStampPrecedence(urlOutcome, stampDocumentId)));
    } catch (err) {
      // getDocumentUrl()/resolveDocumentIdentity()/readDocumentStamp() are designed not to throw for
      // expected outcomes. An unexpected throw is an 'error' outcome — NOT "new": it says nothing
      // about whether Spaarke already tracks this file. The pane stays usable (retry, or an
      // explicit save-as-new).
      console.warn('[Spaarke] Document identity resolution failed', err);
      settle({ kind: 'error', message: err instanceof Error ? err.message : 'Document identity resolution failed.' });
    }
  }, [hostAdapter]);

  // Task 120 (owner UAT round 12 O6): is the email open in Outlook already saved? Capability-gated (NFR-10 —
  // `canResolveEmailIdentity`, Outlook read mode), never `hostType`. A saved copy the caller may read becomes an
  // ordinary resolved identity, so task 111's machinery shows the green "Saved to Spaarke" box, the "Filed to" card or
  // the filing picker, and Find / To Do / Send Email see the saved `.eml`. "Not saved" (and no Message-ID) leaves NO
  // identity — the ordinary save form. So does a FAILED lookup (403, 503, network) when nothing is known about this
  // email: an unanswered first lookup does not block Save the way it does for Word. Task 164: a failed RE-check keeps
  // the identity last known for the same email; only a real "not saved" answer clears it.
  // Shares the attempt counter with the document path, so a stale answer never overwrites a newer one.
  const resolveOpenEmailIdentity = useCallback(async () => {
    const attempt = ++identityAttemptRef.current;
    setDocumentIdentity('checking');
    // Task 143: no claim while the lookup runs; a failed lookup leaves none (task 141's "not determined").
    setUnsavedEmailSavedAttachmentNames(undefined);
    setUnsavedEmailSavedAttachmentCounts(undefined);
    setUnsavedEmailSavedAttachmentFiles(undefined);
    setUnsavedEmailCommunication(undefined);
    let answer: EmailLookupResult = EMAIL_LOOKUP_FAILED;
    let messageId: string | undefined;
    let standaloneNames: string[] | undefined;
    let standaloneCounts: SavedAttachmentCounts | undefined;
    let standaloneFiles: SavedAttachmentFile[] | undefined;
    let communication: { communicationId: string; record: ResolvedRelatedRecord } | undefined;
    try {
      const keys = hostAdapter.getEmailIdentityKeys ? await hostAdapter.getEmailIdentityKeys() : null;
      messageId = keys?.internetMessageId?.trim() || undefined;
      answer = await resolveEmailIdentity(keys, (names, counts, extras) => {
        standaloneNames = names;
        standaloneCounts = counts;
        standaloneFiles = extras?.savedAttachmentFiles;
        communication =
          extras?.communicationId && extras.communicationRecord
            ? { communicationId: extras.communicationId, record: extras.communicationRecord }
            : undefined;
      });
    } catch (err) {
      console.warn('[Spaarke] Email identity lookup failed', err);
    }
    if (attempt !== identityAttemptRef.current) {
      return;
    }
    if (messageId) {
      identityEmailRef.current = messageId;
    }
    const known = knownEmailIdentityRef.current;
    let settled: DocumentIdentityOutcome | null = null;
    if (answer === EMAIL_LOOKUP_FAILED) {
      if (known && known.messageId === messageId) {
        settled = { ...known.identity, lastReadFailed: true };
      }
    } else {
      settled = answer;
      if (!answer && messageId) {
        knownEmailIdentityRef.current = undefined;
      }
    }
    setDocumentIdentity(settled ?? undefined);
    setUnsavedEmailSavedAttachmentNames(settled ? undefined : standaloneNames);
    setUnsavedEmailSavedAttachmentCounts(settled ? undefined : standaloneCounts);
    setUnsavedEmailSavedAttachmentFiles(settled ? undefined : standaloneFiles);
    setUnsavedEmailCommunication(settled ? undefined : communication);
    if (settled) {
      setSavedContext(prev => applyDocumentIdentityOutcome(prev, settled, toFriendlyRegardingType));
    }
  }, [hostAdapter]);

  // Task 120: after a pane save of an email, the identity becomes the saved `.eml` — read by its id (task 112's route),
  // so a later Cancel, Find and To Do all see it, and reopening the pane finds it by message id.
  // A failed read keeps the id with the record unknown; the saved context then keeps what the save itself reported
  // (`handleSaved`), so it is only updated from a fully read identity.
  const adoptSavedEmailIdentity = useCallback(async (documentId: string) => {
    const attempt = ++identityAttemptRef.current;
    const outcome = await identityOfSavedDocument(documentId);
    if (!outcome || attempt !== identityAttemptRef.current) {
      return;
    }
    setDocumentIdentity(outcome);
    if (outcome.kind === 'resolved' && outcome.relatedRecordKnown !== false) {
      setSavedContext(prev => applyDocumentIdentityOutcome(prev, outcome, toFriendlyRegardingType));
    }
  }, []);

  // Runs once per pane session, after authentication (the resolver call needs a token), so it also covers
  // the "sign in after pane load" path — "do not resolve on every render" (task 013 step 6).
  // Task 139 (review F1): also only once the pane has STARTED. The adapter's capabilities depend on its item mode,
  // which is unknown while start-up has failed (no item); after a successful Retry the mode is known, so the
  // lookup must run then (`isInitializing` / `startupFailure` are dependencies for that reason).
  useEffect(() => {
    if (!isAuthenticated || isInitializing || startupFailure || identityResolutionAttempted.current) {
      return;
    }
    const capabilities = hostAdapter.getCapabilities();
    if (capabilities.canGetDocumentUrl) {
      identityResolutionAttempted.current = true;
      void resolveOpenDocumentIdentity();
    } else if (capabilities.canResolveEmailIdentity) {
      identityResolutionAttempted.current = true;
      void resolveOpenEmailIdentity();
    }
  }, [
    isAuthenticated,
    isInitializing,
    startupFailure,
    hostAdapter,
    resolveOpenDocumentIdentity,
    resolveOpenEmailIdentity,
  ]);

  // Task 111: the Save tab filed the open document to a record. The identity (which the card and the green box read)
  // and the saved context (Create To Do's regarding) take the record at once — no reload, no re-resolve.
  const handleDocumentFiled = useCallback((documentId: string, record: ResolvedRelatedRecord) => {
    setDocumentIdentity(prev => applyFiledRecord(prev, documentId, record));
    setSavedContext(prev =>
      prev?.documentId && cleanGuid(prev.documentId) === cleanGuid(documentId)
        ? applyDocumentIdentityOutcome(
            prev,
            {
              kind: 'resolved',
              documentId: cleanGuid(documentId),
              documentName: prev.documentName ?? '',
              fileName: prev.fileName ?? '',
              relatedRecord: record,
            },
            toFriendlyRegardingType
          )
        : prev
    );
  }, []);

  // "Check again" / "Try again" in the Save tab (task 024).
  // Task 116: gated like the automatic run above. Outlook has no open document (`canGetDocumentUrl` false), so a
  // "Try again" there must not call `getDocumentUrl()` — it threw CAPABILITY_NOT_SUPPORTED and Find showed
  // "Document identity resolution failed" (B2B guest UAT, 2026-10-08).
  // Task 120: in Outlook read mode the same actions (and the return-from-Spaarke refresh) re-run the email lookup.
  const retryDocumentIdentity = useCallback(() => {
    const capabilities = hostAdapter.getCapabilities();
    if (capabilities.canGetDocumentUrl) {
      void resolveOpenDocumentIdentity();
    } else if (capabilities.canResolveEmailIdentity) {
      void resolveOpenEmailIdentity();
    }
  }, [hostAdapter, resolveOpenDocumentIdentity, resolveOpenEmailIdentity]);

  const handleCreateTodo = useCallback(
    async (input: CreateTodoInput): Promise<CreateTodoResult> => {
      if (!savedContext || !savedContext.regardingEntity || !savedContext.regardingRecordId) {
        // Host-neutral (task 049 / NFR-10): a Word document is "saved", not "filed as an email".
        return { ok: false, error: 'Save this to Spaarke first (Save tab).' };
      }
      // Browser test harness: a demo context id → mock success so the UX is iterable
      // without a real Dataverse write.
      if (savedContext.communicationId?.startsWith('demo-')) {
        await new Promise(resolve => setTimeout(resolve, 600));
        return { ok: true };
      }
      // FR-14 (task 035): carry the document/communication regarding alongside the record regarding
      // when known. documentId is Word-only (task 013's resolved identity); communicationId is the
      // Outlook counterpart. A demo-prefixed communicationId (browser harness) is never sent to the
      // server — the real-communicationId path returns above before reaching this call.
      try {
        const token = (await authService.getAccessToken()) ?? '';
        const res = await authenticatedJsonFetch(
          `${apiBaseUrl}/api/office/todo`,
          {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({
              name: input.name,
              description: input.description,
              assignedToContactId: input.assignedToContactId,
              dueDate: input.dueDate,
              priorityScore: input.priorityScore,
              effortScore: input.effortScore,
              regardingEntityType: toFriendlyRegardingType(savedContext.regardingEntity),
              regardingRecordId: savedContext.regardingRecordId,
              regardingRecordName: savedContext.relatedRecord?.displayName ?? savedContext.regardingName,
              // ADR-044: canonicalize every GUID crossing this boundary to bare-lowercase.
              ...(savedContext.documentId ? { documentId: cleanGuid(savedContext.documentId) } : {}),
              ...(savedContext.communicationId ? { communicationId: cleanGuid(savedContext.communicationId) } : {}),
            }),
          },
          token,
          paneRetry
        );
        if (res.status === 401) {
          // #1571: the retry could not renew the session — the sign-in prompt, not a server error. A 403 is a
          // refusal of THIS To Do (Assigned To, owner team…) and keeps the server's own reason below.
          showSignInPrompt();
          return { ok: false, error: SIGN_IN_EXPIRED_MESSAGE };
        }
        if (!res.ok) {
          // Task 091 (UAT-2, negative case): show the server's own reason, not a bare status code.
          const described = await describeFetchFailure(res);
          return { ok: false, error: described.message };
        }
        // Task 091 (UAT-2): the server's 201 body carries the created sprk_todo id — echo it back so
        // the confirmation can offer "Open in Spaarke" (OfficeEndpoints.cs `CreateTodoResponse`).
        const created = (await res.json()) as { todoId?: string };
        return { ok: true, ...(created.todoId ? { todoId: created.todoId } : {}) };
      } catch (err) {
        return { ok: false, error: err instanceof Error ? err.message : 'Create failed.' };
      }
    },
    [savedContext, apiBaseUrl, showSignInPrompt]
  );

  // Assigned-To (Contact) lookup — reuses the Office entity search scoped to Contact.
  const handleSearchContacts = useCallback(
    async (query: string): Promise<ContactOption[]> => {
      // Browser test harness (demo filed context) → static demo contacts.
      if (savedContext?.communicationId?.startsWith('demo-')) {
        await new Promise(resolve => setTimeout(resolve, 200));
        // Task 091 (UAT-2): two contacts sharing a name, each with its own email — the browser harness's
        // own demonstration of the duplicate-name problem the email field solves.
        const demo: ContactOption[] = [
          { id: 'demo-contact-1', name: 'Jane Cooper', email: 'jane.cooper@acme.test', displayInfo: 'Acme Corp · GC' },
          {
            id: 'demo-contact-1b',
            name: 'Jane Cooper',
            email: 'jane.cooper@beta.test',
            displayInfo: 'Beta LLC · Paralegal',
          },
          { id: 'demo-contact-2', name: 'Robert Fox', displayInfo: 'Acme Corp · Paralegal' },
          {
            id: 'demo-contact-3',
            name: 'Wade Warren',
            email: 'wade.warren@beta.test',
            displayInfo: 'Beta LLC · Counsel',
          },
        ];
        const q = query.toLowerCase();
        return demo.filter(c => c.name.toLowerCase().includes(q));
      }
      try {
        const token = (await authService.getAccessToken()) ?? '';
        const res = await authenticatedJsonFetch(
          `${apiBaseUrl}/api/office/search/entities?q=${encodeURIComponent(query)}&type=Contact&top=10`,
          {},
          token,
          paneRetry
        );
        if (res.status === 401) {
          // #1571: the retry could not renew the session — the sign-in prompt (a banner: the form stays as typed),
          // and the search says it failed rather than showing an empty result list.
          showSignInPrompt();
          throw new ContactSearchError(`${CONTACT_SEARCH_FAILED_MESSAGE} ${SIGN_IN_EXPIRED_MESSAGE}`);
        }
        if (!res.ok) {
          // #1571 review F3: a refusal (403) or a server fault is not "no contacts match" — say so, with the server's
          // own reason.
          const described = await describeFetchFailure(res);
          throw new ContactSearchError(`${CONTACT_SEARCH_FAILED_MESSAGE} ${described.message}`);
        }
        const data = (await res.json()) as {
          results?: { id: string; name: string; displayInfo?: string; email?: string }[];
        };
        return (data.results ?? []).map(r => ({
          id: r.id,
          name: r.name,
          ...(r.displayInfo ? { displayInfo: r.displayInfo } : {}),
          // Task 091 (UAT-2): additive, from the server's new EntitySearchResult.Email.
          ...(r.email ? { email: r.email } : {}),
        }));
      } catch (err) {
        // A failed search rejects (the pickers show "could not search contacts"); never an empty list.
        if (err instanceof ContactSearchError) throw err;
        throw new ContactSearchError(`${CONTACT_SEARCH_FAILED_MESSAGE} Check your connection and try again.`);
      }
    },
    [savedContext, apiBaseUrl, showSignInPrompt]
  );

  // Send Email (task 036 / FR-15). Capability-gated (NFR-10, never a `hostType` conditional) via
  // `resolveSendEmailAffordance` — see `sendEmailAffordance` below. `Office.context.mailbox` does not exist in
  // Word, so `canComposeEmail` is always false there: Outlook gets the native-compose button; Word emails a
  // document from its Email tab instead (task 096 — replaced task 086's two-choice menu).
  const [sendEmailStatus, setSendEmailStatus] = useState<'idle' | 'sending'>('idle');
  const [sendEmailError, setSendEmailError] = useState<string | null>(null);
  const { announce: announceSendEmail, liveRegion: sendEmailLiveRegion } = useAnnounce();

  const handleSendEmail = useCallback(async () => {
    setSendEmailStatus('sending');
    setSendEmailError(null);
    try {
      const subject = await hostAdapter.getSubject();
      // Task 096: links to the document's and the record's SPAARKE records — never a Graph sharing link, which
      // SharePoint Embedded refuses ("This sharing scenario is not supported on CSP Container site").
      const result = prepareSendEmail({
        document: savedContext?.documentId
          ? { documentId: savedContext.documentId, name: savedContext.documentName ?? savedContext.fileName ?? null }
          : null,
        relatedRecord: buildSendEmailRelatedRecordInput(savedContext),
        subject,
        orgUrl: process.env.ORG_URL,
      });

      if (result.kind === 'nothing-to-send') {
        // The button shows only when there is a document or record to link, so this means the links could not
        // be built — since task 096 both are Spaarke record links, which need ORG_URL. Say so; never no-op.
        const message = 'Spaarke links are not available: ORG_URL is not configured.';
        setSendEmailError(message);
        announceSendEmail(message, 'assertive');
        return;
      }

      const composeResult = await hostAdapter.composeNewEmail({
        subject: result.content.subject,
        htmlBody: result.content.htmlBody,
      });
      if (!composeResult.success) {
        const message = composeResult.errorMessage ?? 'Could not open the compose window.';
        setSendEmailError(message);
        announceSendEmail(message, 'assertive');
        return;
      }
      announceSendEmail('Opened a new email with the document and record links.', 'polite');
    } catch (err) {
      const message = err instanceof Error ? err.message : 'Could not send email.';
      setSendEmailError(message);
      announceSendEmail(message, 'assertive');
    } finally {
      setSendEmailStatus('idle');
    }
  }, [hostAdapter, savedContext, announceSendEmail]);

  // Task 096: stable token getter / cache-clear for the Email tab's injected fetch (the shared compose engine
  // receives a fetch function, never a token — ADR-028).
  const getPaneAccessToken = useCallback(() => authService.getAccessToken(), []);

  // Task 133: the Invoice view's seams. Stable identities: the view reloads the firm list when `loadFirms` changes.
  const getInvoiceAccessToken = useCallback(async () => (await authService.getAccessToken()) || '', []);
  const submitInvoice = useMemo(
    () =>
      createInvoiceSubmitHandler({
        config: { apiBaseUrl, getAccessToken: getInvoiceAccessToken },
        email: hostAdapterInvoiceEmailSource(hostAdapter),
      }),
    [apiBaseUrl, getInvoiceAccessToken, hostAdapter]
  );
  const loadFirms = useCallback(
    (target: InvoiceSubmissionTarget) =>
      loadInvoiceFirms(target, { apiBaseUrl, getAccessToken: getInvoiceAccessToken }),
    [apiBaseUrl, getInvoiceAccessToken]
  );
  // Task 134 slice C (ebilling 095g): list the law firms a record can be given, and add one. The add alone: the pane
  // never removes a firm.
  const listLawFirmsForRecord = useCallback(
    (args: ListLawFirmsArgs, signal?: AbortSignal) =>
      listLawFirms(args, { apiBaseUrl, getAccessToken: getInvoiceAccessToken }, signal),
    [apiBaseUrl, getInvoiceAccessToken]
  );
  const addFirmToCoreRecord = useCallback(
    (target: InvoiceSubmissionTarget, firmId: string) =>
      addFirmToRecord(target, firmId, { apiBaseUrl, getAccessToken: getInvoiceAccessToken }),
    [apiBaseUrl, getInvoiceAccessToken]
  );
  const loadPrefill = useCallback(
    (invoiceId: string) => loadCorrectionPrefill(invoiceId, { apiBaseUrl, getAccessToken: getInvoiceAccessToken }),
    [apiBaseUrl, getInvoiceAccessToken]
  );
  // The open email's earlier submission, shown at the top of the view (contract §11, ebilling 095a).
  const loadPreviousInvoiceSubmission = useMemo(
    () =>
      createPreviousSubmissionLoader({
        config: { apiBaseUrl, getAccessToken: getInvoiceAccessToken },
        adapter: hostAdapter,
      }),
    [apiBaseUrl, getInvoiceAccessToken, hostAdapter]
  );
  const followPreviousInvoiceSubmission = useMemo(
    () => createPreviousSubmissionFollower({ config: { apiBaseUrl, getAccessToken: getInvoiceAccessToken } }),
    [apiBaseUrl, getInvoiceAccessToken]
  );
  // The record the open email is already filed to (task 120's lookup — the Save tab's "Filed to"): the view starts there.
  const invoiceFiledTo = useMemo(() => invoiceFiledRecord(documentIdentity), [documentIdentity]);

  // Task 113 (provisioning's guest sign-in test): "⋮ → Diagnostics" opens a panel above the tab content; the tabs
  // stay mounted underneath, so closing it loses nothing.
  const [showDiagnostics, setShowDiagnostics] = useState(false);
  const openDiagnostics = useCallback(() => setShowDiagnostics(true), []);
  const clearPaneTokenCache = useCallback(() => authService.clearCache(), []);

  // Settings handler (placeholder)
  const handleSettings = () => {
    // Will open settings dialog in later tasks
    console.log('Settings clicked');
  };

  // Error handler for error boundary
  const handleError = (boundaryError: Error, errorInfo: React.ErrorInfo) => {
    console.error('App error boundary caught:', boundaryError, errorInfo);
    // Could send to telemetry service here
  };

  // Determine title and host type. `getHostType()` already returns the narrow `HostType` union —
  // no ternary/normalization needed (task 040 / FR-19 audit: the prior form was a no-op host-name
  // comparison left over from before the return type was this precise).
  const hostType: HostType = hostAdapter.getHostType();
  const displayTitle = title || 'Spaarke Add-in';

  // Outlook taskpane banner indicator (smart-todo-decoupling-r3 FR-28 / A-1). Capability-gated
  // (task 040 / FR-19, NFR-10) — never a `hostType` conditional: `canShowLinkedTodos` is always
  // false on Word (no `sprk_communication` counterpart), so this is a no-op there without needing
  // to know which host is running. The hook is ALSO inert when communicationId is undefined
  // (belt-and-suspenders — see useLinkedTodosForCommunication's own undefined-id no-op).
  const canShowLinkedTodos = hostAdapter.getCapabilities().canShowLinkedTodos;
  const indicatorTargetId = canShowLinkedTodos ? communicationId : undefined;
  const linkedTodos = useLinkedTodosForCommunication(indicatorTargetId);
  const handleViewLinkedTodos = useCallback(() => {
    if (indicatorTargetId && onViewLinkedTodos) {
      onViewLinkedTodos(indicatorTargetId);
    }
  }, [indicatorTargetId, onViewLinkedTodos]);
  const showLinkedTodosBanner =
    canShowLinkedTodos &&
    indicatorTargetId !== undefined &&
    (linkedTodos.isLoading || linkedTodos.error !== null || linkedTodos.count > 0);

  // Send Email (task 036 / FR-15): gated on CAPABILITIES only, never `hostType` (NFR-10) —
  // `resolveSendEmailAffordance` is the single tested gating decision (`services/sendEmailService.ts`). Also
  // requires a document or a related record to link — with neither, the button does not render (never
  // rendered-and-disabled). Task 096 removed task 086's Word menu: Word has the Email tab instead.
  const sendEmailAffordance = resolveSendEmailAffordance(
    { canComposeEmail: hostAdapter.getCapabilities().canComposeEmail },
    Boolean(savedContext?.documentId || savedContext?.relatedRecord)
  );
  const canSendEmail = sendEmailAffordance === 'outlook-native';

  // Task 096: capability-gated tabs (NFR-10). Word reports `canEmailFromPane` → the Email tab; Outlook does not.
  // Task 133: `canGetAttachments` (Outlook read mode) → the Invoice tab.
  const tabCapabilities = {
    canEmailFromPane: hostAdapter.getCapabilities().canEmailFromPane,
    canGetAttachments: hostAdapter.getCapabilities().canGetAttachments,
  };

  // Task 077: what Find calls the pane's item. From the `canGetSender` CAPABILITY (NFR-10), never
  // `hostType` — an item that has a sender IS an email, so this is the exact semantic, not a proxy.
  // WordAdapter always reports `canGetSender: false`; OutlookAdapter reports it in read AND compose mode.
  const findItemNoun: FindItemNoun = hostAdapter.getCapabilities().canGetSender ? 'email' : 'document';

  // Task 120: ONE gate for every "Open in Spaarke" affordance the tabs render (To Do, Find, Email; SaveView applies the
  // same helper) — ORG_URL set and the pane can open a browser tab somehow (`openBrowserWindow`, or `window.open` on
  // Office on the web, where task 119 found the affordances hidden). Capabilities only (NFR-10).
  const canOpenRecords = canOpenSpaarkeRecords(hostAdapter.getCapabilities());

  // `CreateTodoView.savedContext` expects the narrower `SavedTodoContext` shape (regardingEntity +
  // regardingRecordId required). `App.savedContext` (AppSavedContext) widens those to optional so a
  // resolved-but-unassociated FR-01 document can still carry documentId/documentName/fileName with
  // no regarding record at all — narrow back here rather than passing a partially-populated object.
  const todoRegardingContext: SavedTodoContext | undefined =
    savedContext?.regardingEntity && savedContext?.regardingRecordId
      ? {
          regardingEntity: savedContext.regardingEntity,
          regardingRecordId: savedContext.regardingRecordId,
          ...(savedContext.communicationId ? { communicationId: savedContext.communicationId } : {}),
          ...(savedContext.regardingName ? { regardingName: savedContext.regardingName } : {}),
          // FR-14 (task 035): task 026's richer display label, when the document-identity path resolved
          // it — preferred by CreateTodoView's regardingLabel over the (possibly number-shaped) regardingName.
          ...(savedContext.relatedRecord?.displayName
            ? { regardingDisplayName: savedContext.relatedRecord.displayName }
            : {}),
          // FR-14 (task 035): the open Word document (task 013), carried alongside the record regarding.
          ...(savedContext.documentId ? { documentId: savedContext.documentId } : {}),
        }
      : undefined;

  // Get user info
  const account = authService.getAccount();
  const userName = account?.name || account?.username;
  const userEmail = account?.username;

  // Show minimal loading spinner during initial auth check
  if (isInitializing) {
    return (
      <FluentProvider theme={theme}>
        <div className={styles.loadingContainer}>
          <Spinner label="Loading..." />
        </div>
      </FluentProvider>
    );
  }

  // Task 139: the pane could not start. Say why and offer Retry — never the Sign in screen, which is for a user who
  // is not signed in. "No email selected" is information, not an add-in fault.
  if (startupFailure) {
    return (
      <FluentProvider theme={theme}>
        <TaskPaneShell
          title={displayTitle}
          hostType={hostType}
          isAuthenticated={isAuthenticated}
          {...(isAuthenticated ? { onSignOut: handleSignOut } : {})}
          version={version}
          {...(buildDate !== undefined ? { buildDate } : {})}
          connectionStatus={connectionStatus}
          showNavigation={false}
          themePreference={preference}
          onThemeChange={setPreference}
          showErrorDetails={showErrorDetails}
          onError={handleError}
        >
          <MessageBar
            intent={startupFailure.noItemSelected ? 'info' : 'error'}
            layout="multiline"
            className={styles.startupFailure}
          >
            <MessageBarBody>{startupFailure.message}</MessageBarBody>
            <MessageBarActions>
              <Button appearance="primary" size="small" onClick={() => void initializeApp()}>
                Retry
              </Button>
            </MessageBarActions>
          </MessageBar>
        </TaskPaneShell>
      </FluentProvider>
    );
  }

  // Not authenticated - show sign in view
  if (!isAuthenticated) {
    return (
      <FluentProvider theme={theme}>
        <TaskPaneShell
          title={displayTitle}
          hostType={hostType}
          isAuthenticated={false}
          version={version}
          {...(buildDate !== undefined ? { buildDate } : {})}
          connectionStatus={connectionStatus}
          showNavigation={false}
          themePreference={preference}
          onThemeChange={setPreference}
          showErrorDetails={showErrorDetails}
          onError={handleError}
        >
          <SignInView onSignIn={handleSignIn} isLoading={isSigningIn} error={error} />
        </TaskPaneShell>
      </FluentProvider>
    );
  }

  // Authenticated - show main app with navigation
  return (
    <FluentProvider theme={theme}>
      <TaskPaneShell
        title={displayTitle}
        hostType={hostType}
        {...(userName !== undefined ? { userName } : {})}
        {...(userEmail !== undefined ? { userEmail } : {})}
        isAuthenticated={true}
        onSignOut={handleSignOut}
        onSettings={handleSettings}
        version={version}
        {...(buildDate !== undefined ? { buildDate } : {})}
        connectionStatus={connectionStatus}
        // FR-03 / task 015: navigation is no longer Outlook-only. Visibility is derived
        // from the shared tab-availability check (getAvailableTabs) rather than a
        // hostType conditional (NFR-10) — Word now gets Save + Find; Outlook keeps
        // Save + Create To Do + Find.
        showNavigation={
          getAvailableTabs(hostType, tabCapabilities).length > 0 && !(currentTab === 'invoice' && invoiceBusy)
        }
        tabCapabilities={tabCapabilities}
        selectedTab={currentTab}
        onTabChange={setCurrentTab}
        themePreference={preference}
        onThemeChange={setPreference}
        showErrorDetails={showErrorDetails}
        onError={handleError}
        // Send Email — Outlook only by capability (`canComposeEmail`, NFR-10), once there is a document and/or
        // related record to link: opens Outlook's native compose window (task 036 / FR-15). Task 106 (owner UAT
        // round 8): rendered in the toolbar after Find as "Send", no longer a full-width button in the body.
        {...(canSendEmail
          ? { onSendEmail: () => void handleSendEmail(), isSendingEmail: sendEmailStatus === 'sending' }
          : {})}
        {...(DIAGNOSTICS_ENABLED ? { onShowDiagnostics: openDiagnostics } : {})}
      >
        {/* #1571 review F1/F2: the session ended mid-use. A banner, not the sign-in page: the tabs below stay mounted,
            so what the user typed (a To Do, a Save) is still there after signing in. */}
        {signInRequired && (
          <MessageBar intent="warning" layout="multiline" className={styles.signInBanner}>
            <MessageBarBody>
              {SIGN_IN_EXPIRED_MESSAGE}
              {error ? ` ${error}` : ''}
            </MessageBarBody>
            <MessageBarActions>
              <Button
                appearance="primary"
                size="small"
                onClick={() => void handleSignIn()}
                disabled={isSigningIn}
                {...(isSigningIn ? { icon: <Spinner size="tiny" /> } : {})}
              >
                {isSigningIn ? 'Signing in…' : 'Sign in'}
              </Button>
            </MessageBarActions>
          </MessageBar>
        )}

        {DIAGNOSTICS_ENABLED && showDiagnostics && (
          <Suspense fallback={<Spinner size="small" label="Loading diagnostics…" />}>
            <DiagnosticsView
              getAccessToken={getPaneAccessToken}
              {...(authService.getSignInDiagnostics ? { signIn: authService.getSignInDiagnostics() } : {})}
              hostDescription={describeOfficeHostSafe()}
              onClose={() => setShowDiagnostics(false)}
            />
          </Suspense>
        )}

        {/* Send Email's live region and error stay in the body; the button itself is in the toolbar (task 106). */}
        {canSendEmail && sendEmailLiveRegion}
        {canSendEmail && sendEmailError && (
          <div className={styles.sendEmailRow}>
            <MessageBar intent="error">
              <MessageBarBody>{sendEmailError}</MessageBarBody>
            </MessageBar>
          </div>
        )}

        {/* Linked Spaarke to-dos banner (Outlook only, smart-todo-decoupling-r3 FR-28) */}
        {showLinkedTodosBanner && (
          <LinkedTodosBanner
            count={linkedTodos.count}
            isLoading={linkedTodos.isLoading}
            error={linkedTodos.error}
            {...(onViewLinkedTodos ? { onViewList: handleViewLinkedTodos } : {})}
          />
        )}

        {/* Create To Do tab — inline first-class sprk_todo creation (no SmartTodo popup) */}
        {currentTab === 'createTodo' && (
          <CreateTodoView
            hostAdapter={hostAdapter}
            onCreateTodo={handleCreateTodo}
            onSearchContacts={handleSearchContacts}
            onGoToSave={() => setCurrentTab('save')}
            {...(todoRegardingContext ? { savedContext: todoRegardingContext } : {})}
            // Task 091 (UAT-2, NFR-10): same pattern as FindView.canOpenRecord / SaveView.canOpenRecord —
            // decided from the live adapter's capabilities, never a hostType check. Gates the created-To-Do
            // confirmation's "Open in Spaarke" link.
            canOpenRecord={canOpenRecords}
          />
        )}

        {/* Task 133: the Outlook "Submit Invoice" view — the Invoice tab (package 1.1.4; a cached older manifest's
            ribbon `?action=submitInvoice` still opens it). The submission and the firm list are ebilling's from-email contract (invoiceSubmissionService);
            corrections are on: ebilling 097b/c/e (#2507) is on master and dev, and the view prepares each one from
            the invoice's correction prefill. The email's earlier submission shows at the top (§11). */}
        {currentTab === 'invoice' && tabCapabilities.canGetAttachments && (
          <InvoiceView
            hostAdapter={hostAdapter}
            apiBaseUrl={apiBaseUrl}
            getAccessToken={getInvoiceAccessToken}
            onSubmit={submitInvoice}
            loadFirms={loadFirms}
            listLawFirms={listLawFirmsForRecord}
            addFirmToRecord={addFirmToCoreRecord}
            correctionAvailable
            loadCorrectionPrefill={loadPrefill}
            onBusyChange={setInvoiceBusy}
            filedRecord={invoiceFiledTo}
            loadPreviousSubmission={loadPreviousInvoiceSubmission}
            followPreviousSubmission={followPreviousInvoiceSubmission}
          />
        )}

        {/* Tab Content */}
        {currentTab === 'save' && (
          <SaveView
            hostAdapter={hostAdapter}
            // Task 021 / FR-07: thread task 013's resolved document identity into the Profile
            // section rather than re-resolving it there.
            {...(savedContext?.documentId ? { resolvedDocumentId: savedContext.documentId } : {})}
            // Task 024 / FR-11: the identity STATE (not just the resolved id) decides the save mode —
            // version by default when resolved; conflict / indeterminate / denied / error never create
            // silently. The retry re-runs task 013's resolution.
            {...(documentIdentity !== undefined ? { documentIdentity } : {})}
            {...(unsavedEmailSavedAttachmentNames !== undefined
              ? { standaloneSavedAttachmentNames: unsavedEmailSavedAttachmentNames }
              : {})}
            {...(unsavedEmailSavedAttachmentCounts !== undefined
              ? { standaloneSavedAttachmentCounts: unsavedEmailSavedAttachmentCounts }
              : {})}
            {...(unsavedEmailSavedAttachmentFiles !== undefined
              ? { standaloneSavedAttachmentFiles: unsavedEmailSavedAttachmentFiles }
              : {})}
            {...(unsavedEmailCommunication ? { emailCommunication: unsavedEmailCommunication } : {})}
            onRetryDocumentIdentity={retryDocumentIdentity}
            onDocumentFiled={handleDocumentFiled}
            // Task 094: lifts the Save tab's saved-state bundle above its own mount lifecycle.
            savedState={saveFlowState}
            onSavedStateChange={setSaveFlowState}
            getAccessToken={async () => {
              // Task 040 / FR-B0: `AuthService.getAccessToken()` ignores any
              // scope argument (see AuthService.ts) — removed as dead code.
              const token = await authService.getAccessToken();
              return token || '';
            }}
            apiBaseUrl={process.env.BFF_API_BASE_URL || 'https://spaarke-bff-dev.azurewebsites.net'}
            onComplete={(docId, docUrl) => {
              console.log('Save complete:', docId, docUrl);
              // task 036 / FR-15: Send Email needs a documentId on BOTH hosts. Word usually already has one
              // from task 013's URL-based resolution (`savedContext.documentId`); Outlook has no such
              // resolution path at all, so a completed save is the ONLY place it ever learns the id. Setting
              // it here (rather than only via documentIdentityService) covers both — and for Word it is a
              // same-value overwrite in the common case (the saved document IS the resolved one).
              if (docId) {
                // Task 096: also keep the saved file's name (from its stored URL), so the Email tab's subject and
                // attachment name are the document's even when it was first saved in this session (the identity
                // resolver supplies names only for documents that were already in Spaarke). `null` for a
                // non-Word file (e.g. an Outlook .eml) — then any name already known is kept.
                const savedFileName = fileNameFromWebUrl(docUrl);
                setSavedContext(prev => ({
                  ...prev,
                  documentId: cleanGuid(docId),
                  ...(savedFileName ? { fileName: savedFileName } : {}),
                }));
                // Task 120: an email's identity becomes the saved `.eml` (capability-gated, NFR-10; Word unchanged —
                // its identity already is the document it just saved).
                if (hostAdapter.getCapabilities().canResolveEmailIdentity) {
                  void adoptSavedEmailIdentity(docId);
                }
              }
            }}
            onSaved={handleSaved}
            // Task 100: the "+ New" form's Assigned To uses the pane's ONE contact search (To Do, Email and Save).
            onSearchContacts={handleSearchContacts}
            onQuickCreate={(entityType, searchQuery) => {
              // Quick Create - opens Dataverse form in new window.
              // Org URL (email-communication-solution-r4 task 072 / FR-25): config-driven,
              // NOT hardcoded — the add-in must not be pinned to the dev org.
              // Leave `ORG_URL` unset to disable Quick Create's Dataverse deep-link
              // (a missing config value degrades to a no-op, not a broken window.open('')).
              const baseUrl = process.env.ORG_URL;
              if (!baseUrl) {
                console.warn('[Spaarke] Quick Create disabled: ORG_URL is not configured.');
                return;
              }
              const entityMap: Record<string, string> = {
                Matter: 'sprk_matter',
                Project: 'sprk_project',
                Account: 'account',
                Contact: 'contact',
              };
              const logicalName = entityMap[entityType] || entityType.toLowerCase();
              // Open quick create form in Dataverse
              const createUrl = `${baseUrl}/main.aspx?etn=${logicalName}&pagetype=entityrecord&cmdbar=false&navbar=off`;
              window.open(createUrl, '_blank', 'width=600,height=700');
              console.log('Quick create:', entityType, searchQuery);
            }}
          />
        )}

        {/* Find tab (task 015 / FR-03; real three-state gate wired by task 033 / FR-16b). Task 034
            still owns the full similarity results view (lazy-scroll + the records bridge) — this
            mount point is unchanged from task 015. */}
        {currentTab === 'find' && (
          <FindView
            {...(documentIdentity !== undefined ? { documentIdentity } : {})}
            // task 077 gaps (b) + (c): the id a completed save produced this session, as Find's
            // identity source of last resort. The producer is `SaveView.onComplete` above, which
            // fires on BOTH hosts (task 036 / FR-15) — so this is what lets a document saved in this
            // session become findable (Word), and the ONLY thing that makes Outlook's Find tab
            // reachable at all, since `canGetDocumentUrl` is always false there.
            {...(savedContext?.documentId ? { savedDocumentId: cleanGuid(savedContext.documentId) } : {})}
            onRetryDocumentIdentity={retryDocumentIdentity}
            onGoToSave={() => setCurrentTab('save')}
            itemNoun={findItemNoun}
            // task 092 (UAT-3, NFR-10): same pattern as SaveView's canOpenRecord — decided from the
            // live adapter's capabilities, never a hostType check. Gates whether Find's document,
            // parent-record and matching-record rows open in Spaarke or render as plain text.
            canOpenRecord={canOpenRecords}
          />
        )}

        {/* Email tab (task 096, owner UAT round 4 items 6-8) — Word only, by the `canEmailFromPane` capability
            that also gates the tab itself (NFR-10). A thin container over the shared compose engine; it sends
            as the user with the document attached and the email associated to the same record. */}
        {currentTab === 'email' && tabCapabilities.canEmailFromPane && (
          <Suspense fallback={<Spinner size="small" label="Loading email…" />}>
            <EmailView
              document={
                savedContext?.documentId
                  ? {
                      documentId: savedContext.documentId,
                      documentName: savedContext.documentName ?? null,
                      fileName: savedContext.fileName ?? null,
                    }
                  : null
              }
              // Task 096: distinguishes "still checking" and "could not confirm" from a genuinely new document, so
              // the tab never tells the user a document is not in Spaarke when the check merely failed.
              {...(documentIdentity === 'checking'
                ? { identityStatus: 'checking' as const }
                : documentIdentity !== undefined &&
                    documentIdentity.kind !== 'resolved' &&
                    documentIdentity.kind !== 'new'
                  ? { identityStatus: 'unconfirmed' as const }
                  : {})}
              relatedRecord={buildSendEmailRelatedRecordInput(savedContext)}
              orgUrl={process.env.ORG_URL}
              bffBaseUrl={apiBaseUrl}
              {...(userEmail ? { fromMailbox: userEmail } : {})}
              getAccessToken={getPaneAccessToken}
              clearTokenCache={clearPaneTokenCache}
              onSearchContacts={handleSearchContacts}
              canOpenRecord={canOpenRecords}
              onGoToSave={() => setCurrentTab('save')}
            />
          </Suspense>
        )}

        {currentTab === 'share' && (
          <ShareView
            onSearch={async query => {
              // Placeholder - will connect to API in later tasks
              console.log('Search:', query);
              return [];
            }}
            onGenerateLink={async (docId, permissions) => {
              // Placeholder - will connect to API in later tasks
              console.log('Generate link:', docId, permissions);
              return `https://spaarke.com/share/${docId}`;
            }}
            onInsertLink={async link => {
              // Placeholder - will use host adapter in later tasks
              console.log('Insert link:', link);
            }}
          />
        )}

        {currentTab === 'search' && (
          <StatusView
            onFetchJobs={async () => {
              // Placeholder - shows document search in later tasks
              return [];
            }}
            refreshInterval={0}
          />
        )}

        {currentTab === 'recent' && (
          <StatusView
            onFetchJobs={async () => {
              // Placeholder - will connect to API in later tasks
              return [];
            }}
            refreshInterval={5000}
          />
        )}
      </TaskPaneShell>
    </FluentProvider>
  );
};
