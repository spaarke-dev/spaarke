/**
 * AISummaryDialogFrame — the frame behind the to-do and activity-feed "AI Summary" dialogs (#3122).
 *
 * Pins what both dialogs rely on: the title row and header dismiss button, the exclusive
 * loading / error / result states, the footer slot, the Analysis card and the suggested-action
 * rows. Each dialog's own text and buttons are pinned next to the dialog (the to-do dialog in
 * `@spaarke/smart-todo-components`, the feed dialog in the SpaarkeAi suite that bundles
 * LegalWorkspace).
 */

import * as React from 'react';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ArrowUpRegular, FolderOpenRegular } from '@fluentui/react-icons';
import {
  AISummaryAnalysisCard,
  AISummaryDialogFrame,
  AISuggestedActionsList,
  type IAISummaryDialogFrameProps,
} from '../AISummaryDialogFrame';

function renderFrame(overrides: Partial<IAISummaryDialogFrameProps> = {}) {
  const props: IAISummaryDialogFrameProps = {
    isOpen: true,
    onClose: jest.fn(),
    onRetry: jest.fn(),
    isLoading: false,
    error: null,
    footer: <button type="button">Footer button</button>,
    children: <div>Result body</div>,
    ...overrides,
  };
  render(
    <FluentProvider theme={webLightTheme}>
      <AISummaryDialogFrame {...props} />
    </FluentProvider>
  );
  return props;
}

const dialog = () => screen.getByRole('dialog');

describe('AISummaryDialogFrame', () => {
  it('renders nothing while closed', () => {
    renderFrame({ isOpen: false });
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('shows the AI Summary title, the title add-on and the content above the body', () => {
    renderFrame({ titleAddon: <span>add-on</span>, beforeBody: <p>before body</p> });
    expect(dialog()).toHaveTextContent('AI Summary');
    expect(dialog()).toHaveTextContent('add-on');
    expect(dialog()).toHaveTextContent('before body');
  });

  it('puts the header dismiss button first and the footer last', () => {
    renderFrame();
    const buttons = within(dialog()).getAllByRole('button');
    expect(buttons[0]).toHaveAttribute('aria-label', 'Close AI Summary dialog');
    expect(buttons[buttons.length - 1]).toHaveTextContent('Footer button');
  });

  it('renders no footer row when no footer is given', () => {
    renderFrame({ footer: undefined });
    const buttons = within(dialog()).getAllByRole('button');
    expect(buttons).toHaveLength(1);
    expect(dialog().querySelector('.fui-DialogActions')).toBeNull();
    expect(buttons[0]).toHaveAttribute('aria-label', 'Close AI Summary dialog');
  });

  it('closes from the header dismiss button', () => {
    const props = renderFrame();
    fireEvent.click(within(dialog()).getByLabelText('Close AI Summary dialog'));
    expect(props.onClose).toHaveBeenCalledTimes(1);
  });

  it('shows the result body when nothing is loading and nothing failed', () => {
    renderFrame();
    expect(dialog()).toHaveTextContent('Result body');
    expect(dialog()).not.toHaveTextContent('Analyzing');
  });

  it('shows only the busy indicator while loading — neither the error nor the body', () => {
    renderFrame({ isLoading: true, error: 'ignored' });
    expect(dialog()).toHaveTextContent('Analyzing…');
    expect(dialog().querySelector('[aria-busy="true"]')).not.toBeNull();
    expect(dialog()).not.toHaveTextContent('Result body');
    expect(dialog()).not.toHaveTextContent('ignored');
  });

  it('shows the error with a Retry button instead of the body', () => {
    const props = renderFrame({ error: 'The AI service is unavailable.' });
    expect(dialog()).toHaveTextContent('The AI service is unavailable.');
    expect(dialog()).not.toHaveTextContent('Result body');
    fireEvent.click(within(dialog()).getByText('Retry'));
    expect(props.onRetry).toHaveBeenCalledTimes(1);
    expect(props.onClose).not.toHaveBeenCalled();
  });

  it('shows an empty body when there is no child, no error and no load', () => {
    renderFrame({ children: null });
    expect(dialog()).toHaveTextContent('AI Summary');
    expect(dialog()).not.toHaveTextContent('Analyzing');
    expect(within(dialog()).getAllByRole('button')).toHaveLength(2);
  });

  it.each(['narrow', 'wide'] as const)('renders every state in the %s size', size => {
    renderFrame({ size, titleAddon: <span>add-on</span> });
    expect(dialog()).toHaveTextContent('Result body');
  });
});

describe('AISummaryAnalysisCard', () => {
  const renderCard = (props: Partial<React.ComponentProps<typeof AISummaryAnalysisCard>> = {}) =>
    render(
      <FluentProvider theme={webLightTheme}>
        <AISummaryAnalysisCard text="The analysis." isMockData={false} {...props} />
      </FluentProvider>
    );

  it('shows the Analysis heading, the text and the extra content, in that order', () => {
    const { container } = renderCard({ children: <span>extra</span> });
    const text = container.textContent ?? '';
    expect(text.indexOf('Analysis')).toBeLessThan(text.indexOf('The analysis.'));
    expect(text.indexOf('The analysis.')).toBeLessThan(text.indexOf('extra'));
    expect(text).not.toContain('Preview data');
  });

  it('shows the preview notice after the extra content only for mock data', () => {
    const { container } = renderCard({ isMockData: true, children: <span>extra</span> });
    const text = container.textContent ?? '';
    expect(text).toContain('Preview data — connect to BFF for live AI analysis');
    expect(text.indexOf('extra')).toBeLessThan(text.indexOf('Preview data'));
  });
});

describe('AISuggestedActionsList', () => {
  const actions = [
    { id: 'raise', label: 'Raise priority', icon: <ArrowUpRegular aria-hidden="true" /> },
    { id: 'open', label: 'Open matter', icon: <FolderOpenRegular aria-hidden="true" /> },
  ];

  it('renders nothing when there are no actions', () => {
    const { container } = render(<AISuggestedActionsList actions={[]} onActionClick={jest.fn()} />);
    expect(container).toBeEmptyDOMElement();
  });

  it('lists the actions in order under the Suggested actions label', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <AISuggestedActionsList actions={actions} onActionClick={jest.fn()} />
      </FluentProvider>
    );
    expect(screen.getByText('Suggested actions')).toBeTruthy();
    const list = screen.getByRole('list', { name: 'Suggested actions' });
    expect(
      within(list)
        .getAllByRole('listitem')
        .map(li => li.textContent)
    ).toEqual(['Raise priority', 'Open matter']);
  });

  it('hands the clicked action id to onActionClick', () => {
    const onActionClick = jest.fn();
    render(
      <FluentProvider theme={webLightTheme}>
        <AISuggestedActionsList actions={actions} onActionClick={onActionClick} />
      </FluentProvider>
    );
    fireEvent.click(screen.getByText('Open matter'));
    expect(onActionClick).toHaveBeenCalledTimes(1);
    expect(onActionClick).toHaveBeenCalledWith('open');
  });
});
