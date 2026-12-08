/**
 * RecordDecisions code page - wiring test (spaarke-intake-pipeline-r1 task 018, FR-11).
 *
 * Renders the page's view (`src/solutions/RecordDecisions/src/RecordDecisionsPage.tsx`, the component `main.tsx` mounts) with a bootstrap
 * double over the REAL worklist and wizard services, and a fetch in `authenticatedFetch`'s production shape, so the whole path is the code
 * that ships. Pinned:
 *   1. nothing is sent until auth is ready, and a malformed launch (or no BFF base) shows the error bar and sends nothing;
 *   2. the panel is rendered directly with no modal envelope (no dialog role) and the wizard is embedded;
 *   3. every call is `{host}/api/v1/signals/...` (the host-only base: never `/api/api`);
 *   4. Claim is the SERVER's: the plan's claim prerequisite shows it, the click POSTs the claim route once, the reloaded plan unlocks Next,
 *      and the decision is ONE POST to the commit route; the page wires no claim of its own;
 *   5. another record's item never appears.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { webLightTheme } from '@fluentui/react-components';
import { RecordDecisionsPage } from '../../../../../solutions/RecordDecisions/src/RecordDecisionsPage';
import type { IRecordDecisionsPageBootstrap } from '../../../../../solutions/RecordDecisions/src/RecordDecisionsPage';
import { throwingAuthenticatedFetch } from './helpers/authenticatedFetchDouble';
import { commitResult, suppression } from '../components/DecisionWizard/__fixtures__/decisionWizardFixtures';

const BASE = 'https://bff.example.test';
const RECORD = 'b1b1b1b1-0000-4000-8000-000000000001';
const OTHER = 'b1b1b1b1-0000-4000-8000-000000000002';
const MINE = '20000000-0000-4000-8000-000000000001';
const THEIRS = '20000000-0000-4000-8000-000000000002';

const worklistBody = {
  lanes: [
    {
      lane: 'Decide',
      groups: [
        {
          core: { recordType: 'sprk_widget', recordId: RECORD, typeLabel: 'Widget', name: 'Widget 1' },
          items: [
            {
              signalId: MINE,
              lane: 'Decide',
              subjectName: 'Widget one item',
              ruleShortName: 'Needs a decision',
              raisedOn: '2026-10-07T09:00:00Z',
            },
          ],
        },
        {
          core: { recordType: 'sprk_widget', recordId: OTHER, typeLabel: 'Widget', name: 'Widget 2' },
          items: [
            { signalId: THEIRS, lane: 'Decide', subjectName: 'Widget two item', ruleShortName: 'Needs a decision' },
          ],
        },
      ],
    },
    { lane: 'Do', groups: [] },
  ],
};

const action = {
  code: 'confirm-action',
  label: 'Confirm it',
  recordClass: 'Judgement',
  isRecommended: true,
  parameters: [],
  effectLines: ['Does the thing'],
  excludes: [],
};

const plan = (prerequisites?: unknown[]) => ({
  signalId: MINE,
  lane: 'Decide',
  policyVersionId: 'dddddddd-0000-0000-0000-0000000000a1',
  actions: [action],
  nextSteps: [],
  dismissalReasons: [],
  ...(prerequisites ? { prerequisites } : {}),
});

const ok = (body: unknown) => ({ ok: true, status: 200, json: async () => body }) as unknown as Response;

interface Call {
  method: string;
  url: string;
}

/** The server: the worklist, the plan (claim unsatisfied until the claim POST), suppression, claim and commit. Records every call. */
function makeServer() {
  const calls: Call[] = [];
  let claimed = false;
  const fetchMock = throwingAuthenticatedFetch(async (url, init) => {
    const method = init?.method ?? 'GET';
    calls.push({ method, url });
    if (url.includes('/signals/worklist')) return ok(worklistBody);
    if (url.endsWith(`/${MINE}/decision-plan`))
      return ok(plan([{ kind: 'claim', satisfied: claimed, ...(claimed ? {} : { canClaim: true }) }]));
    if (url.endsWith(`/${MINE}/suppression`)) return ok(suppression({ signalId: MINE }));
    if (url.endsWith(`/${MINE}/claim`)) {
      claimed = true;
      return ok({ signalId: MINE, claim: { state: 'mine' } });
    }
    if (url.endsWith(`/${MINE}/decision`)) return ok(commitResult({ signals: [{ signalId: MINE, state: 'Acted' }] }));
    throw new Error(`unexpected call ${method} ${url}`);
  });
  return { fetchMock, calls };
}

function bootstrap(
  params: Record<string, string | undefined>,
  over: Partial<IRecordDecisionsPageBootstrap> = {}
): IRecordDecisionsPageBootstrap & { fetchMock: jest.Mock; calls: Call[] } {
  const { fetchMock, calls } = makeServer();
  return {
    theme: webLightTheme,
    params,
    isAuthReady: true,
    bffBaseUrl: BASE,
    authenticatedFetch: fetchMock,
    fetchMock,
    calls,
    ...over,
  } as IRecordDecisionsPageBootstrap & { fetchMock: jest.Mock; calls: Call[] };
}

const LAUNCH = { entity: 'sprk_widget', id: RECORD };
const exact = (name: string) => new RegExp(`^${name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`, 'i');
const button = (name: string) => screen.getByRole('button', { name: exact(name) });

describe('RecordDecisions page: the launch is validated and nothing is sent before it is', () => {
  it('shows Initializing and sends nothing until auth is ready', () => {
    const b = bootstrap(LAUNCH, { isAuthReady: false });
    render(<RecordDecisionsPage b={b} />);
    expect(screen.getByText('Initializing...')).toBeInTheDocument();
    expect(b.fetchMock).not.toHaveBeenCalled();
  });

  it.each([
    ['no table', { id: RECORD }],
    ['no id', { entity: 'sprk_widget' }],
    ['a malformed id', { entity: 'sprk_widget', id: 'not-a-guid' }],
    ['a malformed table', { entity: 'sprk_widget; drop', id: RECORD }],
  ])('%s: shows the error bar and sends nothing', (_name, params) => {
    const b = bootstrap(params);
    render(<RecordDecisionsPage b={b} />);
    expect(screen.getByText('The decisions could not be opened. Close this window and try again.')).toBeInTheDocument();
    expect(b.fetchMock).not.toHaveBeenCalled();
  });

  it('with no BFF base (auth failed to initialise) it says so and sends nothing', () => {
    const b = bootstrap(LAUNCH, { bffBaseUrl: '' });
    render(<RecordDecisionsPage b={b} />);
    expect(screen.getByText('The decisions could not be opened. Close this window and try again.')).toBeInTheDocument();
    expect(b.fetchMock).not.toHaveBeenCalled();
  });
});

describe('RecordDecisions page: the panel over the real services', () => {
  it("lists only this record's item, directly (no dialog envelope), reading the worklist at the host-only base", async () => {
    const b = bootstrap({ ...LAUNCH, id: `{${RECORD.toUpperCase()}}` });
    render(<RecordDecisionsPage b={b} />);

    expect(await screen.findByText('Widget one item')).toBeInTheDocument();
    expect(screen.queryByText('Widget two item')).toBeNull();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(b.calls).toEqual([{ method: 'GET', url: `${BASE}/api/v1/signals/worklist?set=lanes` }]);
  });

  it('claims through the server-described prerequisite, then records ONE decision; every call is at the host-only base', async () => {
    const b = bootstrap(LAUNCH);
    render(<RecordDecisionsPage b={b} />);

    fireEvent.click(await screen.findByRole('button', { name: /widget one item/i }));
    await screen.findByTestId('step-found');
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(screen.getByTestId('claim-prerequisite')).toBeInTheDocument();
    expect(button('Next')).toBeDisabled();

    await act(async () => {
      fireEvent.click(screen.getByTestId('claim-button'));
    });
    await waitFor(() => expect(button('Next')).toBeEnabled());

    fireEvent.click(button('Next'));
    await screen.findByTestId('step-action-confirm-action');
    fireEvent.click(button('Next'));
    await screen.findByTestId('step-confirm');
    fireEvent.click(button('Record decision'));
    await screen.findByTestId('status-bar');

    const posts = b.calls.filter(c => c.method === 'POST').map(c => c.url);
    expect(posts).toEqual([`${BASE}/api/v1/signals/${MINE}/claim`, `${BASE}/api/v1/signals/${MINE}/decision`]);
    for (const call of b.calls) {
      expect(call.url.startsWith(`${BASE}/api/v1/signals/`)).toBe(true);
      expect(call.url).not.toContain('/api/api');
    }
    // The other record's item was never planned or touched.
    expect(b.calls.some(c => c.url.includes(THEIRS))).toBe(false);
  });
});
