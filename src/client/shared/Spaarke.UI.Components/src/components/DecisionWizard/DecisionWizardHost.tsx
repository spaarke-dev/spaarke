/**
 * DecisionWizardHost - the ONE in-app host for the decision wizard (task 058; D-26; ADR-050 launch rule (a)).
 *
 * A Spaarke React surface (the Console, `ThreePaneShell`) mounts this once. While it is mounted, `launchDecisionWizard(event)`
 * (called by the worklist widget when a line is opened) opens `DecisionWizard` here, in `SprkModal`, over the host's own
 * `FluentProvider` (no provider of its own: the modal inherits light and dark, ADR-021). It is never opened with `navigateTo`
 * and never in a `WizardModal`.
 *
 * One wizard at a time: a second launch while one is open resolves at once with `{ opened: false, reason: 'busy' }`.
 */

import * as React from 'react';
import type { AuthenticatedFetchFn, ResponseFetchFn } from '../../utils/fetchTypes';
import { DecisionWizard } from './DecisionWizard';
import { registerDecisionWizardHost } from './decisionWizardLauncher';
import type { DecisionWizardLaunchRequest, DecisionWizardLaunchResult } from './decisionWizardLauncher';
import { createDecisionWizardService } from './decisionWizardService';
import type {
  DecisionItemLoader,
  DecisionLookupSearch,
  DecisionOpenLookup,
  DecisionOpenRecord,
} from './decisionWizardTypes';

export interface DecisionWizardHostProps {
  /** `@spaarke/auth` authenticated fetch (ADR-028: a function, never a token). */
  authenticatedFetch: AuthenticatedFetchFn | ResponseFetchFn;
  /** Spaarke BFF base URL from the host's runtime config. */
  bffBaseUrl: string;
  /** The app-shell `--sprk-ui-scale` (`useUiScale()`). */
  uiScale?: number;
  /** Default item reader; a launch may bring its own. Without either the wizard says the item cannot be read. */
  loadItem?: DecisionItemLoader;
  /** Default search for Lookup / Person fields; a launch may bring its own. */
  lookup?: DecisionLookupSearch;
  /** Default side-pane lookup for Person / Lookup fields (D-182); a launch may bring its own. */
  openLookup?: DecisionOpenLookup;
  /** Default open-record-in-a-modal for the subject link (D-182); a launch may bring its own. */
  openRecord?: DecisionOpenRecord;
  /** Optional seam (FR-15): Confirm shows an optional "because" box and the review carries it. Absent or false: none (the Console). */
  collectBecause?: boolean;
  /** Optional seam: an evidence line that names a record offers "Open in Spaarke" (through `openRecord`). Absent or false: none (the Console). */
  evidenceLinks?: boolean;
  /** Optional seam: render the wizard in place, with no modal envelope, for a frame too small for a dialog. Absent or false: SprkModal. */
  embedded?: boolean;
  /** Optional seam: the modal wizard opens maximized (restorable). Ignored when `embedded`. Absent or false: the wizard size. */
  defaultMaximized?: boolean;
  /** Optional seam: the Confirm step cannot record until it has been showing this long (`CONFIRM_GUARD_MS`). Absent or 0: no guard. */
  confirmGuardMs?: number;
  /** Optional seam: Escape closes the wizard (through the discard check). Absent or false: it never does. */
  closeOnEscape?: boolean;
  /**
   * Optional seam (task 025, ontology-r1 F1): this host has no claim route (the Copilot widget's fetch maps none), so the service gets no
   * `claim` and a plan's claim prerequisite says to claim the item in Spaarke, with no Claim button; Next stays held until the plan says
   * the caller holds the claim. Absent or false: the wizard claims through the BFF (the Console, the Record Decisions dialog).
   */
  claimElsewhere?: boolean;
}

interface ActiveLaunch {
  key: number;
  request: DecisionWizardLaunchRequest;
  settle: (result: DecisionWizardLaunchResult) => void;
}

const NO_LOADER: DecisionItemLoader = () =>
  Promise.reject(new Error('This item cannot be opened here yet: no reader for it is connected.'));

export const DecisionWizardHost: React.FC<DecisionWizardHostProps> = ({
  authenticatedFetch,
  bffBaseUrl,
  uiScale,
  loadItem,
  lookup,
  openLookup,
  openRecord,
  collectBecause,
  evidenceLinks,
  embedded,
  defaultMaximized,
  confirmGuardMs,
  closeOnEscape,
  claimElsewhere,
}) => {
  const [active, setActive] = React.useState<ActiveLaunch | null>(null);
  const activeRef = React.useRef<ActiveLaunch | null>(null);
  const sequence = React.useRef(0);

  const mounted = React.useRef(true);
  React.useEffect(() => {
    mounted.current = true;
    const unregister = registerDecisionWizardHost(request => {
      if (activeRef.current) return Promise.resolve({ opened: false, reason: 'busy' as const });
      return new Promise<DecisionWizardLaunchResult>(resolve => {
        sequence.current += 1;
        const next: ActiveLaunch = { key: sequence.current, request, settle: resolve };
        activeRef.current = next;
        setActive(next);
      });
    });
    return () => {
      unregister();
      mounted.current = false;
      // Never leave a launcher awaiting a wizard that can no longer close. But React's StrictMode (the dev build) runs this cleanup and
      // the effect again straight away on a host that is still there; that is not an unmount, and settling then closed the wizard the
      // moment it opened. So the settling waits one microtask: a host that was mounted again by then stays as it is.
      void Promise.resolve().then(() => {
        if (mounted.current) return;
        activeRef.current?.settle({ opened: true });
        activeRef.current = null;
        setActive(null);
      });
    };
  }, []);

  const close = React.useCallback(() => {
    const current = activeRef.current;
    activeRef.current = null;
    setActive(null);
    current?.settle({ opened: true });
  }, []);

  const service = React.useMemo(() => {
    const full = createDecisionWizardService({ fetch: authenticatedFetch as ResponseFetchFn, baseUrl: bffBaseUrl });
    return claimElsewhere ? { ...full, claim: undefined } : full;
  }, [authenticatedFetch, bffBaseUrl, claimElsewhere]);

  if (!active) return null;
  const { request } = active;

  return (
    <DecisionWizard
      key={active.key}
      itemIds={request.visibleList}
      startItemId={request.itemId}
      service={service}
      loadItem={request.loadItem ?? loadItem ?? NO_LOADER}
      lookup={request.lookup ?? lookup}
      openLookup={request.openLookup ?? openLookup}
      openRecord={request.openRecord ?? openRecord}
      onClose={close}
      onRecorded={event => request.onRecorded?.({ signalId: event.signalId, alsoResolved: event.alsoResolved })}
      onClaimChanged={event => request.onClaimChanged?.(event)}
      uiScale={uiScale}
      collectBecause={collectBecause}
      evidenceLinks={evidenceLinks}
      embedded={embedded}
      defaultMaximized={defaultMaximized}
      confirmGuardMs={confirmGuardMs}
      closeOnEscape={closeOnEscape}
    />
  );
};

DecisionWizardHost.displayName = 'DecisionWizardHost';
