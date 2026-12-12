/**
 * Jest stand-in for `@spaarke/visuals` (mapped in jest.config.js).
 *
 * The real `BarChart` pulls in `@fluentui/react-charting` (ESM, SCSS, d3) and is
 * tested where it lives (Spaarke.Visuals, VisualHost). This suite tests what the
 * RecordSection control owns: which rows it hands the chart. The stub renders
 * those rows as data attributes so a test can read them.
 *
 * `ChartThemeBridge` is a pass-through marked with a test id, so a test can
 * assert the chart is wrapped in it (its theming is tested in Spaarke.Visuals).
 */

import * as React from 'react';

interface IStubPoint {
  label: string;
  value: number;
}

export const BarChart: React.FC<{ data: IStubPoint[]; height?: number }> = ({ data, height }) => (
  <div data-testid="visuals-bar-chart" data-height={height}>
    {data.map(point => (
      <span key={point.label} data-testid="visuals-bar" data-label={point.label} data-value={point.value} />
    ))}
  </div>
);

interface IStubStackSeries {
  label: string;
  color?: string;
}

interface IStubStackPoint {
  label: string;
  values: number[];
}

/** Task 207: the stacked chart's series and bars as data attributes (values joined with "|"). */
export const StackedBarChart: React.FC<{ series: IStubStackSeries[]; points: IStubStackPoint[]; height?: number }> = ({
  series,
  points,
  height,
}) => (
  <div data-testid="visuals-stacked-bar-chart" data-height={height}>
    {series.map(s => (
      <span key={s.label} data-testid="visuals-stack-series" data-label={s.label} data-color={s.color} />
    ))}
    {points.map(point => (
      <span
        key={point.label}
        data-testid="visuals-stack"
        data-label={point.label}
        data-values={point.values.join('|')}
      />
    ))}
  </div>
);

export const ChartThemeBridge: React.FC<{ children?: React.ReactNode }> = ({ children }) => (
  <div data-testid="visuals-chart-theme-bridge">{children}</div>
);

export type IAggregatedDataPoint = IStubPoint & { fieldValue: unknown };
