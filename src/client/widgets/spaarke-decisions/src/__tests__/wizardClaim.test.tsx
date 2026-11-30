/**
 * The claim prerequisite in the widget (intake task 025, ontology-r1 F1). The widget's fetch maps no claim route, so the wizard it hosts
 * has no `claim` (`DecisionWizardHost claimElsewhere`). The real code runs from the host down; the only double is the HOST.
 *
 * Stated contract:
 *  - a plan whose claim prerequisite is unsatisfied says "Claim this item in Spaarke before you decide it.", offers NO Claim button,
 *    and holds Next; nothing but the page and the plan tools is called (no claim, no commit)
 *  - must-not-fire: a plan whose claim the caller holds shows "Claimed by you" and Next is usable
 */
import { configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from '../App';
import { DISCONNECTED, McpHostContext, type McpHostConnection } from '../mcp/mcpHostContext';
import { CONSOLE_BASE, MATTERS, guid, installResponseStandIn } from './laneFixtures';
import { PAGE_TOOL, PLAN_TOOL, PLANS, wizardHost, type ServerItem, type WizardHost } from './wizardFixtures';

installResponseStandIn();
configure({ asyncUtilTimeout: 4000 });

const LANE_OPEN_KEY = 'spaarke.worklist.laneOpen';

const lane = () => screen.getByTestId('worklist-lane-Decide');
const lines = () => within(lane()).getAllByTestId('issue-line');

function mount(host: WizardHost) {
  const value: McpHostConnection = {
    ...DISCONNECTED,
    isConnected: true,
    hostContext: { theme: 'light', availableDisplayModes: ['inline', 'fullscreen'] },
    callTool: host.callTool,
    openLink: host.openLink,
    requestDisplayMode: host.requestDisplayMode,
    toolResult: { consoleBaseUrl: CONSOLE_BASE },
  };
  return render(
    <McpHostContext.Provider value={value}>
      <App />
    </McpHostContext.Provider>
  );
}

async function openItem(n: number) {
  await screen.findByTestId('decide-lane');
  fireEvent.click(lines().find(l => l.getAttribute('data-signal-id') === guid('5', n))!);
  return screen.findByTestId('step-found');
}

const withClaim = (satisfied: boolean): ServerItem['plan'] => ({
  ...PLANS.reviseBudget,
  prerequisites: [{ kind: 'claim', satisfied }],
});

beforeEach(() => {
  window.localStorage.clear();
  window.localStorage.setItem(LANE_OPEN_KEY, JSON.stringify({ Decide: true }));
});

describe('the claim prerequisite in the Copilot widget (no claim route)', () => {
  it('ClaimPrerequisite_Unsatisfied_SaysClaimInSpaarke_NoClaimButton_NextHeld_AndCallsNoClaim', async () => {
    const host = wizardHost([{ n: 1, plan: withClaim(false), core: MATTERS.a.id }]);
    mount(host);
    await openItem(1);

    const block = await screen.findByTestId('claim-prerequisite');
    expect(within(block).getByText('Claim this item in Spaarke before you decide it.')).toBeInTheDocument();
    expect(screen.queryByTestId('claim-button')).toBeNull();
    expect(screen.getByRole('button', { name: /^next$/i })).toBeDisabled();

    // Only the lane page and the plan were read: no claim (the widget has no such tool) and no commit.
    await waitFor(() => expect(host.callsTo(PLAN_TOOL).length).toBeGreaterThan(0));
    expect(host.calls.every(c => c.name === PAGE_TOOL || c.name === PLAN_TOOL)).toBe(true);
  });

  it('ClaimPrerequisite_HeldByTheCaller_ShowsClaimedByYou_AndNextIsUsable', async () => {
    const host = wizardHost([{ n: 1, plan: withClaim(true), core: MATTERS.a.id }]);
    mount(host);
    await openItem(1);

    expect(await screen.findByTestId('claim-held')).toHaveTextContent('Claimed by you');
    expect(screen.queryByText('Claim this item in Spaarke before you decide it.')).toBeNull();
    expect(screen.getByRole('button', { name: /^next$/i })).toBeEnabled();
  });
});
