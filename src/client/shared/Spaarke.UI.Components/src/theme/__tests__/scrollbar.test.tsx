/**
 * Canonical scrollbar styles (ADR-051 A1 — hidden until hover): shape tests for
 * both exports, and render tests proving a component spreading each renders and
 * that Griffel emits the hover / focus-within reveal rules.
 */
import * as React from 'react';
import { render, screen } from '@testing-library/react';
import { FluentProvider, makeStyles, tokens, webLightTheme } from '@fluentui/react-components';
import { thinScrollbarDescendantStyle, thinScrollbarStyle } from '../scrollbar';
import * as themeBarrel from '../index';

type Slot = Record<string, unknown>;
const REVEALED = `${tokens.colorNeutralStroke1} transparent`;

const single = thinScrollbarStyle as Slot;
const desc = thinScrollbarDescendantStyle as Slot;
const at = (style: Slot, key: string): Slot => style[key] as Slot;

const expectNoRawColour = (style: object) => {
  const serialized = JSON.stringify(style);
  expect(serialized).not.toMatch(/#[0-9a-f]{3,8}\b/i);
  expect(serialized).not.toMatch(/rgba?\(/i);
};

describe('theme barrel', () => {
  it('exports both canonical scrollbar styles', () => {
    expect(themeBarrel.thinScrollbarStyle).toBe(thinScrollbarStyle);
    expect(themeBarrel.thinScrollbarDescendantStyle).toBe(thinScrollbarDescendantStyle);
  });
});

describe('thinScrollbarStyle (one scroller)', () => {
  it('hides the thumb at rest but keeps the thin width reserved', () => {
    expect(single.scrollbarWidth).toBe('thin');
    expect(single.scrollbarColor).toBe('transparent transparent');
    expect(at(single, '::-webkit-scrollbar')).toEqual({ width: '8px', height: '8px' });
    expect(at(single, '::-webkit-scrollbar-track')).toEqual({ backgroundColor: 'transparent' });
    expect(at(single, '::-webkit-scrollbar-thumb')).toEqual({
      backgroundColor: 'transparent',
      borderRadius: tokens.borderRadiusMedium,
    });
  });

  it.each([':hover', ':focus-within'])('reveals the token thumb on %s', state => {
    const revealed = at(single, state);
    expect(revealed.scrollbarColor).toBe(REVEALED);
    expect(revealed['::-webkit-scrollbar-thumb']).toEqual({ backgroundColor: tokens.colorNeutralStroke1 });
  });

  it('uses the hover token when the revealed thumb itself is hovered', () => {
    expect(at(single, ':hover')['::-webkit-scrollbar-thumb:hover']).toEqual({
      backgroundColor: tokens.colorNeutralStroke1Hover,
    });
  });

  it('never changes width on reveal (only colour), so content does not shift', () => {
    for (const state of [':hover', ':focus-within']) {
      const revealed = at(single, state);
      expect(revealed).not.toHaveProperty('scrollbarWidth');
      expect(revealed).not.toHaveProperty('::-webkit-scrollbar');
    }
  });

  it('uses semantic tokens or transparent only — no hex or rgb (ADR-021)', () => {
    expectNoRawColour(thinScrollbarStyle);
  });
});

describe('thinScrollbarDescendantStyle (surface root)', () => {
  it('hides every descendant thumb at rest, same width as the single-scroller style', () => {
    expect(at(desc, '& *')).toEqual({ scrollbarWidth: 'thin', scrollbarColor: 'transparent transparent' });
    expect(at(desc, '& *::-webkit-scrollbar')).toEqual(at(single, '::-webkit-scrollbar'));
    expect(at(desc, '& *::-webkit-scrollbar-track')).toEqual({ backgroundColor: 'transparent' });
    expect(at(desc, '& *::-webkit-scrollbar-thumb')).toEqual({
      backgroundColor: 'transparent',
      borderRadius: tokens.borderRadiusMedium,
    });
  });

  it.each([':hover', ':focus-within'])('reveals a descendant scroller thumb on %s', state => {
    expect(at(desc, `& *${state}`)).toEqual({ scrollbarColor: REVEALED });
    expect(at(desc, `& *${state}::-webkit-scrollbar-thumb`)).toEqual({
      backgroundColor: tokens.colorNeutralStroke1,
    });
  });

  it('uses the hover token when a revealed descendant thumb is hovered', () => {
    expect(at(desc, '& *:hover::-webkit-scrollbar-thumb:hover')).toEqual({
      backgroundColor: tokens.colorNeutralStroke1Hover,
    });
  });

  it('uses semantic tokens or transparent only — no hex or rgb (ADR-021)', () => {
    expectNoRawColour(thinScrollbarDescendantStyle);
  });
});

const useStyles = makeStyles({
  pane: { overflowY: 'auto', maxHeight: '120px', ...thinScrollbarStyle },
  root: { height: '200px', overflow: 'hidden', ...thinScrollbarDescendantStyle },
});

const Pane: React.FC = () => {
  const styles = useStyles();
  return (
    <div data-testid="root" className={styles.root}>
      <div data-testid="pane" className={styles.pane}>
        <p>Line one</p>
        <p>Line two</p>
      </div>
    </div>
  );
};

const renderPane = () =>
  render(
    <FluentProvider theme={webLightTheme}>
      <Pane />
    </FluentProvider>
  );

const emittedCss = (): string =>
  Array.from(document.querySelectorAll('style'))
    .map(el => {
      const rules = el.sheet ? Array.from(el.sheet.cssRules).map(r => r.cssText) : [];
      return `${el.textContent ?? ''}\n${rules.join('\n')}`;
    })
    .join('\n');

describe('components spreading the canonical styles', () => {
  it('render their content with generated classes', () => {
    renderPane();
    expect(screen.getByTestId('pane')).toHaveTextContent('Line one');
    expect(screen.getByTestId('pane').className).not.toBe('');
    expect(screen.getByTestId('root').className).not.toBe('');
  });

  it('emit CSS that hides the thumb at rest and reveals it on hover and focus-within', () => {
    renderPane();
    const css = emittedCss();
    expect(css).toMatch(/scrollbar-color:\s*transparent transparent/);
    // single scroller: `.x:hover { scrollbar-color }`
    expect(css).toMatch(/\.[\w-]+:hover\s*\{[^}]*scrollbar-color/);
    expect(css).toMatch(/\.[\w-]+:focus-within\s*\{[^}]*scrollbar-color/);
    // descendant: `.x *:hover { scrollbar-color }`
    expect(css).toMatch(/\*:hover\s*\{[^}]*scrollbar-color/);
    expect(css).toMatch(/\*:focus-within\s*\{[^}]*scrollbar-color/);
  });
});
