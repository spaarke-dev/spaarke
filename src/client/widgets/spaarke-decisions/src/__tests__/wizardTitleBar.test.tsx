/**
 * The widget keeps the shared wizard's title bar (spaarke-intake-pipeline-r1 task 018, fix round 2). The Record Decisions dialog hides it
 * through the shared wizard's optional `hideTitle` seam; this host does not pass it, so both places still show what they showed:
 *  - the in-frame dialog (the shared modal wizard): a dialog with an accessible title
 *  - master-detail (the embedded wizard): the title bar's level-1 heading and its Close
 */
import '@testing-library/jest-dom';
import { screen } from '@testing-library/react';
import { wizardHost } from './wizardFixtures';
import { LANE_OPEN_KEY, mount, oneClickItems, openItem } from './wizardHarness';

beforeEach(() => {
  window.localStorage.clear();
  window.localStorage.setItem(LANE_OPEN_KEY, JSON.stringify({ Decide: true }));
});

describe('the title bar, with hideTitle never passed by this host', () => {
  it('the dialog: the modal wizard is titled', async () => {
    mount(wizardHost(oneClickItems(1)));
    await openItem(1);
    expect(screen.getByRole('dialog')).toHaveAccessibleName(/\S/);
  });

  it('master-detail: the embedded wizard draws its title bar heading and Close', async () => {
    mount(wizardHost(oneClickItems(1), { dialogFails: true }));
    await openItem(1);
    const heading = screen.getByRole('heading', { level: 1 });
    expect(heading.textContent).toMatch(/\S/);
    const close = screen.getAllByRole('button', { name: /^close$/i });
    expect(close.length).toBeGreaterThan(0);
  });
});
