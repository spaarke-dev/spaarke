/**
 * SearchResultsWidget — a hit's title calls the host's citation handler with its documentId (#4237).
 *
 * The BFF's search payload carries `documentId` but no `url`. The workspace wrapper always passes the widget the
 * `useCitationLink` handler (the one chat citations use); a hit with a documentId and no url now makes its title a
 * button that calls it. Covers:
 *   - the widget calls `onLink(documentId)` on a title click;
 *   - a hit without a documentId (or any hit when the host passes no `onLink`) has no action, and a hit with a `url`
 *     keeps its anchor;
 *   - through the real workspace wrapper + bus, the click dispatches the same `context_highlight` event as
 *     `handleCitationClick` for that id.
 *
 * Titles and ids are synthetic.
 */

import React from 'react';
import '@testing-library/jest-dom';
import { fireEvent, render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import SearchResultsWidget from '../SearchResultsWidget';
import { PaneEventBus } from '../../../events/PaneEventBus';
import { PaneEventBusProvider } from '../../../events/PaneEventBusContext';
import type { ContextPaneEvent } from '../../../events/PaneEventTypes';
import { handleCitationClick } from '../../../interactions/CitationLinkHandler';
import { createWorkspaceWrapper } from '../../../widgets/workspace/WorkspaceWidgetWrapper';

const DATA = {
  query: 'indemnity',
  results: [
    { id: 'hit-1', title: 'Synthetic alpha', excerpt: 'a', score: 0.9, documentId: 'doc-alpha' },
    { id: 'hit-2', title: 'Synthetic beta', excerpt: 'b', score: 0.8 },
    { id: 'hit-3', title: 'Synthetic gamma', excerpt: 'c', score: 0.7, documentId: 'doc-gamma', url: 'https://example.test/g' },
  ],
};

function withTheme(ui: React.ReactElement): React.ReactElement {
  return <FluentProvider theme={webLightTheme}>{ui}</FluentProvider>;
}

describe('SearchResultsWidget — open a hit through the citation handler (#4237)', () => {
  it('a title click calls onLink with the hit’s documentId', () => {
    const onLink = jest.fn();
    render(withTheme(<SearchResultsWidget data={DATA} onLink={onLink} />));

    fireEvent.click(screen.getByRole('button', { name: 'Synthetic alpha' }));

    expect(onLink).toHaveBeenCalledTimes(1);
    expect(onLink).toHaveBeenCalledWith('doc-alpha');
  });

  it('negative: a hit without a documentId has no action; a hit with a url keeps its anchor and is not a button', () => {
    const onLink = jest.fn();
    render(withTheme(<SearchResultsWidget data={DATA} onLink={onLink} />));

    // Only the first hit is a button.
    expect(screen.getAllByTestId('search-result-open')).toHaveLength(1);
    expect(screen.queryByRole('button', { name: 'Synthetic beta' })).not.toBeInTheDocument();
    expect(screen.getByText('Synthetic beta')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Synthetic gamma' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Synthetic gamma' })).toHaveAttribute('href', 'https://example.test/g');
    expect(onLink).not.toHaveBeenCalled();
  });

  it('negative: with no onLink from the host, no title is a button', () => {
    render(withTheme(<SearchResultsWidget data={DATA} />));

    expect(screen.queryAllByTestId('search-result-open')).toHaveLength(0);
    expect(screen.getByText('Synthetic alpha')).toBeInTheDocument();
  });

  it('through the workspace wrapper, the click dispatches the same event a citation click does, with that documentId', async () => {
    const bus = new PaneEventBus();
    const received: ContextPaneEvent[] = [];
    bus.subscribe('context', e => received.push(e));

    // What a citation click dispatches for the same id, from the same utility.
    const expected: ContextPaneEvent[] = [];
    handleCitationClick(((_c: 'context', e: ContextPaneEvent) => expected.push(e)) as never, { citationId: 'doc-alpha' });

    const Wrapped = createWorkspaceWrapper(() => import('../SearchResultsWidget') as never, 'SearchResults');
    render(
      withTheme(
        <PaneEventBusProvider bus={bus}>
          <Wrapped data={DATA as never} widgetType="SearchResults" queryParams={{ sessionId: 's', turnId: '0' }} />
        </PaneEventBusProvider>
      )
    );

    fireEvent.click(await screen.findByRole('button', { name: 'Synthetic alpha' }));

    expect(expected).toHaveLength(1);
    expect(received).toEqual(expected);
    expect(received[0]).toMatchObject({ type: 'context_highlight', citationId: 'doc-alpha' });
  });
});
