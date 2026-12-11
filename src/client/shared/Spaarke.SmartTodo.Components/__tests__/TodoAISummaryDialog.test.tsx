/**
 * TodoAISummaryDialog — behaviour pin for the to-do AI Summary dialog (#3122).
 *
 * The dialog composes the shared AI-summary frame from `@spaarke/ui-components`
 * (`components/AISummaryDialog`). This file pins what the user sees and does in the
 * to-do dialog — its text, its buttons and their order, and its loading / error / empty /
 * result states — so a change to the shared frame that alters this dialog fails here.
 * The frame's own contract is tested next to it in `@spaarke/ui-components`.
 *
 * `@spaarke/ui-components` is mocked to the frame's SOURCE: the package's other suites mock
 * this barrel because it needs a built `dist` (see `Header.test.tsx`); the frame has no such
 * dependency, so the mock hands the dialog the real component.
 *
 * Manual render harness (react-dom/client + act) — this package has no @testing-library/react.
 */

jest.mock('@spaarke/ui-components', () => require('../../Spaarke.UI.Components/src/components/AISummaryDialog'), {
  virtual: true,
});

import '@testing-library/jest-dom';
import * as React from 'react';
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { TodoAISummaryDialog, type ITodoAISummaryDialogProps } from '../src/components/SmartToDo/TodoAISummaryDialog';
import type { ITodoScoringResult } from '../src/types/todoScoringTypes';

// eslint-disable-next-line @typescript-eslint/no-explicit-any
(globalThis as any).IS_REACT_ACT_ENVIRONMENT = true;

const RESULT: ITodoScoringResult = {
  priority: { score: 80, level: 'High', factors: [{ name: 'Due date', value: '3 days', points: 20 }] },
  effort: {
    score: 40,
    level: 'Med',
    baseEffort: 30,
    multipliers: [{ name: 'Complex matter', value: 1.3, applied: true }],
  },
  analysis: 'This to-do is due soon and needs a partner review.',
  suggestedActions: [
    { label: 'Raise priority', icon: 'ArrowUpRegular' },
    { label: 'Reassign', icon: 'PersonSwapRegular' },
  ],
  isMockData: false,
};

const MOCK_NOTICE = 'Preview data — connect to BFF for live AI analysis';

interface Harness {
  props: ITodoAISummaryDialogProps;
  unmount: () => void;
}

let mounted: Array<() => void> = [];

function renderDialog(overrides: Partial<ITodoAISummaryDialogProps> = {}): Harness {
  const props: ITodoAISummaryDialogProps = {
    isOpen: true,
    eventTitle: 'Review the lease amendment',
    result: RESULT,
    isLoading: false,
    error: null,
    onClose: jest.fn(),
    onRetry: jest.fn(),
    ...overrides,
  };
  const host = document.createElement('div');
  document.body.appendChild(host);
  let root: Root;
  act(() => {
    root = createRoot(host);
    root.render(
      <FluentProvider theme={webLightTheme}>
        <TodoAISummaryDialog {...props} />
      </FluentProvider>
    );
  });
  const unmount = () => {
    act(() => root.unmount());
    host.remove();
  };
  mounted.push(unmount);
  return { props, unmount };
}

const surface = (): HTMLElement => document.body.querySelector('[role="dialog"]') as HTMLElement;
const buttons = (): HTMLButtonElement[] => Array.from(surface().querySelectorAll('button'));
const click = (el: Element) =>
  act(() => {
    (el as HTMLElement).click();
  });

afterEach(() => {
  mounted.forEach(fn => fn());
  mounted = [];
});

describe('TodoAISummaryDialog', () => {
  it('renders nothing while closed', () => {
    renderDialog({ isOpen: false });
    expect(document.body.querySelector('[role="dialog"]')).toBeNull();
  });

  it('shows the title, the to-do title and the footer Close button', () => {
    renderDialog();
    expect(surface()).toHaveTextContent('AI Summary');
    const subtitle = surface().querySelector('[title="Review the lease amendment"]');
    expect(subtitle).toHaveTextContent('Review the lease amendment');
    // header dismiss first, footer Close last
    const labels = buttons().map(b => b.getAttribute('aria-label') ?? b.textContent);
    expect(labels[0]).toBe('Close AI Summary dialog');
    expect(labels[labels.length - 1]).toBe('Close AI Summary dialog');
    expect(buttons()[buttons().length - 1]).toHaveTextContent('Close');
  });

  it('omits the subtitle when there is no to-do title', () => {
    renderDialog({ eventTitle: '' });
    expect(surface().querySelector('[title]')).toBeNull();
  });

  it('shows the scoring cards, the analysis and the suggested actions in order', () => {
    renderDialog();
    const text = surface().textContent ?? '';
    expect(text).toContain('Priority');
    expect(text).toContain('Effort');
    expect(text).toContain('Analysis');
    expect(text).toContain(RESULT.analysis);
    expect(text.indexOf('Analysis')).toBeLessThan(text.indexOf('Suggested actions'));
    const list = surface().querySelector('ul[aria-label="Suggested actions"]') as HTMLElement;
    expect(Array.from(list.querySelectorAll('li')).map(li => li.textContent)).toEqual(['Raise priority', 'Reassign']);
    expect(text).not.toContain(MOCK_NOTICE);
  });

  it('shows the preview notice only for mock data', () => {
    renderDialog({ result: { ...RESULT, isMockData: true } });
    expect(surface()).toHaveTextContent(MOCK_NOTICE);
  });

  it('hides the suggested-actions section when the result has none', () => {
    renderDialog({ result: { ...RESULT, suggestedActions: [] } });
    expect(surface()).not.toHaveTextContent('Suggested actions');
    expect(surface().querySelector('ul')).toBeNull();
  });

  it('clicking a suggested action leaves the dialog open', () => {
    const { props } = renderDialog();
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    click(surface().querySelector('li button') as HTMLElement);
    expect(props.onClose).not.toHaveBeenCalled();
  });

  it('shows only the busy indicator while loading', () => {
    renderDialog({ isLoading: true, error: 'ignored', result: RESULT });
    expect(surface()).toHaveTextContent('Analyzing…');
    expect(surface().querySelector('[aria-busy="true"]')).not.toBeNull();
    expect(surface()).not.toHaveTextContent('Analysis');
    expect(surface()).not.toHaveTextContent('ignored');
  });

  it('shows the error with a working Retry and no result', () => {
    const { props } = renderDialog({ error: 'The AI service is unavailable.' });
    expect(surface()).toHaveTextContent('The AI service is unavailable.');
    expect(surface()).not.toHaveTextContent('Analysis');
    const retry = buttons().find(b => b.textContent === 'Retry') as HTMLButtonElement;
    click(retry);
    expect(props.onRetry).toHaveBeenCalledTimes(1);
  });

  it('shows no body at all when there is no result, no error and no load in flight', () => {
    renderDialog({ result: null });
    expect(surface()).toHaveTextContent('AI Summary');
    expect(surface()).not.toHaveTextContent('Analysis');
    expect(surface()).not.toHaveTextContent('Analyzing');
    expect(buttons().map(b => b.getAttribute('aria-label'))).toEqual([
      'Close AI Summary dialog',
      'Close AI Summary dialog',
    ]);
  });

  it('closes from the header dismiss button and from the footer Close button', () => {
    const { props } = renderDialog();
    const [dismiss] = buttons();
    click(dismiss);
    expect(props.onClose).toHaveBeenCalledTimes(1);
    click(buttons()[buttons().length - 1]);
    expect(props.onClose).toHaveBeenCalledTimes(2);
  });
});
