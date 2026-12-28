/**
 * SummarizeFilesDialog.tsx
 * Multi-step wizard dialog for "Summarize New File(s)".
 *
 * Uses WizardShell with 3 static steps + dynamic follow-on steps:
 *   0 — Upload file(s)       (FileUploadZone + UploadedFileList)
 *   1 — Run Analysis          (SummaryResultsStep — AI-generated summary)
 *   2 — Next Steps            (shared WizardFollowOns FollowOnGrid — card selection)
 *   3+ — Follow-on steps (config-driven via FollowOnCardConfig[]):
 *        - Send Email          (shared SendEmailFollowOnStep + short-summary toggle)
 *        - Create Project      (SummarizeCreateProjectStep)
 *        - Work on Analysis    (SummarizeAnalysisStep)
 *
 * The follow-on card set is expressed as a FollowOnCardConfig[] consumed by the
 * shared, config-driven FollowOnGrid (design.md §5.9) — NOT a local fork. The
 * grid injects/removes each dynamic step imperatively at click time via
 * shellRef.current.addDynamicStep()/removeDynamicStep().
 *
 * This shared library version accepts `authenticatedFetch`, `bffBaseUrl`,
 * `dataService`, and `navigationService` as props — no platform-specific
 * imports are used.
 */
import * as React from 'react';
import { Button, Checkbox, MessageBar, MessageBarBody, Text, makeStyles, tokens } from '@fluentui/react-components';
import { CheckmarkCircleFilled, MailRegular, FolderAddRegular, ClipboardTaskRegular } from '@fluentui/react-icons';

import { WizardShell } from '../Wizard/WizardShell';
import type { IWizardShellHandle, IWizardStepConfig, IWizardSuccessConfig } from '../Wizard/wizardShellTypes';

import type { IUploadedFile, IFileValidationError } from '../FileUpload/fileUploadTypes';
import { useHandoffFileLeg, type HandoffFileRefs } from '../CreateRecordWizard/useHandoffFileLeg';
import { FileUploadZone } from '../FileUpload/FileUploadZone';
import { UploadedFileList } from '../FileUpload/UploadedFileList';
import { searchUsersAsLookup } from '../CreateMatterWizard/matterService';

import { SummaryResultsStep } from './SummaryResultsStep';
import { FollowOnGrid, SendEmailFollowOnStep } from '../WizardFollowOns';
import { holdComposedEmailUploadsDuring, useDiscardComposedEmailUploadsOnClose } from '../EmailComposer/uploadDiscard';
import type { FollowOnCardConfig } from '../WizardFollowOns';
import { SummarizeCreateProjectStep } from './SummarizeCreateProjectStep';
import { SummarizeAnalysisStep } from './SummarizeAnalysisStep';
import { createAiPrefillSession } from '../../hooks/useAiPrefill';
import { streamSummarize } from './summarizeService';
import type { AuthenticatedFetchFn } from './summarizeService';
import type { ISummarizeResult, SummarizeStatus } from './summarizeTypes';
import type { LinearRunEvent } from '../../hooks/useLinearRunProgress';
import type { ICreateProjectFormState } from '../CreateProjectWizard/projectFormTypes';
import { EMPTY_PROJECT_FORM } from '../CreateProjectWizard/projectFormTypes';
import { ProjectService, saysProjectNotCreated } from '../CreateProjectWizard/projectService';
import { provisionSecureProject, type IProvisionProjectResult } from '../CreateProjectWizard/provisioningService';
import { SecureProvisioningOutcome } from '../CreateProjectWizard/SecureProvisioningOutcome';
import type { IDataService, INavigationService } from '../../types/serviceInterfaces';
import { EMPTY_COMPOSED_EMAIL, isComposedEmailReady, sendComposedEmail } from '../EmailComposer/composeOnlySend';
import type { IComposedEmail, IEmailComposeHandlers } from '../EmailComposer/composeOnlySend';

// ---------------------------------------------------------------------------
// Local follow-on identifiers + email template builders
// ---------------------------------------------------------------------------

/**
 * The summary-oriented follow-on card ids this wizard offers. These are plain
 * `FollowOnCardConfig.id` strings — `create-project` / `work-on-analysis` are
 * intentionally non-canonical (not in the shared {@link FollowOnId} union), and
 * that is expected: the shared grid accepts any string id (design.md §5.9).
 */
export type SummaryActionId = 'send-email' | 'create-project' | 'work-on-analysis';

/** Subject line for the file-summary email. */
export function buildSummaryEmailSubject(): string {
  return 'Document Summary';
}

/** Body for the file-summary email, using the long or short summary. */
export function buildSummaryEmailBody(summary: string, shortSummary: string, useShort: boolean): string {
  const summaryContent = useShort ? shortSummary : summary;

  return (
    `Dear Colleague,\n\n` +
    `Please find the AI-generated summary of the uploaded documents below.\n\n` +
    `Kind regards,\n` +
    `[Your Name]\n\n` +
    `────────────────────────────────────\n\n` +
    summaryContent
  );
}

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface ISummarizeFilesDialogProps {
  open: boolean;
  onClose: () => void;
  /** IDataService for Dataverse operations. */
  dataService?: IDataService;
  /** Navigation service for opening entity records. */
  navigationService?: INavigationService;
  /**
   * Host-built email composer handlers for the Send Email follow-on (task 182, D-219): recipient side pane, record
   * lookup, file upload, template picker and AI draft (`createXrmEmailComposeHandlers` in a Dataverse host).
   */
  emailComposeHandlers?: IEmailComposeHandlers;
  /** Authenticated fetch function for BFF API calls. */
  authenticatedFetch?: AuthenticatedFetchFn;
  /** Base URL for the BFF API. */
  bffBaseUrl?: string;
  /** When true, hides the built-in dialog chrome (for Dataverse embedded mode). */
  embedded?: boolean;
  /**
   * App-shell `--sprk-ui-scale`, forwarded to the wizard's SprkModal (non-embedded only).
   * Task 113 (InAppWizardHost).
   */
  uiScale?: number;
  /**
   * Assistant hand-off FILE references (UAT R5-8 — the create-flow file leg). When launched from
   * the Assistant "Summarize Files" Quick Start card via the surface-launch envelope, `main.tsx`
   * passes the hand-off seed's `{ sessionId, fileIds, fileNames }` here; the dialog fetches each
   * file's binary and pre-seeds the upload step. `undefined`/no sessionId → opens empty as before.
   */
  initialFileRefs?: HandoffFileRefs;
}

// ---------------------------------------------------------------------------
// File state reducer
// ---------------------------------------------------------------------------

interface IFileState {
  uploadedFiles: IUploadedFile[];
  validationErrors: IFileValidationError[];
}

type FileAction =
  | { type: 'ADD_FILES'; files: IUploadedFile[] }
  | { type: 'REMOVE_FILE'; fileId: string }
  | { type: 'SET_VALIDATION_ERRORS'; errors: IFileValidationError[] }
  | { type: 'CLEAR_VALIDATION_ERRORS' }
  | { type: 'RESET' };

function fileReducer(state: IFileState, action: FileAction): IFileState {
  switch (action.type) {
    case 'ADD_FILES': {
      const existing = new Set(state.uploadedFiles.map(f => `${f.name}::${f.sizeBytes}`));
      const newFiles = action.files.filter(f => !existing.has(`${f.name}::${f.sizeBytes}`));
      return {
        ...state,
        uploadedFiles: [...state.uploadedFiles, ...newFiles],
        validationErrors: [],
      };
    }
    case 'REMOVE_FILE':
      return {
        ...state,
        uploadedFiles: state.uploadedFiles.filter(f => f.id !== action.fileId),
      };
    case 'SET_VALIDATION_ERRORS':
      return { ...state, validationErrors: action.errors };
    case 'CLEAR_VALIDATION_ERRORS':
      return { ...state, validationErrors: [] };
    case 'RESET':
      return { uploadedFiles: [], validationErrors: [] };
    default:
      return state;
  }
}

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  stepTitle: {
    display: 'block',
    color: tokens.colorNeutralForeground1,
    marginBottom: tokens.spacingVerticalXS,
  },
  stepSubtitle: {
    display: 'block',
    color: tokens.colorNeutralForeground3,
    marginBottom: tokens.spacingVerticalM,
  },
  errorBar: {
    flexShrink: 0,
  },
});

// ---------------------------------------------------------------------------
// SummarizeFilesDialog
// ---------------------------------------------------------------------------

export const SummarizeFilesDialog: React.FC<ISummarizeFilesDialogProps> = ({
  open,
  onClose,
  dataService,
  navigationService,
  emailComposeHandlers,
  authenticatedFetch,
  bffBaseUrl,
  embedded,
  uiScale,
  initialFileRefs,
}) => {
  const styles = useStyles();
  const shellRef = React.useRef<IWizardShellHandle>(null);

  // ── File state ────────────────────────────────────────────────────────
  const [fileState, fileDispatch] = React.useReducer(fileReducer, {
    uploadedFiles: [],
    validationErrors: [],
  });

  // ── Assistant hand-off file leg (R5-8) ─────────────────────────────────
  // Fetch the session document(s) and pre-seed the upload step (parity with the create wizards). Task 028: only through the
  // injected authenticatedFetch — with none, nothing is fetched (never the global fetch, unauthenticated).
  const handoffFiles = useHandoffFileLeg(open, initialFileRefs, authenticatedFetch, bffBaseUrl ?? '');

  // ── Analysis state ────────────────────────────────────────────────────
  const [summarizeStatus, setSummarizeStatus] = React.useState<SummarizeStatus>('idle');
  const [summarizeResult, setSummarizeResult] = React.useState<ISummarizeResult | null>(null);
  const [summarizeError, setSummarizeError] = React.useState<string | null>(null);
  const abortControllerRef = React.useRef<AbortController | null>(null);

  // ── SSE progress event history (Wave 12 R7) ───────────────────────────
  // Replaces the prior hardcoded numbered step visual. Every `progress`
  // chunk from the BFF /api/workspace/files/summarize SSE stream is appended
  // verbatim and rendered by <LinearRunProgressList> in SummaryResultsStep.
  // The same event shape is what `useLinearRunProgress` produces, so a
  // follow-on refactor can drop `streamSummarize`'s bespoke SSE loop in
  // favor of the shared hook without changing the UI wiring below.
  const [progressEvents, setProgressEvents] = React.useState<LinearRunEvent[]>([]);

  // ── Next Steps state ──────────────────────────────────────────────────
  const [selectedActions, setSelectedActions] = React.useState<SummaryActionId[]>([]);
  const [includeShortSummary, setIncludeShortSummary] = React.useState(false);

  // ── Send Email state ──────────────────────────────────────────────────
  // Task 182 (D-219): the whole composed email — From, To/Cc/Bcc, subject, body, attachments.
  const [email, setEmail] = React.useState<IComposedEmail>(EMPTY_COMPOSED_EMAIL);
  // The Send Email pre-fill runs once per opening: clearing the subject to retype it must not reset the subject and body
  // (and lose a template or AI draft).
  const emailPrefilledRef = React.useRef(false);

  // ── Create Project state ──────────────────────────────────────────────
  const [projectFormValues, setProjectFormValues] = React.useState<ICreateProjectFormState>({ ...EMPTY_PROJECT_FORM });
  const [projectFormValid, setProjectFormValid] = React.useState(false);
  // #4272: what the project pre-fill remembers when the step remounts (Back then Next). A new one on each open.
  const prefillSessionRef = React.useRef(createAiPrefillSession());

  // ── Reset on open ─────────────────────────────────────────────────────
  React.useEffect(() => {
    if (open) {
      fileDispatch({ type: 'RESET' });
      setSummarizeStatus('idle');
      setSummarizeResult(null);
      setSummarizeError(null);
      setProgressEvents([]);
      setSelectedActions([]);
      setIncludeShortSummary(false);
      setEmail(EMPTY_COMPOSED_EMAIL);
      emailPrefilledRef.current = false;
      setProjectFormValues({ ...EMPTY_PROJECT_FORM });
      setProjectFormValid(false);
      prefillSessionRef.current = createAiPrefillSession();
    }
    return () => {
      abortControllerRef.current?.abort();
    };
  }, [open]);

  // ── Seed the hand-off file(s) into the upload step (R5-8) ──────────────
  // Fires after the reset-on-open cleared the file state: the async file-leg fetch resolves later,
  // so this pre-attaches the session document(s) once they arrive.
  React.useEffect(() => {
    if (open && handoffFiles.length > 0) {
      fileDispatch({ type: 'ADD_FILES', files: handoffFiles });
    }
  }, [open, handoffFiles]);

  // ── Refs for dynamic step closures (prevents stale closure bug) ───────
  const summarizeResultRef = React.useRef(summarizeResult);
  summarizeResultRef.current = summarizeResult;
  const selectedActionsRef = React.useRef(selectedActions);
  selectedActionsRef.current = selectedActions;
  const includeShortSummaryRef = React.useRef(includeShortSummary);
  includeShortSummaryRef.current = includeShortSummary;
  const fileStateRef = React.useRef(fileState);
  fileStateRef.current = fileState;
  const emailRef = React.useRef(email);
  emailRef.current = email;
  // Task 220 (#2813): when the wizard closes (with or without Finish), delete the files the Send Email step uploaded that
  // no sent email references. On close, never on reopen (the reopen resets the email).
  useDiscardComposedEmailUploadsOnClose(open, emailRef);
  const projectFormValuesRef = React.useRef(projectFormValues);
  projectFormValuesRef.current = projectFormValues;
  const projectFormValidRef = React.useRef(projectFormValid);
  projectFormValidRef.current = projectFormValid;

  // ── File handlers ─────────────────────────────────────────────────────
  const handleFilesAccepted = React.useCallback(
    (files: IUploadedFile[]) => fileDispatch({ type: 'ADD_FILES', files }),
    []
  );
  const handleValidationErrors = React.useCallback(
    (errors: IFileValidationError[]) => fileDispatch({ type: 'SET_VALIDATION_ERRORS', errors }),
    []
  );
  const handleRemoveFile = React.useCallback((fileId: string) => fileDispatch({ type: 'REMOVE_FILE', fileId }), []);
  const handleClearErrors = React.useCallback(() => fileDispatch({ type: 'CLEAR_VALIDATION_ERRORS' }), []);

  // ── Stable search callback ────────────────────────────────────────────
  const handleSearchUsers = React.useCallback(
    (query: string) => (dataService ? searchUsersAsLookup(dataService, query) : Promise.resolve([])),
    [dataService]
  );

  // ── Run analysis ──────────────────────────────────────────────────────
  const runAnalysis = React.useCallback(async () => {
    if (fileState.uploadedFiles.length === 0) return;

    abortControllerRef.current?.abort();
    const controller = new AbortController();
    abortControllerRef.current = controller;

    setSummarizeStatus('loading');
    setSummarizeError(null);
    setProgressEvents([]);

    try {
      const result = await streamSummarize(
        fileState.uploadedFiles,
        {
          // Wave 12 R7 — each server-emitted `progress` chunk is appended to
          // the LinearRunEvent history verbatim. No client-side step
          // interpretation; the shared LinearRunProgressList renders these
          // as scrolling text.
          onProgressEvent: (step, message) => {
            if (controller.signal.aborted) return;
            setProgressEvents(prev => [
              ...prev,
              {
                kind: 'progress',
                step,
                content: message,
                timestamp: new Date(),
              },
            ]);
          },
        },
        controller.signal,
        authenticatedFetch,
        bffBaseUrl
      );
      if (!controller.signal.aborted) {
        setSummarizeResult(result);
        setSummarizeStatus('success');
      }
    } catch (err: unknown) {
      if (!controller.signal.aborted) {
        const message = err instanceof Error ? err.message : 'An unknown error occurred.';
        setSummarizeError(message);
        setSummarizeStatus('error');
      }
    }
  }, [fileState.uploadedFiles, authenticatedFetch, bffBaseUrl]);

  // Auto-run analysis when entering Step 2 (on first visit with files)
  const analysisAttemptedRef = React.useRef(false);

  // Reset analysis flag when files change
  React.useEffect(() => {
    analysisAttemptedRef.current = false;
    setSummarizeStatus('idle');
    setSummarizeResult(null);
    setSummarizeError(null);
    setProgressEvents([]);
  }, [fileState.uploadedFiles.length]);

  // ── Follow-on card set (config-driven, shared WizardFollowOns grid) ───
  // The summary-oriented card set is expressed as FollowOnCardConfig[] rather
  // than a fork of the grid (design.md §5.9). FollowOnGrid injects/removes the
  // dynamic step imperatively at click time via shellRef; each card owns its
  // step body through `renderStep`, reading dialog form state via refs (the
  // same stale-closure-proof pattern the prior hand-rolled sync effect used).
  //
  // `renderSelectedExtra` carries the "include only short summary" toggle inline
  // in the grid while Send Email is selected — the slot added specifically for
  // this wizard, so its summary-specific card stays config, not a grid fork.
  const followOnCards: FollowOnCardConfig[] = React.useMemo(
    () => [
      {
        id: 'send-email',
        label: 'Send Email',
        description: 'Compose and send an email with the file summary.',
        icon: <MailRegular fontSize={28} />,
        isSkippable: true,
        canAdvance: () => isComposedEmailReady(emailRef.current),
        renderSelectedExtra: () => (
          <Checkbox
            checked={includeShortSummary}
            onChange={(_e, data) => setIncludeShortSummary(!!data.checked)}
            label="Include only short summary in email"
          />
        ),
        renderStep: () => (
          <SendEmailFollowOnStep
            title="Send Email"
            subtitle="Compose an email with the file summary. It is sent when you finish the wizard, from the mailbox chosen in From."
            value={emailRef.current}
            onChange={setEmail}
            composeHandlers={emailComposeHandlers}
            onSearchRecipients={handleSearchUsers}
            headerContent={
              <Checkbox
                checked={includeShortSummaryRef.current}
                onChange={(_e, data) => setIncludeShortSummary(!!data.checked)}
                label="Include only short summary"
              />
            }
          />
        ),
      },
      {
        id: 'create-project',
        label: 'Create Project',
        description: 'Launch the Create Project wizard with the uploaded files.',
        icon: <FolderAddRegular fontSize={28} />,
        isSkippable: true,
        canAdvance: () => projectFormValidRef.current,
        renderStep: () => (
          <SummarizeCreateProjectStep
            dataService={dataService!}
            uploadedFiles={fileStateRef.current.uploadedFiles}
            onValidChange={setProjectFormValid}
            onFormValues={setProjectFormValues}
            initialFormValues={projectFormValuesRef.current}
            prefillSession={prefillSessionRef.current}
            authenticatedFetch={authenticatedFetch}
            bffBaseUrl={bffBaseUrl}
          />
        ),
      },
      {
        id: 'work-on-analysis',
        label: 'Work on Analysis',
        description: 'Choose a playbook to run analysis on the uploaded files.',
        icon: <ClipboardTaskRegular fontSize={28} />,
        isSkippable: true,
        canAdvance: () => true, // work-on-analysis has no hard requirement
        renderStep: () => (
          <SummarizeAnalysisStep
            dataService={dataService!}
            navigationService={navigationService}
            uploadedFiles={fileStateRef.current.uploadedFiles}
            authenticatedFetch={authenticatedFetch}
            bffBaseUrl={bffBaseUrl}
          />
        ),
      },
    ],
    [
      dataService,
      navigationService,
      authenticatedFetch,
      bffBaseUrl,
      handleSearchUsers,
      includeShortSummary,
      emailComposeHandlers,
    ]
  );

  // ── Pre-fill email fields when send-email is selected ─────────────────
  React.useEffect(() => {
    if (selectedActions.includes('send-email') && summarizeResult && !email.subject && !emailPrefilledRef.current) {
      emailPrefilledRef.current = true;
      setEmail(prev => ({
        ...prev,
        subject: buildSummaryEmailSubject(),
        body: buildSummaryEmailBody(summarizeResult.summary, summarizeResult.shortSummary, includeShortSummary),
        bodyFormat: 'PlainText',
      }));
    }
  }, [selectedActions, summarizeResult, email.subject, includeShortSummary]);

  // ── Update email body when short summary toggle changes ───────────────
  React.useEffect(() => {
    if (selectedActions.includes('send-email') && summarizeResult) {
      // The step restarts its composer from this body when it is open (task 182). The body is plain text, even when
      // the user had switched the composer to rich text: read as HTML, its line breaks would collapse.
      setEmail(prev => ({
        ...prev,
        body: buildSummaryEmailBody(summarizeResult.summary, summarizeResult.shortSummary, includeShortSummary),
        bodyFormat: 'PlainText',
      }));
    }
    // Only re-run when the toggle changes, not on every render
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [includeShortSummary]);

  // ── handleFinish ──────────────────────────────────────────────────────
  const handleFinish = React.useCallback(async (): Promise<IWizardSuccessConfig> => {
    const currentSelectedActions = selectedActionsRef.current;
    const currentEmail = emailRef.current;
    const currentProjectFormValues = projectFormValuesRef.current;

    const completedActions: string[] = [];
    const warnings: string[] = [];
    let createdProjectId: string | undefined;
    let createdProjectName: string | undefined;
    // Task 133: a provisioning failure the same caller can finish is shown with its "Try securing again" action.
    let retryableProvisioning: IProvisionProjectResult | undefined;

    // ── Send Email via the composer's request path (task 182, D-219) ────
    // `sendComposedEmail` is EmailComposer's own send path (mapStateToSendRequest → sendCommunication, ADR-045):
    // the chosen From, To, Cc, Bcc, attachments and body format. No record is created for a summary, so the email
    // carries no association (as before).
    if (currentSelectedActions.includes('send-email') && currentEmail.to.length > 0) {
      if (!authenticatedFetch) {
        // No record exists for a summary, so there is nowhere else to send it from.
        warnings.push('The email was not sent: this page has no connection to the Spaarke email service.');
      } else {
        const emailResult = await sendComposedEmail(currentEmail, {
          associations: [],
          // A summary is filed to no record; as before, its .eml is not archived.
          archiveToSpe: false,
          authenticatedFetch,
          bffBaseUrl,
          onResolveShareLink: emailComposeHandlers?.onResolveShareLink,
        });
        if (emailResult.success) {
          completedActions.push('Email sent');
        } else {
          warnings.push(emailResult.warning ?? 'Email failed.');
        }
      }
    }

    // ── Create Project via Dataverse ──────────────────────────────────
    // Guard on projectFormValid: with the shared grid's `isSkippable` Skip the
    // card stays selected even when skipped (unlike the prior deselect-on-skip
    // footer button), so only create when the form was actually completed —
    // matching the original flow, which could never Finish with an invalid
    // create-project step selected (Finish was disabled by canAdvance).
    if (currentSelectedActions.includes('create-project') && projectFormValidRef.current && dataService) {
      try {
        // authenticatedFetch + bffBaseUrl are REQUIRED here, not optional conveniences.
        //
        // This step renders the same `CreateProjectStep` the real wizard does, Secure toggle
        // included. Securing a project — marking it secure (task 150: the server's first write;
        // `projectService` never writes `sprk_issecure`, which is field-secured) and giving it its
        // OWN container — is `provisionSecureProject`, called below exactly as the wizard does.
        //
        // Before the original fix a user could tick "Secure" here and get a project flagged secure
        // whose documents (then) landed in the SHARED business-unit container, with no warning — the
        // wizard's provisioning-failure message lives on a path this dialog bypasses. That is the
        // exact isolation gap unified-access-control-r2 exists to close. This dialog adds no file or
        // child record to the project it creates, so task 150's hold-back has nothing to hold back here.
        const service = new ProjectService(dataService, authenticatedFetch, bffBaseUrl);
        const result = await service.createProject(currentProjectFormValues);

        if (result.success) {
          completedActions.push(`Project "${result.projectName}" created`);
          createdProjectId = result.projectId;
          createdProjectName = result.projectName;

          // Mirror CreateProjectWizard.tsx onFinish (~:688): provisioning runs AFTER the record
          // exists (it stamps fields on the project, so the row must be there first) and is
          // NON-FATAL — the project was created either way, so a provisioning failure is a
          // warning the admin can act on, never a thrown error that hides the created record.
          // A created project implies both BFF props: `ProjectService.createProject` refuses to create without them
          // (task 022), so the "created but no service to secure it" state cannot arise; the check only narrows types.
          if (currentProjectFormValues.isSecure && result.projectId && authenticatedFetch && bffBaseUrl) {
            try {
              const provisionResult = await provisionSecureProject(
                { projectId: result.projectId, projectRef: result.projectName ?? '' },
                authenticatedFetch,
                bffBaseUrl,
                undefined,
                // Task 049 fix round 2: after a project created secure from creation, only what is left is done.
                { securedAtCreate: result.securedAtCreate === true }
              );
              if (!provisionResult.success) {
                // Since task 076 a secure project without its own container REFUSES uploads (it never
                // falls back to the shared container), and since task 133 the classified message says
                // what state the project was left in — so it is shown as is.
                if (provisionResult.retryable) {
                  retryableProvisioning = provisionResult;
                } else {
                  warnings.push(`Securing the project did not finish: ${provisionResult.errorMessage}`);
                }
              }
            } catch (err) {
              // `provisionSecureProject` never throws; kept as a belt. Task 150: the project may or may not have
              // been marked secure (the server's first write), so the copy claims neither. Copy: owner round 10
              // item 9 (F6 row 5, option A — notes/task-150-issecure-lock.md §6).
              warnings.push(
                `Securing the project did not finish (${err instanceof Error ? err.message : 'Unknown error'}). ` +
                  'The project was created; an administrator can check how far securing it got and finish it.'
              );
            }
          }
        } else {
          // Task 022: a refusal that already says the project was not created is shown as is, not prefixed again.
          const detail = result.errorMessage ?? 'Unknown error';
          warnings.push(saysProjectNotCreated(detail) ? detail : `Project creation failed: ${detail}`);
        }
      } catch (err) {
        warnings.push(`Project creation failed: ${err instanceof Error ? err.message : 'Unknown error'}`);
      }
    }

    // ── Work on Analysis — handled inline (user clicks card) ─────────
    if (currentSelectedActions.includes('work-on-analysis')) {
      completedActions.push('Analysis step viewed');
    }

    const actionSummary = completedActions.length > 0 ? completedActions.join(', ') : 'No follow-on actions';

    const viewProject = createdProjectId
      ? () => {
          if (navigationService) {
            void navigationService.openRecord('sprk_project', createdProjectId!);
          }
          onClose();
        }
      : undefined;

    return {
      icon: <CheckmarkCircleFilled fontSize={64} style={{ color: tokens.colorPaletteGreenForeground1 }} />,
      title: warnings.length > 0 ? 'Summary Complete (with warnings)' : 'Summary Complete',
      body: (
        <>
          <Text size={300} style={{ color: tokens.colorNeutralForeground2 }}>
            Your file summary is ready. {actionSummary}.
          </Text>
          {retryableProvisioning && createdProjectId && authenticatedFetch && bffBaseUrl && (
            <SecureProvisioningOutcome
              projectId={createdProjectId}
              projectRef={createdProjectName}
              initialResult={retryableProvisioning}
              authenticatedFetch={authenticatedFetch}
              bffBaseUrl={bffBaseUrl}
            />
          )}
        </>
      ),
      actions: (
        <>
          {viewProject && (
            <Button appearance="primary" onClick={viewProject} aria-label={`View project: ${createdProjectName}`}>
              View Project
            </Button>
          )}
          <Button appearance="secondary" onClick={onClose}>
            Close
          </Button>
        </>
      ),
      warnings,
    };
  }, [dataService, navigationService, authenticatedFetch, bffBaseUrl, onClose, emailComposeHandlers]);

  // ── Step configurations ───────────────────────────────────────────────

  const stepConfigs: IWizardStepConfig[] = React.useMemo(
    () => [
      // Step 0: Upload file(s)
      {
        id: 'upload-files',
        label: 'Upload file(s)',
        canAdvance: () => fileState.uploadedFiles.length > 0,
        renderContent: () => (
          <>
            <div>
              <Text as="h2" size={500} weight="semibold" className={styles.stepTitle}>
                Upload file(s)
              </Text>
              <Text size={200} className={styles.stepSubtitle}>
                Upload one or more documents to summarize. The AI will analyze and extract key information from your
                files.
              </Text>
            </div>

            {fileState.validationErrors.length > 0 && (
              <MessageBar intent="error" className={styles.errorBar} onMouseEnter={handleClearErrors}>
                <MessageBarBody>
                  {fileState.validationErrors.map((err, i) => (
                    <div key={i}>
                      <strong>{err.fileName}</strong>: {err.reason}
                    </div>
                  ))}
                </MessageBarBody>
              </MessageBar>
            )}

            <FileUploadZone onFilesAccepted={handleFilesAccepted} onValidationErrors={handleValidationErrors} />

            {fileState.uploadedFiles.length > 0 && (
              <UploadedFileList files={fileState.uploadedFiles} onRemove={handleRemoveFile} />
            )}
          </>
        ),
      },

      // Step 1: Run Analysis
      {
        id: 'run-analysis',
        label: 'Run Analysis',
        canAdvance: () => summarizeStatus === 'success' && summarizeResult !== null,
        renderContent: () => {
          // Auto-trigger analysis on first render of this step
          if (!analysisAttemptedRef.current && summarizeStatus === 'idle') {
            analysisAttemptedRef.current = true;
            Promise.resolve().then(() => runAnalysis());
          }

          return (
            <SummaryResultsStep
              status={summarizeStatus}
              result={summarizeResult}
              errorMessage={summarizeError}
              onRetry={runAnalysis}
              events={progressEvents}
            />
          );
        },
      },

      // Step 2: Next Steps (shared, config-driven FollowOnGrid)
      {
        id: 'next-steps',
        label: 'Next Steps',
        canAdvance: () => true,
        isEarlyFinish: () => selectedActions.length === 0,
        renderContent: () => (
          <FollowOnGrid
            cards={followOnCards}
            selected={selectedActions}
            onSelectionChange={next => setSelectedActions(next as SummaryActionId[])}
            addDynamicStep={(cfg, order) => shellRef.current?.addDynamicStep(cfg, order)}
            removeDynamicStep={id => shellRef.current?.removeDynamicStep(id)}
            title="Next Steps"
            subtitle="Choose what you'd like to do with the summary results. Select one or more actions, or click Finish to close."
            emptyHint="No actions selected — click Finish to complete without follow-on steps."
          />
        ),
      },
    ],
    [
      fileState.uploadedFiles,
      fileState.validationErrors,
      summarizeStatus,
      summarizeResult,
      summarizeError,
      selectedActions,
      followOnCards,
      progressEvents,
      styles,
      handleFilesAccepted,
      handleValidationErrors,
      handleRemoveFile,
      handleClearErrors,
      runAnalysis,
    ]
  );

  // ── Render ────────────────────────────────────────────────────────────

  return (
    <WizardShell
      ref={shellRef}
      open={open}
      title="Summarize New File(s)"
      ariaLabel="Summarize New File(s)"
      steps={stepConfigs}
      onClose={onClose}
      // Task 220: the Send Email step's uploads are held from the first moment of Finish (record creation runs before
      // the send), so closing during "Creating…" cannot delete what the send is about to carry.
      onFinish={() => holdComposedEmailUploadsDuring(emailRef.current, handleFinish)}
      finishingLabel="Processing&hellip;"
      finishLabel="Done"
      embedded={embedded}
      hideTitle={embedded}
      {...(uiScale !== undefined ? { uiScale } : {})}
    />
  );
};

// Default export enables React.lazy() dynamic import for bundle-size optimization.
export default SummarizeFilesDialog;
