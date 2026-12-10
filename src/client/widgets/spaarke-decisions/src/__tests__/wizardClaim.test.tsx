/**
 * The claim prerequisite in the widget (intake task 025, ontology-r1 F1). The widget's fetch maps no claim route, so the wizard it hosts
 * has no `claim` (`DecisionWizardHost claimElsewhere`). The real code runs from the host down; the only double is the HOST.
 *
 * Stated contract:
 *  - a plan whose claim prerequisite is unsatisfied says "Claim this item in Spaarke before you decide it.", offers NO Claim button,
 *    and holds Next; nothing but the page and the plan tools is called (no claim, no commit)
 *  - must-not-fire: a plan whose claim the caller holds shows "Claimed by you" and Next is usable
 *
 * The item opens through Start review (the lane shows cards only since ISS-013), via the shared wizard harness.
 */
import '@testing-library/jest-dom';
import { screen, waitFor, within } from '@testing-library/react';
import { MATTERS } from './laneFixtures';
import { PAGE_TOOL, PLAN_TOOL, PLANS, wizardHost, type ServerItem } from './wizardFixtures';
import { button, mount, openItem } from './wizardHarness';

const withClaim = (satisfied: boolean, canClaim = true): ServerItem['plan'] => ({
  ...PLANS.reviseBudget,
  prerequisites: [{ kind: 'claim', satisfied, ...(canClaim ? { canClaim: true } : {}) }],
});

describe('the claim prerequisite in the Copilot widget (no claim route)', () => {
  it('ClaimPrerequisite_Unsatisfied_SaysClaimInSpaarke_NoClaimButton_NextHeld_AndCallsNoClaim', async () => {
    const host = wizardHost([{ n: 1, plan: withClaim(false), core: MATTERS.a.id }]);
    mount(host);
    await openItem();

    const block = await screen.findByTestId('claim-prerequisite');
    expect(within(block).getByText('Claim this item in Spaarke before you decide it.')).toBeInTheDocument();
    expect(screen.queryByTestId('claim-button')).toBeNull();
    expect(button('Next')).toBeDisabled();

    // Only the lane page and the plan were read: no claim (the widget has no such tool) and no commit.
    await waitFor(() => expect(host.callsTo(PLAN_TOOL).length).toBeGreaterThan(0));
    expect(host.calls.every(c => c.name === PAGE_TOOL || c.name === PLAN_TOOL)).toBe(true);
  });

  it('ClaimPrerequisite_UnsatisfiedAndTheCallerCannotClaim_SaysTheLegalTeamMustClaim_NoInvitationToClaim', async () => {
    mount(wizardHost([{ n: 1, plan: withClaim(false, false), core: MATTERS.a.id }]));
    await openItem();

    const block = await screen.findByTestId('claim-prerequisite');
    expect(
      within(block).getByText("Someone in the request's legal team must claim this item before it is decided.")
    ).toBeInTheDocument();
    expect(screen.queryByText('Claim this item in Spaarke before you decide it.')).toBeNull();
    expect(screen.queryByTestId('claim-button')).toBeNull();
    expect(button('Next')).toBeDisabled();
  });

  it('ClaimPrerequisite_HeldByTheCaller_ShowsClaimedByYou_AndNextIsUsable', async () => {
    const host = wizardHost([{ n: 1, plan: withClaim(true), core: MATTERS.a.id }]);
    mount(host);
    await openItem();

    expect(await screen.findByTestId('claim-held')).toHaveTextContent('Claimed by you');
    expect(screen.queryByText('Claim this item in Spaarke before you decide it.')).toBeNull();
    expect(button('Next')).toBeEnabled();
  });
});
