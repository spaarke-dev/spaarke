import * as React from 'react';
import { render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme, tokens } from '@fluentui/react-components';
import { StackedBarChart, toStackedChartData } from '../StackedBarChart';
import { getChartColorPalette } from '../../utils/chartColors';

const series = [{ label: 'Approved', color: tokens.colorBrandBackground }, { label: 'Pending' }, { label: 'Accrued' }];
const points = [
  { label: '2026-11', values: [100, 50, 25] },
  { label: '2026-12', values: [10] },
];

describe('StackedBarChart (ebilling-r1 task 207)', () => {
  it('maps each point to one stack with a segment per series, a missing value as 0', () => {
    const palette = getChartColorPalette().series;
    const data = toStackedChartData(series, points);

    expect(data).toHaveLength(2);
    expect(data[0]).toEqual({
      xAxisPoint: '2026-11',
      chartData: [
        { legend: 'Approved', data: 100, color: tokens.colorBrandBackground },
        { legend: 'Pending', data: 50, color: palette[1] },
        { legend: 'Accrued', data: 25, color: palette[2] },
      ],
    });
    expect(data[1].chartData.map(d => d.data)).toEqual([10, 0, 0]);
  });

  it('renders an SVG chart with a legend entry per series', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <StackedBarChart series={series} points={points} height={180} />
      </FluentProvider>
    );

    expect(document.querySelector('svg')).toBeInTheDocument();
    for (const s of series) {
      expect(screen.getAllByText(s.label).length).toBeGreaterThan(0);
    }
  });

  it('shows a placeholder rather than an empty chart when there are no points', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <StackedBarChart series={series} points={[]} />
      </FluentProvider>
    );

    expect(screen.getByText('No data available')).toBeInTheDocument();
    expect(document.querySelector('svg')).toBeNull();
  });
});
