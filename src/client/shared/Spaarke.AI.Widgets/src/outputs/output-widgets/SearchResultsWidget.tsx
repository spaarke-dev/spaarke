/**
 * SearchResultsWidget
 *
 * Renders a ranked list of AI search result cards. Each card shows the result
 * title (optionally linked), a text excerpt, and a relevance score Badge.
 * Designed for use in the AI output pane when the AI returns a SearchResults
 * SSE payload.
 *
 * NOT PCF-safe — requires React 19 and Fluent UI v9.
 *
 * Data is passed via props — no direct API calls inside this widget.
 *
 * @see ADR-021 — Fluent UI v9 design system (no hard-coded colors)
 * @see ADR-012 — Shared component library
 */

import * as React from 'react';
import {
  makeStyles,
  mergeClasses,
  tokens,
  Text,
  Caption1,
  Badge,
  Link,
  Card,
  CardHeader,
  Spinner,
  Button,
  MessageBar,
  MessageBarBody,
  MessageBarActions,
} from '@fluentui/react-components';
import type { OutputWidgetProps } from '../types';
import {
  ACCESS_CHECK_UNAVAILABLE_CODE,
  ACCESS_PARTIAL_MESSAGE,
  ACCESS_UNAVAILABLE_MESSAGE,
  ACCESS_WITHHELD_MESSAGE,
  searchAccessNoticeOf,
  type SearchWarningInput,
} from './searchAccessNotice';

// ---------------------------------------------------------------------------
// Data types
// ---------------------------------------------------------------------------

export interface SearchResultItem {
  /** Unique identifier for this result. */
  id: string;
  /** Document or page title. */
  title: string;
  /** Short excerpt or summary of the matching content. */
  excerpt: string;
  /**
   * Relevance score in [0, 1] range. Displayed as a percentage Badge
   * (e.g. 0.87 → "87%").
   */
  score: number;
  /** Optional URL — when present, the title renders as a clickable Link. */
  url?: string;
  /**
   * Optional id of the document this hit is. Together with `SearchResultsData.openDocument`, and when there is no `url`,
   * the title renders as a button that opens the document's record (#4237).
   */
  documentId?: string;
  /** Optional name of the record this document belongs to (for example the matter); shown under the title with the type. */
  parentEntityName?: string;
  /** Optional type of that parent record (for example `sprk_matter`); shown under the title with the name. */
  parentEntityType?: string;
}

export interface SearchResultsData {
  /** The search query that produced these results. */
  query: string;
  /** Ordered list of search results (highest relevance first). */
  results: SearchResultItem[];
  /**
   * The search's `metadata.warnings` (codes, or objects with a `code`), when the producer passes them on (#3528).
   * `ACCESS_CHECK_UNAVAILABLE` and `PARTIAL_RESULTS` are shown to the user: an empty list whose access check did not
   * run says so instead of "No results found", and a list with withheld rows gets a banner. Absent: nothing changes.
   */
  warnings?: SearchWarningInput[];
  /**
   * Optional host action that opens a hit's document record (the Console opens the `sprk_document` form in the standard
   * record modal). Supplied by a host that can; titles without a url and without a host opener stay plain text, so
   * there is no dead link. Never serialized: a host that persists tabs supplies it again each time it renders one.
   */
  openDocument?: (documentId: string) => void;
}

export type SearchResultsWidgetProps = OutputWidgetProps<SearchResultsData> & {
  /**
   * Optional host action that runs the same search again. When supplied, the "could not confirm access" message on an
   * empty list shows a Retry button; absent, the message is shown without one.
   */
  onRetry?: () => void;
  /**
   * Optional ProblemDetails `code` of the failure behind `error`. `ACCESS_CHECK_UNAVAILABLE` (a 503: the server could
   * not check which documents the user may open) shows the "could not confirm access" message instead of the error
   * text, never a permission error (#3528).
   */
  errorCode?: string;
  /**
   * Optional host-supplied content for one result, rendered in the card body under the excerpt when it returns a non-null node (for example
   * "Open in browser" buttons). Absent: nothing extra is drawn, so existing users (the Console) are unchanged.
   */
  renderResultActions?: (result: SearchResultItem) => React.ReactNode;
};

// ---------------------------------------------------------------------------
// Styles — Fluent v9 tokens only (ADR-021)
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalL,
  },
  queryHeader: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXXS,
  },
  queryLabel: {
    color: tokens.colorNeutralForeground3,
    fontWeight: tokens.fontWeightSemibold,
  },
  queryText: {
    fontWeight: tokens.fontWeightSemibold,
  },
  resultList: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
  },
  card: {
    width: '100%',
    boxSizing: 'border-box',
  },
  cardBody: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
  },
  excerpt: {
    color: tokens.colorNeutralForeground2,
  },
  parentLine: {
    color: tokens.colorNeutralForeground3,
  },
  noResults: {
    color: tokens.colorNeutralForeground3,
  },
  errorText: {
    color: tokens.colorStatusDangerForeground1,
  },
});

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

function formatScore(score: number): string {
  return `${Math.round(score * 100)}%`;
}

/** "Name · type" for a hit's parent record, or undefined when the hit carries neither. */
function parentLine(result: SearchResultItem): string | undefined {
  const parts = [result.parentEntityName, result.parentEntityType].filter((p): p is string => !!p && p.trim() !== '');
  return parts.length > 0 ? parts.join(' · ') : undefined;
}

function scoreToBadgeAppearance(score: number): 'filled' | 'tint' | 'ghost' | 'outline' {
  return score >= 0.8 ? 'filled' : score >= 0.5 ? 'tint' : 'ghost';
}

function scoreToBadgeColor(score: number): 'success' | 'warning' | 'important' | 'informative' {
  if (score >= 0.8) return 'success';
  if (score >= 0.5) return 'informative';
  if (score >= 0.3) return 'warning';
  return 'important';
}

/** The access check did not run (#3528): says so, with a Retry only when the host supplied one. */
function AccessUnavailableBar({ onRetry }: { onRetry?: () => void }): React.ReactElement {
  return (
    <MessageBar intent="warning" layout="multiline" data-testid="search-access-unavailable">
      <MessageBarBody>{ACCESS_UNAVAILABLE_MESSAGE}</MessageBarBody>
      {onRetry && (
        <MessageBarActions>
          <Button size="small" onClick={onRetry} data-testid="search-access-retry">
            Retry
          </Button>
        </MessageBarActions>
      )}
    </MessageBar>
  );
}

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

/**
 * SearchResultsWidget renders the AI's search results as a Card list.
 * Each card shows:
 * - Title (a link if url is present; else a button that opens the record when the host supplies openDocument)
 * - Excerpt text
 * - Relevance score as a colour-coded Badge
 */
export default function SearchResultsWidget({
  data,
  isLoading,
  error,
  className,
  renderResultActions,
  onRetry,
  errorCode,
}: SearchResultsWidgetProps): React.ReactElement {
  const styles = useStyles();

  if (isLoading) {
    return (
      <div className={mergeClasses(styles.root, className)}>
        <Spinner size="medium" label="Searching..." />
      </div>
    );
  }

  if (error && errorCode === ACCESS_CHECK_UNAVAILABLE_CODE) {
    return (
      <div className={mergeClasses(styles.root, className)}>
        <AccessUnavailableBar onRetry={onRetry} />
      </div>
    );
  }

  if (error) {
    return (
      <div className={mergeClasses(styles.root, className)}>
        <Text className={styles.errorText}>{error}</Text>
      </div>
    );
  }

  // #3528: the server could not confirm which documents the user may open. An empty list then says so (never "No
  // results found"); a list with withheld rows gets a banner above it.
  const accessNotice = searchAccessNoticeOf(data.warnings, data.results.length);
  const openDocument = data.openDocument;

  return (
    <div className={mergeClasses(styles.root, className)}>
      <div className={styles.queryHeader}>
        <Text size={200} className={styles.queryLabel}>
          Search results for
        </Text>
        <Text size={400} className={styles.queryText}>
          {data.query}
        </Text>
      </div>

      {accessNotice === 'partial' && (
        <MessageBar intent="warning" layout="multiline" data-testid="search-access-partial">
          <MessageBarBody>{ACCESS_PARTIAL_MESSAGE}</MessageBarBody>
        </MessageBar>
      )}

      {accessNotice === 'withheld' && (
        <MessageBar intent="info" layout="multiline" data-testid="search-access-withheld">
          <MessageBarBody>{ACCESS_WITHHELD_MESSAGE}</MessageBarBody>
        </MessageBar>
      )}

      {accessNotice === 'unavailable' ? (
        <AccessUnavailableBar onRetry={onRetry} />
      ) : data.results.length === 0 ? (
        <Text className={styles.noResults}>No results found.</Text>
      ) : (
        <div className={styles.resultList}>
          {data.results.map(result => (
            <Card key={result.id} className={styles.card} appearance="filled-alternative">
              <CardHeader
                header={
                  result.url ? (
                    <Link href={result.url} target="_blank" rel="noopener noreferrer">
                      <Text size={400} weight="semibold">
                        {result.title}
                      </Text>
                    </Link>
                  ) : result.documentId && openDocument ? (
                    <Link as="button" onClick={() => openDocument(result.documentId as string)}>
                      <Text size={400} weight="semibold">
                        {result.title}
                      </Text>
                    </Link>
                  ) : (
                    <Text size={400} weight="semibold">
                      {result.title}
                    </Text>
                  )
                }
                description={
                  parentLine(result) ? (
                    <Caption1 className={styles.parentLine}>{parentLine(result)}</Caption1>
                  ) : undefined
                }
                action={
                  <Badge
                    appearance={scoreToBadgeAppearance(result.score)}
                    color={scoreToBadgeColor(result.score)}
                    size="medium"
                  >
                    {formatScore(result.score)}
                  </Badge>
                }
              />
              <div className={styles.cardBody}>
                <Text size={300} className={styles.excerpt}>
                  {result.excerpt}
                </Text>
                {renderResultActions?.(result) ?? null}
              </div>
            </Card>
          ))}
        </div>
      )}
    </div>
  );
}
