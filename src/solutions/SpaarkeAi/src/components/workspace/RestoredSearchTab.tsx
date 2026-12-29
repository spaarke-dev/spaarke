/**
 * RestoredSearchTab — runs the search of a reopened Search Results tab again.
 *
 * Search results are not kept with a tab, only the question is. The search runs with the person's current access, over the same
 * documents a chat search without a host record covers, and its results go into the tab's data like those of a new search.
 */

import * as React from 'react';
import { Spinner } from '@fluentui/react-components';
import { ContentStateMessage } from '@spaarke/ui-components/components/ContentStateMessage';
import { useAiSession } from '@spaarke/ai-widgets';
import { buildBffApiUrl } from '@spaarke/auth';

/** The number of documents a chat search shows. */
const RESULT_LIMIT = 10;
const EXCERPT_LENGTH = 300;

interface DocumentHit {
  documentId?: string | null;
  name?: string | null;
  combinedScore?: number;
  highlights?: string[] | null;
  tldr?: string | null;
  summary?: string | null;
  parentEntityType?: string | null;
  parentEntityName?: string | null;
}

interface SearchAnswer {
  results?: DocumentHit[];
  metadata?: { warnings?: Array<{ code?: string }> | null };
}

const excerptOf = (hit: DocumentHit): string => {
  const highlight = hit.highlights?.find((h) => h.trim().length > 0)?.replace(/<\/?em>/gi, '');
  const text = (highlight ?? hit.tldr ?? hit.summary ?? '').trim();
  return text.length > EXCERPT_LENGTH ? `${text.slice(0, EXCERPT_LENGTH)}...` : text;
};

/** The Search Results widget's data for an answer of `POST /api/ai/search`. */
export function searchResultsData(query: string, answer: SearchAnswer): Record<string, unknown> {
  const warnings = (answer.metadata?.warnings ?? []).map((w) => w.code).filter((code): code is string => !!code);
  return {
    query,
    isDiscovery: true,
    results: (answer.results ?? []).map((hit) => ({
      id: hit.documentId,
      title: hit.name,
      documentId: hit.documentId,
      parentEntityType: hit.parentEntityType,
      parentEntityName: hit.parentEntityName,
      score: hit.combinedScore ?? 0,
      excerpt: excerptOf(hit),
    })),
    ...(warnings.length > 0 ? { warnings } : {}),
  };
}

export interface RestoredSearchTabProps {
  query: string;
  onResults: (data: Record<string, unknown>) => void;
}

export function RestoredSearchTab({ query, onResults }: RestoredSearchTabProps): React.JSX.Element {
  const { bffBaseUrl, authenticatedFetch } = useAiSession();
  const [attempt, setAttempt] = React.useState(0);
  const [isFailed, setIsFailed] = React.useState(false);
  const requestRef = React.useRef({ authenticatedFetch, onResults });
  requestRef.current = { authenticatedFetch, onResults };

  React.useEffect(() => {
    const abort = new AbortController();
    setIsFailed(false);
    void (async () => {
      try {
        const response = await requestRef.current.authenticatedFetch(buildBffApiUrl(bffBaseUrl, '/ai/search'), {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
          body: JSON.stringify({ query, scope: 'all', options: { limit: RESULT_LIMIT } }),
          signal: abort.signal,
        });
        const answer = (await response.json()) as SearchAnswer;
        if (!abort.signal.aborted) requestRef.current.onResults(searchResultsData(query, answer));
      } catch {
        if (!abort.signal.aborted) setIsFailed(true);
      }
    })();
    return () => abort.abort();
  }, [bffBaseUrl, query, attempt]);

  return isFailed ? (
    <ContentStateMessage state="try-again" onTryAgain={() => setAttempt((n) => n + 1)} />
  ) : (
    <Spinner size="medium" label="Running the search again…" />
  );
}
