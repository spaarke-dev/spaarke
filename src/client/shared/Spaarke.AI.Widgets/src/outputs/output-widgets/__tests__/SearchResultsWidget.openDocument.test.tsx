/**
 * SearchResultsWidget — a hit's title opens the document's record when the host supplies `data.openDocument` (#4237).
 *
 * ADR-038 unit tier; titles are synthetic.
 *   - documentId + host callback + no url -> a button that calls the callback with that hit's documentId
 *   - no documentId, or no host callback  -> plain text (no dead link; the Copilot and Xrm-less hosts)
 *   - url present                         -> the existing anchor, unchanged
 */

import React from 'react';
import '@testing-library/jest-dom';
import { fireEvent } from '@testing-library/react';
import SearchResultsWidget from '../SearchResultsWidget';
import type { SearchResultItem } from '../SearchResultsWidget';
import { renderWithTheme, webLightTheme } from '../../__tests__/test-utils';

const hit = (over: Partial<SearchResultItem> & { id: string }): SearchResultItem => ({
  title: `Synthetic document ${over.id}`,
  excerpt: 'Synthetic excerpt',
  score: 0.9,
  ...over,
});

const render = (results: SearchResultItem[], openDocument?: (documentId: string) => void) =>
  renderWithTheme(<SearchResultsWidget data={{ query: 'q', results, openDocument }} />, webLightTheme);

describe('SearchResultsWidget — title opens the record (#4237)', () => {
  it('a hit with a documentId renders its title as a button that calls the host callback with that documentId', () => {
    const openDocument = jest.fn();
    const { getByRole } = render(
      [hit({ id: 'h1', documentId: 'doc-1' }), hit({ id: 'h2', documentId: 'doc-2' })],
      openDocument
    );

    fireEvent.click(getByRole('button', { name: 'Synthetic document h2' }));

    expect(openDocument).toHaveBeenCalledTimes(1);
    expect(openDocument).toHaveBeenCalledWith('doc-2');
  });

  it('a hit without a documentId renders plain text, not a button', () => {
    const { queryByRole, getByText } = render([hit({ id: 'h1' })], jest.fn());
    expect(getByText('Synthetic document h1')).toBeInTheDocument();
    expect(queryByRole('button')).toBeNull();
    expect(queryByRole('link')).toBeNull();
  });

  it('with no host callback every title is plain text (Copilot and Xrm-less hosts)', () => {
    const { queryByRole, getByText } = render([hit({ id: 'h1', documentId: 'doc-1' })], undefined);
    expect(getByText('Synthetic document h1')).toBeInTheDocument();
    expect(queryByRole('button')).toBeNull();
    expect(queryByRole('link')).toBeNull();
  });

  it('a hit with a url keeps its anchor; the callback is not used for it', () => {
    const openDocument = jest.fn();
    const { getByRole } = render([hit({ id: 'h1', documentId: 'doc-1', url: 'https://example.com/d' })], openDocument);
    const link = getByRole('link', { name: 'Synthetic document h1' });
    expect(link).toHaveAttribute('href', 'https://example.com/d');
    fireEvent.click(link);
    expect(openDocument).not.toHaveBeenCalled();
  });
});
