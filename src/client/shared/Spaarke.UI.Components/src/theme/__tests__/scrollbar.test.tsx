/**
 * Canonical scrollbar styles (ADR-051) — shape tests for the auto-hide variant
 * and a render test proving a component that spreads it renders.
 */
import * as React from 'react';
import { render, screen } from '@testing-library/react';
import { FluentProvider, makeStyles, tokens, webLightTheme } from '@fluentui/react-components';
import { autoHideScrollbarStyle, thinScrollbarStyle } from '../scrollbar';
import * as themeBarrel from '../index';

type Slot = Record<string, unknown>;
const style = autoHideScrollbarStyle as Slot;
const slot = (key: string): Slot => style[key] as Slot;

describe('autoHideScrollbarStyle', () => {
  it('is exported from the theme barrel', () => {
    expect(themeBarrel.autoHideScrollbarStyle).toBe(autoHideScrollbarStyle);
  });

  it('hides the thumb at rest but keeps the thin width reserved', () => {
    expect(style.scrollbarWidth).toBe('thin');
    expect(style.scrollbarColor).toBe('transparent transparent');
    expect(slot('::-webkit-scrollbar')).toEqual({ width: '8px', height: '8px' });
    expect(slot('::-webkit-scrollbar-track')).toEqual({ backgroundColor: 'transparent' });
    expect(slot('::-webkit-scrollbar-thumb')).toEqual({
      backgroundColor: 'transparent',
      borderRadius: tokens.borderRadiusMedium,
    });
  });

  it('keeps the same width as the always-visible thin scrollbar (no layout shift between variants)', () => {
    const thin = thinScrollbarStyle as Slot;
    expect(style.scrollbarWidth).toBe(thin.scrollbarWidth);
    expect(slot('::-webkit-scrollbar')).toEqual(thin['::-webkit-scrollbar']);
  });

  it.each([':hover', ':focus-within'])('reveals the token thumb on %s', state => {
    const revealed = slot(state);
    expect(revealed.scrollbarColor).toBe(`${tokens.colorNeutralStroke1} transparent`);
    expect(revealed['::-webkit-scrollbar-thumb']).toEqual({ backgroundColor: tokens.colorNeutralStroke1 });
  });

  it('uses the hover token when the revealed thumb itself is hovered', () => {
    expect(slot(':hover')['::-webkit-scrollbar-thumb:hover']).toEqual({
      backgroundColor: tokens.colorNeutralStroke1Hover,
    });
  });

  it('never changes width on reveal (only colour) so content does not shift', () => {
    for (const state of [':hover', ':focus-within']) {
      const revealed = slot(state);
      expect(revealed).not.toHaveProperty('scrollbarWidth');
      expect(revealed).not.toHaveProperty('::-webkit-scrollbar');
    }
  });

  it('uses semantic tokens or transparent only — no hex or rgb colours (ADR-021)', () => {
    const serialized = JSON.stringify(autoHideScrollbarStyle);
    expect(serialized).not.toMatch(/#[0-9a-f]{3,8}\b/i);
    expect(serialized).not.toMatch(/rgba?\(/i);
  });
});

const useStyles = makeStyles({
  pane: { overflowY: 'auto', maxHeight: '120px', ...autoHideScrollbarStyle },
});

const Pane: React.FC = () => {
  const styles = useStyles();
  return (
    <div data-testid="pane" className={styles.pane}>
      <p>Line one</p>
      <p>Line two</p>
    </div>
  );
};

describe('a component spreading autoHideScrollbarStyle', () => {
  it('renders its content with a generated class', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <Pane />
      </FluentProvider>
    );
    const pane = screen.getByTestId('pane');
    expect(pane).toHaveTextContent('Line one');
    expect(pane.className).not.toBe('');
  });

  it('emits CSS that reveals the thumb on hover and focus-within', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <Pane />
      </FluentProvider>
    );
    const css = Array.from(document.querySelectorAll('style'))
      .map(el => {
        const rules = el.sheet ? Array.from(el.sheet.cssRules).map(r => r.cssText) : [];
        return `${el.textContent ?? ''}\n${rules.join('\n')}`;
      })
      .join('\n');
    expect(css).toMatch(/:hover\s*\{[^}]*scrollbar-color/);
    expect(css).toMatch(/:focus-within\s*\{[^}]*scrollbar-color/);
    expect(css).toMatch(/scrollbar-color:\s*transparent transparent/);
  });
});
