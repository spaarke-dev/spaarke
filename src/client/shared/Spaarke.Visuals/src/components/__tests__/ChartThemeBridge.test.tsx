/**
 * ChartThemeBridge — react-charting's v8-styled chrome follows the v9 theme.
 *
 * Real react-charting (no mock): the chart's axis styles are merge-styles rules
 * built from the v8 theme `styled()` resolves. Inside the bridge they must carry
 * the Fluent v9 token CSS variables; outside it they keep the v8 light default
 * (`#323130` = v8 `neutralPrimary` / `bodyText`), i.e. `BarChart` is unchanged.
 */
import * as React from 'react';
import { render } from '@testing-library/react';
import { FluentProvider, tokens, webDarkTheme } from '@fluentui/react-components';
import { BarChart } from '../BarChart';
import { ChartThemeBridge, getChartBridgeTheme } from '../ChartThemeBridge';
import type { IAggregatedDataPoint } from '../../types';

const V8_LIGHT_BODY_TEXT = '#323130';

const data: IAggregatedDataPoint[] = [
  { label: 'Jan', value: 100, fieldValue: 'jan' },
  { label: 'Feb', value: 150, fieldValue: 'feb' },
];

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

/** The non-media rule `.{cls} {element} {...}` (not the forced-colors one). */
function ruleFor(cls: string, element: 'text' | 'line'): string {
  const rule = allCssRules().find(r => r.startsWith(`.${cls} ${element} {`));
  if (!rule) throw new Error(`no rule for .${cls} ${element}`);
  return rule;
}

describe('ChartThemeBridge', () => {
  it('styles the chart axis text and gridlines with v9 token variables, not v8 light hex', () => {
    const { container } = render(
      <FluentProvider theme={webDarkTheme}>
        <ChartThemeBridge>
          <BarChart data={data} />
        </ChartThemeBridge>
      </FluentProvider>
    );

    for (const axis of ['xAxis', 'yAxis'] as const) {
      const cls = axisClass(container, axis);
      const text = ruleFor(cls, 'text');
      const line = ruleFor(cls, 'line');
      expect(text).toContain(`fill: ${tokens.colorNeutralForeground1}`);
      expect(line).toContain(`stroke: ${tokens.colorNeutralForeground1}`);
      expect(text).not.toContain(V8_LIGHT_BODY_TEXT);
      expect(line).not.toContain(V8_LIGHT_BODY_TEXT);
    }
  });

  it('leaves BarChart unchanged without the bridge (v8 light default)', () => {
    const { container } = render(
      <FluentProvider theme={webDarkTheme}>
        <BarChart data={data} />
      </FluentProvider>
    );

    const cls = axisClass(container, 'xAxis');
    expect(ruleFor(cls, 'text')).toContain(`fill: ${V8_LIGHT_BODY_TEXT}`);
    expect(ruleFor(cls, 'text')).not.toContain('var(--');
  });

  it('adds no DOM of its own', () => {
    const { container } = render(
      <ChartThemeBridge>
        <span data-testid="child">x</span>
      </ChartThemeBridge>
    );

    expect(container.childNodes).toHaveLength(1);
    expect((container.firstChild as HTMLElement).getAttribute('data-testid')).toBe('child');
  });

  it('maps the v8 semantic colours the charts read to v9 tokens', () => {
    const theme = getChartBridgeTheme();
    expect(theme.semanticColors.bodyText).toBe(tokens.colorNeutralForeground1);
    expect(theme.semanticColors.bodySubtext).toBe(tokens.colorNeutralForeground2);
    expect(theme.semanticColors.bodyBackground).toBe(tokens.colorNeutralBackground1);
    expect(theme.semanticColors.menuDivider).toBe(tokens.colorNeutralStroke2);
    expect(theme.semanticColors.buttonBackground).toBe(tokens.colorNeutralBackground1);
    expect(theme.semanticColors.buttonBorder).toBe(tokens.colorNeutralStroke1);
    expect(theme.semanticColors.focusBorder).toBe(tokens.colorStrokeFocus2);
    expect(theme.palette.neutralPrimary).toBe(tokens.colorNeutralForeground1);
    expect(theme.palette.black).toBe(tokens.colorNeutralForeground1);
    expect(theme.palette.white).toBe(tokens.colorNeutralBackground1);
    expect(theme.palette.themePrimary).toBe(tokens.colorBrandBackground);
  });
});
