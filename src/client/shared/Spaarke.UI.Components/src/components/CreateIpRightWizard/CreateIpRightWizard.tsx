/**
 * CreateIpRightWizard.tsx
 * Thin wrapper around CreateRecordWizard for "Create IP Right" (spaarke-ip-module-r1 task 042; FR-25, FR-28).
 *
 * Provides:
 *   - the one form step (CreateIpRightStep): type, office, filing type, family, parent, details, optional matter. Each list
 *     is the BFF's (task 028), so the pickers never offer what the save would refuse.
 *   - the finish handler: ONE BFF call (`POST /api/v1/child-records/sprk_ipright`). A right with no family gets its
 *     one-member family from the same call (FR-09), so "new family" is not a second write. A refusal is thrown from
 *     `onFinish`, which `WizardShell` shows in its error bar with the wizard still open: nothing was created.
 *   - `hideFilesStep` and `hideNextSteps`: an IP right takes no files at create and the spec names no follow-on actions, so
 *     the form step is the only step and carries Finish.
 *
 * Nothing here writes through `Xrm.WebApi` (ADR-002, FR-07): the data service is used for reads (the stage list and the
 * success screen's reference numbers). The `webApi` the shell wants is built from it and is never called to write.
 *
 * @see ipRightService.ts, ipRightRules.ts, CreateIpRightStep.tsx
 */
import * as React from 'react';
import { Button, MessageBar, MessageBarBody, Text, tokens } from '@fluentui/react-components';
import { CheckmarkCircleFilled } from '@fluentui/react-icons';

import { CreateRecordWizard, type ICreateRecordWizardConfig } from '../CreateRecordWizard';
import type { IWizardSuccessConfig } from '../Wizard/wizardShellTypes';
import type { IDataService, INavigationService } from '../../types/serviceInterfaces';
import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { createWebApiFromDataService } from '../../utils/adapters/dataServiceWebApiAdapter';

import { CreateIpRightStep, type IIpRightStepSnapshot } from './CreateIpRightStep';
import { createIpRight, readIpRightSummary } from './ipRightService';
import { initialIpRightForm, toCreateInput, type IIpLaunchSeed } from './ipRightRules';

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface ICreateIpRightWizardProps {
  /** Whether the wizard dialog is open. */
  open: boolean;
  /** Called when the wizard is closed or cancelled. */
  onClose: () => void;
  /** Reads (the stage list, the new right's numbers). Never written to. */
  dataService: IDataService;
  /** Opens the Dataverse lookup side pane for the family and the matter, and the created right. */
  navigationService?: INavigationService;
  /** `@spaarke/auth`'s fetch; the BFF calls (lookups and the create) go through it. */
  authenticatedFetch: ResponseFetchFn;
  /** BFF base URL (host only). */
  bffBaseUrl: string;
  /** Hides the title bar when a Dataverse modal provides chrome. */
  embedded?: boolean;
  /** The host's `--sprk-ui-scale`, forwarded to the modal (non-embedded only). */
  uiScale?: number;
  /** What the launch says: a preset type (a type-specific New), a family (from a family or its subgrid), a parent, a matter. */
  seed?: IIpLaunchSeed;
  /** Called with the new right's id once it is created, before the success screen (hosts use it to refresh a grid). */
  onCreated?: (rightId: string) => void;
}

// ---------------------------------------------------------------------------
// Success screen actions
// ---------------------------------------------------------------------------

/**
 * How long "View IP Right" waits for the host to refuse before closing. The platform documents no success callback for
 * opening an existing record's form, so silence has to close too.
 */
export const OPEN_REFUSAL_WAIT_MS = 3000;

interface IIpRightSuccessActionsProps {
  rightId: string;
  navigationService?: INavigationService;
  onClose: () => void;
}

/** View / Close. An open that fails keeps the wizard up and says so: the right exists either way. */
const IpRightSuccessActions: React.FC<IIpRightSuccessActionsProps> = ({ rightId, navigationService, onClose }) => {
  const [openFailed, setOpenFailed] = React.useState(false);
  // The View click still waiting to close; dropped when this screen goes away, so a late answer closes nothing.
  const pending = React.useRef<{ timer: number } | null>(null);
  const cancelPending = React.useCallback(() => {
    if (pending.current) window.clearTimeout(pending.current.timer);
    pending.current = null;
  }, []);
  React.useEffect(() => cancelPending, [cancelPending]);

  const viewRight = () => {
    if (!navigationService) {
      onClose();
      return;
    }
    cancelPending();
    setOpenFailed(false);
    const attempt = { timer: 0 };
    pending.current = attempt;
    const close = () => {
      if (pending.current !== attempt) return;
      cancelPending();
      onClose();
    };
    attempt.timer = window.setTimeout(close, OPEN_REFUSAL_WAIT_MS);
    // The refusal is shown, not logged: this file logs nothing (NFR-04, pinned by ipRightService.test.ts).
    navigationService.openRecord('sprk_ipright', rightId).then(close, () => {
      if (pending.current !== attempt) return;
      cancelPending();
      setOpenFailed(true);
    });
  };

  return (
    <>
      {openFailed && (
        <MessageBar intent="error" layout="multiline">
          <MessageBarBody>
            The IP right was created, but it could not be opened. Open it from the IP list.
          </MessageBarBody>
        </MessageBar>
      )}
      <Button appearance="primary" onClick={viewRight} aria-label="View the new IP right">
        View IP Right
      </Button>
      <Button appearance="secondary" onClick={onClose}>
        Close
      </Button>
    </>
  );
};

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

const CreateIpRightWizard: React.FC<ICreateIpRightWizardProps> = ({
  open,
  onClose,
  dataService,
  navigationService,
  authenticatedFetch,
  bffBaseUrl,
  embedded,
  uiScale,
  seed,
  onCreated,
}) => {
  const [snapshot, setSnapshot] = React.useState<IIpRightStepSnapshot | null>(null);
  const snapshotRef = React.useRef(snapshot);
  snapshotRef.current = snapshot;
  // The form the step last reported: Back re-mounts the step, and a re-opened wizard starts from the seed again.
  const [initialForm, setInitialForm] = React.useState(() => initialIpRightForm(seed));

  React.useEffect(() => {
    if (open) {
      setSnapshot(null);
      setInitialForm(initialIpRightForm(seed));
    }
    // `seed` is read when the dialog opens; a changed seed on an open dialog does not reset what the user typed.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open]);

  const onSnapshot = React.useCallback((next: IIpRightStepSnapshot) => setSnapshot(next), []);
  const webApiAdapter = React.useMemo(() => createWebApiFromDataService(dataService), [dataService]);
  const onCreatedRef = React.useRef(onCreated);
  onCreatedRef.current = onCreated;

  const config: ICreateRecordWizardConfig = React.useMemo(
    () => ({
      title: 'Create IP Right',
      entityLabel: 'IP right',
      hideFilesStep: true,
      hideNextSteps: true,

      infoStep: {
        id: 'create-ip-right',
        label: 'IP Right Details',
        // The step reports whether the form is complete (it knows the lists the answers must be in).
        canAdvance: () => snapshotRef.current !== null && snapshotRef.current.problem === null,
        renderContent: () => (
          <CreateIpRightStep
            authenticatedFetch={authenticatedFetch}
            bffBaseUrl={bffBaseUrl}
            dataService={dataService}
            navigationService={navigationService}
            initialForm={initialForm}
            onSnapshot={onSnapshot}
          />
        ),
      },

      finishingLabel: 'Creating IP right…',

      onFinish: async (): Promise<IWizardSuccessConfig> => {
        const current = snapshotRef.current;
        if (!current || current.problem !== null) {
          throw new Error(current?.problem ?? 'The form is not complete.');
        }
        // A refusal rejects with the BFF's message; the shell shows it and stays open (nothing was created).
        const input = toCreateInput(
          current.form,
          current.offices,
          current.filingTypes,
          current.baseDateNeed,
          current.internationalDateNeed
        );
        const result = await createIpRight(authenticatedFetch, bffBaseUrl, input);
        const rightId = result.rightId;
        onCreatedRef.current?.(rightId);

        const summary = await readIpRightSummary(dataService, rightId);
        const title = current.form.name.trim();
        const joinedFamily = current.form.familyMode === 'existing';
        const warnings = result.warnings;

        return {
          icon: <CheckmarkCircleFilled fontSize={64} style={{ color: tokens.colorPaletteGreenForeground1 }} />,
          title: warnings.length > 0 ? 'IP right created with warnings' : 'IP right created!',
          body: (
            <Text size={300} style={{ color: tokens.colorNeutralForeground2 }}>
              <span style={{ color: tokens.colorBrandForeground1, fontWeight: 600 }}>&ldquo;{title}&rdquo;</span> has
              been created
              {summary.referenceNumber ? ` as ${summary.referenceNumber}` : ''}
              {joinedFamily
                ? ' in the family you chose.'
                : summary.familyReferenceNumber
                  ? `, with its new family ${summary.familyReferenceNumber}.`
                  : ', with a new family.'}
            </Text>
          ),
          actions: <IpRightSuccessActions rightId={rightId} navigationService={navigationService} onClose={onClose} />,
          warnings,
        };
      },
    }),
    [authenticatedFetch, bffBaseUrl, dataService, navigationService, initialForm, onSnapshot, onClose, snapshot]
  );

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

export default CreateIpRightWizard;
export { CreateIpRightWizard };
