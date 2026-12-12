/**
 * TimelineFieldCell — the `timeline` renderer cell (ebilling-r1 task 200).
 *
 * Reads a stored JSON timeline memo, parses it with the shared pure
 * `parseTimelineSeries` (row keys from the layout, default month / spend), and
 * draws it with `BarChart` from `@spaarke/visuals` (ADR-012 reuse; no chart is
 * written here). With `timeline.series` in the layout (task 207) it draws
 * `StackedBarChart` instead: one segment per stored series plus the layout's
 * record-based series, with a legend. An empty or malformed value, or nothing
 * above 0 to plot, shows the layout's `emptyText` (default "No timeline"),
 * never the raw JSON, never an empty chart and never a throw. Read-only.
 * The chart sits in `ChartThemeBridge` so its chrome follows the v9 theme.
 *
 * Fluent v9 tokens only (ADR-021); React 16/17 safe.
 */

import * as React from 'react';
import { makeStyles, tokens } from '@fluentui/react-components';
import { BarChart, ChartThemeBridge, StackedBarChart } from '@spaarke/visuals';
import type { IAggregatedDataPoint, IStackedBarPoint, IStackedBarSeries } from '@spaarke/visuals';
import { parseTimelineSeries, parseTimelineStacks } from '@spaarke/ui-components/dist/utils/timelineSeries';
import { NO_TIMELINE_TEXT_DEFAULT } from './recordSectionConfig';
import type { RecordSectionTimelineConfig } from './recordSectionConfig';

/** Default empty-state text for a timeline cell (a layout may set its own `emptyText`). */
export const NO_TIMELINE_TEXT = NO_TIMELINE_TEXT_DEFAULT;

/**
 * Stacked series colours by layout position (task 207): Fluent v9 tokens, so
 * they follow light, dark and high contrast. Position, not data, picks the
 * colour, so a series keeps its colour when another has nothing to show.
 */
export const TIMELINE_STACK_COLORS: readonly string[] = [
  tokens.colorBrandBackground,
  tokens.colorPaletteMarigoldBorderActive,
  tokens.colorPaletteTealBorderActive,
  tokens.colorPaletteBerryBorderActive,
  tokens.colorPalettePurpleBorderActive,
];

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
  /** The record's values, for the layout's record-based series (task 207). */
  values?: Record<string, unknown> | null;
}

/** Map parsed points to the `@spaarke/visuals` data-point shape. */
export function toChartData(value: unknown, timeline?: RecordSectionTimelineConfig): IAggregatedDataPoint[] {
  return parseTimelineSeries(value, { labelKey: timeline?.labelKey, valueKey: timeline?.valueKey }).map(point => ({
    label: point.label,
    value: point.value,
    fieldValue: point.label,
  }));
}

/** What a timeline cell draws: nothing (the empty text), one series, or a stack. */
export type TimelineModel =
  | { readonly kind: 'empty' }
  | { readonly kind: 'bars'; readonly data: IAggregatedDataPoint[] }
  | { readonly kind: 'stacked'; readonly series: IStackedBarSeries[]; readonly points: IStackedBarPoint[] };

/**
 * The "yyyy-MM" month of a date value as the record read returns it: a
 * DateOnly column's "yyyy-MM-dd" string (or an ISO date-time string, taken as
 * written). Anything else: undefined.
 */
export function monthOf(raw: unknown): string | undefined {
  if (typeof raw !== 'string') return undefined;
  const match = /^(\d{4})-(\d{2})/.exec(raw);
  return match ? `${match[1]}-${match[2]}` : undefined;
}

/**
 * Decide what a timeline cell draws (task 207).
 *
 * Without `timeline.series`: one series (`valueKey`) as before. With it: one
 * stacked column per stored series key, then one per `fieldSeries` (the
 * record's value in the bar of its date's month). A series that is 0 in every
 * bar is left out of the chart and the legend, so a value stored before a
 * series existed draws only the series it has. Nothing above 0 to plot (or a
 * malformed value): `empty`, so the cell shows its one-line text instead of an
 * empty chart area.
 */
export function buildTimelineModel(
  value: unknown,
  timeline?: RecordSectionTimelineConfig,
  values?: Record<string, unknown> | null
): TimelineModel {
  const series = timeline?.series ?? [];
  if (series.length === 0) {
    const data = toChartData(value, timeline);
    return data.some(point => point.value !== 0) ? { kind: 'bars', data } : { kind: 'empty' };
  }

  const stacks = parseTimelineStacks(value, { labelKey: timeline?.labelKey, seriesKeys: series.map(s => s.key) });
  if (stacks.points.length === 0) return { kind: 'empty' };

  const columns: { label: string; color: string; values: number[] }[] = series.map((s, index) => ({
    label: s.label,
    color: TIMELINE_STACK_COLORS[index % TIMELINE_STACK_COLORS.length],
    values: stacks.points.map(point => point.values[index]),
  }));
  (timeline?.fieldSeries ?? []).forEach((s, index) => {
    const amount = values?.[s.valueField];
    const month = monthOf(values?.[s.dateField]);
    const usable = typeof amount === 'number' && Number.isFinite(amount) && month !== undefined;
    columns.push({
      label: s.label,
      color: TIMELINE_STACK_COLORS[(series.length + index) % TIMELINE_STACK_COLORS.length],
      values: stacks.points.map(point => (usable && point.label === month ? (amount as number) : 0)),
    });
  });

  const shown = columns.filter(column => column.values.some(v => v !== 0));
  if (shown.length === 0) return { kind: 'empty' };
  return {
    kind: 'stacked',
    series: shown.map(column => ({ label: column.label, color: column.color })),
    points: stacks.points.map((point, row) => ({
      label: point.label,
      values: shown.map(column => column.values[row]),
    })),
  };
}

export const TimelineFieldCell: React.FC<ITimelineFieldCellProps> = ({ label, span, value, timeline, values }) => {
  const styles = useStyles();
  const model = React.useMemo(() => buildTimelineModel(value, timeline, values), [value, timeline, values]);

  return (
    <div
      className={styles.root}
      style={{ gridColumn: `span ${span}` }}
      data-testid="record-section-timeline-field"
      data-span={span}
    >
      <div className={styles.label}>{label}</div>
      {model.kind === 'empty' ? (
        <div className={styles.empty} data-testid="record-section-timeline-empty">
          {timeline?.emptyText ?? NO_TIMELINE_TEXT}
        </div>
      ) : (
        // The bridge makes react-charting's v8-styled chrome (axis text, gridlines,
        // legend, tooltip) follow the active v9 theme: light, dark or high contrast.
        <ChartThemeBridge>
          {model.kind === 'stacked' ? (
            <StackedBarChart series={model.series} points={model.points} height={TIMELINE_CHART_HEIGHT} />
          ) : (
            <BarChart data={model.data} height={TIMELINE_CHART_HEIGHT} showLegend={false} />
          )}
        </ChartThemeBridge>
      )}
    </div>
  );
};
