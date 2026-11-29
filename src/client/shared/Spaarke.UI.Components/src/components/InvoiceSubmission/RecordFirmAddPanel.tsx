/**
 * RecordFirmAddPanel — adds a law firm to a record that has none, from inside the invoice wizard (ebilling-r1 DEF-072, owner option b;
 * design `projects/ebilling-r1/notes/def072-wizard-add-firm.md`, uac-r2 APPROVED 2026-11-28 with four conditions).
 *
 * With `lookupFirm` (def073: a host that can open a Dataverse lookup) the firm is chosen with the host's side-pane lookup and the search
 * list below is neither read nor shown; it is the fallback of a host with no Xrm. Everything after the choice is the same.
 *
 * A search box (debounced) over the active law firms ({@link RecordFirmAddPanelProps.listLawFirms}); the list loads more pages as the
 * user scrolls (ADR-051: a bottom sentinel and an IntersectionObserver, no pager and no "Load more"). Choosing a firm shows what the add
 * does to access (uac-r2 condition 2) BEFORE anything is sent; "Add firm" sends the ONE add, and nothing is sent before that press. The
 * panel only ever adds: it has no remove, replace or clear, so it can never take a firm, or a firm's access, away.
 *
 * The add is sent, and its answer applied, by the WIZARD ({@link RecordFirmAddPanelProps.addFirm}): Back unmounts this panel, and an
 * answer that arrives after that must still count (on a 200 the wizard shows the server's own words about access and continues). A
 * refusal shows its sentence here, while the panel is open, and keeps the panel open.
 *
 * Same behaviour as the Outlook add-in's `AddFirmPanel` (`src/client/office-addins/shared/taskpane/components/AddFirmPanel.tsx`), which
 * lives in the add-in package; this package cannot import it (ADR-012), and the wizard's access statement differs (uac-r2 condition 2).
 *
 * ADR-021: Fluent v9 tokens only.
 */
import * as React from 'react';
import {
  Button,
  Field,
  Listbox,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Option,
  SearchBox,
  Spinner,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import type { OptionOnSelectData, SelectionEvents } from '@fluentui/react-components';
import { thinScrollbarStyle } from '../../theme/scrollbar';
import type { InvoiceFirmOption, InvoiceLawFirmPage, InvoiceRecordFirmAddOutcome } from './types';

/** The search input's debounce. */
export const RECORD_FIRM_SEARCH_DEBOUNCE_MS = 300;
/** ADR-051: the next page is asked for this far before the sentinel scrolls into view. */
const SENTINEL_ROOT_MARGIN = '200px';

/** An add whose answer is unknown (the transport failed): the firm may have been added, and the same add again is safe. */
export const RECORD_FIRM_ADD_UNCONFIRMED_MESSAGE =
  "Spaarke couldn't confirm the firm was added. Try again; adding the same firm again is safe.";

/** The record's firms could not be read (one sentence for the wizard and the internal adapter). */
export const RECORD_FIRMS_READ_FAILED_MESSAGE = "The firms on this record couldn't be checked. Try again.";

/** The host's law-firm lookup could not be opened (def073). */
export const LAW_FIRM_LOOKUP_FAILED_MESSAGE = 'The law firm lookup could not be opened. Try again.';

/** Shown when a search finds no law firm. */
export const NO_LAW_FIRMS_MESSAGE = 'No law firms match.';

/**
 * uac-r2 condition 2: shown once a firm is chosen, before the add. The add is a real grant, made at once, that cancelling the wizard
 * does not undo, so the second sentence is required.
 */
export function describeRecordFirmAddAccess(firmName: string, recordLabel: string): string {
  return (
    `Adding ${firmName} to ${recordLabel} will give the firm's people access to this record, the same as assigning it on the ` +
    "record. This happens now and stays even if you don't finish the invoice."
  );
}

const useStyles = makeStyles({
  panel: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    padding: tokens.spacingVerticalS,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  scroller: {
    maxHeight: '220px',
    overflowY: 'auto',
    ...thinScrollbarStyle,
  },
  sentinel: { height: '1px' },
  status: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, padding: tokens.spacingVerticalXS },
  note: { color: tokens.colorNeutralForeground3 },
  lookupRow: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM, flexWrap: 'wrap' },
  actions: { display: 'flex', alignItems: 'center', justifyContent: 'flex-end', gap: tokens.spacingHorizontalS },
});

export interface RecordFirmAddPanelProps {
  /** How the record is named in the access statement (its name, with its number when it has one). */
  recordLabel: string;
  listLawFirms: (args: { search?: string; page: number }) => Promise<InvoiceLawFirmPage>;
  /**
   * Optional (def073): opens the host's law-firm lookup and resolves with the chosen firm, or `null` when cancelled. PRESENT: the panel
   * is a "Choose a law firm" button and the chosen firm instead of the search and the list, and `listLawFirms` is never called. ABSENT:
   * the search and list. The access statement and "Add firm" are the same either way.
   */
  lookupFirm?: () => Promise<InvoiceFirmOption | null>;
  /**
   * Sends the add of this firm to the record AND applies its answer (the wizard: a 200 closes this panel, a refusal that says the firms
   * changed reads them again), whether or not this panel is still mounted. Never rejects (a failure is a `refused` outcome).
   */
  addFirm: (firm: InvoiceFirmOption) => Promise<InvoiceRecordFirmAddOutcome>;
  /** An add for this record, sent before the panel was shown again, still waits for its answer: nothing can be sent meanwhile. */
  busy?: boolean;
  onCancel: () => void;
}

type ListState = { status: 'loading' } | { status: 'ready' } | { status: 'error'; message: string; page: number };

export const RecordFirmAddPanel: React.FC<RecordFirmAddPanelProps> = ({
  recordLabel,
  listLawFirms,
  lookupFirm,
  addFirm,
  busy = false,
  onCancel,
}) => {
  const styles = useStyles();
  // def073: with a host lookup the panel never reads the list.
  const useLookup = lookupFirm !== undefined;
  const [searchText, setSearchText] = React.useState('');
  /** The trimmed search the list is for (the box's text once it has been still for the debounce). */
  const [query, setQuery] = React.useState('');
  const [items, setItems] = React.useState<InvoiceFirmOption[]>([]);
  const [list, setList] = React.useState<ListState>({ status: 'loading' });
  const [hasMore, setHasMore] = React.useState(false);
  const [nextPage, setNextPage] = React.useState(1);
  const [loadingMore, setLoadingMore] = React.useState(false);
  const [selected, setSelected] = React.useState<InvoiceFirmOption | null>(null);
  const [sending, setSending] = React.useState(false);
  const [refusal, setRefusal] = React.useState<string | null>(null);
  const locked = sending || busy;

  // A page is applied only if it belongs to the CURRENT search and the panel is still mounted.
  const generationRef = React.useRef(0);
  const inFlightRef = React.useRef(false);
  const sendingRef = React.useRef(false);
  const mountedRef = React.useRef(true);
  const searchRef = React.useRef<HTMLInputElement | null>(null);
  const lookupButtonRef = React.useRef<HTMLButtonElement | null>(null);
  const lookupRef = React.useRef(lookupFirm);
  lookupRef.current = lookupFirm;
  const [lookingUp, setLookingUp] = React.useState(false);
  const [lookupError, setLookupError] = React.useState<string | null>(null);

  // The user opened the panel with a button that is now gone: focus goes to the search box (or the lookup button).
  React.useEffect(() => {
    (searchRef.current ?? lookupButtonRef.current)?.focus();
  }, []);
  React.useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
      generationRef.current += 1;
    };
  }, []);

  const listRef = React.useRef(listLawFirms);
  listRef.current = listLawFirms;

  const fetchPage = React.useCallback(async (page: number, search: string, generation: number) => {
    inFlightRef.current = true;
    if (page > 1) setLoadingMore(true);
    else setList({ status: 'loading' });
    try {
      const result = await listRef.current({ ...(search ? { search } : {}), page });
      if (generation !== generationRef.current) return;
      setItems(previous => {
        // A firm seen twice (the list shifts between requests) would render twice with the same key.
        const seen = new Set(page === 1 ? [] : previous.map(f => f.firmId));
        const fresh = result.items.filter(f => !seen.has(f.firmId));
        return page === 1 ? fresh : [...previous, ...fresh];
      });
      setHasMore(result.hasMore);
      setNextPage(page + 1);
      setList({ status: 'ready' });
    } catch (err) {
      if (generation !== generationRef.current) return;
      // The rows already shown stay; the message says why, and Retry asks for the page that failed.
      setHasMore(false);
      const message = err instanceof Error && err.message ? err.message : "Couldn't list the law firms. Try again.";
      setList({ status: 'error', message, page });
    } finally {
      if (generation === generationRef.current) {
        inFlightRef.current = false;
        setLoadingMore(false);
      }
    }
  }, []);

  // A new search starts the list again from its first page, and drops the choice (it may not be in the new list).
  React.useEffect(() => {
    if (useLookup) return undefined; // def073: the host's lookup is the only way to choose; nothing is listed
    generationRef.current += 1;
    const generation = generationRef.current;
    inFlightRef.current = false;
    setItems([]);
    setSelected(null);
    setHasMore(false);
    setNextPage(1);
    setLoadingMore(false);
    void fetchPage(1, query, generation);
    return () => {
      generationRef.current += 1;
    };
  }, [query, fetchPage, useLookup]);

  React.useEffect(() => {
    if (useLookup) return undefined;
    const trimmed = searchText.trim();
    if (trimmed === query) return undefined;
    const timer = setTimeout(() => setQuery(trimmed), RECORD_FIRM_SEARCH_DEBOUNCE_MS);
    return () => clearTimeout(timer);
  }, [searchText, query, useLookup]);

  // A CALLBACK ref held in state: the sentinel's arrival must re-run the observer effect (an object ref would leave the list on page 1
  // when the sentinel mounts after the effect ran).
  const [sentinel, setSentinel] = React.useState<HTMLDivElement | null>(null);
  const sentinelRef = React.useCallback((node: HTMLDivElement | null) => setSentinel(node), []);
  const scrollerRef = React.useRef<HTMLDivElement | null>(null);
  // Re-created after every page (`nextPage`): an observer reports the CURRENT intersection when it starts, so a short list that still
  // shows the sentinel asks again instead of waiting for a scroll that never comes.
  React.useEffect(() => {
    if (list.status !== 'ready' || !hasMore || !sentinel || typeof IntersectionObserver === 'undefined')
      return undefined;
    const generation = generationRef.current;
    const observer = new IntersectionObserver(
      entries => {
        if (inFlightRef.current) return;
        if (entries.some(entry => entry.isIntersecting)) void fetchPage(nextPage, query, generation);
      },
      { root: scrollerRef.current, rootMargin: SENTINEL_ROOT_MARGIN, threshold: 0 }
    );
    observer.observe(sentinel);
    return () => observer.disconnect();
  }, [list.status, hasMore, nextPage, query, fetchPage, sentinel]);

  const handleSelect = (_event: SelectionEvents, data: OptionOnSelectData): void => {
    const firm = items.find(f => f.firmId === data.optionValue) ?? null;
    if (firm) {
      setSelected(firm);
      setRefusal(null);
    }
  };

  // The host's lookup (def073). A cancel (null) keeps the previous choice; a rejection says so, with Retry, and keeps it.
  const handleLookup = async (): Promise<void> => {
    const lookup = lookupRef.current;
    if (!lookup) return;
    setLookingUp(true);
    setLookupError(null);
    try {
      const firm = await lookup();
      if (firm && mountedRef.current) {
        setSelected(firm);
        setRefusal(null);
      }
    } catch {
      if (mountedRef.current) setLookupError(LAW_FIRM_LOOKUP_FAILED_MESSAGE);
    } finally {
      if (mountedRef.current) setLookingUp(false);
    }
  };

  const send = async (firm: InvoiceFirmOption): Promise<void> => {
    if (sendingRef.current) return;
    sendingRef.current = true;
    setSending(true);
    setRefusal(null);
    let outcome: InvoiceRecordFirmAddOutcome;
    try {
      outcome = await addFirm(firm);
    } catch {
      // The wizard's add never rejects; if it does, the add may have happened.
      outcome = { kind: 'refused', message: RECORD_FIRM_ADD_UNCONFIRMED_MESSAGE, firmsMayHaveChanged: true };
    } finally {
      sendingRef.current = false;
      if (mountedRef.current) setSending(false);
    }
    // A 200 was applied by the wizard (this panel closes); a refusal is said here.
    if (mountedRef.current && outcome.kind === 'refused') setRefusal(outcome.message);
  };

  return (
    <div className={styles.panel} role="group" aria-label="Add a law firm to this record" data-testid="record-firm-add">
      {useLookup && (
        <>
          <div className={styles.lookupRow}>
            <Button
              appearance="secondary"
              ref={lookupButtonRef}
              onClick={() => void handleLookup()}
              disabled={locked || lookingUp}
              data-testid="record-firm-lookup"
            >
              Choose a law firm
            </Button>
            {selected && (
              <Text size={300} data-testid="record-firm-selected">
                {`Selected: ${selected.name}`}
              </Text>
            )}
          </div>
          {lookupError && (
            <MessageBar intent="error" layout="multiline" role="alert" data-testid="record-firm-lookup-error">
              <MessageBarBody>{lookupError}</MessageBarBody>
              <MessageBarActions>
                <Button
                  appearance="outline"
                  size="small"
                  disabled={lookingUp}
                  onClick={() => void handleLookup()}
                  data-testid="record-firm-lookup-retry"
                >
                  Retry
                </Button>
              </MessageBarActions>
            </MessageBar>
          )}
        </>
      )}
      {!useLookup && (
        <Field label="Search law firms">
          <SearchBox
            ref={el => {
              searchRef.current = el;
            }}
            value={searchText}
            onChange={(_e, data) => setSearchText(data.value)}
            placeholder="Firm name"
            disabled={locked}
            data-testid="record-firm-search"
          />
        </Field>
      )}

      {!useLookup && (
        <div className={styles.scroller} ref={scrollerRef}>
          {list.status === 'loading' && (
            <div className={styles.status}>
              <Spinner size="tiny" />
              <Text size={200}>Loading law firms…</Text>
            </div>
          )}
          {list.status === 'ready' && items.length === 0 && (
            <Text size={200} className={styles.note} data-testid="record-firm-empty">
              {NO_LAW_FIRMS_MESSAGE}
            </Text>
          )}
          {items.length > 0 && (
            <Listbox
              aria-label="Law firms"
              selectedOptions={selected ? [selected.firmId] : []}
              onOptionSelect={handleSelect}
              data-testid="record-firm-list"
            >
              {items.map(firm => (
                <Option key={firm.firmId} value={firm.firmId} text={firm.name} disabled={locked}>
                  {firm.name}
                </Option>
              ))}
            </Listbox>
          )}
          {loadingMore && (
            <div className={styles.status}>
              <Spinner size="tiny" />
              <Text size={200}>Loading more law firms…</Text>
            </div>
          )}
          {list.status === 'error' && (
            <MessageBar intent="error" layout="multiline" role="alert" data-testid="record-firm-list-error">
              <MessageBarBody>{list.message}</MessageBarBody>
              <MessageBarActions>
                <Button
                  appearance="outline"
                  size="small"
                  onClick={() => void fetchPage(list.page, query, generationRef.current)}
                >
                  Retry
                </Button>
              </MessageBarActions>
            </MessageBar>
          )}
          {list.status === 'ready' && hasMore && (
            <div ref={sentinelRef} className={styles.sentinel} aria-hidden="true" data-testid="record-firm-sentinel" />
          )}
        </div>
      )}

      {selected && (
        <MessageBar intent="warning" layout="multiline" data-testid="record-firm-access-statement">
          <MessageBarBody>{describeRecordFirmAddAccess(selected.name, recordLabel)}</MessageBarBody>
        </MessageBar>
      )}
      {refusal && (
        <MessageBar intent="error" layout="multiline" role="alert" data-testid="record-firm-refusal">
          <MessageBarBody>{refusal}</MessageBarBody>
        </MessageBar>
      )}

      <div className={styles.actions}>
        {locked && <Spinner size="tiny" label="Adding the firm…" />}
        {/* disabledFocusable while an add waits: focus stays on the button the user pressed, so a refusal does not drop it to the page. */}
        <Button
          appearance="primary"
          disabled={!selected && !locked}
          disabledFocusable={locked}
          onClick={() => selected && !locked && void send(selected)}
          data-testid="record-firm-confirm"
        >
          Add firm
        </Button>
        <Button appearance="secondary" disabled={locked} onClick={onCancel} data-testid="record-firm-cancel">
          Cancel
        </Button>
      </div>
    </div>
  );
};

RecordFirmAddPanel.displayName = 'RecordFirmAddPanel';
