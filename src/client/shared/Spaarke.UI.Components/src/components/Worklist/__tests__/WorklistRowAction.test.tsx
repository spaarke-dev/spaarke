/**
 * The optional `rowAction` seam of `WorklistWidget` (spaarke-intake-pipeline-r1 task 019, FR-11): a host names an action for a row (the
 * intake Claim) and the widget shows its button under that row. Both sides are pinned:
 *  - absent, no row has an action and the lanes render exactly as before;
 *  - present, the button appears only on the rows the provider names, one call per click, disabled while the call is out, and the host's
 *    sentence is shown as it comes;
 *  - a success reads the lists again (the item moves on as the server's state moved on); a refusal does not.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import { WorklistWidget } from '..';
import type { WorklistRowActionProvider } from '..';
import { ROUTE_BODIES, fakeService } from '../__fixtures__/worklistRouteFixtures';

const TODAY = new Date(2026, 9, 9, 10, 30);

beforeEach(() => window.localStorage.clear());

function renderWidget(rowAction?: WorklistRowActionProvider) {
  const service = fakeService(ROUTE_BODIES);
  render(
    <FluentProvider theme={webLightTheme}>
      <WorklistWidget
        service={service}
        today={TODAY}
        launchWizard={jest.fn(async () => ({ opened: true }))}
        rowAction={rowAction}
      />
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

/** The fixture's Service request card is the only core of that type in the Decide lane. */
const onServiceRequests =
  (run: () => Promise<{ ok: boolean; message: string }>): WorklistRowActionProvider =>
  (_item, core) =>
    core?.recordType === 'sprk_servicerequest' ? { label: 'Claim', run } : null;

describe('WorklistWidget rowAction', () => {
  it('absent: no row has an action', async () => {
    renderWidget();
    const lane = await openDecideLane();

    expect(within(lane).queryByTestId('row-action')).toBeNull();
    expect(within(lane).queryByTestId('row-action-button')).toBeNull();
  });

  it('present: the button shows only on the rows the provider names', async () => {
    renderWidget(onServiceRequests(jest.fn()));
    const lane = await openDecideLane();

    const lines = within(lane).getAllByTestId('issue-line').length;
    const buttons = within(lane).getAllByTestId('row-action-button');
    expect(buttons).toHaveLength(1);
    expect(buttons[0]).toHaveTextContent('Claim');
    expect(lines).toBeGreaterThan(buttons.length);
  });

  it('one call per click: disabled while the call is out, then the sentence shows and the lists are read again', async () => {
    let finish: (v: { ok: boolean; message: string }) => void = () => undefined;
    const run = jest.fn(() => new Promise<{ ok: boolean; message: string }>(resolve => (finish = resolve)));
    const service = renderWidget(onServiceRequests(run));
    const lane = await openDecideLane();
    const reads = service.read.mock.calls.length;

    const button = within(lane).getByTestId('row-action-button');
    fireEvent.click(button);
    fireEvent.click(button);
    expect(button).toBeDisabled();
    expect(run).toHaveBeenCalledTimes(1);

    await act(async () => finish({ ok: true, message: 'You have claimed this request.' }));

    expect(await within(lane).findByTestId('row-action-result')).toHaveTextContent('You have claimed this request.');
    await waitFor(() => expect(service.read.mock.calls.length).toBeGreaterThan(reads));
    expect(within(lane).queryByTestId('row-action-button')).toBeNull();
  });

  it('a refusal shows the sentence, keeps the button for another try and reads nothing again', async () => {
    const run = jest.fn().mockResolvedValue({ ok: false, message: 'Someone else has claimed this request.' });
    const service = renderWidget(onServiceRequests(run));
    const lane = await openDecideLane();
    const reads = service.read.mock.calls.length;

    await act(async () => fireEvent.click(within(lane).getByTestId('row-action-button')));

    expect(await within(lane).findByTestId('row-action-result')).toHaveTextContent(
      'Someone else has claimed this request.'
    );
    expect(within(lane).getByTestId('row-action-button')).toBeEnabled();
    expect(service.read.mock.calls.length).toBe(reads);
  });

  it('a rejected call shows a plain retryable sentence and never the host error text', async () => {
    const run = jest.fn().mockRejectedValue(new Error('boom: record 123'));
    renderWidget(onServiceRequests(run));
    const lane = await openDecideLane();

    await act(async () => fireEvent.click(within(lane).getByTestId('row-action-button')));

    const result = await within(lane).findByTestId('row-action-result');
    expect(result).toHaveTextContent('This step could not be completed. Try again.');
    expect(result.textContent).not.toContain('record 123');
  });
});
