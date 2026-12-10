/**
 * CreateEventWizard.tsx
 * Thin wrapper around CreateRecordWizard for "Create New Event".
 *
 * Provides only:
 *   - Entity-specific form step (CreateEventStep)
 *   - Finish handler (EventService.createEvent + EntityCreationService for email)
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
 * optimization (same pattern as CreateProjectWizard).
 *
 * @see IDataService — high-level data access abstraction
 * @see INavigationService — navigation abstraction
 */
import * as React from 'react';
import { Button, Text, tokens } from '@fluentui/react-components';
import { CheckmarkCircleFilled } from '@fluentui/react-icons';

import {
  CreateRecordWizard,
  type ICreateRecordWizardConfig,
  type IFinishContext,
  type IAssociateToStepConfig,
  type AssociationResult,
} from '../CreateRecordWizard';
import { useHandoffFileLeg, type HandoffFileRefs } from '../CreateRecordWizard/useHandoffFileLeg';
import { EVENT_REGARDING_TARGETS } from '../AssociateToStep/types';

import type { IWizardSuccessConfig } from '../Wizard/wizardShellTypes';

import { CreateEventStep } from './CreateEventStep';
import { EventService } from './eventService';
import { EMPTY_EVENT_FORM } from './formTypes';
import type { ICreateEventFormState } from './formTypes';

import { EntityCreationService } from '../../services/EntityCreationService';
import type { IUploadedFile } from '../FileUpload/fileUploadTypes';
import type { IDataService, INavigationService } from '../../types/serviceInterfaces';
import {
  searchContactsAsLookup,
  searchOrganizationsAsLookup,
  searchUsersAsLookup,
  searchMatterTypes,
  searchPracticeAreas,
} from '../CreateWorkAssignmentWizard/workAssignmentService';
import { completeOrClose } from '../../services/surfaceHandoff/readHandoff';
import {
  EMAIL_NOT_SENT_NO_SERVER,
  attachWizardFilesToEmail,
  emailAttachesWizardFiles,
  sendComposedEmail,
} from '../EmailComposer/composeOnlySend';
import type { IEmailComposeHandlers } from '../EmailComposer/composeOnlySend';
import { createWebApiFromDataService } from '../../utils/adapters/dataServiceWebApiAdapter';

// ---------------------------------------------------------------------------
// Pure helpers (exported for unit testing — see __tests__/CreateEventWizard.associateToStep.test.ts)
// ---------------------------------------------------------------------------

/**
 * The navigation property of `sprk_document`'s lookup to the event a file was uploaded for: column `sprk_relatedevent`,
 * navigation property `sprk_RelatedEvent` (live metadata; `Spaarke.Dataverse.DocumentLinkFields`). There is NO
 * `sprk_event` column on `sprk_document` — the old `sprk_Event@odata.bind` failed every event-filed document save
 * (unified-access-control-r2 round 34 item 6; fixed by task 147 r1c, which moved this writer onto the BFF).
 */
export const EVENT_DOCUMENT_NAV_PROP = 'sprk_RelatedEvent';

/**
 * Uploads the wizard's files for a new event and creates each one's `sprk_document` row, filed under the event through
 * {@link EVENT_DOCUMENT_NAV_PROP}: one chain per file (upload → document → attach), several at once
 * ({@link EntityCreationService.uploadAndCreateDocuments}, bff-performance-r1 FR-03). The rows are created through the
 * BFF (`POST /api/v1/child-records/sprk_document`, task 147); a refusal is a per-file warning.
 */
export function uploadEventDocuments(
  entityService: Pick<EntityCreationService, 'uploadAndCreateDocuments'>,
  eventId: string,
  eventName: string,
  files: IUploadedFile[]
): ReturnType<EntityCreationService['uploadAndCreateDocuments']> {
  return entityService.uploadAndCreateDocuments({ entityLogicalName: 'sprk_event', recordId: eventId }, files, {
    parentEntityName: 'sprk_events',
    parentEntityId: eventId,
    navigationProperty: EVENT_DOCUMENT_NAV_PROP,
    // No `containerId` — `sprk_graphdriveid` comes from the server's upload response.
    options: { parentRecordName: eventName },
  });
}

/**
 * Determines the `associateToStep` config for CreateEventWizard.
 *
 * Gated MORE PRECISELY than `TodoWizardDialog`'s equivalent (which enables
 * purely on `navigationService` presence): `CreateEventWizard` is consumed by
 * BOTH the locked Visual Host launch (task 012 `initialAssociation`/
 * `lockAssociation=true` seed) AND the pre-existing standalone Code Page
 * (`src/solutions/CreateEventWizard/src/main.tsx`), which already passes a
 * `navigationService` but neither `initialAssociation` nor `lockAssociation`.
 *
 * Gating purely on `navigationService` would suddenly surface an unlocked,
 * un-seeded Associate-To step on that Code Page — a UX regression to an
 * already-shipped surface (task 015 step 7 finding). Requiring an explicit
 * signal (`initialAssociation` supplied OR `lockAssociation === true`)
 * preserves that surface's existing behavior (no Associate-To step at all)
 * while enabling the Visual Host locked-launch path this task targets.
 *
 * `showAssociateToStep` (spaarkeai-assistant-enhancements-r1 task 014 /
 * FR-A5) adds a THIRD, purely additive gate: a caller that wants the
 * unlocked association picker WITHOUT pre-seeding a value (e.g. the
 * Assistant's create-task launch, before task 013's smart pre-seed wires an
 * `initialAssociation`) can opt in explicitly. Defaults to `false`/undefined,
 * so every existing caller (Visual Host locked launch, standalone Code Page)
 * is unaffected — this is an extension of the existing gate, not a fork.
 * `entityTypes` is `EVENT_REGARDING_TARGETS`, which already covers
 * matter/project/invoice (plus account/contact/work-assignment/analysis/
 * budget/organization) — no new entity-type catalog is introduced.
 */
export function resolveEventAssociateToStepConfig(
  navigationService: INavigationService | undefined,
  initialAssociation: AssociationResult | undefined,
  lockAssociation: boolean | undefined,
  showAssociateToStep?: boolean
): IAssociateToStepConfig | undefined {
  if (!navigationService) return undefined;
  if (initialAssociation === undefined && !lockAssociation && !showAssociateToStep) return undefined;

  return {
    entityTypes: EVENT_REGARDING_TARGETS.slice(),
    navigationService,
    initialAssociation,
    lockAssociation,
  };
}

/**
 * Copies the wizard's selected/seeded regarding association
 * (`IFinishContext.association`) onto the form fields `EventService.createEvent`
 * expects (`regardingRecordId`/`regardingRecordName` — read off `formValues`
 * per its JSDoc contract; the entity type is passed as a separate argument).
 *
 * When no association is present (AssociateToStep hidden, or the user
 * skipped it), `formValues` passes through unchanged — behaviorally identical
 * to the pre-task-015 create path (no regarding parent).
 */
export function mergeEventRegardingFromAssociation(
  formValues: ICreateEventFormState,
  association: AssociationResult | null
): ICreateEventFormState {
  if (!association) return formValues;
  return {
    ...formValues,
    regardingRecordId: association.recordId,
    regardingRecordName: association.recordName,
  };
}

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface ICreateEventWizardProps {
  /** Whether the wizard dialog is open. */
  open: boolean;
  /** Called when the wizard is closed/cancelled. */
  onClose: () => void;
  /** IDataService for Dataverse entity operations. */
  dataService: IDataService;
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
   * Optional pre-filled regarding association (visual-host-create-button-r1
   * task 012/015). When supplied, the AssociateToStep starts pre-selected with
   * this record — the user may still change it or clear it before advancing,
   * UNLESS `lockAssociation` is also `true` (see below).
   */
  initialAssociation?: AssociationResult;
  /**
   * When `true`, the Associate-To step is hidden entirely and
   * `initialAssociation` flows straight through to `onFinish` (via
   * `context.association`) without ever showing the picker — used when the
   * parent record is unambiguous, e.g. a wizard launched from a Visual Host
   * visual (design §5.5, task 012's VisualHostRoot seed).
   *
   * Defaults to `false`. See `resolveEventAssociateToStepConfig` for the full
   * gating rule (also requires `navigationService` and either this flag or
   * `initialAssociation` to be present) — this keeps the pre-existing Code
   * Page entry point (`src/solutions/CreateEventWizard/src/main.tsx`, which
   * passes `navigationService` but neither of these two props) unchanged.
   */
  lockAssociation?: boolean;
  /**
   * When `true`, surfaces the unlocked Associate-To step (matter/project/
   * invoice/… per `EVENT_REGARDING_TARGETS`, or none) even when no
   * `initialAssociation`/`lockAssociation` is supplied. Added
   * spaarkeai-assistant-enhancements-r1 task 014 / FR-A5 for the Assistant's
   * create-task launch — see `resolveEventAssociateToStepConfig` doc comment
   * for the full gating rule. Defaults to `false`; every existing caller is
   * unaffected.
   */
  showAssociateToStep?: boolean;
  /**
   * Assistant hand-off pre-seed (spaarkeai-assistant-enhancements-r1 task 013).
   * When launched from the Assistant's `create-task` `surface_launch` flow (task
   * 012 `launchSurface`), the solution `main.tsx` maps the hand-off seed
   * (`useWizardPageBootstrap.handoffSeed` -> `mapEventHandoffSeed`) into these initial
   * form values so the wizard opens PRE-FILLED with the drafted event name /
   * description (and any high-confidence resolved event-type). Merged over
   * {@link EMPTY_EVENT_FORM}; omitted keys keep their empty default. `undefined` when
   * opened directly — the wizard then opens empty exactly as before.
   */
  initialFormValues?: Partial<ICreateEventFormState>;
  /**
   * Optional success callback (spaarkeai-assistant-enhancements-r1 D-013-04).
   * Invoked with the created event's record id when the wizard reaches its
   * success screen and the user closes/views it — INSTEAD of {@link onClose}.
   * The Assistant surface-launch host (`useWizardPageBootstrap.completeHandoff`)
   * wires this to write the committed `SurfaceHandoffResult` so a launched
   * `create-task` reads back as committed (P5 honest-ack) rather than
   * "cancelled" (which the orchestrator infers from the absence of a result).
   *
   * When omitted, the success screen falls back to {@link onClose} — behavior
   * is unchanged for every non-launch caller. The CANCEL path always uses
   * {@link onClose} (no result write → cancellation is inferred).
   */
  onComplete?: (recordId: string) => void;
  /**
   * Assistant hand-off FILE references (UAT R5-7 — the create-flow file leg for events).
   * When launched from the Assistant "create an event from this file" flow, the solution
   * `main.tsx` passes the hand-off seed's `{ sessionId, fileIds, fileNames }` here. The wizard
   * fetches each file's binary from the BFF and pre-seeds the "Upload documents" step so the
   * drafted-from document rides the wizard's existing upload+link+index pipeline onto the new
   * event. `undefined`/no sessionId → nothing fetched; the files step opens empty as before.
   */
  initialFileRefs?: HandoffFileRefs;
}

// ---------------------------------------------------------------------------
// CreateEventWizard
// ---------------------------------------------------------------------------

const CreateEventWizard: React.FC<ICreateEventWizardProps> = ({
  open,
  onClose,
  dataService,
  navigationService,
  emailComposeHandlers,
  embedded,
  uiScale,
  authenticatedFetch: authFetch,
  bffBaseUrl,
  resolveSpeContainerId,
  initialAssociation,
  lockAssociation,
  showAssociateToStep,
  initialFormValues,
  onComplete,
  initialFileRefs,
}) => {
  // Assistant hand-off pre-seed (task 013): merge drafted values over the empty
  // defaults so the wizard opens PRE-FILLED. Stable per `initialFormValues` identity.
  const seededFormState = React.useMemo<ICreateEventFormState>(
    () => ({ ...EMPTY_EVENT_FORM, ...(initialFormValues ?? {}) }),
    [initialFormValues]
  );

  // -- Entity-specific form state --------------------------------------------
  const [formValid, setFormValid] = React.useState(false);
  const [formValues, setFormValues] = React.useState<ICreateEventFormState>(seededFormState);
  const formValuesRef = React.useRef(formValues);
  formValuesRef.current = formValues;

  // Reset form state on open (to the seeded values, not bare empties, so a
  // hand-off-launched wizard re-opens pre-filled).
  React.useEffect(() => {
    if (open) {
      setFormValid(false);
      setFormValues(seededFormState);
    }
  }, [open, seededFormState]);

  // -- Search callbacks ------------------------------------------------------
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

  // -- WebApi adapter for CreateRecordWizard ---------------------------------
  const webApiAdapter = React.useMemo(() => createWebApiFromDataService(dataService), [dataService]);

  // -- Assistant hand-off file leg (R5-7) ------------------------------------
  // Fetch the drafted-from session document(s) and pre-seed them into the Upload step so they
  // attach to the new event (parity with CreateMatterWizard). Empty for direct opens.
  const handoffFiles = useHandoffFileLeg(open, initialFileRefs, authFetch ?? fetch, bffBaseUrl ?? '');

  // -- Wizard config ---------------------------------------------------------
  const config: ICreateRecordWizardConfig = React.useMemo(
    () => ({
      title: 'Create New Event',
      entityLabel: 'event',
      filesStepSubtitle: 'Upload documents to associate with this event, or click Next to skip.',
      finishingLabel: 'Creating event\u2026',
      // R5-7: files the Assistant create-flow drafted from, fetched above and pre-seeded into
      // the Upload step so they attach to the new event.
      initialFiles: handoffFiles,

      // visual-host-create-button-r1 task 015 -- see resolveEventAssociateToStepConfig
      // doc comment for the gating rationale (precise gate vs. TodoWizardDialog's
      // navigationService-only gate, to avoid a Code Page regression).
      associateToStep: resolveEventAssociateToStepConfig(
        navigationService,
        initialAssociation,
        lockAssociation,
        showAssociateToStep
      ),

      infoStep: {
        id: 'create-record',
        label: 'Event Details',
        canAdvance: () => formValid,
        renderContent: _wizardFiles => (
          <CreateEventStep
            dataService={dataService}
            navigationService={navigationService}
            onValidChange={setFormValid}
            onFormValues={setFormValues}
            initialFormValues={formValues}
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

      resolveSpeContainerId,

      buildEmailSubject: (entityName: string) => `New Event: ${entityName}`,
      buildEmailBody: (fields: Record<string, string>) =>
        `Dear Colleague,\n\nA new event, "${fields.eventName || ''}", has been created.\n\n` +
        `Please review and take any necessary action.\n\n` +
        `Kind regards,\n[Your Name]`,
      getEntityName: () => formValuesRef.current.eventName,
      getFormFields: () => ({
        eventName: formValuesRef.current.eventName,
        eventTypeName: formValuesRef.current.eventTypeName,
      }),

      onFinish: async (context: IFinishContext): Promise<IWizardSuccessConfig> => {
        // visual-host-create-button-r1 task 015: copy the AssociateToStep's
        // selected/seeded regarding association (context.association -- null
        // when the step is absent/skipped) onto the fields EventService.createEvent
        // reads off formValues, then pass the entity type as the separate
        // regardingEntityName argument (ADR-024 applyResolverFields contract).
        const currentFormValues = mergeEventRegardingFromAssociation(formValuesRef.current, context.association);

        // Task 023 (spec FR-16): authFetch/bffBaseUrl are how EventService reaches the BFF child-records route; the
        // create goes there (never Xrm.WebApi) and the server maps fields fill-only from the regarding association,
        // which EventService names as the mapping source. A host that omits either cannot create (fails closed).
        const eventService = new EventService(dataService, authFetch, bffBaseUrl);
        const result = await eventService.createEvent(currentFormValues, context.association?.entityType);
        if (!result.success) {
          throw new Error(result.errorMessage ?? 'Failed to create event');
        }

        const eventId = result.eventId!;
        const eventName = result.eventName!;
        const warnings: string[] = [...result.warnings];

        // Files and email overlapped (bff-performance-r1 FR-03, task 033): once the event exists, the files' chains
        // (upload → document → attach per file) and the email start together. An email that attaches wizard files waits
        // for their documents; one without them does not. Warnings keep their old order (files, then email).
        //
        // Task 076: keyed on the EVENT. `sprk_event` was added to
        // `EntityAccessFilter.EntitySetByType` by item 7 (`f85796f70`) with its `sprk_document`
        // lookup column verified present, so the record-keyed route resolves for this type.
        // #3897: the document created for each wizard file, by the file's id, for the Finish email's attachments.
        const filesStep = (async (): Promise<{
          warnings: string[];
          documentIdByFileId: Record<string, string>;
          documentProfile: Promise<void>;
        }> => {
          const stepWarnings: string[] = [];
          let documentIdByFileId: Record<string, string> = {};
          let documentProfile: Promise<void> = Promise.resolve();
          if (context.uploadedFiles.length > 0 && authFetch && bffBaseUrl) {
            try {
              const entityService = new EntityCreationService(webApiAdapter, authFetch, bffBaseUrl);
              // UAC-r2 task 147 r1c (round 34 item 6): filed through `sprk_RelatedEvent` — `sprk_document` has NO
              // `sprk_event` column; the old `sprk_Event` bind failed every event-filed document save.
              const filed = await uploadEventDocuments(entityService, eventId, eventName, context.uploadedFiles);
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
          } else if (context.uploadedFiles.length > 0 && !context.speContainerId) {
            stepWarnings.push('SPE container not configured — files were not uploaded to SharePoint Embedded.');
          }
          return { warnings: stepWarnings, documentIdByFileId, documentProfile };
        })();

        // Send email (if selected)
        const emailStep = (async (): Promise<string[]> => {
          const stepWarnings: string[] = [];
          if (
            context.selectedActions.includes('send-email') &&
            context.followOn.email.to.length > 0 &&
            authFetch &&
            bffBaseUrl
          ) {
            // Task 182 (D-219): the composer's request path (From, To, Cc, Bcc, attachments), filed under the event.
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
              associations: [{ entityType: 'sprk_event', entityId: eventId, entityName: eventName }],
              authenticatedFetch: authFetch,
              bffBaseUrl,
              onResolveShareLink: emailComposeHandlers?.onResolveShareLink,
            });
            if (!emailResult.success && emailResult.warning) stepWarnings.push(emailResult.warning);
          } else if (context.selectedActions.includes('send-email') && context.followOn.email.to.length > 0) {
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

        const hasWarnings = warnings.length > 0;

        // D-013-04: on the SUCCESS path a real record exists, so route the close
        // through `onComplete(eventId)` (honest-ack) when the host supplied it;
        // otherwise fall back to the plain `onClose` (unchanged for non-launch
        // callers). The CANCEL path elsewhere still uses bare `onClose`.
        const finishSuccess = () => completeOrClose(eventId, onClose, onComplete);

        const viewEvent = () => {
          if (navigationService) {
            navigationService.openRecord('sprk_event', eventId);
          }
          finishSuccess();
        };

        return {
          icon: <CheckmarkCircleFilled fontSize={64} style={{ color: tokens.colorPaletteGreenForeground1 }} />,
          title: hasWarnings ? 'Event created with warnings' : 'Event created!',
          body: (
            <Text size={300} style={{ color: tokens.colorNeutralForeground2 }}>
              <span style={{ color: tokens.colorBrandForeground1, fontWeight: 600 }}>&ldquo;{eventName}&rdquo;</span>{' '}
              has been created
              {hasWarnings
                ? ', though some operations could not complete. See details below.'
                : ' and is ready to use.'}
            </Text>
          ),
          actions: (
            <>
              <Button appearance="primary" onClick={viewEvent} aria-label={`View event: ${eventName}`}>
                View Event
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
      initialAssociation,
      lockAssociation,
      showAssociateToStep,
      handoffFiles,
    ]
  );

  // -- Render ----------------------------------------------------------------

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

export default CreateEventWizard;
export { CreateEventWizard };
