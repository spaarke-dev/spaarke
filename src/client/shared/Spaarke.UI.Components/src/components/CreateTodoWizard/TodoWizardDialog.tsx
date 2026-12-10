/**
 * TodoWizardDialog.tsx
 * Thin wrapper around CreateRecordWizard for "Create New To Do" (R3 — targets `sprk_todo`).
 *
 * Per smart-todo-decoupling-r3 spec:
 *   - FR-15: The wizard creates `sprk_todo` records (NOT `sprk_event` with `todoflag=true`).
 *   - FR-16: The AssociateToStep step is skippable (skipping creates a standalone todo
 *            with all 11 regarding lookups and 4 resolver fields null).
 *   - ADR-024: When the user selects a regarding record, `applyResolverFields` is invoked
 *              by the service layer to atomically populate the entity-specific lookup
 *              and the four resolver fields.
 *   - OS-1: No compat path — never writes a sprk_event row.
 *
 * Default export enables React.lazy() dynamic import (preserved from R1/R2).
 *
 * Dependencies are injected via props — no solution-specific imports.
 *
 * @see CreateRecordWizard — the underlying multi-step shell (reused; AssociateToStep is
 *                           prepended as wizard step 0 via the `associateToStep` config).
 * @see TodoService — the create handler (writes sprk_todo + optional resolver fields).
 * @see ./formTypes.ts — captured form state shape
 */
import * as React from 'react';
import { Button, Text, tokens } from '@fluentui/react-components';
import { CheckmarkCircleFilled } from '@fluentui/react-icons';

import { CreateRecordWizard, type ICreateRecordWizardConfig, type IFinishContext } from '../CreateRecordWizard';

import type { IWizardSuccessConfig } from '../Wizard/wizardShellTypes';
import { TODO_REGARDING_TARGETS } from '../AssociateToStep/types';

import { CreateTodoStep } from './CreateTodoStep';
import { TodoService } from './todoService';
import { broadcastTodoCreated } from './todoWizardHostSupport';
import { EMPTY_TODO_FORM } from './formTypes';
import type { ICreateTodoFormState, IInitialRegarding } from './formTypes';

import {
  searchContactsAsLookup,
  searchOrganizationsAsLookup,
  searchUsersAsLookup,
} from '../CreateMatterWizard/matterService';

import type { IDataService, INavigationService } from '../../types/serviceInterfaces';
import type { AuthenticatedFetchFn } from '../../services/EntityCreationService';
import { attachWizardFilesToEmail, sendComposedEmail } from '../EmailComposer/composeOnlySend';
import type { IEmailComposeHandlers } from '../EmailComposer/composeOnlySend';
import { createWebApiFromDataService } from '../../utils/adapters/dataServiceWebApiAdapter';

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface ICreateTodoWizardProps {
  /** Whether the dialog is currently open. */
  open: boolean;
  /** Callback invoked when the user clicks Cancel or closes the dialog. */
  onClose: () => void;
  /** IDataService for Dataverse operations. */
  dataService: IDataService;
  /**
   * INavigationService for opening the Dataverse lookup dialog from the
   * AssociateToStep wizard step. When omitted, the AssociateToStep is
   * disabled (wizard runs without the regarding step). Most callers should
   * pass a real INavigationService so users can associate the To Do.
   */
  navigationService?: INavigationService;
  /**
   * Host-built email composer handlers for the Send Email follow-on (task 182, D-219): recipient side pane, record
   * lookup, file upload, template picker and AI draft (`createXrmEmailComposeHandlers` in a Dataverse host).
   */
  emailComposeHandlers?: IEmailComposeHandlers;
  /**
   * Optional initial regarding selection (R3 FR-16). When supplied, the
   * AssociateToStep is pre-filled with this record so launch contexts that
   * already know the parent record (e.g., a Matter detail-page ribbon
   * button, the Outlook "Create To Do" ribbon) skip the user-selection step.
   * The user may still change the selection or clear it before advancing.
   *
   * Canonical launch contexts (see
   * `projects/smart-todo-decoupling-r3/notes/createtodo-launch-contract.md`):
   *   1. Kanban "Add To Do"                  → `undefined` (no pre-fill)
   *   2. Parent-form ribbon (Matter / etc.)  → launch record triple
   *   3. Outlook add-in "Create To Do"       → `sprk_communication` triple
   *
   * Task 031 added the prop surface; task 032 wired the pre-fill end-to-end
   * via `IAssociateToStepConfig.initialAssociation`.
   */
  initialRegarding?: IInitialRegarding;
  /**
   * Authenticated fetch function for BFF API calls.
   * Required for email send operations.
   */
  authenticatedFetch: AuthenticatedFetchFn;
  /**
   * BFF API base URL (e.g. "https://spe-api-dev-67e2xz.azurewebsites.net/api").
   */
  bffBaseUrl: string;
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
   * Optional default assignee (smart-todo-r5 UAT 2026-08-17, item #1). When
   * supplied, the wizard opens with "Assigned To" pre-filled to this CONTACT
   * (typically the current user's contact — `sprk_todo.sprk_assignedto` targets
   * the OOB `contact` table). Seeded non-destructively: it fills the field only
   * while it's still empty, so a user's own pick (or a late-resolving contact)
   * is never clobbered. Omitted / no `contactId` → opens blank (today's
   * behavior).
   */
  defaultAssignedTo?: { contactId: string; contactName?: string };
}

// ---------------------------------------------------------------------------
// TodoWizardDialog
// ---------------------------------------------------------------------------

const TodoWizardDialog: React.FC<ICreateTodoWizardProps> = ({
  open,
  onClose,
  dataService,
  navigationService,
  emailComposeHandlers,
  initialRegarding,
  authenticatedFetch,
  bffBaseUrl,
  embedded,
  uiScale,
  resolveSpeContainerId,
  defaultAssignedTo,
}) => {
  const [formValid, setFormValid] = React.useState(false);
  const [formValues, setFormValues] = React.useState<ICreateTodoFormState>(EMPTY_TODO_FORM);
  const formValuesRef = React.useRef(formValues);
  formValuesRef.current = formValues;

  React.useEffect(() => {
    if (open) {
      setFormValid(false);
      setFormValues(EMPTY_TODO_FORM);
    }
  }, [open]);

  // smart-todo-r5 UAT 2026-08-17 (item #1) — seed "Assigned To" with the
  // default contact (the current user) when the wizard opens. Separate from the
  // reset effect above and NON-DESTRUCTIVE: it fills the field only while it's
  // still empty, so it never clobbers a user's own pick — and it re-seeds
  // correctly if the contact resolves asynchronously AFTER the wizard opened
  // (the host resolves it via a Dataverse query). Keyed on the primitive fields
  // (not the object identity) so it doesn't re-run on every render.
  const defaultAssignedContactId = defaultAssignedTo?.contactId;
  const defaultAssignedContactName = defaultAssignedTo?.contactName;
  React.useEffect(() => {
    if (open && defaultAssignedContactId) {
      setFormValues(prev =>
        prev.assignedToId
          ? prev
          : { ...prev, assignedToId: defaultAssignedContactId, assignedToName: defaultAssignedContactName ?? '' }
      );
    }
  }, [open, defaultAssignedContactId, defaultAssignedContactName]);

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

  const config: ICreateRecordWizardConfig = React.useMemo(
    () => ({
      title: 'Create New To Do',
      entityLabel: 'to do',
      filesStepSubtitle: 'Upload documents to associate with this to do, or click Next to skip.',
      finishingLabel: 'Creating to do…',

      // FR-16: AssociateToStep is prepended (skippable). The CreateRecordWizard
      // shell renders the eleven-target dropdown + lookup; selection is captured
      // into context.association and passed through to onFinish.
      //
      // R3 task 032 — launch-context pre-fill (FR-16):
      // When the caller supplies `initialRegarding`, the AssociateToStep starts with
      // that record pre-selected. Three canonical launch contexts:
      //   1. Kanban "Add To Do"                  → initialRegarding = undefined (no pre-fill)
      //   2. Parent-form ribbon (Matter / etc.)  → initialRegarding = launch record
      //   3. Outlook add-in "Create To Do"       → initialRegarding = sprk_communication
      // See projects/smart-todo-decoupling-r3/notes/createtodo-launch-contract.md.
      associateToStep: navigationService
        ? {
            entityTypes: TODO_REGARDING_TARGETS.slice(),
            navigationService,
            initialAssociation: initialRegarding,
          }
        : undefined,

      infoStep: {
        id: 'create-record',
        label: 'To Do Details',
        canAdvance: () => formValid,
        renderContent: _wizardFiles => (
          <CreateTodoStep
            dataService={dataService}
            navigationService={navigationService}
            // UAT 2026-06-21 — sprk_todo.sprk_assignedto migrated to a Contact
            // lookup. The wizard's Assignee picker now searches the OOB
            // `contact` entity (not systemuser) so the selected GUID matches
            // the lookup's target. Prop name kept as `onSearchUsers` for back-
            // compat with the existing CreateTodoStep signature.
            onSearchUsers={handleSearchContacts}
            onValidChange={setFormValid}
            onFormValues={setFormValues}
            initialFormValues={formValues}
          />
        ),
      },

      // Assign Work follow-on: lookups open the Dataverse side pane (owner D-219).
      navigationService,

      // Send Email follow-on: the host's composer handlers (task 182, D-219).
      emailComposeHandlers,

      searchContacts: handleSearchContacts,
      searchOrganizations: handleSearchOrganizations,
      searchUsers: handleSearchUsers,

      resolveSpeContainerId: resolveSpeContainerId ? resolveSpeContainerId : () => Promise.resolve(''),

      buildEmailSubject: (entityName: string) => `New To Do: ${entityName}`,
      buildEmailBody: (fields: Record<string, string>) =>
        `Dear Colleague,\n\nA new to do item, "${fields.title || ''}", has been created.\n\n` +
        `Please review and take any necessary action.\n\n` +
        `Kind regards,\n[Your Name]`,
      getEntityName: () => formValuesRef.current.title,
      getFormFields: () => ({
        title: formValuesRef.current.title,
      }),

      onFinish: async (context: IFinishContext): Promise<IWizardSuccessConfig> => {
        const currentFormValues = formValuesRef.current;

        // ── Create sprk_todo (ADR-024: applyResolverFields runs inside TodoService when
        //    a regarding triple is supplied; skipped wizard means context.association is null)
        // Task 024 (FR-16): TodoService posts the create to the BFF child-records route with
        // authenticatedFetch/bffBaseUrl (never Xrm.WebApi) and names the regarding parent as the
        // mapping source; the server does the field mapping, not the client.
        const todoService = new TodoService(dataService, authenticatedFetch, bffBaseUrl);
        // ISS-027 / task 119: thread the wizard's attached files through so TodoService can
        // upload them to SPE and create the linked sprk_document rows AFTER the to do exists.
        // Zero files is a no-op inside createTodo — the zero-files path is unchanged.
        const result = await todoService.createTodo(currentFormValues, context.association, context.uploadedFiles);
        if (!result.success) {
          throw new Error(result.errorMessage ?? 'Failed to create to do');
        }

        const todoId = result.todoId!;
        const todoName = result.todoName!;
        // R4 task 100 (W-2): tell the LegalWorkspace To Do widget to refetch. The create no longer goes through
        // dataService.createRecord (task 024), so the host's withTodoCreatedBroadcast wrapper does not see it.
        broadcastTodoCreated(todoId);
        // Seed with any warnings TodoService already accumulated (the server's create warnings,
        // and — as of task 119 — file upload / document-record-link warnings). Previously
        // dropped here, which is how a failed upload could reach this panel silently.
        const warnings: string[] = [...(result.warnings ?? [])];

        // ── Send email (if selected) — preserved from R1/R2 follow-on flow ────────
        if (context.selectedActions.includes('send-email') && context.followOn.email.to.length > 0) {
          // Task 182 (D-219): the composer's request path (From, To, Cc, Bcc, attachments).
          // Per FR-15: the association entity type is sprk_todo (NOT sprk_event)
          // #3897: attach the wizard files the user kept in the email step, as the documents created from them.
          const withFiles = attachWizardFilesToEmail(
            context.followOn.email,
            context.uploadedFiles,
            result.documentIdByFileId
          );
          if (withFiles.warning) warnings.push(withFiles.warning);
          const emailResult = await sendComposedEmail(withFiles.email, {
            associations: [{ entityType: 'sprk_todo', entityId: todoId, entityName: todoName }],
            authenticatedFetch,
            bffBaseUrl,
            onResolveShareLink: emailComposeHandlers?.onResolveShareLink,
          });
          if (!emailResult.success && emailResult.warning) warnings.push(emailResult.warning);
        }

        const hasWarnings = warnings.length > 0;

        return {
          icon: <CheckmarkCircleFilled fontSize={64} style={{ color: tokens.colorPaletteGreenForeground1 }} />,
          title: hasWarnings ? 'To Do created with warnings' : 'To Do created!',
          body: (
            <Text size={300} style={{ color: tokens.colorNeutralForeground2 }}>
              <span style={{ color: tokens.colorBrandForeground1, fontWeight: 600 }}>&ldquo;{todoName}&rdquo;</span> has
              been added to your to do list
              {hasWarnings ? ', though some operations could not complete. See details below.' : '.'}
            </Text>
          ),
          actions: (
            <Button appearance="primary" onClick={onClose}>
              Done
            </Button>
          ),
          warnings,
        };
      },
    }),
    [
      formValid,
      formValues,
      dataService,
      navigationService,
      emailComposeHandlers,
      initialRegarding,
      authenticatedFetch,
      bffBaseUrl,
      handleSearchContacts,
      handleSearchOrganizations,
      handleSearchUsers,
      onClose,
      resolveSpeContainerId,
    ]
  );

  // Adapt IDataService to the webApi shape that CreateRecordWizard expects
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

export { TodoWizardDialog };
export default TodoWizardDialog;
