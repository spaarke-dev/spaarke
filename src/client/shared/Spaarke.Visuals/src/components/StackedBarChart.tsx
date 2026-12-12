/**
 * StackedBarChart Component (ebilling-r1 task 207)
 *
 * Vertical bars with several series stacked per category, and a legend, using
 * Fluent UI Charting `VerticalStackedBarChart`. `BarChart` draws one value per
 * category; a stack needs the stacked chart's own data shape, so this is a
 * separate component rather than a mode of `BarChart`.
 *
 * Read-only: no drill-through. Colours are Fluent v9 tokens (ADR-021): a
 * series' own `color`, else the shared chart palette by series position. Put
 * the chart inside `ChartThemeBridge` so its axis text, legend and tooltip
 * follow the active v9 theme.
 */

import * as React from 'react';
import { useRef, useState, useEffect } from 'react';
import { VerticalStackedBarChart } from '@fluentui/react-charting';
import type { IVerticalStackedChartProps } from '@fluentui/react-charting';
import { makeStyles, tokens, Text } from '@fluentui/react-components';
import { getChartColorPalette } from '../utils/chartColors';

/** One stacked series: its legend text and an optional colour (a token value). */
export interface IStackedBarSeries {
  label: string;
  color?: string;
}

/** One category (bar): its label and one value per series, in series order. */
export interface IStackedBarPoint {
  label: string;
  values: number[];
}

export interface IStackedBarChartProps {
  /** The series, bottom of the stack first. */
  series: IStackedBarSeries[];
  /** The bars, in display order. A missing value reads as 0. */
  points: IStackedBarPoint[];
  /** Chart title */
  title?: string;
  /** Whether to show the legend. Default true. */
  showLegend?: boolean;
  /** Height of the chart in pixels. Default 300. */
  height?: number;
  /** Whether the chart follows its container's width. Default true. */
  responsive?: boolean;
}

const useStyles = makeStyles({
  container: {
    display: 'flex',
    flexDirection: 'column',
    width: '100%',
  },
  title: {
    marginBottom: '2px',
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
  },
  placeholder: {
    color: tokens.colorNeutralForeground3,
  },
});

/** The chart's data: one stack per point, one segment per series, colours resolved. Exported for tests. */
export function toStackedChartData(
  series: IStackedBarSeries[],
  points: IStackedBarPoint[]
): IVerticalStackedChartProps[] {
  const palette = getChartColorPalette().series;
  return points.map(point => ({
    xAxisPoint: point.label,
    chartData: series.map((s, index) => ({
      legend: s.label,
      data: point.values[index] ?? 0,
      color: s.color ?? palette[index % palette.length],
    })),
  }));
}

/**
 * StackedBarChart - Renders categories as vertical bars with stacked series and a legend
 */
export const StackedBarChart: React.FC<IStackedBarChartProps> = ({
  series,
  points,
  title,
  showLegend = true,
  height = 300,
  responsive = true,
}) => {
  const styles = useStyles();
  const containerRef = useRef<HTMLDivElement>(null);
  const [containerWidth, setContainerWidth] = useState<number>(400);

  useEffect(() => {
    if (!responsive || !containerRef.current) return;

    const resizeObserver = new ResizeObserver(entries => {
      for (const entry of entries) {
        setContainerWidth(entry.contentRect.width);
      }
    });

    resizeObserver.observe(containerRef.current);
    return () => resizeObserver.disconnect();
  }, [responsive]);

  const data = React.useMemo(() => toStackedChartData(series, points), [series, points]);

  if (series.length === 0 || points.length === 0) {
    return (
      <div className={styles.container}>
        {title && <Text className={styles.title}>{title}</Text>}
        <Text className={styles.placeholder}>No data available</Text>
      </div>
    );
  }

  return (
    <div className={styles.container} ref={containerRef}>
      {title && <Text className={styles.title}>{title}</Text>}
      <VerticalStackedBarChart
        data={data}
        width={responsive ? containerWidth : undefined}
        height={height}
        hideLegend={!showLegend}
        barWidth={32}
        yAxisTickCount={5}
        chartTitle={title}
      />
    </div>
  );
};
