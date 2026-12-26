/**
 * The Rules Browser page (spaarke-rules-engine-r1 task 606, FR-39), rendered through its real API client against a fake BFF
 * (`testKit.ts`): the access state, filters, lazy-scroll paging, the stage filter that appears with the server's stage facet, the rule view
 * and the per-version Task counts.
 */

import '@testing-library/jest-dom';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { App } from '../App';
import { createRulesBrowserApi } from '../services/rulesBrowserApi';
import { BASE, DRAFT_LABEL, EXPLANATION, RELEASE_ID, makeServer, problem, type Call, type FakeServer, type ServerOptions } from './testKit';

// ---- IntersectionObserver: jsdom has none; the page's bottom sentinel is "scrolled to" by calling the latest observer ---------------------
interface FakeObserver {
  callback: IntersectionObserverCallback;
  connected: boolean;
}
let observers: FakeObserver[] = [];

beforeEach(() => {
  observers = [];
  class FakeIntersectionObserver {
    private readonly self: FakeObserver;
    constructor(callback: IntersectionObserverCallback) {
      this.self = { callback, connected: false };
      observers.push(this.self);
    }
    observe(): void {
      this.self.connected = true;
    }
    disconnect(): void {
      this.self.connected = false;
    }
    unobserve(): void {}
    takeRecords(): IntersectionObserverEntry[] {
      return [];
    }
  }
  (globalThis as unknown as { IntersectionObserver: unknown }).IntersectionObserver = FakeIntersectionObserver;
});

/** The person scrolls to the bottom: the live observer sees the sentinel. */
function scrollToBottom(): void {
  const live = [...observers].reverse().find(o => o.connected);
  if (!live) throw new Error('no live IntersectionObserver: the list has nothing more to load');
  act(() => live.callback([{ isIntersecting: true } as IntersectionObserverEntry], {} as IntersectionObserver));
}

function open(opts: ServerOptions = {}) {
  const server = makeServer(opts);
  const api = createRulesBrowserApi(server.fetchFn, BASE);
  const view = render(
    <FluentProvider theme={webLightTheme}>
      <App api={api} />
    </FluentProvider>
  );
  return { server, ...view };
}

/** The latest list request the page made. */
const lastList = (server: FakeServer): Call | undefined => {
  const all = server.listCalls();
  return all[all.length - 1];
};
const rows = (): HTMLElement[] => screen.queryAllByTestId('rulesbrowser-row');
const countText = (): string => screen.getByTestId('rulesbrowser-count').textContent ?? '';
const select = (testId: string): HTMLSelectElement => screen.getByTestId(testId) as HTMLSelectElement;

describe('access', () => {
  it('a 403 shows the docketing administrator access state, not an error and not a list', async () => {
    const { server } = open({ forbidden: true });
    const state = await screen.findByTestId('rulesbrowser-no-access');
    expect(state).toHaveTextContent('Docketing administrator access needed');
    expect(state).toHaveTextContent('You need docketing administrator access');
    expect(screen.queryByTestId('rulesbrowser-list')).not.toBeInTheDocument();
    expect(screen.queryByTestId('rulesbrowser-list-failed')).not.toBeInTheDocument();
    expect(server.calls).toHaveLength(1);
  });

  it('a release that has not been applied is its own state', async () => {
    open({ listProblem: problem(404, 'rules.release.none_applied') });
    expect(await screen.findByTestId('rulesbrowser-none-applied')).toHaveTextContent('No rules release has been applied yet');
  });

  it('a release this version cannot evaluate says so, and lists no rule', async () => {
    open({ listProblem: problem(503, 'rules.release.unknown_marker') });
    const failed = await screen.findByTestId('rulesbrowser-list-failed');
    expect(failed).toHaveTextContent('The rules release has a rule this version of the server cannot evaluate, so none of its rules are in use.');
    expect(rows()).toHaveLength(0);
  });

  it('another failure is a message with a retry, and the server detail is never shown', async () => {
    open({ listProblem: problem(503, 'rules.release.store_unavailable') });
    const failed = await screen.findByTestId('rulesbrowser-list-failed');
    expect(failed).toHaveTextContent('The rules release cannot be read right now');
    expect(within(failed).getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  });
});

describe('the list and its filters', () => {
  it('opens on the first page of the applied release with its counts', async () => {
    const { server } = open();
    await waitFor(() => expect(rows()).toHaveLength(50));
    expect(countText()).toBe('50 of 120 rules');
    expect(screen.getByTestId('rulesbrowser-release')).toHaveTextContent('Applied release 2026.12.1');
    expect(server.listCalls()[0].query.get('skip')).toBe('0');
    expect(server.listCalls()[0].query.get('top')).toBe('50');
  });

  it('filters by jurisdiction, IP type, rule family and rule type on the fixture release', async () => {
    const { server } = open();
    await waitFor(() => expect(rows()).toHaveLength(50));

    fireEvent.change(select('rulesbrowser-filter-jurisdiction'), { target: { value: 'US' } });
    await waitFor(() => expect(countText()).toBe('50 of 60 rules'));
    expect(lastList(server)?.query.get('jurisdiction')).toBe('US');
    expect(lastList(server)?.query.get('skip')).toBe('0');

    fireEvent.change(select('rulesbrowser-filter-iptype'), { target: { value: 'TRADEMARK' } });
    await waitFor(() => expect(countText()).toBe('20 of 20 rules'));
    expect(lastList(server)?.query.get('ipType')).toBe('TRADEMARK');
    expect(lastList(server)?.query.get('jurisdiction')).toBe('US');

    fireEvent.change(select('rulesbrowser-filter-family'), { target: { value: 'US.PAT.OA.NONFINAL.MAILED' } });
    await waitFor(() => expect(lastList(server)?.query.get('trigger')).toBe('US.PAT.OA.NONFINAL.MAILED'));
    await waitFor(() => expect(rows().length).toBeGreaterThan(0));
    for (const row of rows()) expect(row).toHaveTextContent('US.PAT.OA.NONFINAL.MAILED');

    fireEvent.change(select('rulesbrowser-filter-ruletype'), { target: { value: 'Watch' } });
    await waitFor(() => expect(lastList(server)?.query.get('ruleType')).toBe('Watch'));
  });

  it('shows every trigger of a rule, in the list and in the rule', async () => {
    open({ firstTriggers: ['US.FEE.PAID', 'US.FEE.LAPSE_INSTRUCTED'] });
    await waitFor(() => expect(rows()).toHaveLength(50));
    expect(rows()[0]).toHaveTextContent('US.FEE.PAID, US.FEE.LAPSE_INSTRUCTED');
    fireEvent.click(rows()[0]);
    expect(await screen.findByTestId('rulesbrowser-facts')).toHaveTextContent('US.FEE.PAID, US.FEE.LAPSE_INSTRUCTED');
  });

  it('the filter lists keep their values and counts for the whole release while a filter is on', async () => {
    open();
    await waitFor(() => expect(rows()).toHaveLength(50));
    const before = within(select('rulesbrowser-filter-jurisdiction')).getAllByRole('option').map(o => o.textContent);
    expect(before).toEqual(['All', 'EP (60)', 'US (60)']);
    fireEvent.change(select('rulesbrowser-filter-jurisdiction'), { target: { value: 'US' } });
    await waitFor(() => expect(countText()).toBe('50 of 60 rules'));
    expect(within(select('rulesbrowser-filter-jurisdiction')).getAllByRole('option').map(o => o.textContent)).toEqual(before);
  });

  it('searches the key and title after a pause, and clears every filter', async () => {
    const { server } = open();
    await waitFor(() => expect(rows()).toHaveLength(50));
    fireEvent.change(screen.getByTestId('rulesbrowser-search'), { target: { value: 'R007' } });
    await waitFor(() => expect(lastList(server)?.query.get('q')).toBe('R007'));
    await waitFor(() => expect(countText()).toBe('1 of 1 rules'));

    fireEvent.click(screen.getByTestId('rulesbrowser-clear'));
    await waitFor(() => expect(countText()).toBe('50 of 120 rules'));
    expect(lastList(server)?.query.has('q')).toBe(false);
    expect((screen.getByTestId('rulesbrowser-search') as HTMLInputElement).value).toBe('');
  });

  it('says so when no rule matches', async () => {
    open();
    await waitFor(() => expect(rows()).toHaveLength(50));
    fireEvent.change(screen.getByTestId('rulesbrowser-search'), { target: { value: 'no such rule anywhere' } });
    expect(await screen.findByTestId('rulesbrowser-empty')).toHaveTextContent('No rules match these filters.');
  });
});

describe('lazy scroll (ADR-051)', () => {
  it('loads the next page when the bottom is reached, until every rule is loaded, with no pager', async () => {
    const { server } = open();
    await waitFor(() => expect(rows()).toHaveLength(50));
    expect(screen.queryByRole('button', { name: /load more|next/i })).not.toBeInTheDocument();

    scrollToBottom();
    await waitFor(() => expect(rows()).toHaveLength(100));
    expect(lastList(server)?.query.get('skip')).toBe('50');
    expect(countText()).toBe('100 of 120 rules');

    scrollToBottom();
    await waitFor(() => expect(rows()).toHaveLength(120));
    expect(lastList(server)?.query.get('skip')).toBe('100');
    expect(countText()).toBe('120 of 120 rules');

    // Everything is loaded: no observer is left watching, and no further page is asked for.
    expect(observers.some(o => o.connected)).toBe(false);
    expect(server.listCalls()).toHaveLength(3);
  });

  it('a page is never listed twice', async () => {
    open();
    await waitFor(() => expect(rows()).toHaveLength(50));
    scrollToBottom();
    await waitFor(() => expect(rows()).toHaveLength(100));
    const titles = rows().map(r => r.textContent);
    expect(new Set(titles).size).toBe(titles.length);
  });

  it('a later page that fails keeps the rules already loaded and can be asked for again', async () => {
    const { server } = open({ failRequest: i => (i === 1 ? problem(503, 'rules.release.store_unavailable') : undefined) });
    await waitFor(() => expect(rows()).toHaveLength(50));
    scrollToBottom();
    const failed = await screen.findByTestId('rulesbrowser-more-failed');
    expect(failed).toHaveTextContent('More rules could not be loaded.');
    expect(rows()).toHaveLength(50);
    expect(screen.queryByTestId('rulesbrowser-list-failed')).not.toBeInTheDocument();

    fireEvent.click(within(failed).getByRole('button', { name: 'Try again' }));
    scrollToBottom();
    await waitFor(() => expect(rows()).toHaveLength(100));
    expect(screen.queryByTestId('rulesbrowser-more-failed')).not.toBeInTheDocument();
    expect(lastList(server)?.query.get('skip')).toBe('50');
  });

  it('a change of filters starts again at the first page', async () => {
    const { server } = open();
    await waitFor(() => expect(rows()).toHaveLength(50));
    scrollToBottom();
    await waitFor(() => expect(rows()).toHaveLength(100));
    fireEvent.change(select('rulesbrowser-filter-jurisdiction'), { target: { value: 'EP' } });
    await waitFor(() => expect(countText()).toBe('50 of 60 rules'));
    expect(lastList(server)?.query.get('skip')).toBe('0');
  });

  it('a release applied during the scroll restarts the list rather than mixing two releases', async () => {
    const { server } = open({ hashForRequest: i => (i === 1 ? 'sha256:bbbb' : 'sha256:cccc') });
    await waitFor(() => expect(rows()).toHaveLength(50));
    scrollToBottom();
    // The second request answers for a different content hash: the list is reloaded from skip 0 and holds one release's rules only.
    await waitFor(() => expect(server.listCalls().length).toBeGreaterThanOrEqual(3));
    await waitFor(() => expect(lastList(server)?.query.get('skip')).toBe('0'));
    await waitFor(() => expect(rows()).toHaveLength(50));
  });
});

describe('the stage filter (task 606b, shown only when the server provides the stage facet)', () => {
  it('is not on the page against a server with no stage facet', async () => {
    const { server } = open({ withStage: false });
    await waitFor(() => expect(rows()).toHaveLength(50));
    expect(screen.queryByTestId('rulesbrowser-filter-stage')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Stage')).not.toBeInTheDocument();
    expect(server.listCalls().every(c => !c.query.has('stage'))).toBe(true);
  });

  it('appears with the facet, lists its values in words with counts, and filters', async () => {
    const { server } = open({ withStage: true });
    await waitFor(() => expect(rows()).toHaveLength(50));
    const stage = select('rulesbrowser-filter-stage');
    const options = within(stage).getAllByRole('option').map(o => o.textContent ?? '');
    expect(options[0]).toBe('All');
    expect(options.some(o => o.startsWith('Prosecution ('))).toBe(true);
    expect(options.some(o => o.startsWith('No stage ('))).toBe(true);
    // The request carries no stage until one is picked.
    expect(server.listCalls().every(c => !c.query.has('stage'))).toBe(true);

    fireEvent.change(stage, { target: { value: 'PROSECUTION' } });
    await waitFor(() => expect(lastList(server)?.query.get('stage')).toBe('PROSECUTION'));
    await waitFor(() => expect(rows().length).toBeGreaterThan(0));
    await waitFor(() => expect(Number(countText().split(' of ')[1].split(' ')[0])).toBeLessThan(120));
    for (const row of rows()) expect(row).toHaveTextContent('Prosecution');
  });

  it('filters to the rules with no stage', async () => {
    const { server } = open({ withStage: true });
    await waitFor(() => expect(rows()).toHaveLength(50));
    fireEvent.change(select('rulesbrowser-filter-stage'), { target: { value: 'unset' } });
    await waitFor(() => expect(lastList(server)?.query.get('stage')).toBe('unset'));
    await waitFor(() => expect(countText()).toMatch(/^\d+ of 17 rules$/));
  });
});

describe('the rule view', () => {
  async function openFirstRule(opts: ServerOptions = {}) {
    const ctx = open(opts);
    await waitFor(() => expect(rows()).toHaveLength(50));
    fireEvent.click(rows()[0]);
    return ctx;
  }

  it('shows the English text, the sources and the assurance tier', async () => {
    const { server } = await openFirstRule();
    const detail = await screen.findByTestId('rulesbrowser-detail');
    expect(within(detail).getByTestId('rulesbrowser-english').textContent).toBe(EXPLANATION);
    expect(within(detail).getByTestId('rulesbrowser-assurance')).toHaveTextContent(DRAFT_LABEL);
    expect(DRAFT_LABEL.startsWith('draft - not counsel-verified')).toBe(true);
    const source = within(detail).getByTestId('rulesbrowser-source');
    expect(source).toHaveTextContent('USC-35, 2024, 133');
    expect(source).toHaveTextContent('abandoned if the applicant fails to reply');
    expect(within(source).getByRole('link')).toHaveAttribute('href', 'https://example.gov/35usc133');

    const call = server.calls.find(c => c.pathname.includes('/rules/US-R001'));
    expect(call?.url).toContain('/api/rules/releases/docketing%2F2026.12.1/rules/US-R001?version=1');
  });

  it('shows the per-version Task counts, with the version being read marked', async () => {
    const { server } = await openFirstRule({
      counts: [
        { ruleKey: 'US-R001', ruleVersion: 1, releaseId: RELEASE_ID, created: 7, open: 2 },
        { ruleKey: 'US-R001', ruleVersion: 2, releaseId: 'docketing/2027.01.0', created: 1, open: 1 },
      ],
    });
    const counts = await screen.findByTestId('rulesbrowser-counts-table');
    const tableRows = within(counts).getAllByTestId('rulesbrowser-counts-row');
    expect(tableRows).toHaveLength(2);
    expect(within(tableRows[0]).getByTestId('rulesbrowser-counts-created')).toHaveTextContent('7');
    expect(within(tableRows[0]).getByTestId('rulesbrowser-counts-open')).toHaveTextContent('2');
    expect(tableRows[0]).toHaveAttribute('aria-current', 'true');
    expect(tableRows[1]).not.toHaveAttribute('aria-current');
    expect(screen.getByTestId('rulesbrowser-counts-summary')).toHaveTextContent('This version created 7 Tasks; 2 are still open.');
    expect(server.calls.find(c => c.pathname === '/api/rules/reports/by-version')?.query.get('ruleKey')).toBe('US-R001');
  });

  it('says so when the version has created no Tasks', async () => {
    await openFirstRule({ counts: [] });
    expect(await screen.findByTestId('rulesbrowser-counts-summary')).toHaveTextContent('This version has not created any Tasks.');
  });

  it('a failed count does not hide the rule', async () => {
    await openFirstRule({ countsProblem: problem(503, 'rules.report.unavailable') });
    expect(await screen.findByTestId('rulesbrowser-counts-failed')).toHaveTextContent('The Task counts cannot be read right now');
    expect(screen.getByTestId('rulesbrowser-english')).toBeInTheDocument();
  });

  it('a rule that cannot be explained is a message, not a blank pane', async () => {
    await openFirstRule({ detailProblem: problem(500, 'rules.rule.explanation_failed') });
    const failed = await screen.findByTestId('rulesbrowser-detail-failed');
    expect(failed).toHaveTextContent("This rule can't be shown in plain English right now.");
  });

  it('shows a source address as a link only when it is a web address', async () => {
    await openFirstRule({ sources: [{ authorityCode: 'X', edition: null, locator: '1', quote: null, url: 'javascript:alert(1)' }] });
    const source = await screen.findByTestId('rulesbrowser-source');
    expect(within(source).queryByRole('link')).not.toBeInTheDocument();
    expect(source).toHaveTextContent('javascript:alert(1)');
  });

  it('says when a rule cites no sources', async () => {
    await openFirstRule({ sources: [] });
    expect(await screen.findByTestId('rulesbrowser-no-sources')).toHaveTextContent('This rule cites no sources.');
  });

  it('shows the stage of a rule when the server sends it', async () => {
    await openFirstRule({ withStage: true });
    const facts = await screen.findByTestId('rulesbrowser-facts');
    expect(facts).toHaveTextContent('Stage');
    expect(facts).toHaveTextContent('Filing');
  });

  it('opens on a placeholder and keeps the choice marked', async () => {
    open();
    await waitFor(() => expect(rows()).toHaveLength(50));
    expect(screen.getByTestId('rulesbrowser-placeholder')).toBeInTheDocument();
    fireEvent.click(rows()[1]);
    await screen.findByTestId('rulesbrowser-detail');
    expect(rows()[1]).toHaveAttribute('aria-selected', 'true');
    expect(rows()[0]).toHaveAttribute('aria-selected', 'false');
  });
});

describe('wiring and writes', () => {
  it('every call the page made was a GET', async () => {
    const { server } = open();
    await waitFor(() => expect(rows()).toHaveLength(50));
    scrollToBottom();
    await waitFor(() => expect(rows()).toHaveLength(100));
    fireEvent.click(rows()[0]);
    await screen.findByTestId('rulesbrowser-counts-table');
    expect(server.calls.length).toBeGreaterThanOrEqual(4);
    expect(server.calls.every(c => c.method === 'GET')).toBe(true);
  });
});
