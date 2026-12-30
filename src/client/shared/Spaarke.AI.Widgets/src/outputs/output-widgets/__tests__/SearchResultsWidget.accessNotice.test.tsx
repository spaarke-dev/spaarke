/**
 * SearchResultsWidget — says so when the server could not confirm which documents the user may open (#3528).
 *
 *   - empty + ACCESS_CHECK_UNAVAILABLE        -> the message (and a Retry when the host supplies one); never "No results found"
 *   - results + ACCESS_CHECK_UNAVAILABLE (with or without PARTIAL_RESULTS) -> a warning banner above the results
 *   - results + PARTIAL_RESULTS alone         -> an info bar (never `try again`), results still shown
 *   - error with code ACCESS_CHECK_UNAVAILABLE -> the message, not the error text (never a permission error)
 *   - no warning                               -> unchanged
 */

import React from 'react';
import '@testing-library/jest-dom';
import { fireEvent } from '@testing-library/react';
import SearchResultsWidget from '../SearchResultsWidget';
import { renderWithTheme, webLightTheme, mockSearchResultsProps } from '../../__tests__/test-utils';

const UNAVAILABLE = "We couldn't confirm which documents you can open right now. Try again in a moment.";
const PARTIAL = "Some results may be missing because we couldn't confirm your access to them. Try again in a moment.";
const WITHHELD = 'Some results may not be shown. Search within a specific record for a complete list.';

function propsWith(warnings: unknown, results = mockSearchResultsProps().data.results) {
  const base = mockSearchResultsProps();
  return { ...base, data: { ...base.data, results, warnings } as typeof base.data };
}

describe('SearchResultsWidget — access could not be confirmed (#3528)', () => {
  it('empty + ACCESS_CHECK_UNAVAILABLE: says so, never "No results found"', () => {
    const { getByText, queryByText } = renderWithTheme(
      <SearchResultsWidget {...propsWith([{ code: 'ACCESS_CHECK_UNAVAILABLE', message: 'x' }], [])} />,
      webLightTheme
    );

    expect(getByText(UNAVAILABLE)).toBeTruthy();
    expect(queryByText('No results found.')).toBeNull();
    expect(queryByText(/timed out|timeout/i)).toBeNull();
  });

  it('empty + ACCESS_CHECK_UNAVAILABLE as a bare code string works too', () => {
    const { getByText } = renderWithTheme(
      <SearchResultsWidget {...propsWith(['ACCESS_CHECK_UNAVAILABLE'], [])} />,
      webLightTheme
    );
    expect(getByText(UNAVAILABLE)).toBeTruthy();
  });

  it('shows a Retry only when the host supplies one, and it runs the host action', () => {
    const none = renderWithTheme(
      <SearchResultsWidget {...propsWith(['ACCESS_CHECK_UNAVAILABLE'], [])} />,
      webLightTheme
    );
    expect(none.queryByTestId('search-access-retry')).toBeNull();
    none.unmount();

    const onRetry = jest.fn();
    const withRetry = renderWithTheme(
      <SearchResultsWidget {...propsWith(['ACCESS_CHECK_UNAVAILABLE'], [])} onRetry={onRetry} />,
      webLightTheme
    );
    fireEvent.click(withRetry.getByTestId('search-access-retry'));
    expect(onRetry).toHaveBeenCalledTimes(1);
  });

  it('results + ACCESS_CHECK_UNAVAILABLE: a banner above the results, results still shown', () => {
    const { getByText, queryByText } = renderWithTheme(
      <SearchResultsWidget {...propsWith([{ code: 'ACCESS_CHECK_UNAVAILABLE' }])} />,
      webLightTheme
    );

    expect(getByText(PARTIAL)).toBeTruthy();
    expect(getByText('Contract Analysis 2024')).toBeTruthy();
    expect(queryByText(UNAVAILABLE)).toBeNull();
  });

  it('results + PARTIAL_RESULTS alone: an info bar, never "try again", results still shown', () => {
    const { getByText, queryByText, queryByTestId } = renderWithTheme(
      <SearchResultsWidget {...propsWith([{ code: 'PARTIAL_RESULTS' }])} onRetry={jest.fn()} />,
      webLightTheme
    );

    expect(getByText(WITHHELD)).toBeTruthy();
    expect(queryByTestId('search-access-withheld')).toBeTruthy();
    expect(getByText('Contract Analysis 2024')).toBeTruthy();
    expect(queryByText(PARTIAL)).toBeNull();
    expect(queryByTestId('search-access-retry')).toBeNull();
    expect(queryByText(/try again|timed out|timeout/i)).toBeNull();
  });

  it('results + ACCESS_CHECK_UNAVAILABLE and PARTIAL_RESULTS together: the warning copy, not the info copy', () => {
    const { getByText, queryByText } = renderWithTheme(
      <SearchResultsWidget {...propsWith([{ code: 'PARTIAL_RESULTS' }, { code: 'ACCESS_CHECK_UNAVAILABLE' }])} />,
      webLightTheme
    );

    expect(getByText(PARTIAL)).toBeTruthy();
    expect(queryByText(WITHHELD)).toBeNull();
  });

  it('an error with code ACCESS_CHECK_UNAVAILABLE shows the message, not the error text', () => {
    const base = mockSearchResultsProps();
    const { getByText, queryByText } = renderWithTheme(
      <SearchResultsWidget {...base} error="You do not have access." errorCode="ACCESS_CHECK_UNAVAILABLE" />,
      webLightTheme
    );

    expect(getByText(UNAVAILABLE)).toBeTruthy();
    expect(queryByText('You do not have access.')).toBeNull();
  });

  it('an error with another code (or none) is shown as before', () => {
    const base = mockSearchResultsProps();
    const { getByText, queryByText } = renderWithTheme(
      <SearchResultsWidget {...base} error="Search failed." errorCode="HTTP_500" />,
      webLightTheme
    );

    expect(getByText('Search failed.')).toBeTruthy();
    expect(queryByText(UNAVAILABLE)).toBeNull();
  });

  it('no warning: unchanged. An empty list says "No results found." and shows no notice', () => {
    const { getByText, queryByText } = renderWithTheme(
      <SearchResultsWidget {...propsWith(undefined, [])} />,
      webLightTheme
    );

    expect(getByText('No results found.')).toBeTruthy();
    expect(queryByText(UNAVAILABLE)).toBeNull();
    expect(queryByText(PARTIAL)).toBeNull();
  });

  it('no warning: results are shown with no banner', () => {
    const { getByText, queryByText } = renderWithTheme(
      <SearchResultsWidget {...propsWith(undefined)} />,
      webLightTheme
    );

    expect(getByText('Contract Analysis 2024')).toBeTruthy();
    expect(queryByText(PARTIAL)).toBeNull();
  });

  it('PARTIAL_RESULTS with nothing shown, and unrelated warnings, are unchanged', () => {
    const partialEmpty = renderWithTheme(
      <SearchResultsWidget {...propsWith([{ code: 'PARTIAL_RESULTS' }], [])} />,
      webLightTheme
    );
    expect(partialEmpty.getByText('No results found.')).toBeTruthy();
    expect(partialEmpty.queryByText(WITHHELD)).toBeNull();
    partialEmpty.unmount();

    const other = renderWithTheme(
      <SearchResultsWidget {...propsWith([{ code: 'EMBEDDING_FALLBACK' }])} />,
      webLightTheme
    );
    expect(other.queryByText(PARTIAL)).toBeNull();
    expect(other.getByText('Contract Analysis 2024')).toBeTruthy();
  });

  it('a malformed warnings value is ignored', () => {
    const { getByText } = renderWithTheme(
      <SearchResultsWidget {...propsWith({ code: 'ACCESS_CHECK_UNAVAILABLE' }, [])} />,
      webLightTheme
    );
    expect(getByText('No results found.')).toBeTruthy();
  });
});
