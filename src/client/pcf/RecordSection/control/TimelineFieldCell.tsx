/**
 * TimelineFieldCell — the `timeline` renderer cell (ebilling-r1 task 200).
 *
 * Reads a stored JSON timeline memo, parses it with the shared pure
 * `parseTimelineSeries` (row keys from the layout, default month / spend), and
 * draws it with `BarChart` from `@spaarke/visuals` (ADR-012 reuse; no chart is
 * written here). An empty or malformed value shows "No timeline", never the raw
 * JSON and never a throw. Read-only: the figures are stored server-side values.
 * The chart sits in `ChartThemeBridge` so its chrome follows the v9 theme.
 *
 * Fluent v9 tokens only (ADR-021); React 16/17 safe.
 */

import * as React from 'react';
import { makeStyles, tokens } from '@fluentui/react-components';
import { BarChart, ChartThemeBridge } from '@spaarke/visuals';
import type { IAggregatedDataPoint } from '@spaarke/visuals';
import { parseTimelineSeries } from '@spaarke/ui-components/dist/utils/timelineSeries';
import type { RecordSectionTimelineConfig } from './recordSectionConfig';

/** Empty-state text for a timeline cell. */
export const NO_TIMELINE_TEXT = 'No timeline';

/** Chart height in px: a compact strip, not a dashboard tile. */
const TIMELINE_CHART_HEIGHT = 180;

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    minWidth: 0,
    rowGap: tokens.spacingVerticalXXS,
  },
  // Same typography as the sibling field labels (NumberField / TextField).
  label: {
    color: tokens.colorNeutralForeground1,
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightRegular,
    lineHeight: tokens.lineHeightBase300,
    paddingBottom: tokens.spacingVerticalXS,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
  },
  empty: {
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase300,
    lineHeight: tokens.lineHeightBase300,
    backgroundColor: tokens.colorNeutralBackground3,
    borderRadius: tokens.borderRadiusMedium,
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    paddingLeft: tokens.spacingHorizontalS,
    paddingRight: tokens.spacingHorizontalS,
  },
});

export interface ITimelineFieldCellProps {
  label: string;
  span: 1 | 2 | 3;
  /** The stored value (JSON string) or null. */
  value: unknown;
  /** Optional row-shape override from the layout. */
  timeline?: RecordSectionTimelineConfig;
}

/** Map parsed points to the `@spaarke/visuals` data-point shape. */
export function toChartData(value: unknown, timeline?: RecordSectionTimelineConfig): IAggregatedDataPoint[] {
  return parseTimelineSeries(value, { labelKey: timeline?.labelKey, valueKey: timeline?.valueKey }).map(point => ({
    label: point.label,
    value: point.value,
    fieldValue: point.label,
  }));
}

export const TimelineFieldCell: React.FC<ITimelineFieldCellProps> = ({ label, span, value, timeline }) => {
  const styles = useStyles();
  const data = React.useMemo(() => toChartData(value, timeline), [value, timeline]);

  return (
    <div
      className={styles.root}
      style={{ gridColumn: `span ${span}` }}
      data-testid="record-section-timeline-field"
      data-span={span}
    >
      <div className={styles.label}>{label}</div>
      {data.length === 0 ? (
        <div className={styles.empty} data-testid="record-section-timeline-empty">
          {NO_TIMELINE_TEXT}
        </div>
      ) : (
        // The bridge makes react-charting's v8-styled chrome (axis text, gridlines,
        // tooltip) follow the active v9 theme: light, dark or high contrast.
        <ChartThemeBridge>
          <BarChart data={data} height={TIMELINE_CHART_HEIGHT} showLegend={false} />
        </ChartThemeBridge>
      )}
    </div>
  );
};
