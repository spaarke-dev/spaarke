/**
 * Shared mounting helpers for the wizard tests in the widget (task 032 fix round): the whole widget (`App`) over a host double, as the
 * widget runs it. Not a test file (no `.test.`), so jest does not run it.
 */
import * as React from 'react';
import { configure, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { markComplete } from '@spaarke/ui-components/components/DecisionWizard/__fixtures__/decisionWizardFixtures';
import { App } from '../App';
import { DISCONNECTED, McpHostContext, type McpHostConnection } from '../mcp/mcpHostContext';
import { CONSOLE_BASE, installResponseStandIn } from './laneFixtures';
import { PLANS, type ServerItem, type WizardHost } from './wizardFixtures';

installResponseStandIn();
configure({ asyncUtilTimeout: 4000 });

export const exact = (name: string) => new RegExp(`^${name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`, 'i');
/**
 * The lane's review bar has Previous / Next / Stop review buttons of its own, so with a review started (Start review, the only way to open
 * a Work Item now, ISS-013) a bare "Next" names two buttons. The wizard's buttons are the ones outside the bar.
 */
const outsideReviewBar = (found: HTMLElement[]) => found.filter(el => !el.closest('[data-testid="decide-review-bar"]'));
export const button = (name: string) => {
  const found = outsideReviewBar(screen.getAllByRole('button', { name: exact(name) }));
  if (found.length !== 1) throw new Error(`Expected one wizard button named "${name}", found ${found.length}`);
  return found[0];
};
export const lane = () => screen.getByTestId('worklist-lane-Decide');
export const count = () => screen.getByTestId('lane-count-Decide');
/** The lane's Start review button (the lane shows cards only: there is no row to open, ISS-013). */
export const startButton = () => screen.getByTestId('lane-start-Decide');
export const startReview = () => fireEvent.click(startButton());
/** The review bar's "n of N" label: N is the number of items the wizard can still walk in the lane as last read. */
export const reviewPosition = () => screen.getByTestId('decide-review-position');

export function mount(host: WizardHost, connection: Partial<McpHostConnection> = {}, strict = false) {
  const value: McpHostConnection = {
    ...DISCONNECTED,
    isConnected: true,
    hostContext: { theme: 'light', availableDisplayModes: ['inline', 'fullscreen'] },
    callTool: host.callTool,
    openLink: host.openLink,
    requestDisplayMode: host.requestDisplayMode,
    toolResult: { consoleBaseUrl: CONSOLE_BASE },
    ...connection,
  };
  const tree = (
    <McpHostContext.Provider value={value}>
      <App />
    </McpHostContext.Provider>
  );
  return render(strict ? <React.StrictMode>{tree}</React.StrictMode> : tree);
}

/** Starts the review, which opens the lane's first Work Item; resolves when the wizard shows What was found. */
export async function openItem() {
  await screen.findByTestId('decide-lane');
  startReview();
  return screen.findByTestId('step-found');
}

/** Waits for Confirm's Record button to be usable (it is held for the Confirm guard). */
export async function recordButtonReady(name: RegExp = /^(record decision|dismiss and record)$/i) {
  await screen.findByTestId('step-confirm');
  await waitFor(() => expect(screen.getByRole('button', { name })).toBeEnabled());
  return screen.getByRole('button', { name });
}

/** The browser's Enter on the focused element: keydown, then a click when it is an enabled button (what holding Enter repeats). */
export function pressEnter(repeat: boolean) {
  const target = document.activeElement ?? document.body;
  const proceeded = fireEvent.keyDown(target, { key: 'Enter', code: 'Enter', repeat });
  if (proceeded && target instanceof HTMLButtonElement && !target.disabled) fireEvent.click(target);
}

/** One action with nothing to fill in, and no Next steps: Next on the action step goes straight to Confirm. */
export const ONE_CLICK_PLAN = { ...PLANS.reviseBudget, actions: [markComplete], nextSteps: [] };
export const oneClickItems = (more = 1): ServerItem[] => [
  { n: 1, plan: ONE_CLICK_PLAN },
  ...Array.from({ length: more }, (_, i) => ({ n: i + 2, plan: ONE_CLICK_PLAN })),
];

/** From What was found to the last action step, with the focus on its Next button. */
export async function toLastActionStep() {
  fireEvent.click(await nextButton()); // What was found -> the action
  await screen.findByTestId('step-action-mark-complete');
  const next = await nextButton();
  next.focus();
  return next;
}

/**
 * The wizard's Next button, found including hidden elements. In the dialog the first open of a cold run leaves aria-hidden on the dialog
 * surface (Fluent / tabster) for a variable time, longer under load, so a role query that skips hidden elements finds nothing even though
 * the button is there and enabled. Which button it is does not depend on that attribute, so the query does not wait for it.
 */
export const nextButton = () =>
  waitFor(() => {
    const found = outsideReviewBar(screen.getAllByRole('button', { name: exact('Next'), hidden: true }));
    expect(found).toHaveLength(1);
    return found[0];
  });
