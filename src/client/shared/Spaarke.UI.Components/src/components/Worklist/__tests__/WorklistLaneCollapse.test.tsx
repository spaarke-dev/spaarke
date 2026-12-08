/**
 * Worklist lane subtitles and the collapsible card list - unit tests (task 169, D-195 as amended by the owner 2026-11-30, ISS-013).
 * The stated contract:
 *  - each lane keeps its title and shows the D-195 subtitle ("Items that need your decision", "Your work that is due soon or overdue")
 *  - the card list starts collapsed on EVERY load; the title, subtitle, count, start button and metric cards stay visible
 *  - the toggle ("Show items" / "Hide items", aria-expanded, aria-controls) opens and closes it; the two lanes are independent
 *  - nothing is stored: a re-mount starts closed again, and browser storage (readable or not) is never touched
 *  - a metric card only filters its lane and leaves the list closed; only "Show items" opens it; the start button works in either state
 *  - `hideItemList` (the Copilot widget) renders cards only: no toggle and no list region
 *  - the lane keys and test ids are unchanged
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import { WorklistWidget } from '..';
import type { WorklistService } from '..';
import type { DecisionWizardLaunchRequest } from '../../DecisionWizard';
import { WorklistLanePanel } from '../WorklistLanePanel';
import { buildLaneView } from '../worklistView';
import { A1, body, fakeService } from '../__fixtures__/worklistRouteFixtures';

const TODAY = new Date(2026, 9, 9, 10, 30);

type Launch = jest.Mock<Promise<{ opened: boolean }>, [DecisionWizardLaunchRequest]>;

function renderWidget(service: WorklistService = fakeService(), aggregateRow?: React.ReactNode) {
  const launchWizard: Launch = jest.fn(async () => ({ opened: true }));
  const utils = render(
    <FluentProvider theme={webLightTheme}>
      <WorklistWidget service={service} today={TODAY} launchWizard={launchWizard} aggregateRow={aggregateRow} />
    </FluentProvider>
  );
  return { ...utils, launchWizard };
}

const ready = () => screen.findByTestId('worklist-widget');
const lane = (name: 'Decide' | 'Do') => screen.getByTestId(`worklist-lane-${name}`);
const toggle = (name: 'Decide' | 'Do') => within(lane(name)).getByTestId(`lane-toggle-${name}`);
const region = (name: 'Decide' | 'Do') => within(lane(name)).getByTestId(`lane-region-${name}`);

beforeEach(() => window.localStorage.clear());
afterEach(() => jest.restoreAllMocks());

describe('lane subtitles', () => {
  it('shows the D-195 subtitle under each unchanged title, and describes the section by it', async () => {
    renderWidget();
    await ready();
    expect(within(lane('Decide')).getByRole('heading', { name: 'Decide' })).toBeInTheDocument();
    expect(within(lane('Do')).getByRole('heading', { name: 'Do' })).toBeInTheDocument();
    expect(within(lane('Decide')).getByText('Items that need your decision')).toBeVisible();
    expect(within(lane('Do')).getByText('Your work that is due soon or overdue')).toBeVisible();
    expect(lane('Decide')).toHaveAccessibleDescription('Items that need your decision');
    expect(lane('Do')).toHaveAccessibleDescription('Your work that is due soon or overdue');
    // Button labels and test ids are unchanged.
    expect(within(lane('Decide')).getByRole('button', { name: 'Start review' })).toBeVisible();
    expect(within(lane('Do')).getByRole('button', { name: 'Work through these' })).toBeVisible();
  });
});

describe('collapsible card list', () => {
  it('starts collapsed with no stored value, and keeps the title, subtitle, count, button and metric cards visible', async () => {
    renderWidget();
    await ready();
    for (const name of ['Decide', 'Do'] as const) {
      const l = within(lane(name));
      expect(toggle(name)).toHaveAttribute('aria-expanded', 'false');
      expect(toggle(name)).toHaveTextContent('Show items');
      expect(region(name)).not.toBeVisible();
      // The author CSS must not override the hidden attribute: a `display: flex` class on a hidden element still shows it.
      expect(window.getComputedStyle(region(name)).display).toBe('none');
      expect(l.getByRole('button', { name: /^All/ })).toBeVisible();
      expect(l.getByRole('heading', { name })).toBeVisible();
      expect(l.getByTestId(`lane-subtitle-${name}`)).toBeVisible();
      expect(l.getByTestId(`lane-count-${name}`)).toBeVisible();
      expect(l.getByTestId(`lane-start-${name}`)).toBeVisible();
    }
  });

  it('the toggle opens and closes the list, and wires aria-controls to the region', async () => {
    renderWidget();
    await ready();
    expect(toggle('Decide')).toHaveAttribute('aria-controls', region('Decide').id);

    await userEvent.click(toggle('Decide'));
    expect(toggle('Decide')).toHaveAttribute('aria-expanded', 'true');
    expect(toggle('Decide')).toHaveTextContent('Hide items');
    expect(region('Decide')).toBeVisible();
    expect(within(region('Decide')).getAllByTestId('issue-line').length).toBeGreaterThan(0);

    await userEvent.click(toggle('Decide'));
    expect(toggle('Decide')).toHaveAttribute('aria-expanded', 'false');
    expect(region('Decide')).not.toBeVisible();
  });

  it('nothing is remembered: a re-mount starts closed again, the lanes are independent, and storage is never written', async () => {
    const setItem = jest.spyOn(Storage.prototype, 'setItem');
    const first = renderWidget();
    await ready();
    await userEvent.click(toggle('Do'));
    expect(toggle('Do')).toHaveAttribute('aria-expanded', 'true');
    // Opening Do leaves Decide closed.
    expect(toggle('Decide')).toHaveAttribute('aria-expanded', 'false');
    first.unmount();

    renderWidget();
    await ready();
    expect(toggle('Do')).toHaveAttribute('aria-expanded', 'false');
    expect(region('Do')).not.toBeVisible();
    expect(toggle('Decide')).toHaveAttribute('aria-expanded', 'false');
    expect(setItem).not.toHaveBeenCalled();
    expect(window.localStorage.length).toBe(0);
  });

  it('a value left in storage by an earlier version is ignored, and browser storage that throws is never touched', async () => {
    window.localStorage.setItem('spaarke.worklist.laneOpen', JSON.stringify({ Decide: true, Do: true }));
    const getItem = jest.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('storage blocked');
    });
    const setItem = jest.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('storage blocked');
    });
    renderWidget();
    await ready();
    for (const name of ['Decide', 'Do'] as const) {
      expect(toggle(name)).toHaveAttribute('aria-expanded', 'false');
      expect(region(name)).not.toBeVisible();
    }
    await userEvent.click(toggle('Decide'));
    expect(region('Decide')).toBeVisible();
    await userEvent.click(toggle('Decide'));
    expect(region('Decide')).not.toBeVisible();
    expect(getItem).not.toHaveBeenCalled();
    expect(setItem).not.toHaveBeenCalled();
  });

  it('a metric card only filters its own lane and leaves the list closed; Show items then opens it (ISS-013)', async () => {
    renderWidget();
    await ready();
    const card = within(lane('Do'))
      .getAllByRole('button', { name: /./ })
      .find(b => b.getAttribute('aria-pressed') === 'false' && !b.hasAttribute('disabled'))!;
    await userEvent.click(card);
    // The filter is on (the "Showing n of m" line is mounted inside the region) but the list stays closed.
    expect(toggle('Do')).toHaveAttribute('aria-expanded', 'false');
    expect(region('Do')).not.toBeVisible();
    expect(within(region('Do')).getByTestId('lane-showing-Do')).toBeInTheDocument();
    expect(toggle('Decide')).toHaveAttribute('aria-expanded', 'false');

    await userEvent.click(toggle('Do'));
    expect(region('Do')).toBeVisible();
    expect(within(region('Do')).getByTestId('lane-showing-Do')).toBeVisible();
  });

  it('Start review works while the list is collapsed, and walks the lane full visible list', async () => {
    const { launchWizard } = renderWidget();
    await ready();
    expect(region('Decide')).not.toBeVisible();
    await userEvent.click(within(lane('Decide')).getByRole('button', { name: 'Start review' }));
    expect(launchWizard.mock.calls[0][0].itemId).toBe(A1);
    expect(launchWizard.mock.calls[0][0].visibleList.length).toBeGreaterThan(1);
    expect(region('Decide')).not.toBeVisible();
  });

  it('the aggregate row and the "Showing n of m" line sit inside the collapsed region (D-195)', async () => {
    renderWidget(fakeService(), <div data-testid="agg">8 emails await a match confirmation</div>);
    await ready();
    // Collapsed: the aggregate row is mounted but not visible, and it is inside the Do lane's region.
    expect(within(region('Do')).getByTestId('worklist-aggregate-row')).not.toBeVisible();
    await userEvent.click(toggle('Do'));
    expect(within(region('Do')).getByTestId('worklist-aggregate-row')).toBeVisible();

    // A filter shows "Showing n of m" in the region (and hides the aggregate row); closing the lane hides the line, opening restores it.
    // The card only filters (ISS-013): the list is still open from the toggle above.
    const card = within(lane('Do')).getByRole('button', { name: /^Coming due,/ });
    await userEvent.click(card);
    expect(within(region('Do')).getByTestId('lane-showing-Do')).toBeVisible();
    await userEvent.click(toggle('Do'));
    expect(within(region('Do')).getByTestId('lane-showing-Do')).not.toBeVisible();
    await userEvent.click(toggle('Do'));
    expect(within(region('Do')).getByTestId('lane-showing-Do')).toBeVisible();
  });

  it('an empty Decide lane has no toggle and shows its empty message', async () => {
    renderWidget(fakeService({ lanes: body('lanes', [], []) }));
    await ready();
    expect(within(lane('Decide')).queryByTestId('lane-toggle-Decide')).not.toBeInTheDocument();
    expect(within(lane('Decide')).getByTestId('lane-empty-Decide')).toBeVisible();
    expect(within(lane('Decide')).getByTestId('lane-empty-Decide')).toHaveTextContent('Nothing to decide.');
    // The empty message is outside the (collapsed) region.
    expect(region('Decide')).not.toContainElement(screen.getByTestId('lane-empty-Decide'));
  });

  it('an empty Do lane with an aggregate row has a toggle: the row is hidden until opened, the empty message always shows', async () => {
    renderWidget(
      fakeService({ lanes: body('lanes', [], []) }),
      <div data-testid="agg">8 emails await a match confirmation</div>
    );
    await ready();
    expect(toggle('Do')).toHaveAttribute('aria-expanded', 'false');
    expect(within(lane('Do')).getByTestId('lane-empty-Do')).toBeVisible();
    expect(within(lane('Do')).getByTestId('lane-empty-Do')).toHaveTextContent('No other items to do.');
    expect(screen.getByTestId('agg')).not.toBeVisible();

    await userEvent.click(toggle('Do'));
    expect(screen.getByTestId('agg')).toBeVisible();
    expect(within(lane('Do')).getByTestId('lane-empty-Do')).toBeVisible();
    // Decide has nothing and no aggregate row: still no toggle.
    expect(within(lane('Decide')).queryByTestId('lane-toggle-Decide')).not.toBeInTheDocument();
  });
});

describe('hideItemList (the Copilot widget: cards only)', () => {
  const source = fakeService();

  async function renderPanel(hideItemList: boolean) {
    const data = await source.read('lanes');
    const view = buildLaneView(data.Decide, 'Decide', 'all');
    const onStart = jest.fn();
    render(
      <FluentProvider theme={webLightTheme}>
        <WorklistLanePanel
          lane="Decide"
          view={view}
          today={TODAY}
          onSelectKey={() => undefined}
          onOpenItem={() => undefined}
          onStart={onStart}
          hideItemList={hideItemList}
          belowHeader={<div data-testid="below" />}
        />
      </FluentProvider>
    );
    return { view, onStart };
  }

  it('renders the header, count, cards, start button and belowHeader, but no toggle, no list region and no rows', async () => {
    const { view, onStart } = await renderPanel(true);
    expect(screen.getByRole('heading', { name: 'Decide' })).toBeVisible();
    expect(screen.getByTestId('lane-count-Decide')).toHaveTextContent(String(view.allItems.length));
    expect(screen.getByRole('button', { name: /^All/ })).toBeVisible();
    expect(screen.getByTestId('below')).toBeInTheDocument();
    expect(screen.queryByTestId('lane-toggle-Decide')).not.toBeInTheDocument();
    expect(screen.queryByTestId('lane-region-Decide')).not.toBeInTheDocument();
    expect(screen.queryByTestId('matter-card')).not.toBeInTheDocument();
    expect(screen.queryByTestId('issue-line')).not.toBeInTheDocument();
    await userEvent.click(screen.getByTestId('lane-start-Decide'));
    expect(onStart).toHaveBeenCalledTimes(1);
  });

  it('the default (false) keeps the toggle and the list, so the Console is unchanged', async () => {
    await renderPanel(false);
    expect(screen.getByTestId('lane-toggle-Decide')).toBeInTheDocument();
    expect(screen.getByTestId('lane-region-Decide')).toBeInTheDocument();
  });

  it('still shows the empty text for an empty lane', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <WorklistLanePanel
          lane="Decide"
          view={buildLaneView([], 'Decide', 'all')}
          today={TODAY}
          onSelectKey={() => undefined}
          onOpenItem={() => undefined}
          onStart={() => undefined}
          hideItemList
        />
      </FluentProvider>
    );
    expect(screen.getByTestId('lane-empty-Decide')).toHaveTextContent('Nothing to decide.');
  });
});
