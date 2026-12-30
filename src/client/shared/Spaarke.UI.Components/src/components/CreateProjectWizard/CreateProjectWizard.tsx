/**
 * CreateProjectWizard.tsx
 * Thin wrapper around CreateRecordWizard for "Create New Project".
 *
 * Provides only:
 *   - Entity-specific form step (CreateProjectStep)
 *   - Finish handler (ProjectService.createProject + EntityCreationService for files)
 *   - Search callbacks (contacts, organizations, users)
 *   - Email template builders
 *
 * All generic wizard mechanics (file upload, follow-on steps, state
 * management) are handled by the shared CreateRecordWizard component.
 *
 * Dependencies are injected via props (no solution-specific imports):
 *   - dataService: IDataService for Dataverse operations
 *   - authenticatedFetch: MSAL-backed fetch function
 *   - bffBaseUrl: BFF API base URL
 *   - navigationService: optional INavigationService for opening records
 *
 * Default export enables React.lazy() dynamic import for bundle-size
 * optimization (same pattern as WizardDialog.tsx).
 *
 * @see IDataService — high-level data access abstraction
 * @see INavigationService — navigation abstraction
 */
import * as React from 'react';
import { Button, Text, tokens } from '@fluentui/react-components';
import { CheckmarkCircleFilled } from '@fluentui/react-icons';

import { CreateRecordWizard, type ICreateRecordWizardConfig, type IFinishContext } from '../CreateRecordWizard';

import type { IWizardSuccessConfig } from '../Wizard/wizardShellTypes';

import { CreateProjectStep } from './CreateProjectStep';
import { createAiPrefillSession } from '../../hooks/useAiPrefill';
import { ProjectService } from './projectService';
import { searchOrganizationsAsLookup } from '../CreateMatterWizard/matterService';
import { EMPTY_PROJECT_FORM } from './projectFormTypes';
import type { ICreateProjectFormState } from './projectFormTypes';

import { EntityCreationService } from '../../services/EntityCreationService';
import { discoverNavProps } from '../../services/PolymorphicResolverService';
import type { IDataService, INavigationService, IUploadService } from '../../types/serviceInterfaces';
import type { ILookupItem } from '../../types/LookupTypes';
import type { IHostStagedFile, IUploadedFile, UploadedFileType } from '../FileUpload/fileUploadTypes';
import { completeOrClose } from '../../services/surfaceHandoff/readHandoff';
import { describeHeldBackForSecure, provisionSecureProject, type IProvisionProjectResult } from './provisioningService';
import { SecureProvisioningOutcome } from './SecureProvisioningOutcome';
import { EventService } from '../CreateEventWizard/eventService';
import { WorkAssignmentService } from '../CreateWorkAssignmentWizard/workAssignmentService';
import type { ICreateWorkAssignmentFormState, IAssignWorkState } from '../CreateWorkAssignmentWizard/formTypes';
import type { AssociationResult } from '../AssociateToStep/types';
import { fileProjectUnderMatter, linkProjectToMatter } from '../../utils/adapters/bffChildWriteAdapter';
import {
  EMAIL_NOT_SENT_NO_SERVER,
  attachWizardFilesToEmail,
  emailAttachesWizardFiles,
  sendComposedEmail,
} from '../EmailComposer/composeOnlySend';
import type { IEmailComposeHandlers } from '../EmailComposer/composeOnlySend';
import { createWebApiFromDataService } from '../../utils/adapters/dataServiceWebApiAdapter';
import { searchContactsAsLookup, searchUsersAsLookup } from '../../services/userLookup';

// ---------------------------------------------------------------------------
// Association wiring helpers
// ---------------------------------------------------------------------------

/**
 * Update the sprk_project record to set its account lookup (N:1).
 *
 * Discovers the correct navigation property name at runtime so we don't
 * hard-code a column name that may drift between environments.
 */
async function associateProjectWithAccount(
  dataService: IDataService,
  projectId: string,
  accountId: string,
  navPropFetch?: typeof fetch
): Promise<void> {
  // The nav-prop of the project's account lookup, from the shared discovery (#2909: one query and one cache per
  // entity for the page). It never throws; when metadata is unavailable it returns [] and the known column name stands.
  // mcp-r3 task 030: through the host's fetch when it supplied one.
  const accountRel = (await discoverNavProps('sprk_project', navPropFetch)).find(e => e.referencedEntity === 'account');
  const navPropBind = `${accountRel?.navPropName || 'sprk_Account'}@odata.bind`;

  await dataService.updateRecord('sprk_project', projectId, {
    [navPropBind]: `/accounts(${accountId})`,
  });
}

// ---------------------------------------------------------------------------
// Search helper functions (use IDataService instead of IWebApi)
// ---------------------------------------------------------------------------

// Contact and user search: the shared services/userLookup implementations (#2866).

async function searchMatterTypesAsLookup(dataService: IDataService, query: string): Promise<ILookupItem[]> {
  if (!query || query.trim().length < 1) return [];
  const safeFilter = query.trim().replace(/'/g, "''");
  const options =
    `?$select=sprk_mattertype_refid,sprk_mattertypename` +
    `&$filter=contains(sprk_mattertypename,'${safeFilter}')` +
    `&$orderby=sprk_mattertypename asc&$top=10`;
  const result = await dataService.retrieveMultipleRecords('sprk_mattertype_ref', options);
  return result.entities.map(e => ({
    id: e['sprk_mattertype_refid'] as string,
    name: e['sprk_mattertypename'] as string,
  }));
}

async function searchPracticeAreasAsLookup(dataService: IDataService, query: string): Promise<ILookupItem[]> {
  if (!query || query.trim().length < 1) return [];
  const safeFilter = query.trim().replace(/'/g, "''");
  const options =
    `?$select=sprk_practicearea_refid,sprk_practiceareaname` +
    `&$filter=contains(sprk_practiceareaname,'${safeFilter}')` +
    `&$orderby=sprk_practiceareaname asc&$top=10`;
  const result = await dataService.retrieveMultipleRecords('sprk_practicearea_ref', options);
  return result.entities.map(e => ({
    id: e['sprk_practicearea_refid'] as string,
    name: e['sprk_practiceareaname'] as string,
  }));
}

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface ICreateProjectWizardProps {
  /** Whether the wizard dialog is open. */
  open: boolean;
  /** Called when the wizard is closed/cancelled. */
  onClose: () => void;
  /** IDataService for Dataverse entity operations. */
  dataService: IDataService;
  /** Optional IUploadService for file uploads. */
  uploadService?: IUploadService;
  /** Optional INavigationService for opening records after creation. */
  navigationService?: INavigationService;
  /**
   * Host-built email composer handlers for the Send Email follow-on (task 182, D-219): recipient side pane, record
   * lookup, file upload, template picker and AI draft (`createXrmEmailComposeHandlers` in a Dataverse host).
   */
  emailComposeHandlers?: IEmailComposeHandlers;
  /** When true, hides the title bar (Dataverse modal provides chrome). */
  embedded?: boolean;
  /**
   * App-shell `--sprk-ui-scale`, forwarded to the wizard's SprkModal (non-embedded only).
   * Task 112 (InAppWizardHost).
   */
  uiScale?: number;
  /** MSAL-backed authenticated fetch function for BFF API calls. */
  authenticatedFetch?: typeof fetch;
  /** BFF API base URL. */
  bffBaseUrl?: string;
  /**
   * Optional callback to resolve the SPE container ID for file uploads.
   * Called when the wizard opens. If not provided, file uploads will be skipped.
   */
  resolveSpeContainerId?: () => Promise<string>;
  /**
   * AAD tenant ID. No longer read for indexing: the server queues post-upload RAG indexing when a file is attached
   * (bff-performance-r1, FR-02). Kept so existing hosts keep compiling. Typically sourced from solution
   * `config.tenantId` in `main.tsx`.
   */
  tenantId?: string;
  /**
   * Assistant hand-off pre-seed (spaarkeai-assistant-enhancements-r1 UAT #1 — the
   * create-project mirror of CreateMatterWizard's `initialFormValues`). When the
   * wizard was launched from the Assistant's `surface_launch` create flow, the
   * solution `main.tsx` maps the hand-off seed (`handoffSeed` → `mapProjectHandoffSeed`)
   * into these initial form values so the wizard opens PRE-FILLED with the drafted
   * project name / description (and any high-confidence resolved project-type /
   * practice-area dropdown). Merged over {@link EMPTY_PROJECT_FORM}; omitted keys keep
   * their empty default. `undefined` when opened directly — the wizard opens empty
   * exactly as before (no regression).
   */
  initialFormValues?: Partial<ICreateProjectFormState>;
  /**
   * Assistant hand-off FILE references (UAT #1 create-flow file leg — the project
   * mirror of CreateMatterWizard's `initialFileRefs`). The solution `main.tsx` passes
   * the hand-off seed's `{ sessionId, fileIds, fileNames }`. The wizard fetches each
   * file's binary from the BFF
   * (`GET /api/ai/chat/sessions/{sessionId}/documents/{fileId}/content`), wraps it as a
   * browser `File`, and pre-seeds the "Add file(s)" step so the drafted-from document
   * rides the wizard's EXISTING upload+link+index pipeline into the new project's
   * container. `undefined` (or no `sessionId`) → nothing fetched; the files step opens
   * empty exactly as before (no regression for direct opens).
   */
  initialFileRefs?: {
    readonly sessionId?: string;
    readonly fileIds: ReadonlyArray<string>;
    readonly fileNames?: ReadonlyArray<string>;
  };
  /**
   * Optional success callback (UAT #1 — the project mirror of CreateMatterWizard's
   * `onComplete`). Invoked with the created project's record id when the wizard reaches
   * its success screen and the user closes/views it — INSTEAD of {@link onClose}. The
   * Assistant surface-launch host wires this to write the committed
   * `SurfaceHandoffResult` so a launched create reads back as committed (P5 honest-ack)
   * rather than "cancelled". When omitted, the success screen falls back to
   * {@link onClose} — behavior is unchanged for every non-launch caller. The CANCEL
   * path always uses {@link onClose}.
   */
  onComplete?: (recordId: string) => void;
  /**
   * Launch-context pre-fill (unified-access-control-r2 task 195): the record the new project is linked to, pre-selected
   * in the Associate-To step — the matter when the wizard is opened from a matter's Projects subgrid (the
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
   * Files the host already holds and saves with the project itself (spaarkeai-mcp-bff-api-r3 task 030, FR-04; set by
   * the Microsoft 365 Copilot record-create widget). Add file(s) lists them as added and read-only, with no drop zone
   * and no remove; the AI pre-fill runs from them by POSTing `{ "hostFileIds": [...] }` (no bytes) to
   * `{bffBaseUrl}/api/workspace/projects/pre-fill` through {@link authenticatedFetch}, which the host answers; Finish
   * uploads nothing and creates no document for them. `initialFileRefs` is then ignored. Omitted — the Add file(s)
   * step, pre-fill and uploads are as before.
   */
  hostStagedFiles?: ReadonlyArray<IHostStagedFile>;
  /**
   * The fetch the Finish's nav-prop discovery (`discoverNavProps`: the `/api/data/v9.0/EntityDefinitions(...)`
   * metadata read) runs through (spaarkeai-mcp-bff-api-r3 task 030, FR-04g), so a host with no Dataverse session
   * answers it and the global fetch is not called. Covers the project create and its account link; the Next Steps
   * follow-ons (work assignment, event) keep their own discovery, so such a host also sets {@link hideNextSteps}.
   * Omitted — the global fetch, as before.
   */
  navPropFetch?: typeof fetch;
}

// ---------------------------------------------------------------------------
// Assistant hand-off file leg (UAT #1): fetched-File → IUploadedFile
// ---------------------------------------------------------------------------

/** Wizard-supported upload types keyed by lowercase extension. */
const HANDOFF_EXT_TO_FILE_TYPE: Readonly<Record<string, UploadedFileType>> = {
  '.pdf': 'pdf',
  '.docx': 'docx',
  '.xlsx': 'xlsx',
};

/**
 * Build an {@link IUploadedFile} from a browser File fetched via the session
 * document-content endpoint. Returns null for an unsupported extension so unsupported
 * session files are skipped rather than injected as invalid entries.
 */
function handoffFileToUploaded(file: File): IUploadedFile | null {
  const dot = file.name.lastIndexOf('.');
  const ext = dot >= 0 ? file.name.slice(dot).toLowerCase() : '';
  const fileType = HANDOFF_EXT_TO_FILE_TYPE[ext];
  if (!fileType) return null;
  return {
    id: `handoff-${file.name}-${file.size}`,
    name: file.name,
    sizeBytes: file.size,
    fileType,
    file,
  };
}

// ---------------------------------------------------------------------------
// CreateProjectWizard
// ---------------------------------------------------------------------------

const CreateProjectWizard: React.FC<ICreateProjectWizardProps> = ({
  open,
  onClose,
  dataService,
  uploadService: _uploadService,
  navigationService,
  emailComposeHandlers,
  embedded,
  uiScale,
  authenticatedFetch: authFetch,
  bffBaseUrl,
  resolveSpeContainerId,
  initialFormValues,
  initialFileRefs,
  onComplete,
  initialAssociation,
  lockAssociation,
  hideNextSteps,
  hostStagedFiles,
  navPropFetch,
}) => {
  // Assistant hand-off pre-seed (UAT #1): merge the drafted values over the empty
  // defaults so the wizard opens PRE-FILLED. Stable per `initialFormValues` identity
  // (the host memoizes it) — degrades to EMPTY_PROJECT_FORM when nothing was seeded.
  const seededFormState = React.useMemo<ICreateProjectFormState>(
    () => ({ ...EMPTY_PROJECT_FORM, ...(initialFormValues ?? {}) }),
    [initialFormValues]
  );

  // ── Entity-specific form state ──────────────────────────────────────────
  const [formValid, setFormValid] = React.useState(false);
  const [formValues, setFormValues] = React.useState<ICreateProjectFormState>(seededFormState);
  const formValuesRef = React.useRef(formValues);
  formValuesRef.current = formValues;

  // -- Assistant hand-off file leg (UAT #1) --
  // Fetch the drafted-from session document(s) from the BFF and pre-seed them into the
  // Add file(s) step (via `config.initialFiles`) so they ride the wizard's own
  // upload+link+index pipeline into the new project's container. Fail-soft: a failed
  // fetch / unsupported type is skipped; nothing carried → the files step is empty
  // exactly as a direct open. Never inline binary through the URL (envelope invariant).
  const [handoffFiles, setHandoffFiles] = React.useState<IUploadedFile[]>([]);
  React.useEffect(() => {
    if (!open) {
      setHandoffFiles([]);
      return;
    }
    const sessionId = initialFileRefs?.sessionId;
    const fileIds = initialFileRefs?.fileIds;
    // mcp-r3 task 030: with host-staged files the hand-off files are not fetched (the Add file(s) step would ignore them).
    if (hostStagedFiles || !sessionId || !fileIds || fileIds.length === 0 || !authFetch || !bffBaseUrl) {
      return;
    }
    const fileNames = initialFileRefs?.fileNames;
    let cancelled = false;
    void (async () => {
      const built: IUploadedFile[] = [];
      for (let i = 0; i < fileIds.length; i++) {
        const fileId = fileIds[i];
        try {
          const res = await authFetch(
            `${bffBaseUrl}/api/ai/chat/sessions/${encodeURIComponent(sessionId)}/documents/${encodeURIComponent(fileId)}/content`
          );
          if (!res.ok) continue;
          const blob = await res.blob();
          const name = fileNames?.[i] ?? `document-${i + 1}`;
          const file = new File([blob], name, { type: blob.type || 'application/octet-stream' });
          const uploaded = handoffFileToUploaded(file);
          if (uploaded) built.push(uploaded);
        } catch {
          // Non-fatal: a fetch failure (expired binary, network) just means that file
          // isn't pre-attached; the user can add it manually.
        }
      }
      if (!cancelled && built.length > 0) setHandoffFiles(built);
    })();
    return () => {
      cancelled = true;
    };
  }, [open, initialFileRefs, authFetch, bffBaseUrl, hostStagedFiles]);

  // Reset form state on open (to the seeded values, not bare empties, so a
  // hand-off-launched wizard re-opens pre-filled).
  React.useEffect(() => {
    if (open) {
      setFormValid(false);
      setFormValues(seededFormState);
    }
  }, [open, seededFormState]);

  // #4272: what the AI pre-fill remembers across Back-then-Next (the info step remounts): the files already applied and
  // the fields the user changed. A new one each time the wizard opens.
  const prefillSessionRef = React.useRef(createAiPrefillSession());
  React.useEffect(() => {
    if (open) prefillSessionRef.current = createAiPrefillSession();
  }, [open]);

  // ── Secure parent (preview only) ────────────────────────────────────────
  // A project under a secure matter is secure too: when the Matter chosen in "Associate To" is secure, the Secure
  // toggle is turned on and locked. A non-secure matter, an account, no association or a failed read leaves it
  // editable; the server still decides the create. Only the latest association's answer is applied.
  const [parentSecure, setParentSecure] = React.useState(false);
  const associationRequestRef = React.useRef(0);
  const handleAssociationChange = React.useCallback(
    (association: AssociationResult | null) => {
      const request = ++associationRequestRef.current;
      setParentSecure(false);
      if (association?.entityType !== 'sprk_matter' || !association.recordId) return;
      void (async () => {
        try {
          const matter = (await dataService.retrieveRecord(
            'sprk_matter',
            association.recordId,
            '?$select=sprk_issecure'
          )) as { sprk_issecure?: unknown } | null;
          if (request === associationRequestRef.current) setParentSecure(matter?.sprk_issecure === true);
          // eslint-disable-next-line no-restricted-syntax -- an unreadable parent leaves the secure toggle editable; this read only presets the UI and the server's mapping-source rule decides on create (task 022)
        } catch {
          // Unknown: leave the toggle editable (the server's rule still applies).
        }
      })();
    },
    [dataService]
  );

  // Task 022 fix round 4: the lock forces Secure on (CreateProjectStep); when a parent change releases it, Secure goes back
  // to the value it had before the lock (off if it was never set). A choice made while unlocked is that value, so it is
  // kept. Held here, not in the step: the step remounts with the wizard's values, and the parent changes on another step.
  const secureBeforeLockRef = React.useRef<boolean | null>(null);
  React.useEffect(() => {
    if (parentSecure) {
      if (secureBeforeLockRef.current === null) secureBeforeLockRef.current = formValuesRef.current.isSecure === true;
      return;
    }
    if (secureBeforeLockRef.current === null) return;
    const restored = secureBeforeLockRef.current;
    secureBeforeLockRef.current = null;
    setFormValues(prev => (prev.isSecure === restored ? prev : { ...prev, isSecure: restored }));
  }, [parentSecure]);

  // ── Search callbacks ────────────────────────────────────────────────────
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
    (query: string) => searchMatterTypesAsLookup(dataService, query),
    [dataService]
  );
  const handleSearchPracticeAreas = React.useCallback(
    (query: string) => searchPracticeAreasAsLookup(dataService, query),
    [dataService]
  );

  // ── WebApi adapter for CreateRecordWizard ─────────────────────────────
  const webApiAdapter = React.useMemo(() => createWebApiFromDataService(dataService), [dataService]);

  // ── Wizard config ───────────────────────────────────────────────────────
  const config: ICreateRecordWizardConfig = React.useMemo(
    () => ({
      title: 'Create New Project',
      entityLabel: 'project',
      filesStepSubtitle:
        'Upload documents to associate with this project. The AI will extract key information to assist with project setup.',
      finishingLabel: formValues.isSecure
        ? 'Creating project and provisioning secure infrastructure\u2026'
        : 'Creating project\u2026',

      // UAT #1: files the Assistant create-flow drafted from, fetched above and
      // pre-seeded into the Add file(s) step so they attach to the new project.
      initialFiles: handoffFiles,
      // mcp-r3 task 027 (FR-16): opt-in; omitted → Next Steps shown as before.
      hideNextSteps,
      // mcp-r3 task 030: opt-in; omitted → the Add file(s) step as before.
      hostStagedFiles,

      // ── Associate To step (step 1) ──────────────────────────────────────
      // Allows the user to optionally link the new project to an Account or
      // Matter before completing the wizard. The step is optional — the user
      // can skip it and still create the project.
      ...(navigationService
        ? {
            associateToStep: {
              entityTypes: [
                { label: 'Account', entityType: 'account' },
                { label: 'Matter', entityType: 'sprk_matter' },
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
        canAdvance: () => formValid,
        renderContent: wizardFiles => (
          <CreateProjectStep
            dataService={dataService}
            onValidChange={setFormValid}
            onFormValues={setFormValues}
            uploadedFiles={wizardFiles}
            hostStagedFiles={hostStagedFiles}
            prefillSession={prefillSessionRef.current}
            initialFormValues={formValues}
            authenticatedFetch={authFetch}
            bffBaseUrl={bffBaseUrl}
            navigationService={navigationService}
            parentSecure={parentSecure}
          />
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
        // Projects don't have a matterTypeId; seed practice area from the project form
        assignWorkPracticeAreaId: formValuesRef.current.practiceAreaId,
        assignWorkPracticeAreaName: formValuesRef.current.practiceAreaName,
      }),

      resolveSpeContainerId,

      // Provide the data service for the "Create Event" follow-on step
      // (used by CreateEventStep for event type lookups).
      eventDataService: dataService,

      buildEmailSubject: (entityName: string) => `New Project: ${entityName}`,
      buildEmailBody: (fields: Record<string, string>) => {
        const typeStr = fields.projectTypeName ? ` ${fields.projectTypeName.toLowerCase()}` : '';
        const areaStr = fields.practiceAreaName ? ` (${fields.practiceAreaName})` : '';
        return (
          `Dear Client,\n\n` +
          `We are pleased to confirm that your${typeStr} project, "${fields.projectName || ''}"${areaStr}, ` +
          `has been created in our legal management system.\n\n` +
          `Our team will be in touch shortly to discuss next steps and any actions required from you.\n\n` +
          `Please do not hesitate to reach out if you have any questions.\n\n` +
          `Kind regards,\n[Your Name]\n[Firm Name]`
        );
      },
      getEntityName: () => formValuesRef.current.projectName,
      getFormFields: () => ({
        projectName: formValuesRef.current.projectName,
        projectTypeName: formValuesRef.current.projectTypeName,
        practiceAreaName: formValuesRef.current.practiceAreaName,
      }),

      onFinish: async (context: IFinishContext): Promise<IWizardSuccessConfig> => {
        const warnings: string[] = [];
        const currentFormValues = formValuesRef.current;
        const mergedFormValues: ICreateProjectFormState = { ...currentFormValues };

        // 1. No BU-derived defaults are resolved (task 022, FR-16, FR-38/FR-40): the project's index and container
        // columns are the server's, and the uploaded files are indexed without naming an index.

        // 2. Create the sprk_project record through the BFF child-records route (task 022, FR-16): only the user's
        // values travel; the server maps (fill-only), owns and numbers the project. The AssociateToStep selection is the
        // explicit mapping source, and a secure request is created secure from creation (task 049 fix round 2). Without
        // authFetch/bffBaseUrl the service refuses the create (it never falls back to Xrm.WebApi).
        const projectService = new ProjectService(dataService, authFetch, bffBaseUrl, navPropFetch);
        const result = await projectService.createProject(
          mergedFormValues,
          undefined,
          context.association,
          parentSecure
        );
        if (!result.success) {
          throw new Error(result.errorMessage ?? 'Failed to create project');
        }

        const projectId = result.projectId!;
        const projectName = result.projectName!;
        warnings.push(...result.warnings);

        // 1a. Provision Secure Project infrastructure when the Secure Project toggle is enabled — FIRST, before any
        //     child record or file (task 150). Since task 022 every secure-requested project is created secure from
        //     creation (task 049 fix round 2: flagged, owned by the Secure Record business unit's named owner team and
        //     shared to the creator in the create itself), so this call does only what is left — normally nothing
        //     (`already_provisioned`, success), else the container the create could not finish. A failure keeps the
        //     hold-back below. No business unit or account is created (BFF task 021).
        let provisioningWarning: string | undefined;
        let provisioningSucceeded = false;
        // Task 133: a failure the SAME caller can finish is rendered with its "Try securing again" action instead of
        // as a warning, because the success screen is static and the action needs state.
        let retryableProvisioning: IProvisionProjectResult | undefined;
        if (mergedFormValues.isSecure && authFetch && bffBaseUrl) {
          const provisionResult = await provisionSecureProject(
            {
              projectId,
              // Only a fallback for the SPE container's display name; it no longer names anything
              // in Dataverse.
              projectRef: projectName,
              // The wizard collects no colleagues, so no `sharePrincipalIds` are sent. The creator
              // is shared to regardless — the server takes their identity from the token, not from
              // this request. Colleagues are added afterwards through Manage Access (FR-29).
            },
            authFetch,
            bffBaseUrl,
            undefined,
            // Task 049 fix round 2: after a project created secure from creation, this call only does what is left.
            { securedAtCreate: result.securedAtCreate === true }
          );

          provisioningSucceeded = provisionResult.success;
          // Round 29: per-person warnings (named colleagues the server did not share to). The wizard names none today,
          // so none arrive; a host that does shows them with its other warnings.
          if (provisionResult.warnings && provisionResult.warnings.length > 0)
            warnings.push(...provisionResult.warnings);

          if (!provisionResult.success) {
            // Non-fatal for the WIZARD — the project record exists either way. What the failure left
            // behind depends on where it stopped (task 133): before any change, undone, secured without
            // storage, or — only on a double failure — needing an administrator. `errorMessage` is
            // authored copy classified from the endpoint's `reasonCode` (task 068) and describes that
            // state; the server's raw ProblemDetails detail never reaches it.
            if (provisionResult.retryable) {
              retryableProvisioning = provisionResult;
            } else {
              provisioningWarning = provisionResult.errorMessage;
            }
          }
        }
        // Task 022: "secure requested but no BFF to ask" cannot reach this point — `ProjectService.createProject` refuses
        // the create without `authFetch`/`bffBaseUrl` (no Xrm.WebApi fallback), so the condition above only narrows types.
        // Were it ever reached, `provisioningSucceeded` stays false: the hold-back below holds and the title is not
        // "Secure Project created!".

        // Task 150 — THE ORDERING TRAP. The client no longer writes sprk_issecure, so a secure-requested project whose
        // provisioning stopped BEFORE the server marked it secure is an ordinary record: an upload or a child created
        // now would land in the shared business-unit container (or, for an email, the shared archive), and SPE cannot
        // take that back. So when secure was requested and provisioning did not succeed, NOTHING is added to the
        // project — no file, no work assignment, no event, no email. What was skipped is said in `skippedForSecure`.
        const secureBlocked = mergedFormValues.isSecure && !provisioningSucceeded;
        const skippedForSecure: string[] = [];

        // 1b. Create Work Assignment (sprk_workassignment) linked to this project
        // Delegates to the shared WorkAssignmentService, which performs nav-prop
        // discovery and applies the Polymorphic Resolver pattern (ADR-024).
        // Hardcoded relationship-style names would otherwise fail with
        // "undeclared property" errors.
        const wantsWorkAssignment =
          context.selectedActions.includes('assign-counsel') && !!context.followOn.assignWorkName.trim();
        if (secureBlocked && wantsWorkAssignment) skippedForSecure.push('the work assignment');
        // Task 028: the work assignment is created by the BFF through the injected authenticatedFetch. Without it the create is
        // not run (never sent unauthenticated through the global fetch); the person is told, as for any other refusal.
        if (!secureBlocked && wantsWorkAssignment && (!authFetch || !bffBaseUrl)) {
          warnings.push(
            'Work assignment could not be created (this screen is not connected to the Spaarke service). ' +
              'You can create it manually from the project record.'
          );
        }
        if (!secureBlocked && wantsWorkAssignment && authFetch && bffBaseUrl) {
          try {
            const waForm: ICreateWorkAssignmentFormState = {
              recordType: 'project',
              recordId: projectId,
              recordName: projectName,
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
            // authFetch / bffBaseUrl carry the work assignment's create: it POSTs to the BFF
            // (/api/v1/child-records/sprk_workassignment). They are also used for SPE file upload,
            // which we never trigger here (empty uploadedFiles array).
            const waService = new WorkAssignmentService(dataService, authFetch, bffBaseUrl);
            const waResult = await waService.createWorkAssignment(waForm, [], [], waAssignWork);
            if (waResult.status === 'error') {
              warnings.push(
                `Work assignment could not be created (${waResult.errorMessage ?? 'Unknown error'}). ` +
                  'You can create it manually from the project record.'
              );
            } else {
              console.info('[CreateProjectWizard] Work assignment created and linked to project:', projectId);
              if (waResult.warnings.length > 0) warnings.push(...waResult.warnings);
            }
          } catch (err) {
            const message = err instanceof Error ? err.message : 'Unknown error';
            warnings.push(
              `Work assignment could not be created (${message}). ` +
                'You can create it manually from the project record.'
            );
          }
        }

        // 1b-ii. Create Event (sprk_event) linked to this project
        const wantsEvent =
          context.selectedActions.includes('create-event') && !!context.followOn.createEventName.trim();
        if (secureBlocked && wantsEvent) skippedForSecure.push('the event');
        if (!secureBlocked && wantsEvent) {
          try {
            // Task 020: authFetch/bffBaseUrl also drive the Field Mapping
            // Framework engine for this follow-on Event create (Project ->
            // Event pair) — see the primary createEvent wiring in
            // CreateEventWizard.tsx for the full rationale.
            const eventService = new EventService(dataService, authFetch, bffBaseUrl);
            const eventFormValues = {
              eventName: context.followOn.createEventName.trim(),
              eventTypeId: context.followOn.createEventTypeId,
              eventTypeName: context.followOn.createEventTypeName,
              dueDate: context.followOn.createEventDueDate,
              priority: context.followOn.createEventPriority,
              description: context.followOn.createEventDescription,
              regardingRecordId: projectId,
              regardingRecordName: projectName,
              assignedToId: context.followOn.createEventAssignedToId,
              assignedToName: context.followOn.createEventAssignedToName,
            };
            const eventResult = await eventService.createEvent(eventFormValues, 'sprk_project');
            if (eventResult.warnings.length > 0) warnings.push(...eventResult.warnings);
            if (eventResult.success) {
              console.info('[CreateProjectWizard] Event created and linked to project:', projectId);
            } else {
              warnings.push(
                `Event could not be created (${eventResult.errorMessage ?? 'unknown error'}). ` +
                  'You can create it manually from the project record.'
              );
            }
          } catch (err) {
            const message = err instanceof Error ? err.message : 'Unknown error';
            warnings.push(
              `Event could not be created (${message}). ` + 'You can create it manually from the project record.'
            );
          }
        }

        // 1c. Wire association from AssociateToStep (if the user made a selection)
        // Task 195: a project the server found already filed under another matter is said on the result screen (a note,
        // not a warning: nothing failed, the project stays where it is).
        let filingNote: string | undefined;
        const association = context.association;
        if (association?.recordId) {
          try {
            if (association.entityType === 'sprk_matter') {
              // N:N via sprk_Project_Matter_nn intersect — an association; it confers nothing. Task 028 (FR-16): written by the
              // BFF as the caller, through the injected authenticatedFetch — never a Dataverse request from the browser.
              await linkProjectToMatter(authFetch, bffBaseUrl, projectId, association.recordId);
              // Task 195 (#2352): then file the project under the matter — its regarding pair, its one filing root,
              // which the BFF writes. A refusal is its own warning: the link above stands, the filing did not happen.
              // A secure-requested project whose securing did not finish is not filed (like the other adds above):
              // it is said in the held-back warning.
              if (secureBlocked) {
                skippedForSecure.push('filing it under the matter');
              } else {
                try {
                  // A new project is not filed: never a move. Should the server find it filed elsewhere, it leaves it.
                  const filed = await fileProjectUnderMatter(
                    authFetch,
                    bffBaseUrl,
                    dataService,
                    projectId,
                    association.recordId
                  );
                  if (filed === 'already-filed') {
                    filingNote =
                      `The project is linked to "${association.recordName}". It is already filed under another ` +
                      'matter, so it stays filed there; it was not moved.';
                  }
                } catch (fileErr) {
                  const fileMessage = fileErr instanceof Error ? fileErr.message : String(fileErr);
                  warnings.push(
                    `The project is linked to "${association.recordName}", but it could not be filed under that ` +
                      `matter: ${fileMessage} — Its access does not follow the matter until it is filed.`
                  );
                }
              }
            } else if (association.entityType === 'account') {
              // N:1 account lookup on the project record
              await associateProjectWithAccount(dataService, projectId, association.recordId, navPropFetch);
            }
          } catch (err) {
            const message = err instanceof Error ? err.message : String(err);
            // #4588: with no link the matter filing above never ran. A secure-requested project says so in the
            // held-back warning; otherwise it is said here.
            let notFiled = '';
            if (association.entityType === 'sprk_matter') {
              if (secureBlocked) {
                skippedForSecure.push('filing it under the matter');
              } else {
                notFiled =
                  ' The project is also not filed under this matter. ' +
                  'Its access does not follow the matter until it is filed.';
              }
            }
            warnings.push(
              `Association with "${association.recordName}" could not be created: ${message} — ` +
                'You can link the record manually from the project form.' +
                notFiled
            );
          }
        }

        // 1e. No client access sync (task 022). The "Assigned *" pass is the server's, run by the create itself: on a
        //     secure-from-creation project it runs once the record is secured, so the Assigned-To rule sees the secure
        //     flag and suggests its people in Manage Access (task 142, owner A3); when the create could not finish the
        //     securing, the assigned-access reconciliation job runs it (task 049 fix round 1). The client's
        //     `/assigned-access/sync` call that stood here only repeated that pass.

        // 2 and 3 overlapped (bff-performance-r1 FR-03, task 033): the files' chains (upload → document → attach per
        // file) and the email start together, here, once the project is created, secured and filed — the email is filed
        // under the project, so it does not go out ahead of those steps. An email that attaches wizard files waits for
        // their documents; one without them does not. Warnings keep their old order (files, then email).
        //
        // #3897: the document created for each wizard file, by the file's id, for the Finish email's attachments. Stays
        // empty when the files were held back (secure-blocked), and the held-back email is not sent either.
        if (secureBlocked && context.uploadedFiles.length > 0) skippedForSecure.push('the files you attached');
        const filesStep = (async (): Promise<{
          warnings: string[];
          documentIdByFileId: Record<string, string>;
          documentProfile: Promise<void>;
        }> => {
          const stepWarnings: string[] = [];
          let documentIdByFileId: Record<string, string> = {};
          let documentProfile: Promise<void> = Promise.resolve();
          if (!secureBlocked && context.uploadedFiles.length > 0 && authFetch && bffBaseUrl) {
            // Task 076: keyed on the PROJECT. This is the site finding F-9 named — the wizard uploaded into the
            // container resolved when it OPENED, so a project that had just been provisioned a secure container of its
            // own (step 1d above) still had its files written to the shared business-unit container. Resolving
            // server-side from `projectId` closes that window: provisioning has already run by the time we get here.
            try {
              const entityService = new EntityCreationService(webApiAdapter, authFetch, bffBaseUrl);
              const filed = await entityService.uploadAndCreateDocuments(
                { entityLogicalName: 'sprk_project', recordId: projectId },
                context.uploadedFiles,
                {
                  parentEntityName: 'sprk_projects',
                  parentEntityId: projectId,
                  navigationProperty: 'sprk_Project',
                  // No `containerId` — `sprk_graphdriveid` comes from the server's upload response, which for a secure
                  // project is its OWN container, not the shared BU one.
                  options: { parentRecordName: projectName },
                }
              );
              documentProfile = filed.documentProfile;

              for (const err of filed.upload.errors) {
                stepWarnings.push(`File upload failed for "${err.fileName}": ${err.error}`);
              }
              if (filed.upload.uploadedFiles.length > 0) {
                stepWarnings.push(...filed.documents.warnings);
                documentIdByFileId = filed.documents.documentIdByClientFileId ?? {};
              }
              // No indexing call here (bff-performance-r1, FR-02): the server queues indexing when the file is attached.
            } catch (err) {
              const message = err instanceof Error ? err.message : 'File processing failed';
              stepWarnings.push(`File pipeline error: ${message}`);
            }
          } else if (!secureBlocked && context.uploadedFiles.length > 0 && !context.speContainerId) {
            stepWarnings.push('SPE container not configured — files were not uploaded to SharePoint Embedded.');
          }
          return { warnings: stepWarnings, documentIdByFileId, documentProfile };
        })();

        // 3. Send email (if selected) — the sent message is recorded against the project, so it is held back too.
        const wantsEmail = context.selectedActions.includes('send-email') && context.followOn.email.to.length > 0;
        if (secureBlocked && wantsEmail) skippedForSecure.push('the email');
        const emailStep = (async (): Promise<string[]> => {
          const stepWarnings: string[] = [];
          if (!secureBlocked && wantsEmail && authFetch && bffBaseUrl) {
            // Task 182 (D-219): the composer's request path (From, To, Cc, Bcc, attachments), filed under the project.
            // #3897: attach the wizard files the user kept in the email step, as the documents created from them.
            const documentIdByFileId = emailAttachesWizardFiles(context.followOn.email, context.uploadedFiles)
              ? (await filesStep).documentIdByFileId
              : {};
            const withFiles = attachWizardFilesToEmail(
              context.followOn.email,
              context.uploadedFiles,
              documentIdByFileId
            );
            if (withFiles.warning) stepWarnings.push(withFiles.warning);
            const emailResult = await sendComposedEmail(withFiles.email, {
              associations: [{ entityType: 'sprk_project', entityId: projectId, entityName: projectName }],
              authenticatedFetch: authFetch,
              bffBaseUrl,
              onResolveShareLink: emailComposeHandlers?.onResolveShareLink,
            });
            if (!emailResult.success && emailResult.warning) stepWarnings.push(emailResult.warning);
          } else if (!secureBlocked && wantsEmail) {
            stepWarnings.push(EMAIL_NOT_SENT_NO_SERVER);
          }
          return stepWarnings;
        })();

        // Both settle before either result is read, so no request is left running behind the result screen.
        await Promise.allSettled([filesStep, emailStep]);
        const filesOutcome = await filesStep;
        warnings.push(...filesOutcome.warnings);
        warnings.push(...(await emailStep));
        // The Document Profile requests went out when the last document existed; the Finish ends after them.
        await filesOutcome.documentProfile;

        // Surface a provisioning refusal as the designed state the service classified, VERBATIM.
        //
        // The old copy appended "the Business Unit, SPE container, and External Access Account may
        // need to be provisioned manually" to every failure. Two of those three things are no longer
        // created by anything (BFF task 021), and the sentence was appended even to refusals where
        // nothing whatsoever had been attempted. `errorMessage` already says what happened and what
        // to do about it, per failure kind — anything added here would contradict it.
        if (provisioningWarning) {
          warnings.push(provisioningWarning);
        }

        // Task 150: what was held back because securing did not finish (nothing reached shared storage).
        const heldBack = describeHeldBackForSecure(skippedForSecure);
        if (heldBack) {
          warnings.push(heldBack);
        }

        const hasWarnings = warnings.length > 0;

        // UAT #1 (honest-ack): on SUCCESS a real record exists, so route the close
        // through `onComplete(projectId)` when the host supplied it (the launch host
        // writes the committed SurfaceHandoffResult); otherwise fall back to plain
        // `onClose` (unchanged for non-launch callers). CANCEL always uses `onClose`.
        const finishSuccess = () => completeOrClose(projectId, onClose, onComplete);

        const viewProject = () => {
          if (navigationService) {
            navigationService.openRecord('sprk_project', projectId);
          }
          finishSuccess();
        };

        return {
          icon: <CheckmarkCircleFilled fontSize={64} style={{ color: tokens.colorPaletteGreenForeground1 }} />,
          // The secure title is keyed on `provisioningSucceeded`, not on the toggle. The toggle only
          // says what was ASKED for; calling the result a "Secure Project" when provisioning was
          // refused would announce a designation the record does not have — and the refusal path is
          // the normal one in an environment that has no secure topology yet.
          title: hasWarnings
            ? 'Project created with warnings'
            : provisioningSucceeded
              ? 'Secure Project created!'
              : 'Project created!',
          body: (
            <>
              <Text size={300} style={{ color: tokens.colorNeutralForeground2 }}>
                <span style={{ color: tokens.colorBrandForeground1, fontWeight: 600 }}>
                  &ldquo;{projectName}&rdquo;
                </span>{' '}
                has been created
                {hasWarnings
                  ? ', though some operations could not complete. See details below.'
                  : provisioningSucceeded
                    ? ' with its own document container, and is shared with you. Anyone else who needs it has to be added explicitly.'
                    : retryableProvisioning
                      ? '.'
                      : ' and is ready to use.'}
              </Text>
              {filingNote && (
                <Text block size={300} style={{ color: tokens.colorNeutralForeground2 }}>
                  {filingNote}
                </Text>
              )}
              {retryableProvisioning && authFetch && bffBaseUrl && (
                <SecureProvisioningOutcome
                  projectId={projectId}
                  projectRef={projectName}
                  initialResult={retryableProvisioning}
                  authenticatedFetch={authFetch}
                  bffBaseUrl={bffBaseUrl}
                />
              )}
            </>
          ),
          actions: (
            <>
              <Button appearance="primary" onClick={viewProject} aria-label={`View project: ${projectName}`}>
                View Project
              </Button>
              <Button appearance="secondary" onClick={finishSuccess}>
                Close
              </Button>
            </>
          ),
          warnings,
        };
      },
    }),
    [
      formValid,
      formValues,
      dataService,
      handleSearchContacts,
      handleSearchOrganizations,
      handleSearchUsers,
      handleSearchMatterTypes,
      handleSearchPracticeAreas,
      onClose,
      onComplete,
      authFetch,
      bffBaseUrl,
      navigationService,
      emailComposeHandlers,
      resolveSpeContainerId,
      webApiAdapter,
      handoffFiles,
      initialAssociation,
      lockAssociation,
      hideNextSteps,
      hostStagedFiles,
      navPropFetch,
      handleAssociationChange,
      parentSecure,
    ]
  );

  // ── Render ──────────────────────────────────────────────────────────────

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

export default CreateProjectWizard;
export { CreateProjectWizard };
