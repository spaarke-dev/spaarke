/**
 * Jest stand-in for `@spaarke/visuals` (mapped in jest.config.js).
 *
 * The real `BarChart` pulls in `@fluentui/react-charting` (ESM, SCSS, d3) and is
 * tested where it lives (Spaarke.Visuals, VisualHost). This suite tests what the
 * RecordSection control owns: which rows it hands the chart. The stub renders
 * those rows as data attributes so a test can read them.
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

export type IAggregatedDataPoint = IStubPoint & { fieldValue: unknown };
