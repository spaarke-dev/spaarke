/**
 * The optional `hideTitle` and `contentHeader` seams of the decision wizard (spaarke-intake-pipeline-r1 task 018, fix round 2; ADR-050:
 * a wizard embedded under platform chrome must not draw a second header).
 *
 * Pinned (both sides):
 *  - `embedded` alone draws the title bar (the item's headline as a level-1 heading, and a Close): the default every other host keeps
 *    (the Copilot widget's master-detail, any embedded host);
 *  - `embedded` + `hideTitle` draws neither the heading nor the title bar's Close, and the wizard is otherwise the same (steps, footer);
 *  - the modal wizard (the Console) is unchanged by the seams' absence: its dialog is titled with the headline;
 *  - `contentHeader` is given the SAME text the title bar shows, and a `requestClose` that is the title bar's close (the discard check
 *    first): nothing unrecorded closes at once, an unrecorded choice asks first, and "Keep deciding" closes nothing;
 *  - absent, no header is drawn.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { DO_ID, doItem, doPlan } from '../__fixtures__/decisionWizardFixtures';
import { DecisionWizardHost } from '../DecisionWizardHost';
import { launchDecisionWizard } from '../decisionWizardLauncher';
import { makeLoader, makeService, renderWizard } from './decisionTestKit';

const exact = (name: string) => new RegExp(`^${name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`, 'i');
const button = (name: string) => screen.getByRole('button', { name: exact(name) });

function setup(props: Partial<Parameters<typeof renderWizard>[0]> = {}) {
  const service = makeService({ plans: { [DO_ID]: { ...doPlan, nextSteps: [] } } });
  const view = renderWizard({
    service,
    loadItem: makeLoader([doItem]),
    itemIds: [DO_ID],
    startItemId: DO_ID,
    ...props,
  });
  return { service, ...view };
}

/** The title bar's heading: the shell draws it as a level-1 heading. */
const titleHeading = () => screen.queryByRole('heading', { level: 1 });

async function ready() {
  await screen.findByTestId('step-found');
}

describe('hideTitle (embedded)', () => {
  it('embedded alone keeps the title bar: the headline as a heading and a Close', async () => {
    setup({ embedded: true });
    await ready();
    expect(titleHeading()).toBeInTheDocument();
    expect(titleHeading()?.textContent?.length).toBeGreaterThan(0);
    expect(screen.getAllByRole('button', { name: /^close$/i }).length).toBeGreaterThan(0);
  });

  it('embedded + hideTitle draws no heading and no title-bar Close, and keeps the steps and the footer', async () => {
    setup({ embedded: true, hideTitle: true });
    await ready();
    expect(titleHeading()).toBeNull();
    expect(screen.queryByRole('button', { name: /^close$/i })).toBeNull();
    expect(screen.getByRole('navigation', { name: 'Wizard steps' })).toBeInTheDocument();
    expect(button('Next')).toBeInTheDocument();
  });

  it('hideTitle false is the same as absent', async () => {
    setup({ embedded: true, hideTitle: false });
    await ready();
    expect(titleHeading()).toBeInTheDocument();
  });

  it('the modal wizard (the Console) is unchanged when the seams are absent: a dialog titled with the headline', async () => {
    setup();
    await ready();
    const dialog = screen.getByRole('dialog');
    expect(dialog).toBeInTheDocument();
    expect(dialog).toHaveAccessibleName(/\S/);
  });
});

describe('contentHeader', () => {
  const header = jest.fn();
  beforeEach(() => {
    header.mockReset();
    header.mockImplementation(({ title, requestClose }: { title: string; requestClose: () => void }) => (
      <div data-testid="host-header">
        <button onClick={requestClose}>Host back</button>
        <span data-testid="host-title">{title}</span>
      </div>
    ));
  });

  it('is given the text the title bar shows (one source), and nothing is drawn without it', async () => {
    const { unmount } = setup({ embedded: true });
    await ready();
    const shown = titleHeading()?.textContent;
    expect(screen.queryByTestId('host-header')).toBeNull();
    unmount();

    setup({ embedded: true, contentHeader: header });
    await ready();
    expect(screen.getByTestId('host-title').textContent).toBe(shown);
    expect(shown).toMatch(/\S/);
  });

  it('closes at once when nothing is unrecorded, and writes nothing', async () => {
    const { onClose, service } = setup({ embedded: true, hideTitle: true, contentHeader: header });
    await ready();
    fireEvent.click(button('Host back'));
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(service.commit).not.toHaveBeenCalled();
  });

  it('goes through the discard check when a choice was made: asks first, Keep deciding closes nothing, Discard closes', async () => {
    const { onClose, service } = setup({ embedded: true, hideTitle: true, contentHeader: header });
    await ready();
    fireEvent.click(button('Next')); // to Mark complete
    await screen.findByTestId('step-action-mark-complete');
    fireEvent.click(button('Next')); // takes it: a choice
    await screen.findByTestId('step-confirm');

    fireEvent.click(button('Host back'));
    expect(await screen.findByText('Discard unrecorded choices?')).toBeInTheDocument();
    expect(onClose).not.toHaveBeenCalled();

    fireEvent.click(await screen.findByRole('button', { name: 'Keep deciding', hidden: true }));
    await waitFor(() => expect(screen.queryByText('Discard unrecorded choices?')).toBeNull());
    expect(onClose).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: 'Host back' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Discard and close', hidden: true }));
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(service.commit).not.toHaveBeenCalled();
  });
});

describe('the hosts keep the title bar by default (DecisionWizardHost, no hideTitle)', () => {
  const fetchFn = jest.fn(async (url: string) => {
    const body = url.includes('suppression')
      ? { signalId: DO_ID, dismissalsInWindow: 0, windowDays: 30, threshold: 3, suppressed: false }
      : { ...doPlan, nextSteps: [] };
    return { ok: true, status: 200, json: async () => body } as unknown as Response;
  });

  function mountHost(embedded: boolean) {
    const view = render(
      <FluentProvider theme={webLightTheme}>
        <DecisionWizardHost authenticatedFetch={fetchFn as never} bffBaseUrl="" embedded={embedded} />
      </FluentProvider>
    );
    void launchDecisionWizard({
      itemId: DO_ID,
      core: null,
      visibleList: [DO_ID],
      loadItem: makeLoader([doItem]),
    } as never);
    return view;
  }

  it('the Console host (the modal wizard): the dialog carries the headline as its title', async () => {
    mountHost(false);
    await ready();
    const dialog = screen.getByRole('dialog');
    expect(dialog).toHaveAccessibleName(/\S/);
  });

  it('the in-page host (the widget master-detail form): the embedded title bar and its Close are drawn', async () => {
    mountHost(true);
    await ready();
    expect(titleHeading()).toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: /^close$/i }).length).toBeGreaterThan(0);
  });
});
