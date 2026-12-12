/**
 * CommunicationTimelineRegardingApp — form-bound viewer mounting the shared
 * `<CommunicationTimeline/>` component in **regarding mode** (task 020) on
 * the 11 ADR-024 regarding-family entity forms (task 021, FR-04).
 *
 * Placement (ADR-006 — form-bound via placement, not a bound field; mirrors
 * the sibling `CommunicationTimelineApp`): the host record IS the regarding
 * target. Unlike the R1 thread-id control (which needs a lookup indirection
 * for the `sprk_communication` placement), this variant reads the host
 * record's `(entityType, id)` straight from the Xrm page context — no
 * `context.webAPI.retrieveRecord` call is needed before rendering.
 *
 * The shared `<CommunicationTimeline mode="regarding" .../>` component owns
 * rendering the threads-as-collapsible-groups view internally — it polls the
 * BFF `by-regarding` endpoint (task 010) via the injected
 * `authenticatedFetch`/`bffBaseUrl` (ADR-028). This host component's ONLY job
 * is resolving `(entityType, id)` from context + wiring auth. Regarding mode
 * is READ-ONLY (no compose box — composing stays in thread-id mode, the
 * sibling `CommunicationTimeline` PCF); this host never wires send/compose
 * props.
 */

import * as React from 'react';
import { authenticatedFetch } from '@spaarke/auth';
import { CommunicationTimeline, type CommunicationTimelineProps, cleanGuid, getXrm } from '@spaarke/ui-components';
import { IInputs } from './generated/ManifestTypes';
import {
  usePcfAuthBootstrap,
  createHostContext,
  PcfShellFrame,
  resolveRegardingContext,
  type IHostFormPage,
  type PcfShellNotice,
  readPcfManifestSettings,
} from '@spaarke/communication-components/logic/pcf-host';
import { getMsalClientId, getBffApiAppId, getApiBaseUrl, getTenantId } from '../../shared/utils/environmentVariables';

/** The environment-variable readers the shared auth bootstrap resolves its settings with. */
const PCF_ENV = { getMsalClientId, getBffApiAppId, getApiBaseUrl, getTenantId };
// getXrm is never passed as a value (the Xrm capability guard follows every getXrm value to its uses).
const getClientUrl = (): unknown => getXrm('clientUrl')?.Utility?.getGlobalContext().getClientUrl();

// React 16 type seam: the shared lib's .d.ts is emitted against newer React
// types, whose FC return type is incompatible with React 16's JSX element
// type. Cast at the boundary (same pattern as CommunicationTimeline/
// CommunicationMessageActions/CommunicationActions/RegardingResolver).
// Runtime is unaffected — the compiled module is identical.
const CommunicationTimelineR16 = CommunicationTimeline as unknown as React.ComponentType<CommunicationTimelineProps>;

const POLL_INTERVAL_MS = 5000;

// Host-form readers (#2866). getXrm stays in this file, so the capability guard follows every use.
const hostPage = (): IHostFormPage | undefined => getXrm('page')?.Page as IHostFormPage | undefined;
const { getHostRecordId, getHostEntityName } = createHostContext({
  readEntityId: () => hostPage()?.data?.entity?.getId?.(),
  readEntityName: () => hostPage()?.data?.entity?.getEntityName?.(),
  cleanGuid,
});

export interface ICommunicationTimelineRegardingAppProps {
  context: ComponentFramework.Context<IInputs>;
  version: string;
}

export const CommunicationTimelineRegardingApp: React.FC<ICommunicationTimelineRegardingAppProps> = ({
  context,
  version,
}) => {
  const { showVersionFooter, ...manifestAuth } = readPcfManifestSettings(context.parameters);

  const hostEntityName = React.useMemo(() => getHostEntityName(), []);
  const hostRecordId = React.useMemo(() => getHostRecordId(), []);
  const webApi = context.webAPI;

  // Bootstrap @spaarke/auth once (identical pattern to CommunicationTimelineApp).
  const { authReady, authError, bffBaseUrl } = usePcfAuthBootstrap({
    controlLabel: 'The communication timeline is',
    webApi,
    ...manifestAuth,
    env: PCF_ENV,
    getClientUrl,
  });

  const regardingContext = React.useMemo(
    () => resolveRegardingContext(hostEntityName, hostRecordId),
    [hostEntityName, hostRecordId]
  );

  // The frame (loading / error / unavailable notice, version footer) is shared with the other PCFs (#3096).
  let notice: PcfShellNotice | undefined;
  if (authError) {
    notice = { kind: 'error', message: authError };
  } else if (!authReady) {
    notice = { kind: 'loading', label: 'Loading conversations…' };
  } else if (!regardingContext) {
    notice = {
      kind: 'info',
      message:
        'Communication timeline unavailable — place this control on a supported record form (Matter, Project, Invoice, Service Request, Work Assignment, Event, Budget, Analysis, Organization, Account, or Contact).',
    };
  }

  return (
    <PcfShellFrame notice={notice} version={showVersionFooter ? version : undefined} fillContent>
      {regardingContext && (
        <CommunicationTimelineR16
          mode="regarding"
          entityType={regardingContext.entityType}
          id={regardingContext.id}
          authenticatedFetch={authenticatedFetch}
          bffBaseUrl={bffBaseUrl}
          pollIntervalMs={POLL_INTERVAL_MS}
        />
      )}
    </PcfShellFrame>
  );
};
