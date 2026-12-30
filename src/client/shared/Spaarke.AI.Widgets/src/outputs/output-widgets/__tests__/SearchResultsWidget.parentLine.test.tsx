/**
 * SearchResultsWidget — a hit shows its parent record's name and type under the title (#4237).
 *
 * ADR-038 unit tier; names are synthetic.
 *   - parentEntityName and/or parentEntityType present -> one caption line, "name · type"
 *   - both absent (or blank)                           -> no line
 */

import React from 'react';
import '@testing-library/jest-dom';
import SearchResultsWidget from '../SearchResultsWidget';
import type { SearchResultItem } from '../SearchResultsWidget';
import { renderWithTheme, webLightTheme } from '../../__tests__/test-utils';

const hit = (over: Partial<SearchResultItem> & { id: string }): SearchResultItem => ({
  title: `Synthetic document ${over.id}`,
  excerpt: 'Synthetic excerpt',
  score: 0.9,
  ...over,
});

const render = (results: SearchResultItem[]) =>
  renderWithTheme(<SearchResultsWidget data={{ query: 'q', results }} />, webLightTheme);

describe('SearchResultsWidget — parent record line (#4237)', () => {
  it('shows the parent name and type as one line under the title', () => {
    const { getByText } = render([
      hit({ id: 'h1', parentEntityName: 'Synthetic matter', parentEntityType: 'sprk_matter' }),
    ]);
    expect(getByText('Synthetic matter · sprk_matter')).toBeInTheDocument();
  });

  it('shows only the part that is present', () => {
    const { getByText } = render([hit({ id: 'h1', parentEntityName: 'Synthetic matter' })]);
    expect(getByText('Synthetic matter')).toBeInTheDocument();
  });

  it('negative: omits the line when both are absent or blank', () => {
    const { queryByText, container } = render([
      hit({ id: 'h1' }),
      hit({ id: 'h2', parentEntityName: ' ', parentEntityType: '' }),
    ]);
    expect(queryByText(/·/)).not.toBeInTheDocument();
    // Title, excerpt, score badge only: no caption element rendered for the parent line.
    expect(container.querySelectorAll('.fui-CardHeader__description')).toHaveLength(0);
  });
});
