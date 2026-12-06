/**
 * ReconciliationWorkspaceWidget.tsx
 *
 * Direct-widget mount for the shared `ReconciliationWorkspace` composition root
 * (email-communication-intelligence-r2 task 061/062, Pillar E). Registered as
 * the SpaarkeAi workspace widget type `communications-reconciliation` in
 * `register-workspace-widgets.ts`. Dual-mount with the standalone
 * `sprk_communicationreconciliation` Code Page (`src/solutions/CommunicationReconciliation`)
 * — BOTH mounts render the SAME `ReconciliationWorkspace` from
 * `@spaarke/communication-components` unchanged; only the host-adapter resolution
 * differs per mount (this file for the SpaarkeAi direct widget, the code-page
 * `main.tsx` for the standalone tab).
 *
 * `ReconciliationWorkspace` is host-agnostic (ADR-012) and declares its
 * dependencies as plain props rather than resolving them itself. This file's
 * ONLY job is that resolution (mirrors `EmailWorkspaceWidget.tsx`):
 *   - `webApi` — the raw `Xrm.WebApi` bridge (the same Xrm.WebApi-compatible
 *     shape PCF hosts pass as `context.webAPI`), used to build the row's
 *     `EmailConnectionsReview` write context + picker (052 reused write path).
 *     Absent ⇒ the widget fails closed and renders nothing.
 *   - `authenticatedFetch` / `bffBaseUrl` / the chat session — from `useAiSession()`
 *     (this widget only ever mounts inside SpaarkeAi's `AiSessionProvider` tree);
 *     they thread BFF queue-feed / apply / dismiss / `.eml` render calls (ADR-028).
 *   - `views` — the shared `RECONCILIATION_VIEWS`, the same view switcher the code page shows (owner decision 2026-12-06).
 *   - everything else (`dataverseClient`, `resolveReview` / `resolveRegarding`, the
 *     "New record" chooser hand-off) — `useXrmReconciliationHostProps`, the host
 *     wiring this widget shares with the code page (#3099).
 *
 * `configId` is NOT passed — `ReconciliationGrid` defaults to its
 * `NEEDS_REVIEW_CONFIG_ID` placeholder (task 059 seeds + sets the real record).
 *
 * ADR-039 / BFF §10 (Path C): surface identity stays in CODE — no server-side
 * surface-identity endpoint/record. ADR-022: React 19, NOT PCF-safe.
 */
import * as React from 'react';
import { makeStyles } from '@fluentui/react-components';
import {
  ReconciliationWorkspace,
  RECONCILIATION_VIEWS,
  useXrmReconciliationHostProps,
  type EmailWorkspaceWebApi,
} from '@spaarke/communication-components';
import { getXrm, CreateRecordChooserModal } from '@spaarke/ui-components';
import { useAiSession } from '../../providers/useAiSession';
import type { WorkspaceWidgetProps } from '../../types/widget-types';

// Bounded-height host for the DIRECT widget mount — same full-height-widget
// pattern used by `EmailWorkspaceWidget` / `CommunicationsWorkspaceWidget`: the
// SpaarkeAi tab/section content area is CONTENT-DRIVEN, so a plain `height:100%`
// collapses to auto. Declare an explicit viewport-based FLOOR + matching CAP so
// the widget pins to a DEFINITE box and the grid + browse shell scroll within it.
const useStyles = makeStyles({
  host: {
    display: 'flex',
    flexDirection: 'column',
    height: '100%',
    width: '100%',
    minWidth: 0,
    minHeight: 'calc(100vh - 200px)',
    maxHeight: 'calc(100vh - 200px)',
    overflow: 'hidden',
  },
});

// Row → review props and row → confirmed regarding come from the SHARED `buildResolveReview` / `resolveRegarding`
// (`logic/connections/reconciliationResolvers.ts`), the same copies the standalone code page and the LegalWorkspace
// section use. word-add-in-r1 task 142 (ISS-043, #3194): this widget kept its own inline copies, which never passed the
// written regarding (`filedAssociations`, `regardingRecordId`), so the Console showed "No confident match" for a filed
// Suggested email, and its gate (filed lookups `undefined`) could never open Fields/Tasks for a typed regarding.

/**
 * Direct workspace widget wrapper for `<ReconciliationWorkspace />`.
 *
 * `data` / `isLoading` / `error` / `className` / `isActiveTab` from
 * `WorkspaceWidgetProps` are intentionally unused — the reconciliation surface is
 * not AI-directed data; it drives its own Dataverse reads via the embedded
 * `ReconciliationGrid` once mounted with host adapters.
 */
export const ReconciliationWorkspaceWidget: React.FC<WorkspaceWidgetProps> = () => {
  const styles = useStyles();
  const { authenticatedFetch, bffBaseUrl, chatSessionId, setChatSessionId } = useAiSession();

  // Bumped after an association is confirmed so the grid re-loads and
  // `resolveRegarding` reflects the new association (the prop's documented
  // "host refreshes the grid" contract). Used as a React `key` remount signal.
  const [refreshKey, setRefreshKey] = React.useState(0);
  const handleAssociationsChanged = React.useCallback(() => setRefreshKey(n => n + 1), []);

  // Xrm.WebApi-compatible bridge for the associations additive-write path (052)
  // + the embedded PolymorphicPicker — the same object shape a PCF host passes as
  // `context.webAPI`. Satisfies BOTH `IResolverWriteContext['webApi']` and
  // `IPolymorphicPickerWebApi` (= `EmailWorkspaceWebApi`).
  const webApi = React.useMemo(() => getXrm()?.WebApi as EmailWorkspaceWebApi | undefined, []);

  // The Console's chat session carries the `.eml` hand-off (E1c), so the launched wizard shares the Assistant's session.
  const chatSession = React.useMemo(
    () => ({ get: () => chatSessionId ?? undefined, set: setChatSessionId }),
    [chatSessionId, setChatSessionId]
  );

  // The Xrm-backed adapters, review / regarding wiring and "New record" chooser hand-off shared with the code page (#3099).
  const { workspaceProps, chooserProps } = useXrmReconciliationHostProps({
    authenticatedFetch,
    bffBaseUrl,
    onAssociationsChanged: handleAssociationsChanged,
    webApi,
    chatSession,
  });

  if (!webApi) {
    // No Dataverse host available (e.g. a non-MDA dev shell). The reconciliation
    // write path cannot be resolved — fail closed rather than mount a
    // partially-wired component (mirrors `EmailWorkspaceWidget`).
    return null;
  }

  return (
    <div className={styles.host} data-testid="reconciliation-widget-scroll-host">
      <ReconciliationWorkspace key={refreshKey} views={RECONCILIATION_VIEWS} {...workspaceProps} />
      <CreateRecordChooserModal {...chooserProps} bffBaseUrl={bffBaseUrl ?? ''} />
    </div>
  );
};

export default ReconciliationWorkspaceWidget;
