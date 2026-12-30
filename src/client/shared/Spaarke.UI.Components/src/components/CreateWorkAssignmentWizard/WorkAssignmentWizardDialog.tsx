/**
 * WorkAssignmentWizardDialog.tsx
 * Orchestrator for the Work Assignment creation wizard.
 *
 * Uses WizardShell directly (not CreateRecordWizard) because the step
 * sequence differs: Step 1 is record selection, Step 2 is file upload,
 * and follow-on steps have different fields.
 *
 * Steps:
 *   [0] Work to Assign (SelectWorkStep)
 *   [1] Add Files (AddFilesStep) -- skippable
 *   [2] Enter Info (EnterInfoStep) -- pre-filled from record or AI
 *   [3] Next Steps (shared WizardFollowOns FollowOnGrid) -- early finish if 0 selected
 *   [4+] Dynamic: Assign Work, Send Email, Create Event
 *
 * Processing:
 *   When files are uploaded, the finish handler uploads to SPE, creates
 *   document records, and triggers AI analysis (same as Create Matter).
 *   The finishing label changes to "Processing..." when files exist.
 *
 * Dependencies are injected via props -- no solution-specific imports.
 */
import * as React from 'react';
import { Button, Text, Spinner, tokens } from '@fluentui/react-components';
import {
  CheckmarkCircleFilled,
  ErrorCircleFilled,
  PersonRegular,
  MailRegular,
  CalendarRegular,
} from '@fluentui/react-icons';

import { WizardShell } from '../Wizard/WizardShell';
import type { IWizardShellHandle, IWizardStepConfig, IWizardSuccessConfig } from '../Wizard/wizardShellTypes';
import { searchUsersAsLookup } from './workAssignmentService';

import type {
  ICreateWorkAssignmentFormState,
  IAssignWorkState,
  ICreateFollowOnEventState,
  WorkAssignmentFollowOnId,
} from './formTypes';
import { EMPTY_WORK_ASSIGNMENT_FORM, EMPTY_ASSIGN_WORK_STATE, EMPTY_FOLLOW_ON_EVENT_STATE } from './formTypes';
import { WorkAssignmentService } from './workAssignmentService';
import { SelectWorkStep } from './SelectWorkStep';
import { AddFilesStep } from './AddFilesStep';
import { EnterInfoStep } from './EnterInfoStep';
import { createAiPrefillSession } from '../../hooks/useAiPrefill';
import { AssignWorkStep } from './AssignWorkStep';
import { CreateFollowOnEventStep } from './CreateFollowOnEventStep';
// Shared, config-driven Next-Steps grid + reusable Send Email step
// (WizardFollowOns consolidation, design.md §5.9). The Assign Work + Create
// Event step BODIES remain local: they feed the canonical (unchanged)
// workAssignmentService, whose IAssignWorkState / ICreateFollowOnEventState
// contracts differ from the shared AssignWork/CreateEvent follow-on steps
// (those create *child* records for CreateRecordWizard). See task 023 notes.
import { FollowOnGrid, SendEmailFollowOnStep, followOnStepId } from '../WizardFollowOns';
import { holdComposedEmailUploadsDuring, useDiscardComposedEmailUploadsOnClose } from '../EmailComposer/uploadDiscard';
import type { FollowOnCardConfig } from '../WizardFollowOns';
import type { IUploadedFile } from '../FileUpload/fileUploadTypes';
import { useHandoffFileLeg, type HandoffFileRefs } from '../CreateRecordWizard/useHandoffFileLeg';
import type { IDataService, INavigationService } from '../../types/serviceInterfaces';
import type { AuthenticatedFetchFn } from '../../services/EntityCreationService';
import { cleanGuid } from '../../utils/guid';
import { getXrm } from '../../utils/xrmContext';
import { completeOrClose } from '../../services/surfaceHandoff/readHandoff';
import { EMPTY_COMPOSED_EMAIL, isComposedEmailReady } from '../EmailComposer/composeOnlySend';
import type { IComposedEmail, IEmailComposeHandlers } from '../EmailComposer/composeOnlySend';

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface IWorkAssignmentWizardDialogProps {
  open: boolean;
  onClose: () => void;
  /**
   * Surface-launch honest-ack seam (#1420; parity with `CreateMatterWizard.onComplete`). Called with
   * the new work assignment's id when the user leaves the SUCCESS screen (Close or View Record), in
   * place of `onClose`, so a launched create reads back as committed. The host writes the committed
   * `SurfaceHandoffResult` and closes. The cancel path (× / Cancel / the error screen's Close) always
   * calls `onClose` and writes nothing, so cancellation stays inferred from the absent result.
   */
  onComplete?: (recordId: string) => void;
  /** IDataService for Dataverse operations. */
  dataService: IDataService;
  /**
   * Authenticated fetch function for BFF API calls.
   * Required for AI pre-fill and file upload features.
   */
  authenticatedFetch: AuthenticatedFetchFn;
  /**
   * BFF API base URL (e.g. "https://spe-api-dev-67e2xz.azurewebsites.net/api").
   */
  bffBaseUrl: string;
  /**
   * SPE container ID. If not provided, the wizard will attempt
   * to resolve it from the business unit (requires Xrm context).
   */
  containerId?: string;
  /**
   * Optional navigation service for opening entity records.
   * If provided, the success screen "View Record" button will use this.
   */
  navigationService?: INavigationService;
  /**
   * Host-built email composer handlers for the Send Email follow-on (task 182, D-219): recipient side pane, record
   * lookup, file upload, template picker and AI draft (`createXrmEmailComposeHandlers` in a Dataverse host).
   */
  emailComposeHandlers?: IEmailComposeHandlers;
  /**
   * When `embedded={true}`, the wizard relies on the Dataverse modal chrome
   * for the title bar and close button. Default: false.
   */
  embedded?: boolean;
  /**
   * App-shell `--sprk-ui-scale`, forwarded to the wizard's SprkModal (non-embedded only).
   * Task 112 (InAppWizardHost).
   */
  uiScale?: number;
  /**
   * Resolves the SPE container ID for file uploads.
   * Called once during the finish handler. If not provided and containerId is
   * not set, file uploads will be skipped.
   */
  resolveSpeContainerId?: () => Promise<string>;
  /**
   * AAD tenant ID. Forwarded to `WorkAssignmentService` so post-upload RAG
   * indexing via the SDAP client (`services/sdap`) routes to the correct multi-tenant
   * index. When omitted, indexing is skipped (files still upload to SPE).
   */
  tenantId?: string;
  /**
   * Assistant hand-off FILE references (UAT R5-8 — the create-flow file leg). When launched from
   * the Assistant's `create-work-assignment` surface_launch flow, `main.tsx` passes the hand-off
   * seed's `{ sessionId, fileIds, fileNames }` here; the dialog fetches each file's binary and
   * pre-seeds the Add Files step. `undefined`/no sessionId → the files step opens empty as before.
   */
  initialFileRefs?: HandoffFileRefs;
}

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

const WorkAssignmentWizardDialog: React.FC<IWorkAssignmentWizardDialogProps> = ({
  open,
  onClose,
  onComplete,
  dataService,
  authenticatedFetch,
  bffBaseUrl,
  containerId,
  navigationService,
  emailComposeHandlers,
  embedded,
  uiScale,
  resolveSpeContainerId,
  tenantId,
  initialFileRefs,
}) => {
  const shellRef = React.useRef<IWizardShellHandle>(null);

  // -- Assistant hand-off file leg (R5-8) ------------------------------------
  // Fetch the drafted-from session document(s) and pre-seed the Add Files step (parity with
  // CreateMatterWizard/CreateEventWizard). Empty for direct opens. See the seed effect below.
  const handoffFiles = useHandoffFileLeg(open, initialFileRefs, authenticatedFetch, bffBaseUrl);

  // -- Form state ------------------------------------------------------------
  const [formState, setFormState] = React.useState<ICreateWorkAssignmentFormState>(EMPTY_WORK_ASSIGNMENT_FORM);
  const [uploadedFiles, setUploadedFiles] = React.useState<IUploadedFile[]>([]);
  // Work to Assign and Add Files hold their own state, seeded from the dialog when they mount. A new key remounts one that
  // is already on screen when the dialog itself changed that state (a reopen, a handed-off file that arrives late).
  const [openSeed, setOpenSeed] = React.useState(0);
  const [filesSeed, setFilesSeed] = React.useState(0);
  const [selectedActions, setSelectedActions] = React.useState<WorkAssignmentFollowOnId[]>([]);
  const [assignWorkState, setAssignWorkState] = React.useState<IAssignWorkState>(EMPTY_ASSIGN_WORK_STATE);
  const [followOnEventState, setFollowOnEventState] =
    React.useState<ICreateFollowOnEventState>(EMPTY_FOLLOW_ON_EVENT_STATE);
  // Task 182 (D-219): the whole composed email — From, To/Cc/Bcc, subject, body, attachments.
  const [email, setEmail] = React.useState<IComposedEmail>(EMPTY_COMPOSED_EMAIL);

  // Pre-fill values from selected record (loaded asynchronously)
  const [prefillValues, setPrefillValues] = React.useState<Partial<ICreateWorkAssignmentFormState> | undefined>(
    undefined
  );
  const [isPrefilling, setIsPrefilling] = React.useState(false);

  // -- canAdvance tracking via refs ------------------------------------------
  const selectWorkValidRef = React.useRef(false);
  const enterInfoValidRef = React.useRef(false);
  const followOnEventValidRef = React.useRef(true);

  // -- Refs for stale closure prevention -------------------------------------
  const formStateRef = React.useRef(formState);
  formStateRef.current = formState;
  const uploadedFilesRef = React.useRef(uploadedFiles);
  uploadedFilesRef.current = uploadedFiles;
  const selectedActionsRef = React.useRef(selectedActions);
  selectedActionsRef.current = selectedActions;
  const assignWorkStateRef = React.useRef(assignWorkState);
  assignWorkStateRef.current = assignWorkState;
  const followOnEventStateRef = React.useRef(followOnEventState);
  followOnEventStateRef.current = followOnEventState;
  const emailRef = React.useRef(email);
  emailRef.current = email;
  // Task 220 (#2813): when the wizard closes (with or without Finish), delete the files the Send Email step uploaded that
  // no sent email references. On close, never on reopen (the reopen resets the email).
  useDiscardComposedEmailUploadsOnClose(open, emailRef);

  // Refs for pre-fill state (stale closure prevention in renderContent)
  const isPrefillRef = React.useRef(isPrefilling);
  isPrefillRef.current = isPrefilling;
  const prefillRef = React.useRef(prefillValues);
  prefillRef.current = prefillValues;

  // Enter Info is rendered only while it is the current step, so Back to it REMOUNTS it. Once it has reported values
  // (`enterInfoSeenRef`), a remount is seeded from them (not from the record pre-fill) so nothing the person entered,
  // Assigned To included, is lost. Cleared when the selected record changes (its pre-fill applies afresh). A reopen needs
  // no reset of its own: it empties the form, and the seed IS the form (and the record change above clears it too).
  // AI pre-fill is skipped on a remount only when the form holds something (`formHoldsEntries`): an empty form (nothing
  // reported yet, an unfinished or failed AI run, files added after an empty first visit) still gets its AI run.
  const enterInfoSeenRef = React.useRef(false);
  // #4272: what the AI pre-fill remembers across those remounts (the files applied, the fields the person changed), so a
  // field cleared back to an empty form is not refilled. A new one on reopen and when the selected record changes.
  const prefillSessionRef = React.useRef(createAiPrefillSession());
  // The Send Email subject/body this dialog last pre-filled; while the body still equals it the person has not edited
  // it, so a later change on Enter Info refreshes it (otherwise the summary would name a stale Assigned To).
  const autoEmailRef = React.useRef<{ subject: string; body: string } | null>(null);

  // -- Service (re-created when containerId resolves) ------------------------
  const [resolvedContainerId, setResolvedContainerId] = React.useState(containerId ?? '');
  const serviceRef = React.useRef<WorkAssignmentService | null>(null);
  if (!serviceRef.current) {
    serviceRef.current = new WorkAssignmentService(
      dataService,
      authenticatedFetch,
      bffBaseUrl,
      resolvedContainerId || containerId,
      tenantId
    );
  }

  // -- Resolve container ID on open ------------------------------------------
  React.useEffect(() => {
    if (!open) return;
    if (containerId) {
      setResolvedContainerId(containerId);
      serviceRef.current = new WorkAssignmentService(
        dataService,
        authenticatedFetch,
        bffBaseUrl,
        containerId,
        tenantId
      );
      return;
    }
    if (resolveSpeContainerId) {
      let cancelled = false;
      resolveSpeContainerId()
        .then(cid => {
          if (!cancelled && cid) {
            setResolvedContainerId(cid);
            serviceRef.current = new WorkAssignmentService(dataService, authenticatedFetch, bffBaseUrl, cid, tenantId);
          }
        })
        .catch(err => {
          console.warn('[WorkAssignmentWizard] Container ID resolution failed:', err);
        });
      return () => {
        cancelled = true;
      };
    }
    return undefined;
  }, [open, dataService, authenticatedFetch, bffBaseUrl, containerId, resolveSpeContainerId]);

  // -- Reset on open ---------------------------------------------------------
  React.useEffect(() => {
    if (open) {
      setFormState(EMPTY_WORK_ASSIGNMENT_FORM);
      setOpenSeed(n => n + 1);
      setUploadedFiles([]);
      setSelectedActions([]);
      setAssignWorkState(EMPTY_ASSIGN_WORK_STATE);
      setFollowOnEventState(EMPTY_FOLLOW_ON_EVENT_STATE);
      setEmail(EMPTY_COMPOSED_EMAIL);
      autoEmailRef.current = null;
      prefillSessionRef.current = createAiPrefillSession();
      setPrefillValues(undefined);
      setIsPrefilling(false);
      selectWorkValidRef.current = false;
      enterInfoValidRef.current = false;
      followOnEventValidRef.current = true;
      // Clear any follow-on dynamic steps a prior run left in the shell. The
      // shell's own reset only re-homes to step 0; it does not trim injected
      // steps. FollowOnGrid injects/removes at click-time, so on reopen we
      // must remove leftovers here (parity with the pre-consolidation
      // selection-diff cleanup). removeDynamicStep is a no-op for absent ids.
      (['assign-work', 'send-email', 'create-event'] as WorkAssignmentFollowOnId[]).forEach(cardId =>
        shellRef.current?.removeDynamicStep(followOnStepId(cardId))
      );
    }
  }, [open]);

  // -- Seed the hand-off file(s) into the Add Files step (R5-8) ---------------
  // Runs AFTER the reset-on-open cleared uploadedFiles: the async file-leg fetch resolves later, so
  // this fires when handoffFiles becomes non-empty and pre-attaches them. Guarded on `open`.
  React.useEffect(() => {
    if (open && handoffFiles.length > 0) {
      // Added to any file the user picked meanwhile, once each.
      setUploadedFiles(prev => [...prev, ...handoffFiles.filter(h => !prev.some(f => f.id === h.id))]);
      setFilesSeed(n => n + 1);
    }
  }, [open, handoffFiles]);

  // -- Step validity callbacks -----------------------------------------------
  const handleSelectWorkValid = React.useCallback((valid: boolean) => {
    selectWorkValidRef.current = valid;
    shellRef.current?.requestUpdate();
  }, []);

  const handleSelectWorkValues = React.useCallback(
    (values: Pick<ICreateWorkAssignmentFormState, 'recordType' | 'recordId' | 'recordName'>) => {
      setFormState(prev => ({ ...prev, ...values }));
    },
    []
  );

  // -- Pre-fill from selected record -----------------------------------------
  React.useEffect(() => {
    const { recordType, recordId } = formState;
    // A different record means its pre-fill applies afresh: Enter Info is no longer seeded from its earlier values.
    enterInfoSeenRef.current = false;
    prefillSessionRef.current = createAiPrefillSession();
    // Never leave the PREVIOUS record's values behind: if this record's read fails, Enter Info must not seed from them.
    setPrefillValues(undefined);
    if (!recordId || !recordType) {
      return;
    }

    let cancelled = false;
    (async () => {
      setIsPrefilling(true);
      try {
        const values = await serviceRef.current!.readRecordForPrefill(
          recordType as 'matter' | 'project' | 'invoice' | 'event',
          recordId
        );
        if (!cancelled) {
          setPrefillValues(values);
        }
      } catch {
        // Non-fatal -- user can still fill in manually
      } finally {
        if (!cancelled) setIsPrefilling(false);
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [formState.recordId, formState.recordType]);

  const handleUploadedFilesChange = React.useCallback((files: IUploadedFile[]) => setUploadedFiles(files), []);

  const handleEnterInfoValid = React.useCallback((valid: boolean) => {
    enterInfoValidRef.current = valid;
    shellRef.current?.requestUpdate();
  }, []);

  const handleEnterInfoValues = React.useCallback(
    (
      values: Pick<
        ICreateWorkAssignmentFormState,
        | 'name'
        | 'description'
        | 'matterTypeId'
        | 'matterTypeName'
        | 'practiceAreaId'
        | 'practiceAreaName'
        | 'priority'
        | 'responseDueDate'
        | 'assignedToId'
        | 'assignedToName'
      >
    ) => {
      enterInfoSeenRef.current = true;
      setFormState(prev => ({ ...prev, ...values }));

      // Refresh the Send Email summary while the person has not edited it.
      const auto = autoEmailRef.current;
      if (auto && values.name) {
        const next = buildEmailPrefill({ ...formStateRef.current, ...values });
        if (emailRef.current.body === auto.body) {
          setEmail(prev => ({
            ...prev,
            body: next.body,
            bodyFormat: 'PlainText',
            subject: prev.subject === auto.subject ? next.subject : prev.subject,
          }));
          autoEmailRef.current = next;
        }
      }
    },
    []
  );

  const handleFollowOnEventValid = React.useCallback((valid: boolean) => {
    followOnEventValidRef.current = valid;
    shellRef.current?.requestUpdate();
  }, []);

  const handleSearchUsers = React.useCallback(
    (query: string) => searchUsersAsLookup(dataService, query),
    [dataService]
  );

  // -- Follow-on cards (config-driven; drives WizardFollowOns FollowOnGrid) ---
  // Card ids are the canonical WorkAssignmentFollowOnId union values so the
  // finish handler's `actions.includes('assign-work' | 'send-email' |
  // 'create-event')` checks and the email pre-fill effect keep working
  // unchanged. Selecting a card injects the matching dynamic step
  // (`followon-{id}`); the wizard still owns each step's form state via refs.
  const followOnCards = React.useMemo<FollowOnCardConfig[]>(
    () => [
      {
        id: 'assign-work',
        label: 'Assign Work',
        description: 'Assign attorneys, paralegals, and law firms to this work assignment.',
        icon: <PersonRegular />,
        renderStep: () => (
          <AssignWorkStep
            dataService={dataService}
            authenticatedFetch={authenticatedFetch}
            bffBaseUrl={bffBaseUrl}
            containerId={containerId}
            onFormValues={setAssignWorkState}
            initialValues={assignWorkStateRef.current}
            navigationService={navigationService}
          />
        ),
      },
      {
        id: 'send-email',
        label: 'Send Email',
        description: 'Send an email notification about this work assignment.',
        icon: <MailRegular />,
        canAdvance: () => isComposedEmailReady(emailRef.current),
        renderStep: () => (
          <SendEmailFollowOnStep
            title="Send Email"
            value={emailRef.current}
            onChange={setEmail}
            composeHandlers={emailComposeHandlers}
            onSearchRecipients={handleSearchUsers}
            // #3897: the files added in the files step are offered as attachments (attached at Finish).
            wizardFiles={uploadedFilesRef.current.map(f => ({ id: f.id, name: f.name, sizeBytes: f.sizeBytes }))}
          />
        ),
      },
      {
        id: 'create-event',
        label: 'Create an Event',
        // Sidebar step label stays "Create Event" (matches pre-consolidation).
        stepLabel: 'Create Event',
        description: 'Create a follow-up event linked to this work assignment.',
        icon: <CalendarRegular />,
        canAdvance: () => followOnEventValidRef.current,
        renderStep: () => (
          <CreateFollowOnEventStep
            dataService={dataService}
            onValidChange={handleFollowOnEventValid}
            onFormValues={setFollowOnEventState}
            initialValues={followOnEventStateRef.current}
            navigationService={navigationService}
          />
        ),
      },
    ],
    [
      dataService,
      authenticatedFetch,
      bffBaseUrl,
      containerId,
      handleFollowOnEventValid,
      handleSearchUsers,
      navigationService,
      emailComposeHandlers,
    ]
  );

  // -- Pre-fill email when entering Send Email step --------------------------
  // Once per open (`autoEmailRef`): later the subject/body belong to the person, and only an UNEDITED body is refreshed
  // (handleEnterInfoValues). Keying this on an empty subject rewrote the subject and overwrote an edited body whenever the
  // person cleared the subject to retype it.
  React.useEffect(() => {
    if (selectedActions.includes('send-email') && !autoEmailRef.current && formStateRef.current.name) {
      const prefill = buildEmailPrefill(formStateRef.current);
      autoEmailRef.current = prefill;
      setEmail(prev => ({ ...prev, subject: prefill.subject, body: prefill.body, bodyFormat: 'PlainText' }));

      // Auto-CC the current user (unless the person already has a Cc)
      if (emailRef.current.cc.length === 0) {
        resolveCurrentUserEmail(dataService)
          .then(address => {
            if (address) {
              setEmail(prev => (prev.cc.length > 0 ? prev : { ...prev, cc: [{ email: address, resolved: false }] }));
            }
          })
          .catch(() => {});
      }
    }
  }, [selectedActions, dataService]);

  // -- Build base steps ------------------------------------------------------
  const steps = React.useMemo<IWizardStepConfig[]>(
    () => [
      {
        id: 'select-work',
        label: 'Work to Assign',
        canAdvance: () => selectWorkValidRef.current,
        isSkippable: true,
        renderContent: () => (
          <SelectWorkStep
            key={openSeed}
            onValidChange={handleSelectWorkValid}
            onFormValues={handleSelectWorkValues}
            // The step reports its values on mount: without the seed, Back dropped the record and emptied Enter Info.
            initialValues={formStateRef.current}
            navigationService={navigationService}
          />
        ),
      },
      {
        id: 'add-files',
        label: 'Add Files',
        canAdvance: () => true,
        isSkippable: true,
        // Seeded from the dialog: the step reports its list on mount, so without it Back (or a handed-off file) lost the
        // files.
        renderContent: () => (
          <AddFilesStep
            key={filesSeed}
            onUploadedFilesChange={handleUploadedFilesChange}
            initialUploadedFiles={uploadedFilesRef.current}
          />
        ),
      },
      {
        id: 'enter-info',
        label: 'Enter Info',
        canAdvance: () => enterInfoValidRef.current,
        renderContent: () => {
          if (isPrefillRef.current) {
            return (
              <div
                style={{
                  display: 'flex',
                  flexDirection: 'column',
                  alignItems: 'center',
                  gap: tokens.spacingVerticalL,
                  padding: tokens.spacingVerticalXXL,
                }}
              >
                <Spinner size="medium" label="Loading record details..." />
              </div>
            );
          }
          return (
            <EnterInfoStep
              dataService={dataService}
              onValidChange={handleEnterInfoValid}
              onFormValues={handleEnterInfoValues}
              initialValues={enterInfoSeenRef.current ? formStateRef.current : prefillRef.current}
              uploadedFiles={uploadedFilesRef.current}
              prefillSession={prefillSessionRef.current}
              hasInitialValues={
                (enterInfoSeenRef.current && formHoldsEntries(formStateRef.current)) || !!prefillRef.current
              }
              authenticatedFetch={authenticatedFetch}
              bffBaseUrl={bffBaseUrl}
              navigationService={navigationService}
            />
          );
        },
      },
      {
        id: 'next-steps',
        label: 'Next Steps',
        canAdvance: () => true,
        isEarlyFinish: () => selectedActionsRef.current.length === 0,
        renderContent: () => (
          <FollowOnGrid
            cards={followOnCards}
            selected={selectedActions}
            onSelectionChange={next => setSelectedActions(next as WorkAssignmentFollowOnId[])}
            addDynamicStep={(config, order) => shellRef.current?.addDynamicStep(config, order)}
            removeDynamicStep={stepId => shellRef.current?.removeDynamicStep(stepId)}
            title="Next Steps"
            subtitle="Select additional actions to perform after creating the work assignment."
            emptyHint="You can skip this step to create the work assignment without additional actions."
          />
        ),
      },
    ],
    [
      dataService,
      authenticatedFetch,
      bffBaseUrl,
      containerId,
      selectedActions,
      followOnCards,
      handleSelectWorkValid,
      handleSelectWorkValues,
      handleUploadedFilesChange,
      handleEnterInfoValid,
      handleEnterInfoValues,
      navigationService,
      openSeed,
      filesSeed,
    ]
  );

  // -- Finish handler --------------------------------------------------------
  const handleFinish = React.useCallback(async (): Promise<IWizardSuccessConfig | void> => {
    const form = formStateRef.current;
    const actions = selectedActionsRef.current;
    const files = uploadedFilesRef.current;
    const service = serviceRef.current!;

    // 1. Create work assignment record (includes file upload + document records) and 2. the follow-on Send Email: the
    //    service sends it once the record exists — alongside the uploads, or after the documents when it attaches wizard
    //    files (#3897; bff-performance-r1 FR-03) — and returns its warnings in `emailWarnings`.
    const result = await service.createWorkAssignment(
      form,
      [], // No linked doc IDs -- docs are on the associated record
      files,
      actions.includes('assign-work') ? assignWorkStateRef.current : undefined,
      undefined,
      actions.includes('send-email')
        ? { email: emailRef.current, onResolveShareLink: emailComposeHandlers?.onResolveShareLink }
        : undefined
    );

    if (result.status === 'error') {
      return {
        icon: <ErrorCircleFilled fontSize={64} style={{ color: tokens.colorPaletteRedForeground1 }} />,
        title: 'Error',
        body: (
          <Text size={300} style={{ color: tokens.colorNeutralForeground2 }}>
            {result.errorMessage ?? 'An unknown error occurred.'}
          </Text>
        ),
        actions: (
          <Button appearance="primary" onClick={onClose}>
            Close
          </Button>
        ),
        warnings: result.warnings,
      };
    }

    const waId = result.workAssignmentId!;
    const warnings = [...result.warnings];

    // 2. Follow-on Send Email (sent inside createWorkAssignment above): its warnings after the create's own, as before.
    if (result.emailWarnings) warnings.push(...result.emailWarnings);

    // 3. Execute follow-on: Create Event
    if (actions.includes('create-event')) {
      const eventResult = await service.createFollowOnEvent(waId, followOnEventStateRef.current, form.name);
      if (!eventResult.success && eventResult.warning) {
        warnings.push(eventResult.warning);
      }
      // The route's non-fatal warnings for the event (a mapped value the server did not write), shown like the work assignment's.
      if (eventResult.success && eventResult.warnings?.length) {
        warnings.push(...eventResult.warnings);
      }
    }

    const hasWarnings = warnings.length > 0;

    // #1420: on the SUCCESS path a real record exists, so route the close through
    // `onComplete(waId)` (honest-ack) when the host supplied it; otherwise plain `onClose`.
    const finishSuccess = () => completeOrClose(waId, onClose, onComplete);

    const viewRecord = () => {
      if (navigationService) {
        navigationService.openRecord('sprk_workassignment', waId);
      }
      finishSuccess();
    };

    return {
      icon: <CheckmarkCircleFilled fontSize={64} style={{ color: tokens.colorPaletteGreenForeground1 }} />,
      title: hasWarnings ? 'Work assignment created with warnings' : 'Work assignment created!',
      body: (
        <Text size={300} style={{ color: tokens.colorNeutralForeground2 }}>
          <span style={{ color: tokens.colorBrandForeground1, fontWeight: 600 }}>&ldquo;{form.name}&rdquo;</span> has
          been created
          {hasWarnings
            ? ', though some follow-on actions could not complete. See details below.'
            : ' and is ready to use.'}
        </Text>
      ),
      actions: (
        <>
          <Button appearance="primary" onClick={viewRecord} aria-label={`View record: ${form.name}`}>
            View Record
          </Button>
          <Button appearance="secondary" onClick={finishSuccess}>
            Close
          </Button>
        </>
      ),
      warnings: hasWarnings ? warnings : undefined,
    };
  }, [onClose, onComplete, navigationService, emailComposeHandlers]);

  // -- Determine finishing label based on whether files exist -----------------
  const hasFiles = uploadedFiles.length > 0;
  const finishingLabel = hasFiles ? 'Processing...' : 'Creating...';

  // -- Render ----------------------------------------------------------------
  return (
    <WizardShell
      ref={shellRef}
      open={open}
      title="Create Work Assignment"
      steps={steps}
      onClose={onClose}
      // Task 220: the Send Email step's uploads are held from the first moment of Finish (record creation runs before
      // the send), so closing during "Creating…" cannot delete what the send is about to carry.
      onFinish={() => holdComposedEmailUploadsDuring(emailRef.current, handleFinish)}
      finishLabel="Create"
      finishingLabel={finishingLabel}
      embedded={embedded}
      hideTitle={embedded}
      {...(uiScale !== undefined ? { uiScale } : {})}
    />
  );
};

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

async function resolveCurrentUserEmail(dataService: IDataService): Promise<string | null> {
  try {
    // Get current user ID via the shared cross-frame walker (task 081 / C-8).
    const userId = cleanGuid(getXrm('utility')?.Utility?.getGlobalContext?.()?.userSettings?.userId);
    if (!userId) return null;

    const result = await dataService.retrieveRecord('systemuser', userId, '?$select=internalemailaddress');
    return (result['internalemailaddress'] as string) || null;
  } catch {
    return null;
  }
}

/** True when Enter Info holds something (entered or AI-filled) that a repeated AI run would overwrite. */
function formHoldsEntries(f: ICreateWorkAssignmentFormState): boolean {
  return !!(f.name.trim() || f.description.trim() || f.matterTypeId || f.practiceAreaId || f.assignedToId);
}

/** The Send Email subject and body this dialog pre-fills from the Enter Info values. */
function buildEmailPrefill(f: ICreateWorkAssignmentFormState): { subject: string; body: string } {
  const lines = [`A new work assignment has been created:`, '', `Name: ${f.name}`];
  if (f.description) lines.push(`Description: ${f.description}`);
  if (f.matterTypeName) lines.push(`Matter Type: ${f.matterTypeName}`);
  if (f.practiceAreaName) lines.push(`Practice Area: ${f.practiceAreaName}`);
  if (f.responseDueDate) lines.push(`Response Due Date: ${f.responseDueDate}`);
  lines.push(`Priority: ${getPriorityLabel(f.priority)}`);
  if (f.assignedToName) lines.push(`Assigned To: ${f.assignedToName}`);
  return { subject: `Work Assignment: ${f.name}`, body: lines.join('\n') };
}

function getPriorityLabel(priority: number): string {
  switch (priority) {
    case 100000000:
      return 'Low';
    case 100000001:
      return 'Normal';
    case 100000002:
      return 'High';
    case 100000003:
      return 'Urgent';
    default:
      return 'Normal';
  }
}

export default WorkAssignmentWizardDialog;
