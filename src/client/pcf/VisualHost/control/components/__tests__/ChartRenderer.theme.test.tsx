/**
 * ChartRenderer — ISS-066: react-charting charts follow the Fluent v9 theme.
 *
 * Real react-charting (no mock). The chart's axis styles are merge-styles rules
 * built from the v8 theme `styled()` resolves. ChartRenderer wraps every visual
 * in `ChartThemeBridge`, so under a v9 theme the axis text / gridlines carry the
 * v9 token CSS variables (which resolve to the dark values under
 * `webDarkTheme`) instead of the v8 light default (`#323130`).
 *
 * Covers every react-charting visual VisualHost renders: bar, line/area, donut.
 */
import * as React from 'react';
import { render } from '@testing-library/react';
import { FluentProvider, tokens, webDarkTheme, webLightTheme } from '@fluentui/react-components';
import { ChartRenderer } from '../ChartRenderer';
import { VisualType } from '../../types';
import type { IChartDefinition, IChartData } from '../../types';

// The self-fetching card visuals pull in @spaarke/ui-components (ESM `marked`,
// not transformable under this jest config); they are irrelevant to charts.
jest.mock('../DueDateCard', () => ({ DueDateCardVisual: () => null }));
jest.mock('../DueDateCardList', () => ({ DueDateCardListVisual: () => null }));

const V8_LIGHT_BODY_TEXT = '#323130';

const chartData: IChartData = {
  dataPoints: [
    { label: 'Jan', value: 100, fieldValue: 'jan' },
    { label: 'Feb', value: 150, fieldValue: 'feb' },
    { label: 'Mar', value: 120, fieldValue: 'mar' },
  ],
  totalRecords: 3,
} as IChartData;

const definition = (visualType: VisualType): IChartDefinition =>
  ({
    sprk_chartdefinitionid: 'cd-1',
    sprk_name: 'Test chart',
    sprk_visualtype: visualType,
  }) as IChartDefinition;

/** Every CSS rule merge-styles has injected into the document. */
function allCssRules(): string[] {
  return Array.from(document.styleSheets).flatMap(sheet => Array.from(sheet.cssRules).map(rule => rule.cssText));
}

/** The merge-styles class (e.g. `xAxis-140`) on the chart's axis `<g>`. */
function axisClass(container: HTMLElement, axis: 'xAxis' | 'yAxis'): string {
  const groups = Array.from(container.querySelectorAll('svg g[class]'));
  for (const g of groups) {
    const cls = (g.getAttribute('class') ?? '').split(/\s+/).find(c => c.startsWith(`${axis}-`));
    if (cls) return cls;
  }
  throw new Error(`no ${axis} group rendered`);
}

function textRuleFor(cls: string): string {
  const rule = allCssRules().find(r => r.startsWith(`.${cls} text {`));
  if (!rule) throw new Error(`no text rule for .${cls}`);
  return rule;
}

const renderChart = (visualType: VisualType, theme: typeof webDarkTheme) =>
  render(
    <FluentProvider theme={theme}>
      <ChartRenderer chartDefinition={definition(visualType)} chartData={chartData} height={300} />
    </FluentProvider>
  );

describe('ChartRenderer theme bridge (ISS-066)', () => {
  const axisCharts: Array<[string, VisualType]> = [
    ['BarChart', VisualType.BarChart],
    ['LineChart', VisualType.LineChart],
    ['AreaChart', VisualType.AreaChart],
  ];

  it.each(axisCharts)('%s axis text uses the v9 token variable under a dark theme, not v8 light hex', (_n, type) => {
    const { container } = renderChart(type, webDarkTheme);
    const text = textRuleFor(axisClass(container, 'xAxis'));
    expect(text).toContain(`fill: ${tokens.colorNeutralForeground1}`);
    expect(text).not.toContain(V8_LIGHT_BODY_TEXT);
  });

  it.each(axisCharts)('%s keeps the same token-variable styling under the light theme', (_n, type) => {
    const { container } = renderChart(type, webLightTheme);
    const text = textRuleFor(axisClass(container, 'xAxis'));
    // Variables resolve against the active v9 theme, so light stays light.
    expect(text).toContain(`fill: ${tokens.colorNeutralForeground1}`);
    expect(text).not.toContain(V8_LIGHT_BODY_TEXT);
  });

  it('DonutChart centre text uses the v9 token variable under a dark theme, not v8 light hex', () => {
    const { container } = renderChart(VisualType.DonutChart, webDarkTheme);
    const centre = container.querySelector('svg text[class*="insideDonutString"]');
    expect(centre).not.toBeNull();
    const cls = (centre as Element)
      .getAttribute('class')!
      .split(/\s+/)
      .find(c => c.startsWith('insideDonutString'))!;
    const rule = allCssRules().find(r => r.startsWith(`.${cls} {`));
    expect(rule).toBeDefined();
    expect(rule).toContain(`fill: ${tokens.colorNeutralForeground1}`);
    expect(rule).not.toContain(V8_LIGHT_BODY_TEXT);
  });
});
