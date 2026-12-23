/**
 * DocketTimelineWidget.tsx
 *
 * Direct-widget mount of the docket timeline (spaarke-rules-engine-r1 task 601), registered as the SpaarkeAi workspace widget type
 * `docket-timeline` in `register-workspace-widgets.ts`.
 *
 * Mount data (the widget's whole context, ids only): `{ rightId }` for one IP right, or `{ familyId }` for an IP family. The widget
 * decides no access itself: the timeline and provenance routes read everything as the caller, and a right or family the caller may not
 * read is shown as "not available" (DocketTimelineWidgetView). Hosting agreed with spaarke-ip-module-r1 (2026-12-21): the Console
 * widget only; where the IP section, the right form or the family page open it from is an IP follow-up.
 *
 * This file's only job is to resolve the host slots: the read client over the session's authenticated fetch (ADR-028) and the target
 * from the mount data. ADR-022: React 19, NOT PCF-safe. ADR-021: tokens only.
 */
import * as React from 'react';
import { MessageBar, MessageBarBody, makeStyles } from '@fluentui/react-components';
import { createRulesReadService } from '@spaarke/ui-components';
import { useAiSession } from '../../providers/useAiSession';
import type { WorkspaceWidgetProps } from '../../types/widget-types';
import { DocketTimelineWidgetView } from './DocketTimelineWidgetView';
import type { TimelineTarget } from './DocketTimelineWidgetModel';

/** The registered type string (ADR-039 Path C: surface identity stays in code). */
export const DOCKET_TIMELINE_WIDGET_TYPE = 'docket-timeline';

/** The mount data: exactly one of the two ids. */
export type DocketTimelineWidgetData = { rightId: string } | { familyId: string };

export const NO_TARGET_MESSAGE = 'Open the timeline from an IP right or an IP family.';

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** A bare GUID, lower case; Xrm's braced form (`{...}`, from `getId()`) is accepted. Null when it is not a GUID. */
function guidOf(value: unknown): string | null {
  if (typeof value !== 'string') return null;
  const bare = value.trim().replace(/^\{(.*)\}$/, '$1');
  return GUID.test(bare) ? bare.toLowerCase() : null;
}

/** The target named by the mount data; null when it names neither, both, or an id that is not a GUID. */
export function targetOf(data: unknown): TimelineTarget | null {
  if (typeof data !== 'object' || data === null) return null;
  const { rightId, familyId } = data as { rightId?: unknown; familyId?: unknown };
  const right = guidOf(rightId);
  const family = guidOf(familyId);
  if (right && !family) return { kind: 'right', id: right };
  if (family && !right) return { kind: 'family', id: family };
  return null;
}

const useStyles = makeStyles({
  host: { width: '100%', height: '100%', minWidth: 0, minHeight: 0, boxSizing: 'border-box' },
});

export const DocketTimelineWidget: React.FC<WorkspaceWidgetProps<DocketTimelineWidgetData>> = ({ data, className }) => {
  const styles = useStyles();
  const { authenticatedFetch, bffBaseUrl } = useAiSession();
  const service = React.useMemo(
    () => createRulesReadService({ fetch: authenticatedFetch, baseUrl: bffBaseUrl }),
    [authenticatedFetch, bffBaseUrl]
  );
  const target = React.useMemo(() => targetOf(data), [data]);

  return (
    <div className={styles.host} data-testid="docket-timeline-widget">
      {target ? (
        // Keyed by the target: another right or family mounts a fresh view, so no frame of the previous one (or its open panel) shows.
        <DocketTimelineWidgetView
          key={`${target.kind}:${target.id}`}
          target={target}
          service={service}
          className={className}
        />
      ) : (
        <MessageBar intent="info">
          <MessageBarBody>{NO_TARGET_MESSAGE}</MessageBarBody>
        </MessageBar>
      )}
    </div>
  );
};

export default DocketTimelineWidget;
