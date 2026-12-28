/**
 * CreateMatterWizard.tsx
 * Main exported component for the "Create New Matter" wizard.
 *
 * This is a thin wrapper around CreateRecordWizard that provides:
 *   - AssociateToStep as step 1 (optional, links matter to a Project or Account via N:N)
 *   - Entity-specific form step (CreateRecordStep)
 *   - Finish handler (MatterService.createMatter + success screen + N:N association)
 *   - Search callbacks (contacts, organizations, users)
 *   - Email template builders
 *
 * Step sequence:
 *   1. Associate To  — optional; links to Project (sprk_project) or Account (account)
 *   2. Add file(s)   — upload documents for AI pre-fill
 *   3. Enter Info    — matter form fields
 *   4. Next Steps    — follow-on action selection
 *
 * After matter creation, if a Project association was selected, the N:N
 * sprk_Project_Matter_nn relationship is established through the BFF link
 * route (PUT /api/v1/child-records/sprk_project/{id}/matters/{id}) with the
 * injected authenticatedFetch.
 *
 * All generic wizard mechanics (file upload, follow-on steps, state
 * management) are handled by the shared CreateRecordWizard component.
 *
 * Dependencies are injected via props -- no solution-specific imports.
 */
import * as React from 'react';
import { Button, Text, tokens } from '@fluentui/react-components';
import { CheckmarkCircleFilled } from '@fluentui/react-icons';

import { CreateRecordWizard, type ICreateRecordWizardConfig, type IFinishContext } from '../CreateRecordWizard';

import type { IWizardSuccessConfig } from '../Wizard/wizardShellTypes';

import type { ICreateMatterFormState } from './formTypes';
import { useHandoffFileLeg } from '../CreateRecordWizard/useHandoffFileLeg';
import { CreateRecordStep } from './CreateRecordStep';
import { createAiPrefillSession } from '../../hooks/useAiPrefill';
import {
  MatterService,
  IFollowOnActions,
  searchContactsAsLookup,
  searchOrganizationsAsLookup,
  searchUsersAsLookup,
  searchMatterTypes,
  searchPracticeAreas,
} from './matterService';
import type { IDataService, INavigationService } from '../../types/serviceInterfaces';
import { EventService } from '../CreateEventWizard/eventService';
import { fileProjectUnderMatter, linkProjectToMatter } from '../../utils/adapters/bffChildWriteAdapter';
import { WorkAssignmentService } from '../CreateWorkAssignmentWizard/workAssignmentService';
import type { ICreateWorkAssignmentFormState, IAssignWorkState } from '../CreateWorkAssignmentWizard/formTypes';
import type { AuthenticatedFetchFn } from '../../utils/fetchTypes';
import type { AssociationResult } from '../AssociateToStep/types';
import { resolveCurrentUserAsContactAssignee } from '../../services/userLookup';
import { completeOrClose } from '../../services/surfaceHandoff/readHandoff';
import { cleanGuid } from '../../utils/guid';
import { ProjectFilingChoice, readProjectFiling, type ProjectFiling } from './projectFilingChoice';
import type { IEmailComposeHandlers } from '../EmailComposer/composeOnlySend';
import type { IHostStagedFile } from '../FileUpload/fileUploadTypes';
import { createWebApiFromDataService } from '../../utils/adapters/dataServiceWebApiAdapter';

// ---------------------------------------------------------------------------
// Association helper
// ---------------------------------------------------------------------------

/**
 * Creates a Dataverse association between the newly created matter and the
 * record selected in AssociateToStep.
 *
 * - sprk_project: the N:N relationship sprk_Project_Matter_nn, written by the BFF as the caller
 *   (`PUT /api/v1/child-records/sprk_project/{projectId}/matters/{matterId}`, task 028, FR-16) through `bff.authenticatedFetch`.
 *   Without `bff` nothing is sent (never a Dataverse request from the browser) and the link is reported as not made.
 * - account: the matter's account lookup, through `dataService`
 *
 * An invoice is not offered: its matter, project or work assignment is fixed when it is created, and a wrongly filed
 * invoice is returned to the firm and resubmitted on the right record, never moved (EB-D-231; field-mapping-server-write-path-r1
 * task 045g). Any other entity type, an invoice included, writes nothing.
 *
 * Returns a success/failure result; never throws.
 *
 * Exported for unit testing (spaarkeai-assistant-enhancements-r1 task 014) —
 * see `__tests__/CreateMatterWizard.associateToRecord.test.ts`.
 */
export async function associateToRecord(
  dataService: IDataService,
  matterId: string,
  association: AssociationResult,
  bff?: { authenticatedFetch: AuthenticatedFetchFn; bffBaseUrl: string }
): Promise<{ success: boolean }> {
  try {
    const { entityType } = association;
    // Dataverse `Xrm.Utility.lookupObjects` returns GUIDs wrapped in curly braces
    // (e.g. `{39CDE3E3-9D15-...}`). OData `@odata.bind` and `$ref` URLs reject
    // braced GUIDs with HTTP 400 "Error in query syntax". Normalize once here.
    const recordId = cleanGuid(association.recordId);
    const cleanMatterId = cleanGuid(matterId);

    if (entityType === 'sprk_project') {
      // N:N association (sprk_Project_Matter_nn), written by the BFF as the caller (task 028, FR-16). A refusal or a
      // missing seam rejects, and is reported below as a link that was not made.
      await linkProjectToMatter(bff?.authenticatedFetch, bff?.bffBaseUrl, recordId, cleanMatterId);
      console.info(
        '[CreateMatterWizard] N:N association created:',
        `sprk_project(${recordId}) <-> sprk_matter(${cleanMatterId})`
      );
      return { success: true };
    }

    if (entityType === 'account') {
      // For account: update the matter record's account lookup via @odata.bind.
      // This is a N:1 association on the matter side.
      await dataService.updateRecord('sprk_matter', cleanMatterId, {
        'sprk_Account@odata.bind': `/accounts(${recordId})`,
      });
      console.info(
        '[CreateMatterWizard] Account association set:',
        `account(${recordId}) -> sprk_matter(${cleanMatterId})`
      );
      return { success: true };
    }

    // Unsupported entity type -- skip silently
    console.warn('[CreateMatterWizard] Unsupported association entity type:', entityType);
    return { success: true };
  } catch (err) {
    console.warn('[CreateMatterWizard] Association failed:', err instanceof Error ? err.message : err);
    return { success: false };
  }
}

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface ICreateMatterWizardProps {
  /** Whether the dialog is currently open. */
  open: boolean;
  /** Callback invoked when the user clicks Cancel or closes the dialog. */
  onClose: () => void;
  /** IDataService for Dataverse operations. */
  dataService: IDataService;
  /**
   * Authenticated fetch function for BFF API calls.
   * Required for AI pre-fill and summary features.
   */
  authenticatedFetch: AuthenticatedFetchFn;
  /**
   * BFF API base URL (e.g. "https://spe-api-dev-67e2xz.azurewebsites.net/api").
   */
  bffBaseUrl: string;
  /**
   * Optional navigation service for opening entity records.
   * If provided, the success screen "View Matter" button will use this.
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
   * Called once during the finish handler. If not provided, file uploads
   * will be skipped.
   */
  resolveSpeContainerId?: () => Promise<string>;
  /**
   * AAD tenant ID. No longer read for indexing: the server queues post-upload RAG indexing when a file is attached
   * (bff-performance-r1, FR-02). Kept so existing hosts keep compiling.
   * Typically sourced from solution `config.tenantId` in `main.tsx`.
   */
  tenantId?: string;
  /**
   * Assistant hand-off pre-seed (spaarkeai-assistant-enhancements-r1 task 013).
   * When the wizard was launched from the Assistant's `surface_launch` create flow
   * (task 012 `launchSurface`), the solution `main.tsx` maps the hand-off seed
   * (`useWizardPageBootstrap.handoffSeed` → `mapMatterHandoffSeed`) into these
   * initial form values so the wizard opens PRE-FILLED with the drafted matter
   * name / description (and any high-confidence resolved matter-type / practice-area
   * dropdown). Merged over {@link EMPTY_FORM_STATE}; omitted keys keep their empty
   * default. `undefined` when opened directly (not via a hand-off) — the wizard
   * then opens empty exactly as before (no regression).
   */
  initialFormValues?: Partial<ICreateMatterFormState>;
  /**
   * Optional success callback (spaarkeai-assistant-enhancements-r1 D-013-04).
   * Invoked with the created matter's record id when the wizard reaches its
   * success screen and the user closes/views it — INSTEAD of {@link onClose}.
   * The Assistant surface-launch host (`useWizardPageBootstrap.completeHandoff`)
   * wires this to write the committed `SurfaceHandoffResult` so a launched
   * create reads back as committed (P5 honest-ack) rather than "cancelled"
   * (which the orchestrator infers from the absence of a written result).
   *
   * When omitted, the success screen falls back to {@link onClose} — behavior
   * is unchanged for every non-launch caller. The CANCEL path always uses
   * {@link onClose} (no result write → cancellation is inferred).
   */
  onComplete?: (recordId: string) => void;
  /**
   * Assistant hand-off FILE references (assistant-enhancements-r1 UAT W-2/W-5 —
   * the create-flow file leg). When the wizard was launched from the Assistant
   * "create a matter from this file" flow, the solution `main.tsx` passes the
   * hand-off seed's `{ sessionId, fileIds, fileNames }` here. The wizard fetches
   * each file's binary from the BFF
   * (`GET /api/ai/chat/sessions/{sessionId}/documents/{fileId}/content`), wraps it
   * as a browser `File`, and pre-seeds the "Add file(s)" step so the drafted-from
   * document rides the wizard's EXISTING upload+link+index pipeline into the new
   * matter's container. `undefined` (or no `sessionId`) → nothing fetched; the
   * files step opens empty exactly as before (no regression for direct opens).
   */
  initialFileRefs?: {
    readonly sessionId?: string;
    readonly fileIds: ReadonlyArray<string>;
    readonly fileNames?: ReadonlyArray<string>;
  };
  /**
   * Launch-context pre-fill (unified-access-control-r2 task 195): the record the new matter is linked to, pre-selected
   * in the Associate-To step — the project when the wizard is opened from a project's Matters subgrid (the
   * `sprk_Project_Matter_nn` "New" command). `undefined` when opened directly — the step starts empty, as before.
   */
  initialAssociation?: AssociationResult;
  /**
   * With {@link initialAssociation}: hides the Associate-To step so the launch record is the fixed association
   * (CreateRecordWizard's `lockAssociation`). Defaults to `false`.
   */
  lockAssociation?: boolean;
  /**
   * Omits the Next Steps step (and every follow-on action it offers) so Finish completes from Enter Info
   * (spaarkeai-mcp-bff-api-r3 task 027, FR-16; CreateRecordWizard's `hideNextSteps`). Set by the Microsoft 365
   * Copilot record-create widget. Defaults to `false` — the Next Steps step is shown, as before.
   */
  hideNextSteps?: boolean;
  /**
   * Files the host already holds and saves with the matter itself (spaarkeai-mcp-bff-api-r3 task 030, FR-04; set by the
   * Microsoft 365 Copilot record-create widget). Add file(s) lists them as added and read-only, with no drop zone and
   * no remove; the AI pre-fill runs from them by POSTing `{ "hostFileIds": [...] }` (no bytes) to
   * `{bffBaseUrl}/api/workspace/matters/pre-fill` through {@link authenticatedFetch}, which the host answers; Finish
   * uploads nothing and creates no document for them. `initialFileRefs` is then ignored. Omitted — the Add file(s)
   * step, pre-fill and uploads are as before.
   */
  hostStagedFiles?: ReadonlyArray<IHostStagedFile>;
  /**
   * The fetch the Finish's nav-prop discovery (`discoverNavProps`: the `/api/data/v9.0/EntityDefinitions(...)`
   * metadata read) runs through (spaarkeai-mcp-bff-api-r3 task 030, FR-04g), so a host with no Dataverse session
   * answers it and the global fetch is not called. Covers the matter create and its document link; the Next Steps
   * follow-ons (work assignment, event) keep their own discovery, so such a host also sets {@link hideNextSteps}.
   * Omitted — the global fetch, as before.
   */
  navPropFetch?: typeof fetch;
}

// ---------------------------------------------------------------------------
// Empty form state
// ---------------------------------------------------------------------------

const EMPTY_FORM_STATE: ICreateMatterFormState = {
  matterTypeId: '',
  matterTypeName: '',
  practiceAreaId: '',
  practiceAreaName: '',
  matterName: '',
  assignedAttorneyId: '',
  assignedAttorneyName: '',
  assignedParalegalId: '',
  assignedParalegalName: '',
  assignedOutsideCounselId: '',
  assignedOutsideCounselName: '',
  summary: '',
};

// ---------------------------------------------------------------------------
// CreateMatterWizard
// ---------------------------------------------------------------------------

export const CreateMatterWizard: React.FC<ICreateMatterWizardProps> = ({
  open,
  onClose,
  dataService,
  authenticatedFetch,
  bffBaseUrl,
  navigationService,
  emailComposeHandlers,
  embedded,
  uiScale,
  resolveSpeContainerId,
  tenantId,
  initialFormValues,
  onComplete,
  initialFileRefs,
  initialAssociation,
  lockAssociation,
  hideNextSteps,
  hostStagedFiles,
  navPropFetch,
}) => {
  // Assistant hand-off pre-seed (task 013): merge the drafted values over the empty
  // defaults so the wizard opens PRE-FILLED. Stable per `initialFormValues` identity
  // (the host memoizes it) — degrades to EMPTY_FORM_STATE when nothing was seeded.
  const seededFormState = React.useMemo<ICreateMatterFormState>(
    () => ({ ...EMPTY_FORM_STATE, ...(initialFormValues ?? {}) }),
    [initialFormValues]
  );

  // -- Assistant hand-off file leg (UAT W-2/W-5; shared hook per R5-7) --
  // Fetch the drafted-from session document(s) from the BFF and pre-seed them into the Add
  // file(s) step (via `config.initialFiles`) so they ride the wizard's own upload+link+index
  // pipeline into the new matter's container. Shared with CreateEventWizard via useHandoffFileLeg.
  // mcp-r3 task 030: with host-staged files the hand-off files are not fetched (the Add file(s) step would ignore them).
  const handoffFiles = useHandoffFileLeg(
    open,
    hostStagedFiles ? undefined : initialFileRefs,
    authenticatedFetch,
    bffBaseUrl
  );

  // -- Entity-specific form state --
  const [step2Valid, setStep2Valid] = React.useState(false);
  const [step2FormValues, setStep2FormValues] = React.useState<ICreateMatterFormState>(seededFormState);
  const step2FormValuesRef = React.useRef(step2FormValues);
  step2FormValuesRef.current = step2FormValues;

  // Reset form state on open (to the seeded values, not bare empties, so a
  // hand-off-launched wizard re-opens pre-filled).
  React.useEffect(() => {
    if (open) {
      setStep2Valid(false);
      setStep2FormValues(seededFormState);
    }
  }, [open, seededFormState]);

  // #4272: what the AI pre-fill remembers across Back-then-Next (the info step remounts): the files already applied and
  // the fields the user changed. A new one each time the wizard opens.
  const prefillSessionRef = React.useRef(createAiPrefillSession());
  React.useEffect(() => {
    if (open) prefillSessionRef.current = createAiPrefillSession();
  }, [open]);

  // -- Search callbacks --
  const handleSearchContacts = React.useCallback(
    (query: string) => searchContactsAsLookup(dataService, query),
    [dataService]
  );
  const handleSearchOrganizations = React.useCallback(
    (query: string) => searchOrganizationsAsLookup(dataService, query),
    [dataService]
  );
  const handleSearchUsers = React.useCallback(
    (query: string) => searchUsersAsLookup(dataService, query),
    [dataService]
  );
  const handleSearchMatterTypes = React.useCallback(
    (query: string) => searchMatterTypes(dataService, query),
    [dataService]
  );
  const handleSearchPracticeAreas = React.useCallback(
    (query: string) => searchPracticeAreas(dataService, query),
    [dataService]
  );

  // -- Task 195 (#2352): where a picked project is filed, and whether the user moves it --
  // Read once per project (the same answer is shown above the matter's details and used at Finish). A project already
  // filed under another matter is moved only when the user chooses "Move" (default: keep).
  const filingReadsRef = React.useRef(new Map<string, Promise<ProjectFiling>>());
  const getProjectFiling = React.useCallback(
    (projectId: string): Promise<ProjectFiling> => {
      const id = cleanGuid(projectId);
      let read = filingReadsRef.current.get(id);
      if (!read) {
        read = readProjectFiling(dataService, id);
        filingReadsRef.current.set(id, read);
      }
      return read;
    },
    [dataService]
  );
  const [filingView, setFilingView] = React.useState<{
    projectId: string;
    projectName: string;
    filing?: ProjectFiling;
  } | null>(null);
  const moveProjectRef = React.useRef<Record<string, boolean>>({});
  const [moveProject, setMoveProject] = React.useState<Record<string, boolean>>({});
  const handleMoveChange = React.useCallback((projectId: string, move: boolean) => {
    moveProjectRef.current = { ...moveProjectRef.current, [projectId]: move };
    setMoveProject(moveProjectRef.current);
  }, []);
  const handleAssociationChange = React.useCallback(
    (association: AssociationResult | null) => {
      if (association?.entityType !== 'sprk_project' || !association.recordId) {
        setFilingView(null);
        return;
      }
      const projectId = cleanGuid(association.recordId);
      setFilingView({ projectId, projectName: association.recordName });
      void getProjectFiling(projectId).then(filing =>
        setFilingView(view => (view && view.projectId === projectId ? { ...view, filing } : view))
      );
    },
    [getProjectFiling]
  );

  // -- Wizard config --
  const config: ICreateRecordWizardConfig = React.useMemo(
    () => ({
      title: 'Create New Matter',
      entityLabel: 'matter',
      filesStepSubtitle:
        'Upload documents for AI analysis. The AI will extract key information to pre-fill the matter form.',
      finishingLabel: 'Creating matter\u2026',
      // UAT W-2/W-5: files the Assistant create-flow drafted from, fetched above and
      // pre-seeded into the Add file(s) step so they attach to the new matter.
      initialFiles: handoffFiles,
      // mcp-r3 task 027 (FR-16): opt-in; omitted → Next Steps shown as before.
      hideNextSteps,
      // mcp-r3 task 030: opt-in; omitted → the Add file(s) step as before.
      hostStagedFiles,

      // Associate To step — optional step 1.
      // Requires navigationService (for the Dataverse lookup dialog).
      // Allows linking the new matter to a Project or Account before creation
      // ("none" = Skip). An invoice is not offered: its core record is fixed at
      // create (EB-D-231; see associateToRecord).
      ...(navigationService
        ? {
            associateToStep: {
              entityTypes: [
                { label: 'Project', entityType: 'sprk_project' },
                { label: 'Account', entityType: 'account' },
              ],
              navigationService,
              initialAssociation,
              lockAssociation,
              onAssociationChange: handleAssociationChange,
            },
          }
        : {}),

      infoStep: {
        id: 'create-record',
        label: 'Enter Info',
        canAdvance: () => step2Valid,
        renderContent: wizardFiles => (
          <>
            {filingView && (
              <ProjectFilingChoice
                projectName={filingView.projectName}
                filing={filingView.filing}
                move={moveProject[filingView.projectId] === true}
                onMoveChange={move => handleMoveChange(filingView.projectId, move)}
              />
            )}
            <CreateRecordStep
              dataService={dataService}
              uploadedFileNames={wizardFiles.map(f => f.name)}
              uploadedFiles={wizardFiles}
              hostStagedFiles={hostStagedFiles}
              prefillSession={prefillSessionRef.current}
              onValidChange={setStep2Valid}
              onSubmit={values => setStep2FormValues(values)}
              initialFormValues={step2FormValues}
              authenticatedFetch={authenticatedFetch}
              bffBaseUrl={bffBaseUrl}
              navigationService={navigationService}
            />
          </>
        ),
      },

      searchContacts: handleSearchContacts,
      searchOrganizations: handleSearchOrganizations,
      searchUsers: handleSearchUsers,
      searchMatterTypes: handleSearchMatterTypes,
      searchPracticeAreas: handleSearchPracticeAreas,

      // Assign Work follow-on: lookups open the Dataverse side pane (owner D-219).
      navigationService,

      // Send Email follow-on: the host's composer handlers (task 182, D-219).
      emailComposeHandlers,

      getAssignWorkDefaults: () => ({
        assignWorkMatterTypeId: step2FormValuesRef.current.matterTypeId,
        assignWorkMatterTypeName: step2FormValuesRef.current.matterTypeName,
        assignWorkPracticeAreaId: step2FormValuesRef.current.practiceAreaId,
        assignWorkPracticeAreaName: step2FormValuesRef.current.practiceAreaName,
      }),

      // "Assign to me" on the Assign Work follow-on's Attorney field
      // (spaarkeai-assistant-enhancements-r1 task 014 / FR-A4). Reuses the
      // shared current-user -> contact resolution chain (see
      // services/userLookup.ts doc comment) — no new identity mechanism.
      resolveCurrentUserAssignee: () => resolveCurrentUserAsContactAssignee(dataService),

      resolveSpeContainerId: resolveSpeContainerId ? resolveSpeContainerId : () => Promise.resolve(''),

      buildEmailSubject: (entityName: string) => `New Matter: ${entityName}`,
      buildEmailBody: (fields: Record<string, string>) => {
        const typeStr = fields.matterTypeName ? ` ${fields.matterTypeName.toLowerCase()}` : '';
        const areaStr = fields.practiceAreaName ? ` (${fields.practiceAreaName})` : '';
        return (
          `Dear Client,\n\n` +
          `We are pleased to confirm that your${typeStr} matter, "${fields.matterName || ''}"${areaStr}, ` +
          `has been created in our legal management system.\n\n` +
          `Our team will be in touch shortly to discuss next steps and any actions required from you.\n\n` +
          `Please do not hesitate to reach out if you have any questions.\n\n` +
          `Kind regards,\n[Your Name]\n[Firm Name]`
        );
      },
      getEntityName: () => step2FormValuesRef.current.matterName,
      getFormFields: () => ({
        matterName: step2FormValuesRef.current.matterName,
        matterTypeName: step2FormValuesRef.current.matterTypeName,
        practiceAreaName: step2FormValuesRef.current.practiceAreaName,
      }),

      // Provide the data service for the "Create Event" follow-on step
      // (used by CreateEventStep for event type lookups).
      eventDataService: dataService,

      onFinish: async (context: IFinishContext): Promise<IWizardSuccessConfig> => {
        const currentFormValues = step2FormValuesRef.current;
        const mergedFormValues = {
          ...currentFormValues,
        };

        const followOnActions: IFollowOnActions = {};
        if (context.selectedActions.includes('send-email') && context.followOn.email.to.length > 0) {
          // Task 182 (D-219): the whole composed email; MatterService sends it through the composer's request path.
          followOnActions.sendEmail = {
            email: context.followOn.email,
            onResolveShareLink: emailComposeHandlers?.onResolveShareLink,
          };
        }

        const service = new MatterService(
          dataService,
          authenticatedFetch,
          bffBaseUrl,
          context.speContainerId || undefined,
          tenantId,
          navPropFetch
        );
        // Task 021 (FR-16): the server creates the matter (POST /api/v1/child-records/sprk_matter). The
        // AssociateToStep selection goes to that route as the explicit mapping source, and the SERVER maps the
        // fields (fill-only: the user's own values win), owns the record and numbers it. The wizard maps nothing;
        // with no association no source is named and the server maps nothing.
        const result = await service.createMatter(
          mergedFormValues,
          context.uploadedFiles,
          followOnActions,
          undefined,
          context.association
        );

        if (result.status === 'error') {
          throw new Error(result.errorMessage ?? 'An unknown error occurred.');
        }

        const matterId = result.matterId!;
        const matterName = result.matterName!;

        // -- Create Work Assignment (sprk_workassignment) --
        // When the user selected "Assign Work" follow-on and entered a name,
        // delegate to the shared WorkAssignmentService. It performs nav-prop
        // discovery and applies the Polymorphic Resolver pattern (ADR-024) so
        // the regarding-matter link + denormalized resolver fields are set
        // correctly. Hardcoded relationship-style names would otherwise fail
        // with "undeclared property" errors.
        if (context.selectedActions.includes('assign-counsel') && context.followOn.assignWorkName.trim()) {
          try {
            const waForm: ICreateWorkAssignmentFormState = {
              recordType: 'matter',
              recordId: matterId,
              recordName: matterName,
              assignWithoutRecord: false,
              name: context.followOn.assignWorkName.trim(),
              description: context.followOn.assignWorkDescription.trim(),
              matterTypeId: context.followOn.assignWorkMatterTypeId,
              matterTypeName: context.followOn.assignWorkMatterTypeName,
              practiceAreaId: context.followOn.assignWorkPracticeAreaId,
              practiceAreaName: context.followOn.assignWorkPracticeAreaName,
              priority: context.followOn.assignWorkPriority,
              responseDueDate: context.followOn.assignWorkResponseDueDate,
            };
            const waAssignWork: IAssignWorkState = {
              assignedAttorneyId: context.followOn.assignedAttorneyId,
              assignedAttorneyName: context.followOn.assignedAttorneyName,
              assignedParalegalId: context.followOn.assignedParalegalId,
              assignedParalegalName: context.followOn.assignedParalegalName,
              assignedLawFirmId: context.followOn.assignedOutsideCounselId,
              assignedLawFirmName: context.followOn.assignedOutsideCounselName,
              assignedLawFirmAttorneyId: '',
              assignedLawFirmAttorneyName: '',
              notifyResources: false,
            };
            const waService = new WorkAssignmentService(dataService, authenticatedFetch, bffBaseUrl);
            const waResult = await waService.createWorkAssignment(waForm, [], [], waAssignWork);
            if (waResult.status === 'error') {
              result.warnings.push(
                `Work assignment could not be created (${waResult.errorMessage ?? 'Unknown error'}). ` +
                  'You can create it manually from the matter record.'
              );
            } else {
              console.info('[CreateMatterWizard] Work assignment created and linked to matter:', matterId);
              if (waResult.warnings.length > 0) result.warnings.push(...waResult.warnings);
            }
          } catch (err) {
            const message = err instanceof Error ? err.message : 'Unknown error';
            result.warnings.push(
              `Work assignment could not be created (${message}). ` +
                'You can create it manually from the matter record.'
            );
          }
        }

        // -- Create Event (sprk_event) --
        // When the user selected "Create Event" follow-on and entered an event name,
        // create the event record linked to the matter via N:1.
        if (context.selectedActions.includes('create-event') && context.followOn.createEventName.trim()) {
          try {
            // Task 020: authenticatedFetch/bffBaseUrl also drive the Field
            // Mapping Framework engine for this follow-on Event create
            // (Matter -> Event pair) — see the primary createEvent wiring in
            // CreateEventWizard.tsx for the full rationale.
            const eventService = new EventService(dataService, authenticatedFetch, bffBaseUrl);
            const eventFormValues = {
              eventName: context.followOn.createEventName.trim(),
              eventTypeId: context.followOn.createEventTypeId,
              eventTypeName: context.followOn.createEventTypeName,
              dueDate: context.followOn.createEventDueDate,
              priority: context.followOn.createEventPriority,
              description: context.followOn.createEventDescription,
              regardingRecordId: matterId,
              regardingRecordName: matterName,
              assignedToId: context.followOn.createEventAssignedToId,
              assignedToName: context.followOn.createEventAssignedToName,
            };
            const eventResult = await eventService.createEvent(eventFormValues, 'sprk_matter');
            if (eventResult.warnings.length > 0) result.warnings.push(...eventResult.warnings);
            if (eventResult.success) {
              console.info('[CreateMatterWizard] Event created and linked to matter:', matterId);
            } else {
              result.warnings.push(
                `Event could not be created (${eventResult.errorMessage ?? 'unknown error'}). ` +
                  'You can create it manually from the matter record.'
              );
            }
          } catch (err) {
            const message = err instanceof Error ? err.message : 'Unknown error';
            result.warnings.push(
              `Event could not be created (${message}). ` + 'You can create it manually from the matter record.'
            );
          }
        }

        // Task 195: what happened to a linked project's filing, stated on the result screen.
        let filingNote: string | undefined;

        // -- Wire N:N association (sprk_Project_Matter_nn) --
        // If the user selected an association in step 1, create the link now.
        // This is a non-blocking operation -- failure produces a warning, not an error.
        if (context.association?.recordId) {
          const assocResult = await associateToRecord(dataService, matterId, context.association, {
            authenticatedFetch,
            bffBaseUrl,
          });
          if (!assocResult.success) {
            // #4588: with no link the filing below never runs, so for a project the warning also says what that leaves.
            // A project the user kept filed under another matter is as they chose: nothing to add.
            let notFiled = '';
            if (context.association.entityType === 'sprk_project') {
              const projectId = cleanGuid(context.association.recordId);
              const filing = await getProjectFiling(projectId);
              if (filing.kind !== 'filed') {
                notFiled =
                  ' The project is also not filed under this matter. ' +
                  'Its access does not follow the matter until it is filed.';
              } else if (moveProjectRef.current[projectId] === true) {
                notFiled = ` The project was not moved and stays filed under ${filing.label}.`;
              }
            }
            result.warnings.push(
              `Matter created, but could not link to "${context.association.recordName}". ` +
                'You can associate them manually from the matter record.' +
                notFiled
            );
          } else if (context.association.entityType === 'sprk_project') {
            // Task 195 (#2352): the N:N above is an association; it confers nothing. The project's filing root is its
            // regarding pair, which the BFF writes. The pair read when the project was picked drives the choice shown:
            //   - filed under another matter and the user kept it (the default): no filing call; the link stays;
            //   - filed under another matter and the user chose "Move": filed with move (the server re-files it);
            //   - otherwise (not filed, or the read gave nothing): filed WITHOUT move. The server is the judge: a project
            //     it finds filed elsewhere (a pair this user cannot read, or one set since the pick) is left there and
            //     answered 'already-filed', said on the result screen — never a silent move.
            // A refused filing is its own warning: the link stands, the filing did not happen.
            const projectName = context.association.recordName;
            const projectId = cleanGuid(context.association.recordId);
            const filing = await getProjectFiling(projectId);
            const moving = filing.kind === 'filed' && moveProjectRef.current[projectId] === true;
            if (filing.kind === 'filed' && !moving) {
              filingNote = `"${projectName}" is linked to this matter and stays filed under ${filing.label}.`;
            } else {
              try {
                const filed = await fileProjectUnderMatter(
                  authenticatedFetch,
                  bffBaseUrl,
                  dataService,
                  projectId,
                  matterId,
                  { move: moving }
                );
                if (filed === 'already-filed') {
                  filingNote =
                    `"${projectName}" is linked to this matter. It is already filed under another matter, so it ` +
                    'stays filed there; it was not moved.';
                } else if (filing.kind === 'filed') {
                  filingNote =
                    `"${projectName}" was moved from ${filing.label} to this matter; its owning team and the ` +
                    'records under it follow the matter.';
                } else {
                  filingNote = `"${projectName}" is linked to this matter and filed under it.`;
                }
              } catch (fileErr) {
                const fileMessage = fileErr instanceof Error ? fileErr.message : String(fileErr);
                result.warnings.push(
                  `Matter created and linked to "${projectName}", but that project could not be ` +
                    `filed under this matter: ${fileMessage} — Its access does not follow the matter until it is filed.`
                );
              }
            }
          }
        }

        const hasWarnings = result.warnings.length > 0;

        // D-013-04: on the SUCCESS path a real record exists, so route the close
        // through `onComplete(matterId)` (honest-ack) when the host supplied it;
        // otherwise fall back to the plain `onClose` (unchanged for non-launch
        // callers). The CANCEL path elsewhere still uses bare `onClose`.
        const finishSuccess = () => completeOrClose(matterId, onClose, onComplete);

        const viewMatter = () => {
          if (navigationService) {
            navigationService.openRecord('sprk_matter', matterId);
          }
          finishSuccess();
        };

        return {
          icon: <CheckmarkCircleFilled fontSize={64} style={{ color: tokens.colorPaletteGreenForeground1 }} />,
          title: hasWarnings ? 'Matter created with warnings' : 'Matter created!',
          body: (
            <>
              <Text size={300} style={{ color: tokens.colorNeutralForeground2 }}>
                <span style={{ color: tokens.colorBrandForeground1, fontWeight: 600 }}>&ldquo;{matterName}&rdquo;</span>{' '}
                has been created
                {hasWarnings ? ', with warnings. See details below.' : ' and is ready to use.'}
              </Text>
              {filingNote && (
                <Text block size={300} style={{ color: tokens.colorNeutralForeground2 }}>
                  {filingNote}
                </Text>
              )}
            </>
          ),
          actions: (
            <>
              <Button appearance="primary" onClick={viewMatter} aria-label={`View matter: ${matterName}`}>
                View Matter
              </Button>
              <Button appearance="secondary" onClick={finishSuccess}>
                Close
              </Button>
            </>
          ),
          warnings: result.warnings,
        };
      },
    }),
    [
      step2Valid,
      step2FormValues,
      dataService,
      authenticatedFetch,
      bffBaseUrl,
      handleSearchContacts,
      handleSearchOrganizations,
      handleSearchUsers,
      handleSearchMatterTypes,
      handleSearchPracticeAreas,
      onClose,
      onComplete,
      navigationService,
      emailComposeHandlers,
      resolveSpeContainerId,
      handoffFiles,
      initialAssociation,
      lockAssociation,
      hideNextSteps,
      hostStagedFiles,
      navPropFetch,
      handleAssociationChange,
      filingView,
      moveProject,
      handleMoveChange,
      getProjectFiling,
    ]
  );

  // Adapt IDataService to the IWebApi shape that CreateRecordWizard expects
  const webApiAdapter = React.useMemo(() => createWebApiFromDataService(dataService), [dataService]);

  return (
    <CreateRecordWizard
      open={open}
      onClose={onClose}
      webApi={webApiAdapter}
      config={config}
      embedded={embedded}
      uiScale={uiScale}
    />
  );
};

export default CreateMatterWizard;
