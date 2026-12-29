/**
 * @spaarke/ai-widgets — CreateAnalysisWizardWidget
 *
 * Per-type Analysis creation wizard (ai-advanced-capabilities-analysis-hub-r1
 * task 040 / spec FR-12). Renders a 3-step guided create flow as an embedded
 * workspace tab (no modal overlay), mirroring the established
 * `CreateMatterWizardWidget` embedding pattern:
 *
 *   Step 1 "Add file(s)"  — upload OR select an existing Document
 *     (`CreateRecordWizard`'s built-in file step, extended with
 *     `config.existingRecordPicker` — task 040's additive extension).
 *   Step 2 "Analysis Details" — access (owner) + associate-to (regarding
 *     lookup, rendered directly via the shared `AssociateToStep`) + name +
 *     description, all in ONE step (per spec FR-12's 3-step framing).
 *   Step 3 "Next Steps" — Send Email / Create To Do, via
 *     `config.followOnCards` (mirrors the CreateInvoiceWizard "custom next-
 *     steps card set" pattern already shipped in this shared lib).
 *
 * On Finish:
 *   1. Resolves the Step-1 document — either the shared `EntityCreationService`
 *      upload path (here `uploadAndCreateDocuments(null, …)`: per file
 *      `PUT /api/obo/me/files/{path}`, because the `sprk_analysis` row does not exist yet
 *      when the bytes move, → durable `sprk_document` → attach; then Document Profile), the
 *      SAME proven path every Create*Wizard uses (WORKSPACE-ENTITY-CREATION-GUIDE.md),
 *      OR the Step-1 existing-record pick.
 *   2. Creates the `sprk_analysis` record: name / description / work-type /
 *      access (owner) / the ADR-024 regarding resolver fields (via
 *      `applyResolverFields`) / `sprk_documentid` (ADR-007 hop — NEVER an SPE
 *      pointer). The payload holds only what the user entered or picked, the
 *      document bind, the regarding keys and the wizard's own run status. The
 *      client maps nothing: "Associate-to" inheritance is applied by the BFF
 *      (field-mapping-server-write-path-r1, FR-16) — the create goes through
 *      `POST /api/v1/child-records/sprk_analysis` and names the chosen
 *      association parent as its `mappingSource`, so the server fills (fill-only,
 *      after probing Read as the caller) what the user did not enter, and the
 *      server's warnings are shown on the success panel.
 *   3. Marks the Analysis `InProgress` ("run the analysis" — see the
 *      "Run analysis" scoping note below) and dispatches the existing
 *      `document-viewer` workspace widget (`widget_load`) to load the file
 *      to a workspace tab.
 *   4. Applies selected next-steps: "Create To Do" reuses
 *      `createTodoRegardingChild` (created through the BFF, which maps
 *      server-side); "Send Email" sends the user-typed subject/body as they are
 *      (empty allowed) with the analysis as the association — the BFF send path
 *      fills an EMPTY subject/body from the `sprk_analysis → sprk_communication`
 *      mapping and never replaces a typed value (FR-17).
 *
 * Scoping note — "run the analysis" (deviation, documented per task-execute
 * Step 8): this task's declared dependencies are 011 (client type) and 012
 * (regarding resolver) ONLY — the session↔Analysis binding + AI execution
 * plumbing (tasks 020–025, two-tier session model, fork-on-analysis) is
 * built by OTHER tasks in this project and is out of this task's scope. This
 * widget marks `sprk_analysisstatus = InProgress` and opens the source file
 * in a workspace tab (both real, verifiable outcomes using only existing,
 * already-registered surfaces) rather than inventing a new session-start
 * contract. See `projects/ai-advanced-capabilities-analysis-hub-r1/notes/
 * task-040-deviations.md`.
 *
 * REGISTRATION OWNERSHIP: per task 040's parallel-execution constraints, task
 * 030 (Analysis hub widget) owns `register-workspace-widgets.ts` and runs
 * AFTER this task. This file is therefore NOT registered here — it is
 * exported as a plain component (default + named) for the hub (030) and the
 * entry-routing task (050) to register/consume.
 *
 * React 19, NOT PCF-safe.
 *
 * @see CreateRecordWizard        — upstream wizard shell (@spaarke/ui-components)
 * @see AssociateToStep           — regarding-lookup UI (rendered inline in Step 2)
 * @see createRecordViaBffWithWarnings — the BFF child-records create (mappingSource + warnings)
 * @see PolymorphicResolverService — applyResolverFields (ADR-024)
 * @see ADR-007  — sprk_documentid → sprk_document SPE hop; no SPE pointers on sprk_analysis
 * @see ADR-012  — Shared component library (reuse, not fork)
 * @see ADR-021  — Fluent UI v9, no hard-coded colors
 * @see ADR-024  — Polymorphic Resolver Pattern — exactly one regarding field
 */

import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Button,
  Dropdown,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Option,
  Radio,
  RadioGroup,
  Spinner,
  Text,
  Textarea,
  makeStyles,
  mergeClasses,
  tokens,
} from '@fluentui/react-components';
import {
  CalendarCheckmarkRegular,
  CheckmarkCircleFilled,
  DismissRegular,
  MailRegular,
  SearchRegular,
} from '@fluentui/react-icons';

// NOTE: barrel imports only (not deep `@spaarke/ui-components/components/...`
// paths) — this package's jest config maps only the exact `@spaarke/
// ui-components` specifier to source (source-mode testing until dist is
// built in CI); deep subpaths do not resolve under that mapping. The barrel
// re-exports every symbol used below (components/index.ts).
import {
  ANALYSIS_REGARDING_TARGETS,
  AddTodoFollowOnStep,
  CreateRecordWizard,
  EMAIL_NOT_SENT_NO_SERVER,
  EMPTY_COMPOSED_EMAIL,
  EMPTY_TODO_FORM,
  EntityCreationService,
  SendEmailFollowOnStep,
  SprkAnalysisStatus,
  SprkAnalysisWorkType,
  applyResolverFields,
  cleanGuid,
  createRecordViaBffWithWarnings,
  createTodoRegardingChild,
  holdComposedEmailUploadsDuring,
  useDiscardComposedEmailUploadsOnClose,
  createWebApiFromDataService,
  discoverNavProps,
  isComposedEmailReady,
  resolveAnalysisFilePreview,
  sendComposedEmail,
  withBffChildWrites,
} from '@spaarke/ui-components';
import type { AuthenticatedFetchFn } from '@spaarke/auth';
import type {
  AnalysisFilePreviewResolution,
  AssociationResult,
  EntityTypeOption,
  FollowOnCardConfig,
  ICreateRecordWizardConfig,
  ICreateTodoFormState,
  IComposedEmail,
  IDataService,
  IEmailComposeHandlers,
  IFinishContext,
  ILookupItem,
  INavigationService,
  IWizardSuccessConfig,
} from '@spaarke/ui-components';

import type { WorkspaceWidgetProps } from '../../types/widget-types';
import type { WidgetState } from '../../types/shared';
import { useDispatchPaneEvent } from '../../events/useDispatchPaneEvent';

// ---------------------------------------------------------------------------
// Analysis-scoped regarding targets (ADR-024) — Matter / Project / Document
// ---------------------------------------------------------------------------
// DERIVED from the canonical single-source `ANALYSIS_REGARDING_TARGETS`
// (`@spaarke/ui-components`, hoisted 2026-07-29 P2). No local catalog restatement —
// the shape adapters below just project the shared catalog into the two lookup
// maps + the AssociateToStep option array this wizard consumes.

const ANALYSIS_REGARDING_ENTITY_TYPES: readonly EntityTypeOption[] = ANALYSIS_REGARDING_TARGETS.map(t => ({
  label: t.label,
  entityType: t.entityType,
}));

const REGARDING_ENTITY_SET_BY_TYPE: Record<string, string> = Object.fromEntries(
  ANALYSIS_REGARDING_TARGETS.map(t => [t.entityType, t.entitySet])
);

const REGARDING_NAVPROP_HINT_BY_TYPE: Record<string, string> = Object.fromEntries(
  ANALYSIS_REGARDING_TARGETS.map(t => [t.entityType, t.navPropHint])
);

// ---------------------------------------------------------------------------
// Analysis-owned session HostContext sentinel (agreements-r1 task 033 / FR-17)
// ---------------------------------------------------------------------------

/**
 * The HostContext `EntityType` sentinel that marks a chat session ANALYSIS-OWNED — the
 * create-time trigger for the durable `sprk_analysis` FK write on the session's
 * `sprk_aichatsummary` anchor row (`ChatDataverseRepository.CreateSessionAsync`), which is
 * what makes the Analysis queryable via `GET /api/ai/chat/sessions/by-analysis/{analysisId}`.
 *
 * ⚠️ FOOTGUN (verified, HUB-R1-REVIEW §2 A5): under this EntityType, `EntityId` carries an
 * `sprk_analysis` GUID — NOT an `sprk_analysisoutput` GUID. NEVER query the output table with
 * it. This is the ONE client-side constant site; the value MUST match the server's triplicated
 * convention (`ChatSessionManager.AnalysisHostContextEntityType` — ChatSessionManager.cs:473 —
 * plus `ChatDataverseRepository.cs` / `AnalysisEndpoints.cs`). Do not re-type the literal at
 * call sites — import this constant.
 */
export const ANALYSIS_SESSION_HOST_ENTITY_TYPE = 'sprk_analysisoutput';

// ---------------------------------------------------------------------------
// Data payload shape
// ---------------------------------------------------------------------------

/**
 * Data delivered to this widget via the workspace SSE event or on mount.
 *
 * `workTypeValue`/`workTypeLabel` are deliberately RAW (Choice integer +
 * display string), not the semantic `AnalysisWorkTypeId` union from
 * `src/solutions/SpaarkeAi/src/types/sprkAnalysis.ts` — that type lives in
 * the SpaarkeAi SOLUTION, which depends on this shared-lib package, not the
 * reverse (ADR-012). The caller (hub/entry, task 030/050, both living in
 * SpaarkeAi) resolves the semantic id to its numeric value before passing it
 * in. Defaults to Agreement Review (100000000) — the only LIVE work type
 * this project ships (Legal Research / Patent Application are hub-owned
 * "coming soon" cards, task 030 — they never reach this widget).
 */
export interface CreateAnalysisWizardData {
  /** Stable identifier for this wizard instance (PaneEventBus routing). */
  wizardId?: string;
  /** BFF API base URL. */
  bffBaseUrl?: string;
  /** Authenticated fetch injected by the shell (wraps MSAL token acquisition). */
  authenticatedFetch?: AuthenticatedFetchFn;
  /** Dataverse data access (host-context create/read — Data Access Decision Criteria). */
  dataService?: IDataService;
  /** Navigation service (regarding + existing-document lookups). */
  navigationService?: INavigationService;
  /** Optional SPE container resolver (unused by this wizard's file step, kept for parity). */
  resolveSpeContainerId?: () => Promise<string>;
  /** `sprk_worktype` Choice integer value. Defaults to 100000000 (Agreement Review). */
  workTypeValue?: number;
  /** Display label for the work type (used in the wizard title). Defaults to "Agreement Review". */
  workTypeLabel?: string;
  /**
   * Optional agreement sub-domain hint (the `sprk_agreementtype.sprk_key`, e.g. `'nda'`)
   * to pre-select in the Agreement Type picker — set when the launch surface already
   * implies the type (e.g. the "NDA Analysis" Quick Start card). Falls back to the
   * registry's fallback row (`sprk_isfallback`) when absent.
   */
  defaultSubDomain?: string;
  /** Search callback for the Access (owner) lookup — searches systemuser. */
  searchUsers?: (query: string) => Promise<ILookupItem[]>;
  /**
   * Send Email step composer handlers (task 182, D-219): recipient pane, record lookup, upload, templates, AI draft.
   * The Xrm host builds them (`createXrmEmailComposeHandlers`); a missing handler hides its feature.
   */
  emailComposeHandlers?: IEmailComposeHandlers;
  /** Search callback for the To Do Assignee lookup — searches contact/systemuser per host convention. */
  searchAssignees?: (query: string) => Promise<ILookupItem[]>;
  /**
   * Optional launch-context pre-fill (FR-14 2b: record→wizard launch). When
   * supplied, the regarding lookup starts pre-selected to this record; the
   * user may still change or clear it.
   */
  initialAssociation?: AssociationResult;
  /** Optional session id for correlation on the dispatched document-viewer event. */
  sessionId?: string;
  /**
   * ai-advanced-capabilities-analysis-hub-r1 (tabbed Quick Start): render mode.
   * `true` (default) = full-page embedded tab (the original task-040 behavior);
   * `false` = the wizard renders as its OWN Fluent Dialog (a MODAL) via
   * `CreateRecordWizard embedded={false}`. WorkspacePane sets `false` when it
   * hosts the wizard from the Quick Start "Agreement Review" card so the wizard
   * does NOT occupy a workspace tab — on finish it opens its result tab as usual.
   */
  embedded?: boolean;
  /**
   * ai-advanced-capabilities-analysis-hub-r1: called when the wizard closes in
   * MODAL mode (`embedded === false`) so the host can UNMOUNT it. No-op / unused
   * in embedded/tab mode (the tab persists its own completion panel). Provided by
   * WorkspacePane's Create Analysis modal host.
   */
  onRequestClose?: () => void;
}

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    height: '100%',
    minHeight: 0,
    padding: tokens.spacingHorizontalM,
    backgroundColor: tokens.colorNeutralBackground1,
    boxSizing: 'border-box',
  },
  wizardContainer: {
    display: 'flex',
    flexDirection: 'column',
    flex: 1,
    minHeight: 0,
    overflow: 'hidden',
  },
  centered: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    flex: 1,
    gap: tokens.spacingVerticalM,
    color: tokens.colorNeutralForeground3,
  },
  detailsStep: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
  },
  // Assigned Attorney / Paralegal share one row (UAT round 3).
  assignRow: {
    display: 'flex',
    gap: tokens.spacingHorizontalM,
  },
  assignField: {
    flex: 1,
    minWidth: 0,
  },
  stepTitle: {
    color: tokens.colorNeutralForeground1,
    marginBottom: tokens.spacingVerticalXS,
  },
  stepSubtitle: {
    color: tokens.colorNeutralForeground3,
    marginBottom: tokens.spacingVerticalS,
  },
});

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

const EMPTY_SEARCH = () => Promise.resolve([] as ILookupItem[]);

/**
 * Standard Fluent lookup field (ai-advanced-capabilities-analysis-hub-r1 UAT round 3):
 * a read-only `Input` that shows the picked record's name (or a `---` placeholder) with
 * a trailing lookup (search) icon — the same affordance as an OOB Dataverse lookup. The
 * whole field OR the icon opens the OOB right-side lookup pane (caller's `onPick` →
 * `navigationService.openLookup`); once selected, the trailing icon becomes a Clear (×).
 * Used for Assigned Attorney / Paralegal (both `contact` lookups).
 */
interface ContactLookupControlProps {
  value: ILookupItem | null;
  onPick: () => void;
  onClear: () => void;
  disabled?: boolean;
  placeholder?: string;
}

const ContactLookupControl: React.FC<ContactLookupControlProps> = ({
  value,
  onPick,
  onClear,
  disabled,
  placeholder,
}) => (
  <Input
    readOnly
    value={value?.name ?? ''}
    placeholder={placeholder ?? '---'}
    disabled={disabled}
    onClick={disabled ? undefined : onPick}
    input={{ style: { cursor: disabled ? 'default' : 'pointer' } }}
    contentAfter={
      value ? (
        <Button
          appearance="transparent"
          size="small"
          icon={<DismissRegular />}
          aria-label="Clear selection"
          disabled={disabled}
          onClick={e => {
            e.stopPropagation();
            onClear();
          }}
        />
      ) : (
        <Button
          appearance="transparent"
          size="small"
          icon={<SearchRegular />}
          aria-label="Open lookup"
          disabled={disabled}
          onClick={e => {
            e.stopPropagation();
            onPick();
          }}
        />
      )
    }
  />
);

/**
 * A selectable row from the `sprk_agreementtype` reference table (the data-driven
 * agreement sub-domain registry — rows owned by agreements-r1). `key` is the stable
 * `sprk_key` slug carried as `subDomain` in the launch envelope; `id` is the lookup GUID.
 */
interface AgreementTypeRow {
  id: string;
  key: string;
  name: string;
  isFallback: boolean;
}

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

const CreateAnalysisWizardWidget: React.FC<WorkspaceWidgetProps<CreateAnalysisWizardData>> = ({
  data,
  isLoading,
  error,
  className,
}) => {
  const styles = useStyles();
  const dispatch = useDispatchPaneEvent();

  // ── Analysis Details form state (name / description / attorney / paralegal) ──
  // UAT (2026-07-30): 'Access' (ownerid) removed; 'Associate To' moved to a
  // dedicated FIRST step (config.associateToStep). Assigned Attorney / Paralegal
  // are `contact` lookups opened via the OOB right-side lookup pane
  // (navigationService.openLookup), NOT inline typeahead.
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [attorney, setAttorney] = useState<ILookupItem | null>(null);
  const [paralegal, setParalegal] = useState<ILookupItem | null>(null);
  // Transient OOB-lookup error (a failed pane open degrades to an inline notice).
  const [lookupError, setLookupError] = useState<string | null>(null);

  const nameRef = useRef(name);
  nameRef.current = name;
  const descriptionRef = useRef(description);
  descriptionRef.current = description;
  // The files the last Finish filed, kept for a retry: when the analysis create fails after them, pressing Finish again
  // must not file the same files a second time.
  const filedRef = useRef<{
    key: string;
    filed: Awaited<ReturnType<EntityCreationService['uploadAndCreateDocuments']>>;
  } | null>(null);
  const attorneyRef = useRef(attorney);
  attorneyRef.current = attorney;
  const paralegalRef = useRef(paralegal);
  paralegalRef.current = paralegal;

  // ── Agreement Type (sub-domain) picker — reads the sprk_agreementtype registry ──
  const [agreementTypes, setAgreementTypes] = useState<AgreementTypeRow[]>([]);
  const [selectedAgreementTypeId, setSelectedAgreementTypeId] = useState<string | null>(null);
  const selectedAgreementTypeIdRef = useRef<string | null>(null);
  selectedAgreementTypeIdRef.current = selectedAgreementTypeId;

  // ── Review depth (ai-advanced-capabilities-agreements-r1 task 070, UAT2 review-depth selector) ──
  // Small, additive wizard-door affordance alongside the Agreement Type picker: Quick (~20s fast
  // model scan) vs Thorough (~2-3min gpt-5 reasoning; DEFAULT — the legal-quality default per
  // project constraint). Only meaningful when the finish flow arms the auto-run bridge (task 033 —
  // same gating as `autoRunReview`: agreement work-type + a picked sub-domain); rendered
  // unconditionally in this step for simplicity (matches the Agreement Type field's own always-
  // rendered-for-this-work-type placement) — a picked value on a non-agreement work type is simply
  // never read (composeSessionId/autoRunReview never arm without a resolved subDomain).
  const [reviewDepth, setReviewDepth] = useState<'quick' | 'thorough'>('thorough');
  const reviewDepthRef = useRef<'quick' | 'thorough'>('thorough');
  reviewDepthRef.current = reviewDepth;

  // ── Next-steps state (Send Email / Create To Do) ────────────────────────
  const [email, setEmail] = useState<IComposedEmail>(EMPTY_COMPOSED_EMAIL);
  const [todoForm, setTodoForm] = useState<ICreateTodoFormState>(EMPTY_TODO_FORM);

  const emailRef = useRef(email);
  emailRef.current = email;
  const todoFormRef = useRef(todoForm);
  todoFormRef.current = todoForm;

  // ── Completion state ─────────────────────────────────────────────────────
  const [isOpen, setIsOpen] = useState(true);
  const [isCompleted, setIsCompleted] = useState(false);
  // Task 220 (#2813): when the wizard closes (with or without Finish), delete the files the Send Email step uploaded that
  // no sent email references.
  useDiscardComposedEmailUploadsOnClose(isOpen, emailRef);
  const [completedName, setCompletedName] = useState('');

  const embedded = data?.embedded ?? true;
  const onRequestClose = data?.onRequestClose;

  const handleClose = useCallback(() => {
    setIsOpen(false);
    setIsCompleted(true);
    // Modal mode: ask the host (WorkspacePane) to unmount us. No-op in tab mode
    // (onRequestClose is only supplied by the modal host).
    onRequestClose?.();
  }, [onRequestClose]);

  // ── Derived config (search callbacks, webApi adapter) ───────────────────
  const dataService = data?.dataService;
  const authFetch = data?.authenticatedFetch;
  const bffBaseUrl = data?.bffBaseUrl;
  const navigationService = data?.navigationService;
  const workTypeValue = data?.workTypeValue ?? SprkAnalysisWorkType.AgreementAnalysis; // Agreement Review
  const workTypeLabel = data?.workTypeLabel ?? 'Agreement Review';

  const webApiAdapter = useMemo(() => (dataService ? createWebApiFromDataService(dataService) : null), [dataService]);
  const searchUsers = data?.searchUsers ?? EMPTY_SEARCH;
  // eslint-disable-next-line @typescript-eslint/no-unnecessary-condition -- same guarded read as every `data?.` above: a registry mount can pass no widget data at runtime
  const emailComposeHandlers = data?.emailComposeHandlers;
  const searchAssignees = data?.searchAssignees ?? data?.searchUsers ?? EMPTY_SEARCH;

  const handleSearchAssignees = useCallback((query: string) => searchAssignees(query), [searchAssignees]);

  // Assigned Attorney / Paralegal — open the OOB right-side `contact` lookup pane
  // (navigationService.openLookup, ADR: OOB modal over inline typeahead). Both
  // columns (`sprk_assignedattorney1` / `sprk_assignedparalegal1`) target `contact`.
  const handlePickContact = useCallback(
    async (setter: (v: ILookupItem | null) => void): Promise<void> => {
      if (!navigationService) return;
      setLookupError(null);
      try {
        const results = await navigationService.openLookup({ entityType: 'contact', allowMultiSelect: false });
        if (results && results.length > 0) {
          setter({ id: results[0].id, name: results[0].name });
        }
      } catch (err) {
        setLookupError(err instanceof Error ? err.message : 'Could not open the lookup. Please try again.');
      }
    },
    [navigationService]
  );

  // ── Load the Agreement Type registry (sprk_agreementtype) for the picker ────
  // Data-driven: only `sprk_isselectable` rows appear; default selection is the
  // launch hint (defaultSubDomain → sprk_key) else the fallback row (sprk_isfallback).
  // The lookup is optional — an unavailable/empty table leaves the picker blank and
  // the analysis still creates.
  const defaultSubDomain = data?.defaultSubDomain;
  useEffect(() => {
    if (!dataService) return;
    let cancelled = false;
    void (async () => {
      try {
        const result = await dataService.retrieveMultipleRecords(
          'sprk_agreementtype',
          '?$select=sprk_agreementtypeid,sprk_key,sprk_name,sprk_isfallback' +
            '&$filter=sprk_isselectable eq true&$orderby=sprk_name'
        );
        if (cancelled) return;
        const rows: AgreementTypeRow[] = (result.entities ?? []).map((e: Record<string, unknown>) => ({
          id: String(e.sprk_agreementtypeid ?? ''),
          key: String(e.sprk_key ?? ''),
          name: String(e.sprk_name ?? '(unnamed)'),
          isFallback: Boolean(e.sprk_isfallback),
        }));
        setAgreementTypes(rows);
        const byHint = defaultSubDomain ? rows.find(r => r.key === defaultSubDomain) : undefined;
        const initial = byHint ?? rows.find(r => r.isFallback) ?? null;
        if (initial) setSelectedAgreementTypeId(initial.id);
      } catch {
        // Reference table unavailable (dev / not yet seeded) — picker stays empty.
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [dataService, defaultSubDomain]);

  // ── Next-steps card set: Send Email / Create To Do (spec FR-12) ─────────
  const followOnCards: FollowOnCardConfig[] = useMemo(
    () => [
      {
        id: 'send-email',
        label: 'Send Notification Email',
        stepLabel: 'Send Email',
        icon: <MailRegular fontSize={28} />,
        description: 'Compose and queue an introductory email about this analysis.',
        // Task 182 (D-219): the shared EmailComposer, compose-only; sent at Finish, filed under the analysis.
        // Task 028 (FR-17, owner 2026-11-25): the subject and message may be left empty; the server fills an empty one
        // from the analysis mapping at send, and refuses the send when nothing filled it (the analysis is kept).
        canAdvance: () => isComposedEmailReady(emailRef.current, { allowEmptySubjectAndBody: true }),
        renderStep: () => (
          <SendEmailFollowOnStep
            value={emailRef.current}
            onChange={setEmail}
            allowEmptySubjectAndBody
            composeHandlers={emailComposeHandlers}
            onSearchRecipients={searchUsers}
            subtitle="The email is sent when you finish the wizard, from the mailbox chosen in From, and is filed under the new analysis. Leave the subject or message empty to have a configured Field Mapping profile fill it from the analysis; if nothing fills it, the email is not sent."
          />
        ),
      },
      {
        id: 'add-todo',
        label: 'Create To Do',
        stepLabel: 'Create To Do',
        icon: <CalendarCheckmarkRegular fontSize={28} />,
        description: 'Create a to do linked to this analysis.',
        renderStep: () =>
          dataService ? (
            <AddTodoFollowOnStep
              dataService={dataService}
              navigationService={navigationService}
              formValues={todoFormRef.current}
              onFormValuesChange={setTodoForm}
              onSearchAssignees={handleSearchAssignees}
            />
          ) : (
            <Text size={300}>To Do creation is not configured for this wizard.</Text>
          ),
      },
    ],
    [dataService, navigationService, searchUsers, handleSearchAssignees, emailComposeHandlers]
  );

  // ── Wizard config ────────────────────────────────────────────────────────
  const config: ICreateRecordWizardConfig | null = useMemo(() => {
    if (!dataService || !webApiAdapter) return null;

    return {
      title: `Create ${workTypeLabel} Analysis`,
      entityLabel: 'analysis',
      filesStepSubtitle: 'Upload the document to analyze, or select an existing one.',

      // Step 1 (UAT 2026-07-30): "Associate To" is now a dedicated FIRST step via
      // CreateRecordWizard's built-in `associateToStep` (mirrors Create New Matter).
      // Footer Cancel | Back | Skip | Next comes free from WizardShell; the step's
      // Next is enabled once a record is selected, Skip bypasses it. `initialAssociation`
      // (entry case 2b — opened in a Matter/Project) pre-fills the picker.
      associateToStep: navigationService
        ? {
            entityTypes: ANALYSIS_REGARDING_ENTITY_TYPES as EntityTypeOption[],
            navigationService,
            initialAssociation: data?.initialAssociation,
          }
        : undefined,

      // Step 2: Add file(s) — REQUIRED (UAT #4): the analysis IS a document review,
      // so onFinish cannot proceed without a doc. Skip is hidden; Next gates on a
      // file or an existing-Document pick.
      requireFilesStep: true,

      // Step 2 extension (task 040): "select existing Document" alongside upload.
      existingRecordPicker: navigationService
        ? {
            navigationService,
            entityType: 'sprk_document',
            entityLabel: 'Document',
          }
        : undefined,

      // Step 3: Analysis Details — name + description + Assigned Attorney / Paralegal.
      // (UAT #5: the description sits on its own line below the title; UAT #6: 'Access'
      // removed, two `contact` lookups added, opened via the OOB right-side pane.)
      infoStep: {
        id: 'analysis-details',
        label: 'Analysis Details',
        canAdvance: () => nameRef.current.trim() !== '',
        renderContent: () => (
          <div className={styles.detailsStep}>
            <div>
              <Text as="h2" size={500} weight="semibold" className={styles.stepTitle}>
                Analysis Details
              </Text>
              <Text as="p" size={200} block className={styles.stepSubtitle}>
                Set the name, description, and assignments for this analysis.
              </Text>
            </div>

            {lookupError && (
              <MessageBar intent="error">
                <MessageBarBody>{lookupError}</MessageBarBody>
              </MessageBar>
            )}

            <Field label="Name" required>
              <Input
                value={name}
                onChange={(_, v) => setName(v.value)}
                placeholder="e.g. MSA Review — Acme Corp"
                aria-label="Analysis name"
              />
            </Field>

            <Field label="Description">
              <Textarea
                value={description}
                onChange={(_, v) => setDescription(v.value)}
                placeholder="Optional description"
                rows={3}
                aria-label="Analysis description"
              />
            </Field>

            <Field label="Agreement Type">
              <Dropdown
                aria-label="Agreement type"
                placeholder="Select agreement type"
                disabled={agreementTypes.length === 0}
                value={agreementTypes.find(r => r.id === selectedAgreementTypeId)?.name ?? ''}
                selectedOptions={selectedAgreementTypeId ? [selectedAgreementTypeId] : []}
                onOptionSelect={(_, d) => setSelectedAgreementTypeId(d.optionValue ?? null)}
              >
                {agreementTypes.map(r => (
                  <Option key={r.id} value={r.id} text={r.name}>
                    {r.name}
                  </Option>
                ))}
              </Dropdown>
            </Field>

            {workTypeValue === SprkAnalysisWorkType.AgreementAnalysis && (
              <Field label="Review Depth">
                <RadioGroup
                  aria-label="Review depth"
                  layout="horizontal"
                  value={reviewDepth}
                  onChange={(_, d) => setReviewDepth(d.value === 'quick' ? 'quick' : 'thorough')}
                >
                  <Radio value="quick" label="Quick (~20 sec)" />
                  <Radio value="thorough" label="Thorough (~2–3 min) — recommended" />
                </RadioGroup>
              </Field>
            )}

            <div className={styles.assignRow}>
              <Field label="Assigned Attorney" className={styles.assignField}>
                <ContactLookupControl
                  value={attorney}
                  onPick={() => handlePickContact(setAttorney)}
                  onClear={() => setAttorney(null)}
                  disabled={!navigationService}
                />
              </Field>

              <Field label="Assigned Paralegal" className={styles.assignField}>
                <ContactLookupControl
                  value={paralegal}
                  onPick={() => handlePickContact(setParalegal)}
                  onClear={() => setParalegal(null)}
                  disabled={!navigationService}
                />
              </Field>
            </div>
          </div>
        ),
      },

      followOnCards,

      resolveSpeContainerId: data?.resolveSpeContainerId,

      // Task 220: the Send Email step's uploads are held from the first moment of Finish (record creation runs before
      // the send), so closing during "Creating…" cannot delete what the send is about to carry.
      onFinish: (context: IFinishContext): Promise<IWizardSuccessConfig> => {
        // The uploaded files' Document Profile requests (bff-performance-r1 FR-03): they go out once the documents exist,
        // and the Finish ends after them whatever its outcome, so none is left running behind a failed Finish.
        let documentProfile: Promise<void> = Promise.resolve();
        return holdComposedEmailUploadsDuring(emailRef.current, async (): Promise<IWizardSuccessConfig> => {
          const finishName = nameRef.current.trim();
          if (!finishName) {
            throw new Error('Please enter a name for the analysis.');
          }

          // -- Step 1: resolve the document (upload OR selected-existing) -----
          let documentId: string | null = null;
          let documentName = finishName;
          // SPE pointer for opening the document in the editable Compose surface (Phase 1).
          let speDriveItemId: string | undefined;
          let speDriveId: string | undefined;

          if (context.selectedExistingRecord) {
            documentId = context.selectedExistingRecord.recordId;
            documentName = context.selectedExistingRecord.recordName;
            // Resolve the SPE pointer from the picked sprk_document (mirrors DocumentComposeLaunch).
            try {
              const docRec = await dataService.retrieveRecord(
                'sprk_document',
                documentId,
                '?$select=sprk_filename,sprk_graphitemid,sprk_graphdriveid'
              );
              speDriveItemId = docRec['sprk_graphitemid'] as string | undefined;
              speDriveId = docRec['sprk_graphdriveid'] as string | undefined;
              documentName = (docRec['sprk_filename'] as string | undefined) ?? documentName;
            } catch {
              /* pointer unavailable — the compose open falls back to the read-only viewer below */
            }
          } else if (context.uploadedFiles.length > 0) {
            if (!authFetch || !bffBaseUrl || !webApiAdapter) {
              throw new Error('Document upload is not available right now. Please try again shortly.');
            }
            // 🔴 PARENTLESS UPLOAD. Task 076: the `sprk_analysis` row does not exist yet — it is
            // created further down, and the document it needs must exist first. So this uses the
            // record-LESS route (`PUT /api/obo/me/files/{path}`) and the SERVER derives the container
            // from the acting user's business unit. Task 076's classification (project notes
            // `task-076-client-cutover-and-supplier-classification.md:54-55`) reads this as legitimately
            // parentless, alongside EmailComposer's local-attachment flow — the only other caller of
            // `uploadFilesWithoutRecord` at HEAD.
            //
            // The client-side `context.speContainerId` guard is GONE: the client no longer resolves a
            // container, so it is not in a position to report one missing. If none can be derived the
            // server refuses with its own explanation, which surfaces through `uploadResult.errors`
            // below.
            //
            // Reuse the shared EntityCreationService — the SAME proven upload path every other
            // Create*Wizard uses (Matter/Project/Event/Invoice/WorkAssignment). See
            // docs/guides/WORKSPACE-ENTITY-CREATION-GUIDE.md §Step 4:
            //   uploadAndCreateDocuments(null, …) → per file: PUT /api/obo/me/files/{path} (record-less),
            //   then a durable sprk_document + attach; then Document Profile analysis (auto)
            // This REPLACES a bespoke POST /api/documents/upload call that targeted a NON-EXISTENT
            // BFF endpoint (§11 reuse violation caught in the 2026-07-29 duplicate-component audit).
            const entityService = new EntityCreationService(webApiAdapter, authFetch, bffBaseUrl);

            // One chain per file (upload → STANDALONE sprk_document → attach), several at once
            // (bff-performance-r1 FR-03): each file's document is created as soon as its own upload
            // finishes. `null` = the record-less upload route. Empty navigationProperty → no parent
            // @odata.bind: the Analysis is the SUBJECT-owner via its sprk_documentid lookup (ADR-007),
            // not a parent of the document — so no child binding. No `containerId` option —
            // `sprk_graphdriveid` is taken from the drive the SERVER reported on the upload response
            // (the same value `speDriveId` below reads).
            const filedKey = JSON.stringify(context.uploadedFiles.map(f => f.id));
            const filed =
              filedRef.current?.key === filedKey
                ? filedRef.current.filed
                : await entityService.uploadAndCreateDocuments(null, context.uploadedFiles, {
                    parentEntityName: '',
                    parentEntityId: '',
                    navigationProperty: '',
                  });
            const uploadResult = filed.upload;
            const docResult = filed.documents;
            // The Document Profile requests overlap the analysis create below; the Finish ends after them.
            documentProfile = filed.documentProfile;
            if (uploadResult.uploadedFiles.length === 0) {
              const firstErr = uploadResult.errors[0]?.error ?? 'unknown error';
              throw new Error(`Document upload failed: ${firstErr}`);
            }

            // The PRIMARY document is the first file the user chose that has a document. The result
            // lists drop a file whose upload or create failed, so position 0 of `uploadedFiles`,
            // `createdDocumentIds` and `context.uploadedFiles` are NOT the same file once any file
            // fails: every value is looked up by the file's own id (`clientFileId`) instead.
            // A file with no document has no entry, so a lookup by file id can be `undefined`.
            const documentIdByFile: Record<string, string | undefined> = docResult.documentIdByClientFileId ?? {};
            const primaryFile = context.uploadedFiles.find(f => documentIdByFile[f.id] !== undefined);
            const primaryUpload = primaryFile
              ? uploadResult.uploadedFiles.find(u => u.clientFileId === primaryFile.id)
              : undefined;
            if (!primaryFile || !primaryUpload) {
              const firstWarn = docResult.warnings[0] ?? 'the document record could not be created';
              throw new Error(`Document upload succeeded but ${firstWarn}.`);
            }
            filedRef.current = { key: filedKey, filed };
            documentId = documentIdByFile[primaryFile.id] ?? null;
            // The SPE pointer of that same file (id = drive-item, driveId = drive), so the
            // document opens in the editable Compose surface (Phase 1).
            speDriveItemId = primaryUpload.id;
            speDriveId = primaryUpload.driveId;
            documentName = primaryFile.name || finishName;
          }

          if (!documentId) {
            throw new Error('Please attach a document or select an existing one before finishing.');
          }

          // -- Build the sprk_analysis create payload --------------------------
          const payload: Record<string, unknown> = {
            sprk_name: finishName,
            sprk_description: descriptionRef.current.trim() || null,
            sprk_worktype: workTypeValue,
            // "Run the analysis" (scoped per this widget's header doc comment):
            // mark InProgress — the session/AI-execution binding is owned by
            // other tasks in this project (020–025).
            sprk_analysisstatus: SprkAnalysisStatus.InProgress,
            'sprk_documentid@odata.bind': `/sprk_documents(${documentId})`,
          };

          const warnings: string[] = [];

          // -- Assigned Attorney / Paralegal (both `contact` lookups, UAT #6) --------
          // Bind via the discovered PascalCase nav-props (`sprk_AssignedAttorney1` /
          // `sprk_AssignedParalegal1`) → `/contacts(id)`, the SAME pattern matterService
          // uses. Discovery is best-effort; the hardcoded PascalCase fallback matches
          // the schema names when discovery is unavailable (e.g. dev).
          const attorneyPick = attorneyRef.current;
          const paralegalPick = paralegalRef.current;
          if (attorneyPick?.id || paralegalPick?.id) {
            let assignNavProps: Awaited<ReturnType<typeof discoverNavProps>> = [];
            try {
              assignNavProps = await discoverNavProps('sprk_analysis');
            } catch {
              /* fall through to hardcoded nav-prop names below */
            }
            const navPropFor = (col: string, fallback: string): string =>
              assignNavProps.find(e => e.columnName === col)?.navPropName ?? fallback;
            if (attorneyPick?.id) {
              payload[`${navPropFor('sprk_assignedattorney1', 'sprk_AssignedAttorney1')}@odata.bind`] =
                `/contacts(${cleanGuid(attorneyPick.id)})`;
            }
            if (paralegalPick?.id) {
              payload[`${navPropFor('sprk_assignedparalegal1', 'sprk_AssignedParalegal1')}@odata.bind`] =
                `/contacts(${cleanGuid(paralegalPick.id)})`;
            }
          }

          // -- Agreement sub-domain (A1/A2): bind the sprk_agreementtype lookup — the
          // level-2 type the review machine orients on. Same discover-nav-prop pattern
          // as the assignees; PascalCase fallback matches the schema name when metadata
          // discovery is unavailable (e.g. dev).
          const agreementTypeId = selectedAgreementTypeIdRef.current;
          if (agreementTypeId) {
            let atNavProps: Awaited<ReturnType<typeof discoverNavProps>> = [];
            try {
              atNavProps = await discoverNavProps('sprk_analysis');
            } catch {
              /* fall through to hardcoded nav-prop name below */
            }
            // The lookup ATTRIBUTE on sprk_analysis is `sprk_agreementtype` (OData
            // `_sprk_agreementtype_value`); `sprk_agreementtypeid` is the reference table's PK.
            // discoverNavProps keys on the attribute logical name; fallback = PascalCase nav-prop.
            const atNavProp =
              atNavProps.find(e => e.columnName === 'sprk_agreementtype')?.navPropName ?? 'sprk_AgreementType';
            payload[`${atNavProp}@odata.bind`] = `/sprk_agreementtypes(${cleanGuid(agreementTypeId)})`;
          }

          // -- Associate-to: ADR-024 resolver fields + Field-Mapping inheritance --
          // Association now comes from the dedicated "Associate To" first step
          // (config.associateToStep → IFinishContext.association), not a local field.
          const finishAssociation = context.association;
          let mappingSource: { entity: string; id: string } | undefined;
          if (finishAssociation) {
            const entitySet = REGARDING_ENTITY_SET_BY_TYPE[finishAssociation.entityType];
            const navPropHint = REGARDING_NAVPROP_HINT_BY_TYPE[finishAssociation.entityType];
            if (entitySet) {
              try {
                const navProps = await discoverNavProps('sprk_analysis');
                await applyResolverFields(
                  webApiAdapter,
                  payload,
                  navProps,
                  finishAssociation.entityType,
                  entitySet,
                  finishAssociation.recordId,
                  finishAssociation.recordName,
                  navPropHint
                );
              } catch (err) {
                warnings.push(
                  `Could not link the regarding record (${err instanceof Error ? err.message : 'unknown error'}).`
                );
              }
            }

            // The association parent is also the mapping source: the server maps from it (fill-only), after probing Read
            // as the caller (FR-04). The client maps nothing.
            mappingSource = { entity: finishAssociation.entityType, id: cleanGuid(finishAssociation.recordId) };
          }

          // -- Create the sprk_analysis record ---------------------------------
          // UAC-r2 task 147 r1 (owner round 28 item 1): the analysis (and its follow-on To Do) is created through the BFF
          // (G5) — the server decides the owner; nothing is created as the user. A refusal surfaces the server's message.
          // field-mapping-server-write-path-r1 task 028 (FR-16): the association parent is named as the `mappingSource`
          // (`?mappingSourceEntity=&mappingSourceId=`), so the server fills what the user did not enter; its warnings
          // (a mapped value not written, a source that could not be read) are shown like any other.
          if (!authFetch || !bffBaseUrl) {
            throw new Error('Creating the analysis is not available right now. Please try again shortly.');
          }
          const childWrites = withBffChildWrites(dataService, authFetch, bffBaseUrl);
          const created = await createRecordViaBffWithWarnings(
            authFetch,
            bffBaseUrl,
            'sprk_analysis',
            payload,
            mappingSource ? { mappingSource } : undefined
          );
          const analysisId = created.id;
          warnings.push(...created.warnings);

          // -- Follow-on: Create To Do (Field-Mapping-driven internally via
          //    TodoService.createTodo — task 021) --------------------------------
          if (context.selectedActions.includes('add-todo') && todoFormRef.current.title.trim()) {
            try {
              const todoResult = await createTodoRegardingChild(
                childWrites,
                todoFormRef.current,
                {
                  entityType: 'sprk_analysis',
                  recordId: analysisId,
                  recordName: finishName,
                },
                authFetch,
                bffBaseUrl
              );
              if (!todoResult.success) {
                warnings.push(
                  `To do could not be created (${todoResult.errorMessage ?? 'Unknown error'}). ` +
                    'You can create it manually from the analysis record.'
                );
              } else if (todoResult.warnings?.length) {
                warnings.push(...todoResult.warnings.map(w => `[Field Mapping] ${w}`));
              }
            } catch (err) {
              const message = err instanceof Error ? err.message : 'Unknown error';
              warnings.push(
                `To do could not be created (${message}). You can create it manually from the analysis record.`
              );
            }
          }

          // -- Follow-on: Send Email (the server fills an empty subject/body from the mapping at send) --
          if (context.selectedActions.includes('send-email') && emailRef.current.to.length > 0) {
            // field-mapping-server-write-path-r1 task 028 (FR-17): the user-typed subject and body go as they are (empty
            // allowed). The send path fills an EMPTY one from the sprk_analysis -> sprk_communication mapping; a typed
            // value is never replaced. The client computes no mapped text.
            // Task 182 (D-219): the composer's request path (From, To, Cc, Bcc, attachments), filed under the analysis.
            const composed = emailRef.current;
            const emailResult = await sendComposedEmail(composed, {
              associations: [{ entityType: 'sprk_analysis', entityId: analysisId, entityName: finishName }],
              authenticatedFetch: authFetch,
              bffBaseUrl,
              onResolveShareLink: emailComposeHandlers?.onResolveShareLink,
              allowEmptySubjectAndBody: true,
            });
            if (!emailResult.success && emailResult.warning) warnings.push(emailResult.warning);
          } else if (context.selectedActions.includes('send-email') && emailRef.current.to.length > 0) {
            warnings.push(EMAIL_NOT_SENT_NO_SERVER);
          }

          // -- Open the document in the EDITABLE Compose/TipTap surface (Phase 1, UAT
          // round 5) so the analysis surface IS the review surface, not a read-only
          // preview. Requires BOTH the SPE drive-item id and drive id (ComposeEditor
          // contract; mirrors DocumentComposeLaunch). Falls back to the read-only
          // document-viewer when the SPE pointer is incomplete.
          const analysisActiveWorkType =
            workTypeValue === SprkAnalysisWorkType.AgreementAnalysis ? 'agreement-analysis' : undefined;
          // agreements-r1 contract A3: carry the picked agreement sub-domain (sprk_key) so the
          // review machine opens ORIENTED (binds the type's knowledge pack) instead of re-inferring.
          const selectedSubDomain = agreementTypes.find(r => r.id === selectedAgreementTypeIdRef.current)?.key;

          // -- FR-17 (agreements-r1 task 033, path B-i): mint the ANALYSIS-OWNED compose session --
          // The wizard-finish flow has no chat session yet; minting it HERE — document-anchored
          // (`documentId` = the durable sprk_document GUID) and Analysis-owned (HostContext sentinel)
          // — does three things at once:
          //   1. DURABLE BIND: `CreateSessionAsync`'s create-time FK write stamps `sprk_analysis` on
          //      the session's `sprk_aichatsummary` row → the session is visible via
          //      `GET /sessions/by-analysis/{analysisId}` (the FR-17 durable-bind acceptance; the
          //      promote silent-FK gap is bypassed entirely — no promote call, hub fix 2f8f11123
          //      hardens the fallback path).
          //   2. SESSION COINCIDENCE: the seed's `composeSessionId` below threads into
          //      `ComposeWorkspace`'s Load request (`?sessionId=`), whose resume path
          //      (`ComposeService.LoadAsync` — `IsSameCrossVersionBinding` on DocumentId) RESUMES
          //      this session as the DOCUMENT session. Chat session ≡ document session, exactly like
          //      the shipped upload-mount door "by construction" — so the DEF-10 register's file
          //      upload, the review dispatch's `sessionIdOverride`, and ComposeWorkspace's
          //      compose-outputs read all target ONE session (no file-id impedance, DEF-09 holds).
          //   3. ADOPTION HAND-OFF: ConversationPane's workspace listener adopts this session as the
          //      pane's active chat session, so the Assistant sees the file + review conversation.
          // Failure is NON-FATAL and DISTINCT (ADR-019): the wizard still succeeds, Compose still
          // opens (shipped behavior), and the warning below tells the user the review must be
          // started manually — no silent partial success, no orphan (the Analysis is already
          // consistent and durable at this point).
          let composeSessionId: string | undefined;
          if (analysisActiveWorkType && speDriveItemId && speDriveId) {
            // ADR-044: bare-lowercase GUIDs. The session's DocumentId must ORDINAL-match the
            // server's resume bindingId (`DocumentRecordId.Value.ToString()` — "D" lowercase).
            const cleanDocumentId = cleanGuid(documentId);
            const cleanAnalysisId = cleanGuid(analysisId);
            try {
              const sessionResp = await authFetch(`${bffBaseUrl}/api/ai/chat/sessions`, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({
                  documentId: cleanDocumentId,
                  hostContext: {
                    entityType: ANALYSIS_SESSION_HOST_ENTITY_TYPE,
                    entityId: cleanAnalysisId,
                    entityName: finishName,
                  },
                }),
              });
              // A non-2xx THROWS (ApiError) → the catch degrades to the warning below.
              const sessionJson = (await sessionResp.json()) as { sessionId?: string };
              composeSessionId =
                typeof sessionJson?.sessionId === 'string' && sessionJson.sessionId.length > 0
                  ? sessionJson.sessionId
                  : undefined;
            } catch {
              /* degrade to the warning below — the wizard result is already durable */
            }
            if (!composeSessionId) {
              warnings.push(
                'The review could not be started automatically — open the document and ask the Assistant to review it.'
              );
            }
          }

          if (speDriveItemId && speDriveId) {
            dispatch('workspace', {
              type: 'widget_load',
              widgetType: 'compose',
              widgetData: {
                compose: {
                  speDriveItemId,
                  speDriveId,
                  sprkDocumentId: documentId,
                  fileName: documentName,
                  ...(analysisActiveWorkType ? { activeWorkType: analysisActiveWorkType } : {}),
                  ...(selectedSubDomain ? { subDomain: selectedSubDomain } : {}),
                  // FR-17 (task 033) hand-off: the Analysis-owned session (adopt + resume as the
                  // document session) + the analysisId it is durably bound to. `autoRunReview`
                  // arms ConversationPane's explicit review door (runExplicit on the picked
                  // sub-domain's pack) — only when a sub-domain was actually picked (a
                  // deterministic explicit run needs a subDomainKey; without one the user
                  // triggers the review conversationally, classifier-gated, as today).
                  ...(composeSessionId
                    ? {
                        composeSessionId,
                        analysisId: cleanGuid(analysisId),
                        // ai-advanced-capabilities-agreements-r1 task 070 (UAT2 review-depth selector):
                        // `reviewDepth` rides alongside `autoRunReview` so ConversationPane's wizard
                        // hand-off listener can call `runExplicit` with the depth already decided —
                        // no post-open depth-choice ask (would defeat the auto-run's whole point).
                        ...(selectedSubDomain ? { autoRunReview: true, reviewDepth: reviewDepthRef.current } : {}),
                      }
                    : {}),
                },
              },
              displayName: documentName,
            });
          } else {
            // Incomplete SPE pointer → read-only preview fallback (correct shape so it
            // doesn't render "Unknown file"). Reuse the shared resolver by treating the
            // document id as the analysis's `sprk_documentid` value.
            // The authenticated fetch is always present here (the create above requires it), so the preview never
            // falls back to an unauthenticated `globalThis.fetch`.
            const createdFilePreview: AnalysisFilePreviewResolution = resolveAnalysisFilePreview(
              { _sprk_documentid_value: documentId, sprk_name: documentName },
              { bffBaseUrl, authenticatedFetch: authFetch }
            );
            dispatch('workspace', {
              type: 'widget_load',
              widgetType: 'document-viewer',
              widgetData: {
                filename: documentName,
                contentType: 'application/octet-stream',
                textContent: '',
                documentId,
                ...(createdFilePreview.status === 'resolved'
                  ? { fetchPreviewUrl: createdFilePreview.fetchPreviewUrl }
                  : {}),
              },
              displayName: documentName,
            });
          }

          // The Document Profile requests for the uploaded files went out when their documents existed; they never fail
          // the Finish (a failure is only logged), but the Finish does not end before them.
          await documentProfile;

          setCompletedName(finishName);

          const hasWarnings = warnings.length > 0;
          // "View" opens the new Analysis as a MODAL (UAT round 3): the OOB
          // `sprk_analysis` form at 85%×85% (openRecordModal), consistent with the
          // grid row-click. Falls back to a plain openRecord when the host adapter
          // doesn't implement the modal variant. The embedded SpaarkeAi on that form
          // now resolves the record via the parent-form frame-walk (main.tsx), so the
          // modal shows THIS analysis rather than the cold workspace.
          const viewAnalysis = () => {
            if (navigationService?.openRecordModal) {
              void navigationService.openRecordModal('sprk_analysis', analysisId);
            } else {
              void navigationService?.openRecord?.('sprk_analysis', analysisId);
            }
            handleClose();
          };

          return {
            icon: <CheckmarkCircleFilled fontSize={64} style={{ color: tokens.colorPaletteGreenForeground1 }} />,
            title: hasWarnings ? 'Analysis created with warnings' : 'Analysis created!',
            body: (
              <Text size={300} style={{ color: tokens.colorNeutralForeground2 }}>
                <span style={{ color: tokens.colorBrandForeground1, fontWeight: 600 }}>&ldquo;{finishName}&rdquo;</span>{' '}
                has been created and the analysis is running.
                {hasWarnings ? ' Some follow-on operations could not complete — see details below.' : ''}
              </Text>
            ),
            warnings: hasWarnings ? warnings : undefined,
            actions: (
              <Button appearance="primary" onClick={viewAnalysis} data-testid="view-analysis-button">
                View
              </Button>
            ),
          };
        }).finally(() => documentProfile);
      },
    };
  }, [
    dataService,
    webApiAdapter,
    navigationService,
    authFetch,
    bffBaseUrl,
    workTypeValue,
    workTypeLabel,
    name,
    description,
    attorney,
    paralegal,
    lookupError,
    handlePickContact,
    followOnCards,
    emailComposeHandlers,
    styles,
    dispatch,
    data?.initialAssociation,
    data?.resolveSpeContainerId,
    data?.sessionId,
    handleClose,
  ]);

  // ── Render: modal mode (embedded === false) ──────────────────────────────
  // Render ONLY the wizard's own Fluent Dialog (a portal) — NO full-height
  // wrapper — so the host (WorkspacePane) can overlay this without a stray
  // background box and unmount on close via onRequestClose. This branch runs
  // BEFORE the loading/error/completed wrappers below so none of them flash a
  // full-height panel behind the modal. The modal host injects services
  // synchronously, so `config` is ready before the modal opens; any not-ready
  // state degrades to null (nothing rendered).
  if (!embedded) {
    if (isLoading || error || isCompleted || !config) return null;
    return (
      <CreateRecordWizard
        open={isOpen}
        onClose={handleClose}
        webApi={webApiAdapter!}
        config={config}
        embedded={false}
        // Default `wizard` size (62vw × min(74vh, 760px)) — replaces the former raw 60vw / 70vh
        // override (ontology task 111; ADR-050).
      />
    );
  }

  // ── Render: loading ──────────────────────────────────────────────────────
  if (isLoading) {
    return (
      <div className={mergeClasses(styles.root, className)}>
        <div className={styles.centered}>
          <Spinner size="medium" label="Loading wizard..." />
        </div>
      </div>
    );
  }

  if (error) {
    return (
      <div className={mergeClasses(styles.root, className)}>
        <div className={styles.centered}>
          <MessageBar intent="error">
            <MessageBarBody>{error}</MessageBarBody>
          </MessageBar>
        </div>
      </div>
    );
  }

  if (isCompleted) {
    return (
      <div className={mergeClasses(styles.root, className)}>
        <div className={styles.centered}>
          <Text size={400} weight="semibold">
            {completedName ? `Analysis "${completedName}" created` : 'Analysis created'}
          </Text>
          <Text style={{ color: tokens.colorNeutralForeground3 }}>This wizard tab can now be closed.</Text>
        </div>
      </div>
    );
  }

  if (!config) {
    return (
      <div className={mergeClasses(styles.root, className)}>
        <div className={styles.centered}>
          <Spinner size="medium" label="Connecting to workspace services..." />
        </div>
      </div>
    );
  }

  return (
    <div className={mergeClasses(styles.root, className)}>
      <div className={styles.wizardContainer}>
        <CreateRecordWizard
          open={isOpen}
          onClose={handleClose}
          webApi={webApiAdapter!}
          config={config}
          embedded={true}
        />
      </div>
    </div>
  );
};

// ---------------------------------------------------------------------------
// serializeState helper (D-08 — query params only)
// ---------------------------------------------------------------------------

/**
 * Serialize the widget's recoverable state for Cosmos DB persistence.
 * Stores only the wizardId (identifiers, not form state) — form fields are
 * NOT serialized, matching the sibling Create*WizardWidget convention.
 */
export function serializeCreateAnalysisWizardState(wizardId: string): WidgetState<CreateAnalysisWizardData> {
  return {
    widgetType: 'create-analysis-wizard',
    version: 1,
    queryParams: {
      wizardId,
    },
    timestamp: new Date().toISOString(),
  };
}

CreateAnalysisWizardWidget.displayName = 'CreateAnalysisWizardWidget';

export { CreateAnalysisWizardWidget };
export default CreateAnalysisWizardWidget;
