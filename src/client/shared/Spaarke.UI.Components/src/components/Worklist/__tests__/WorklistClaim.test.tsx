/**
 * The row's claim, drawn from the route's `claim` member (spaarke-intake-pipeline-r1 task 025, replacing task 019's host `rowAction`).
 * Both sides are pinned:
 *  - a row with no `claim` renders exactly as before (no claim UI at all), and an unknown state is not a claim;
 *  - unclaimed: a Claim button, one service call per click even on a double click, the lists read again after success so the row then
 *    shows what the server says ("Claimed by you"), a fixed sentence under the row (role="status") after a refusal;
 *  - mine / other / other without a name: their texts, no button;
 *  - a service without `claim` offers no button.
 * Also the parser: `claim` survives `parseWorklistResponse`, an unknown state is dropped.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import { WorklistWidget } from '..';
import { parseWorklistResponse } from '../worklistService';
import type { WorklistService } from '../worklistService';
import {
  A1,
  A2,
  A3,
  body,
  fakeService,
  group,
  matterCore,
  routeItem,
  serviceRequestCore,
} from '../__fixtures__/worklistRouteFixtures';

const TODAY = new Date(2026, 9, 9, 10, 30);
const X4 = '10000000-0000-0000-0000-000000000004';
const X5 = '10000000-0000-0000-0000-000000000005';
const X6 = '10000000-0000-0000-0000-000000000006';

beforeEach(() => window.localStorage.clear());

type Raw = Record<string, unknown>;

const claimOf = (claim: Raw | null | undefined): Raw => (claim ? { claim } : {});

const lanes = (claims: { a1?: Raw | null; a2?: Raw | null; a3?: Raw | null } = {}): Raw =>
  body(
    'lanes',
    [
      group(matterCore, [
        routeItem(A1, 'Decide', { subjectName: 'Request one', workType: 'reviewIntake', ...claimOf(claims.a1) }),
        routeItem(A2, 'Decide', { subjectName: 'Request two', workType: 'reviewIntake', ...claimOf(claims.a2) }),
      ]),
      group(serviceRequestCore, [
        routeItem(A3, 'Decide', { subjectName: 'Request three', workType: 'reviewIntake', ...claimOf(claims.a3) }),
        routeItem(X4, 'Decide', {
          subjectName: 'Request four',
          workType: 'reviewIntake',
          claim: { state: 'other', claimedByName: null },
        }),
        routeItem(X5, 'Decide', { subjectName: 'Plain item' }),
        routeItem(X6, 'Decide', { subjectName: 'Odd state', claim: { state: 'borrowed' } }),
      ]),
    ],
    []
  );

function renderWidget(bodies: { lanes: Raw }, claim?: WorklistService['claim']) {
  const service = Object.assign(fakeService(bodies), claim ? { claim } : {});
  render(
    <FluentProvider theme={webLightTheme}>
      <WorklistWidget service={service} today={TODAY} launchWizard={jest.fn(async () => ({ opened: true }))} />
    </FluentProvider>
  );
  return service;
}

async function openDecideLane() {
  await screen.findByTestId('worklist-widget');
  const lane = screen.getByTestId('worklist-lane-Decide');
  const toggle = within(lane).getByTestId('lane-toggle-Decide');
  if (toggle.getAttribute('aria-expanded') === 'false') fireEvent.click(toggle);
  return lane;
}

/** The claim line under the row whose headline contains `subject`. */
const claimLineOf = (lane: HTMLElement, subject: string) => {
  const li = within(lane)
    .getAllByRole('listitem')
    .find(el => within(el).queryByText(new RegExp(subject)));
  return li ? within(li).queryByTestId('worklist-claim') : null;
};

describe('a row with no claim, or an unknown one', () => {
  it('renders exactly as before: no claim UI anywhere', async () => {
    renderWidget({ lanes: lanes() }, jest.fn());
    const lane = await openDecideLane();

    expect(claimLineOf(lane, 'Request one')).toBeNull();
    expect(claimLineOf(lane, 'Request two')).toBeNull();
    expect(claimLineOf(lane, 'Plain item')).toBeNull();
    expect(claimLineOf(lane, 'Odd state')).toBeNull();
    expect(within(lane).queryByTestId('claim-button')).toBeNull();
  });

  it('the parser keeps a known claim and drops an unknown state', () => {
    const data = parseWorklistResponse(lanes({ a1: { state: 'other', claimedByName: 'Pat Doe' } }), 'lanes');
    const items = data.Decide.flatMap(g => g.items);
    expect(items.find(i => i.signalId === A1)?.claim).toEqual({ state: 'other', claimedByName: 'Pat Doe' });
    expect(items.find(i => i.signalId === X6)?.claim).toBeUndefined();
    expect(items.find(i => i.signalId === X5)?.claim).toBeUndefined();
  });
});

describe('the claim states drawn from the data', () => {
  it('mine, other, and other without a name show their texts and no button', async () => {
    renderWidget(
      { lanes: lanes({ a1: { state: 'mine' }, a2: { state: 'other', claimedByName: 'Pat Doe' } }) },
      jest.fn()
    );
    const lane = await openDecideLane();

    expect(within(claimLineOf(lane, 'Request one')!).getByTestId('claim-state')).toHaveTextContent(/^Claimed by you$/);
    expect(within(claimLineOf(lane, 'Request two')!).getByTestId('claim-state')).toHaveTextContent(
      /^Claimed by Pat Doe$/
    );
    expect(within(claimLineOf(lane, 'Request four')!).getByTestId('claim-state')).toHaveTextContent(/^Claimed$/);
    expect(within(lane).queryByTestId('claim-button')).toBeNull();
  });

  it('unclaimed shows a Claim button on that row only', async () => {
    renderWidget({ lanes: lanes({ a1: { state: 'unclaimed', canClaim: true } }) }, jest.fn());
    const lane = await openDecideLane();

    const buttons = within(lane).getAllByTestId('claim-button');
    expect(buttons).toHaveLength(1);
    expect(buttons[0]).toHaveTextContent('Claim');
    expect(within(claimLineOf(lane, 'Request one')!).getByTestId('claim-button')).toBe(buttons[0]);
  });

  it('a service with no claim method offers no button for an unclaimed row', async () => {
    renderWidget({ lanes: lanes({ a1: { state: 'unclaimed', canClaim: true } }) });
    const lane = await openDecideLane();

    expect(within(lane).queryByTestId('claim-button')).toBeNull();
  });

  it.each([
    ['absent', { state: 'unclaimed' }],
    ['false', { state: 'unclaimed', canClaim: false }],
    ['not a boolean', { state: 'unclaimed', canClaim: 'yes' }],
  ])('an unclaimed row whose canClaim is %s says "Not claimed" and offers no Claim button', async (_label, claim) => {
    renderWidget({ lanes: lanes({ a1: claim as Raw }) }, jest.fn());
    const lane = await openDecideLane();

    expect(within(claimLineOf(lane, 'Request one')!).getByTestId('claim-state')).toHaveTextContent(/^Not claimed$/);
    expect(within(lane).queryByTestId('claim-button')).toBeNull();
  });

  it('the parser keeps canClaim only when it is exactly true', () => {
    const data = parseWorklistResponse(
      lanes({ a1: { state: 'unclaimed', canClaim: true }, a2: { state: 'unclaimed', canClaim: 'yes' } }),
      'lanes'
    );
    const items = data.Decide.flatMap(g => g.items);
    expect(items.find(i => i.signalId === A1)?.claim).toEqual({
      state: 'unclaimed',
      claimedByName: null,
      canClaim: true,
    });
    expect(items.find(i => i.signalId === A2)?.claim?.canClaim).toBeUndefined();
  });
});

describe('claiming from the row', () => {
  it('one call per click even on a double click; on ok the lists are read again and the row shows the server state', async () => {
    const bodies = { lanes: lanes({ a1: { state: 'unclaimed', canClaim: true } }) };
    let finish: (v: { ok: true }) => void = () => undefined;
    const claim = jest.fn(() => {
      bodies.lanes = lanes({ a1: { state: 'mine' } });
      return new Promise<{ ok: true }>(resolve => (finish = resolve));
    });
    const service = renderWidget(bodies, claim);
    const lane = await openDecideLane();
    const reads = service.read.mock.calls.length;

    const button = within(lane).getByTestId('claim-button');
    fireEvent.click(button);
    fireEvent.click(button);
    expect(button).toBeDisabled();
    expect(claim).toHaveBeenCalledTimes(1);
    expect(claim).toHaveBeenCalledWith(A1);

    await act(async () => finish({ ok: true }));

    await waitFor(() => expect(service.read.mock.calls.length).toBeGreaterThan(reads));
    await waitFor(() =>
      expect(within(claimLineOf(lane, 'Request one')!).getByTestId('claim-state')).toHaveTextContent('Claimed by you')
    );
    expect(within(lane).queryByTestId('claim-button')).toBeNull();
    expect(claim).toHaveBeenCalledTimes(1);
  });

  it('a refusal shows the fixed sentence under the row (role=status) and reads the lists again, so the row takes the server state', async () => {
    const bodies = { lanes: lanes({ a1: { state: 'unclaimed', canClaim: true } }) };
    const claim = jest.fn(() => {
      // Someone else claimed it first: the server's next read says so.
      bodies.lanes = lanes({ a1: { state: 'other', claimedByName: 'Pat Doe' } });
      return Promise.resolve({ ok: false as const, message: 'Someone else has claimed this item.' });
    });
    const service = renderWidget(bodies, claim);
    const lane = await openDecideLane();
    const reads = service.read.mock.calls.length;

    await act(async () => fireEvent.click(within(lane).getByTestId('claim-button')));

    await waitFor(() => expect(service.read.mock.calls.length).toBeGreaterThan(reads));
    const failure = await within(lane).findByTestId('claim-failure');
    expect(failure).toHaveTextContent('Someone else has claimed this item.');
    expect(failure).toHaveAttribute('role', 'status');
    await waitFor(() =>
      expect(within(claimLineOf(lane, 'Request one')!).getByTestId('claim-state')).toHaveTextContent(
        'Claimed by Pat Doe'
      )
    );
    expect(within(lane).queryByTestId('claim-button')).toBeNull();
    expect(claim).toHaveBeenCalledTimes(1);
  });

  it('a service that throws is shown as a plain retryable sentence, never its text', async () => {
    const claim = jest.fn().mockRejectedValue(new Error('boom: record 123'));
    renderWidget({ lanes: lanes({ a1: { state: 'unclaimed', canClaim: true } }) }, claim);
    const lane = await openDecideLane();

    await act(async () => fireEvent.click(within(lane).getByTestId('claim-button')));

    const failure = await within(lane).findByTestId('claim-failure');
    expect(failure).toHaveTextContent('The item could not be claimed right now. Try again.');
    expect(failure.textContent).not.toContain('record 123');
  });
});
