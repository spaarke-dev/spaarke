/**
 * The widget shell: a FluentProvider whose theme is the host's (ADR-021) around the Console's `SearchResultsWidget` (spaarkeai-mcp-bff-api-r2
 * task 035, FR-16). One component, the Console's own, used as-is through its props: the hits come from the result of `spaarke_search_documents`
 * / `spaarke_find_records` that opened the widget, and further pages from the same tool through the shared widget MCP transport. The widget
 * holds no token and opens no connection (empty CSP): every read is a tool call through the host, and a link opens only through the host's
 * `openLink`. Fluent v9 semantic tokens only; no colour is written here.
 *
 * Opening a document: every hit of a document search has an "Open in browser" button and, for a Word, Excel or PowerPoint file, an "Open in
 * Word" / "Open in Excel" / "Open in PowerPoint" button (record hits have none). A click asks `spaarke_get_document` for that document's links
 * through the same transport (once per document for the life of the opening result; a new result starts the cache again), then hands the chosen
 * link to the host's `openLink`. While a hit's links load, its buttons stay focusable (`disabledFocusable`, NFR-09). A link that is missing,
 * an answer that is an error, or a host that declines the link is said in a warning bar, never silently dropped. The hit's title link is
 * unchanged: it still opens the Dataverse record through the host.
 *
 * Nothing the widget cannot do is drawn:
 *  - a hit with no link has a plain title (the component links a title only when it has a `url`);
 *  - "Load more" appears only when the tool advised a next offset AND the host sent the call's arguments (a further call needs them);
 *  - the score badge the component always draws is hidden, because the tools expose no score (D-035-score);
 *  - an Open in Word/Excel/PowerPoint button appears only for a file type that has a desktop app.
 * Text from a hit is rendered by the component as React text, never HTML.
 */
import * as React from 'react';
import {
  Button,
  FluentProvider,
  MessageBar,
  MessageBarBody,
  Spinner,
  Text,
  makeStyles,
  mergeClasses,
  tokens,
} from '@fluentui/react-components';
import SearchResultsWidget, {
  type SearchResultItem,
} from '../../../shared/Spaarke.AI.Widgets/src/outputs/output-widgets/SearchResultsWidget';
import { useMcpHost } from '../../shared/mcp/mcpHostContext';
import { hostThemeName, themeFromHostContext } from '../../shared/mcp/hostTheme';
import { useWidgetMcpTransport } from '../../shared/mcp/widgetMcpTransport';
import {
  DOCUMENT_NOT_OPENABLE,
  GET_DOCUMENT_TOOL,
  desktopAppOf,
  nextCallArguments,
  noticesFor,
  parseDocumentLinks,
  parseSearchResult,
  queryOf,
  safeLink,
  toResultItems,
  type ParsedDocumentLinks,
  type SearchHit,
  type SearchPage,
} from './search/searchResults';

const useStyles = makeStyles({
  root: {
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
  },
  status: {
    padding: tokens.spacingHorizontalL,
  },
  error: {
    color: tokens.colorPaletteRedForeground1,
  },
  // The component always draws a relevance badge in each card's header action slot; the tools expose no score, so it is hidden.
  noScore: {
    '& .fui-CardHeader__action': {
      display: 'none',
    },
  },
  footer: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'flex-start',
    gap: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
    paddingBottom: tokens.spacingVerticalL,
  },
  ending: {
    color: tokens.colorNeutralForeground3,
  },
  actions: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
  },
});

/** How long the widget waits for the result that opened it before it says none came (the tool answers within 30 s, FR-14). */
export const RESULT_WAIT_MS = 45_000;

const NO_RESULT = 'No search results arrived. Ask again in the chat.';
const LINK_NOT_OPENED = 'Your host did not open that link. Open the record from the Spaarke Console.';
const DESKTOP_NOT_OPENED = 'Copilot did not open the desktop app. Use Open in browser.';

const NO_PAGES: SearchPage[] = [];

interface MorePages {
  /** The opening result these pages continue; a new opening result starts the list again. */
  source: unknown;
  pages: SearchPage[];
}

/** The links of the documents asked for so far, for the life of one opening result. */
interface LinkCache {
  /** The opening result these links belong to. */
  source: unknown;
  byDocument: Map<string, Extract<ParsedDocumentLinks, { status: 'links' }>>;
}

type OpenTarget = 'browser' | 'desktop';

function Shell({ resultWaitMs = RESULT_WAIT_MS }: { resultWaitMs?: number }) {
  const styles = useStyles();
  const { isConnected, error, openLink, toolResult, toolInput } = useMcpHost();
  const transport = useWidgetMcpTransport();

  const opening = React.useMemo(
    () => (toolResult === null || toolResult === undefined ? null : parseSearchResult(toolResult)),
    [toolResult]
  );

  const [more, setMore] = React.useState<MorePages>({ source: undefined, pages: [] });
  const [loading, setLoading] = React.useState(false);
  const [loadError, setLoadError] = React.useState<string | null>(null);
  const [linkError, setLinkError] = React.useState(false);
  // The warning an Open button leaves: the tool's own text, the fixed sentence, or the desktop-app notice.
  const [openNotice, setOpenNotice] = React.useState<string | null>(null);
  // The documents whose links are being fetched; each one's buttons are busy until its answer is in.
  const [fetching, setFetching] = React.useState<ReadonlySet<string>>(() => new Set());
  const [gaveUp, setGaveUp] = React.useState(false);

  const linkCache = React.useRef<LinkCache>({ source: undefined, byDocument: new Map() });
  const currentResult = React.useRef<unknown>(toolResult);
  currentResult.current = toolResult;

  // A new opening result is a new search: forget the pages and notices of the last one.
  const extra = more.source === toolResult ? more.pages : NO_PAGES;
  React.useEffect(() => {
    setLoadError(null);
    setLinkError(false);
    setOpenNotice(null);
  }, [toolResult]);

  // A widget opened with no result at all says so after a while instead of spinning for ever.
  React.useEffect(() => {
    if (!isConnected || opening) return undefined;
    const timer = setTimeout(() => setGaveUp(true), resultWaitMs);
    return () => clearTimeout(timer);
  }, [isConnected, opening, resultWaitMs]);

  const first = opening?.status === 'page' ? opening.page : null;
  const pages = React.useMemo(() => (first ? [first, ...extra] : []), [first, extra]);
  const last = pages.length ? pages[pages.length - 1] : null;
  const hits = React.useMemo(() => pages.flatMap(page => page.hits), [pages]);
  const shown = React.useMemo(() => {
    const seen = new Set<string>();
    return hits.filter(hit => (seen.has(hit.id) ? false : (seen.add(hit.id), true)));
  }, [hits]);

  const next = last && last.nextOffset !== null ? nextCallArguments(last.kind, toolInput, last.nextOffset) : null;
  const notices = last
    ? noticesFor(
        last,
        pages.some(page => page.partial),
        next !== null,
        pages.length
      )
    : { incomplete: [], ending: null };

  const loadMore = React.useCallback(async () => {
    if (!next || loading) return;
    setLoading(true);
    setLoadError(null);
    const result = await transport.callTool(next.tool, next.args);
    const text = result.content?.find(block => block.type === 'text')?.text;
    const parsed = parseSearchResult(result.structuredContent, { isError: result.isError, message: text });
    if (parsed.status === 'page') {
      setMore(previous => ({
        source: toolResult,
        pages: [...(previous.source === toolResult ? previous.pages : []), parsed.page],
      }));
    } else {
      setLoadError(parsed.message);
    }
    setLoading(false);
  }, [next, loading, transport, toolResult]);

  // A link opens only through the host. The component renders a real anchor for a hit with a link (`target="_blank"`); a click on any anchor
  // inside the list is taken here, never left to the frame, and handed to the host's openLink. The Open buttons are buttons, not anchors,
  // so `closest('a')` finds nothing for them and this handler leaves them to their own onClick.
  const openThroughHost = React.useCallback(
    async (event: React.SyntheticEvent) => {
      // Chromium fires `auxclick` for every non-primary button, the context-menu (right) button included: only the middle button opens.
      if (event.type === 'auxclick' && (event as React.MouseEvent).button !== 1) return;
      const target = event.target as Element | null;
      const anchor = target && typeof target.closest === 'function' ? target.closest('a') : null;
      if (!anchor) return;
      event.preventDefault();
      const url = safeLink(anchor.getAttribute('href'));
      if (!url) return;
      let opened = false;
      try {
        opened = await openLink(url);
      } catch {
        opened = false;
      }
      setLinkError(!opened);
    },
    [openLink]
  );

  // The links of one document: from the cache, or from `spaarke_get_document` through the host (the same read the model has, as the caller).
  const linksOf = React.useCallback(
    async (documentId: string): Promise<ParsedDocumentLinks> => {
      const source = currentResult.current;
      if (linkCache.current.source !== source) linkCache.current = { source, byDocument: new Map() };
      const cached = linkCache.current.byDocument.get(documentId);
      if (cached) return cached;

      const result = await transport.callTool(GET_DOCUMENT_TOOL, { documentId });
      const text = result.content?.find(block => block.type === 'text')?.text;
      const parsed = parseDocumentLinks(result.structuredContent, { isError: result.isError, message: text });
      // Only links are kept: an error may be a passing one, so the next click asks again. An answer that arrives after a new search
      // belongs to the old one and is not kept.
      if (parsed.status === 'links' && currentResult.current === source) {
        linkCache.current.byDocument.set(documentId, parsed);
      }
      return parsed;
    },
    [transport]
  );

  const openDocument = React.useCallback(
    async (documentId: string, target: OpenTarget) => {
      if (fetching.has(documentId)) return; // a disabledFocusable button still reports a click on some hosts; one fetch per document at a time
      setLinkError(false);
      setOpenNotice(null);
      const source = currentResult.current;
      setFetching(previous => new Set(previous).add(documentId));
      let links: ParsedDocumentLinks;
      try {
        links = await linksOf(documentId);
      } finally {
        setFetching(previous => {
          const nextSet = new Set(previous);
          nextSet.delete(documentId);
          return nextSet;
        });
      }
      if (currentResult.current !== source) return; // a new search replaced the list while the links loaded

      const url = links.status === 'links' ? (target === 'browser' ? links.webUrl : links.desktopUrl) : undefined;
      if (links.status === 'error' || !url) {
        setOpenNotice(links.status === 'error' ? links.message : DOCUMENT_NOT_OPENABLE);
        return;
      }
      let opened = false;
      try {
        opened = await openLink(url);
      } catch {
        opened = false;
      }
      if (currentResult.current !== source || opened) return;
      if (target === 'browser') setLinkError(true);
      else setOpenNotice(DESKTOP_NOT_OPENED);
    },
    [fetching, linksOf, openLink]
  );

  const hitById = React.useMemo(() => new Map<string, SearchHit>(shown.map(hit => [hit.id, hit])), [shown]);
  const documentsOnly = first !== null && first.kind === 'documents';
  const renderResultActions = React.useCallback(
    (result: SearchResultItem): React.ReactNode => {
      const app = desktopAppOf(hitById.get(result.id)?.fileType);
      const busy = fetching.has(result.id);
      // disabledFocusable, not disabled: a disabled button drops keyboard focus to the page (NFR-09). The labels stay; the busy state is
      // the spinner beside them.
      return (
        <div className={styles.actions} role="group" aria-label={`Open ${result.title}`} aria-busy={busy}>
          <Button
            size="small"
            appearance="secondary"
            disabledFocusable={busy}
            onClick={() => openDocument(result.id, 'browser')}
          >
            Open in browser
          </Button>
          {app ? (
            <Button
              size="small"
              appearance="subtle"
              disabledFocusable={busy}
              onClick={() => openDocument(result.id, 'desktop')}
            >
              {`Open in ${app}`}
            </Button>
          ) : null}
          {busy ? <Spinner size="tiny" label="Getting the links" labelPosition="after" /> : null}
        </div>
      );
    },
    [hitById, fetching, openDocument, styles.actions]
  );

  const pastTheEnd = first !== null && shown.length === 0 && first.offset > 0;
  const data = React.useMemo(() => ({ query: queryOf(toolInput), results: toResultItems(shown) }), [toolInput, shown]);

  let body: React.ReactNode;
  if (error) {
    body = (
      <Text role="alert" className={mergeClasses(styles.status, styles.error)}>
        The widget could not connect to the host.
      </Text>
    );
  } else if (!isConnected) {
    body = <Spinner className={styles.status} size="tiny" label="Connecting to the host" labelPosition="after" />;
  } else if (opening?.status === 'error') {
    body = (
      <Text role="alert" className={mergeClasses(styles.status, styles.error)}>
        {opening.message}
      </Text>
    );
  } else if (!first) {
    body = gaveUp ? (
      <Text role="alert" className={mergeClasses(styles.status, styles.error)}>
        {NO_RESULT}
      </Text>
    ) : (
      <Spinner className={styles.status} size="tiny" label="Waiting for the search results" labelPosition="after" />
    );
  } else {
    body = (
      <>
        {notices.incomplete.map(notice => (
          <MessageBar key={notice} intent="warning">
            <MessageBarBody>{notice}</MessageBarBody>
          </MessageBar>
        ))}
        {linkError ? (
          <MessageBar intent="warning">
            <MessageBarBody>{LINK_NOT_OPENED}</MessageBarBody>
          </MessageBar>
        ) : null}
        {openNotice ? (
          <MessageBar intent="warning">
            <MessageBarBody>{openNotice}</MessageBarBody>
          </MessageBar>
        ) : null}
        {/* Delegated: a click or middle-click on a hit's link is routed to the host (Enter on a focused link is a click). */}
        {/* A list that opened past its start with nothing on it says so below; the component's "No results found." would be wrong for a later page. */}
        {pastTheEnd ? null : (
          <div onClick={openThroughHost} onAuxClick={openThroughHost}>
            <SearchResultsWidget
              data={data}
              className={styles.noScore}
              renderResultActions={documentsOnly ? renderResultActions : undefined}
            />
          </div>
        )}
        <div className={styles.footer} aria-busy={loading}>
          {loadError ? (
            <MessageBar intent="error">
              <MessageBarBody>{loadError}</MessageBarBody>
            </MessageBar>
          ) : null}
          {next ? (
            // disabledFocusable, not disabled: a disabled button drops keyboard focus to the page (NFR-09). The label stays; the busy state is
            // the spinner below and the footer's aria-busy.
            <Button appearance="secondary" disabledFocusable={loading} onClick={loadMore}>
              Load more
            </Button>
          ) : null}
          {loading ? <Spinner size="tiny" label="Loading more results" labelPosition="after" /> : null}
          {notices.ending ? (
            <Text size={200} className={styles.ending}>
              {notices.ending}
            </Text>
          ) : null}
        </div>
      </>
    );
  }

  return (
    <main className={styles.root} aria-label="Spaarke search results">
      {body}
    </main>
  );
}

export function App({ resultWaitMs }: { resultWaitMs?: number } = {}) {
  const { hostContext } = useMcpHost();
  return (
    <FluentProvider theme={themeFromHostContext(hostContext)} data-theme={hostThemeName(hostContext)}>
      <Shell resultWaitMs={resultWaitMs} />
    </FluentProvider>
  );
}
