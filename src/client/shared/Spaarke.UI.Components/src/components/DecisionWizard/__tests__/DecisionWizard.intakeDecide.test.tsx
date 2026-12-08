/**
 * The intake Work Items in the shared decision wizard (spaarke-intake-pipeline-r1 task 019, FR-11). The wizard stays the ONE decision
 * surface; the intake approval and triage plans differ from an ordinary Decide plan in three optional ways, each pinned on both sides here:
 *  (A) an EMPTY dismissal-reason list means no dismissal path: Confirm tells the person to take an action instead of offering a reason
 *      (an ordinary Decide plan still dismisses exactly as before);
 *  (B) complete-triage leaves the item open for the shortly-following re-evaluation and says so in its own words (the budget inquiry keeps
 *      "Inquiry sent, still open");
 *  (C) task 025 (replacing 019's host `preDecision` seam): the plan's SERVER-described `prerequisites` (kind `claim`) gate the FOUND step's
 *      Next. Absent data: nothing shows and Next works. An unknown kind is ignored. Unsatisfied: the prompt and a Claim button (one call per
 *      click), Next held; after a claim the plan is read again and Next unlocks only when the reloaded plan says satisfied; a refusal
 *      shows its sentence and Next stays held.
 */

import '@testing-library/jest-dom';
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import type {
  DecisionAction,
  DecisionPlan,
  DecisionPrerequisite,
  DecisionReview,
  DecisionWizardItem,
} from '../decisionWizardTypes';
import { PATH_B_ID, commitResult, decideReasons, pathBItem, pathBPlan } from '../__fixtures__/decisionWizardFixtures';
import type { SignalClaimResult } from '../../../utils/claimSignal';
import { makeLoader, makeService, renderWizard } from './decisionTestKit';

const INTAKE_ID = '66666666-6666-6666-6666-666666666666';
const TRIAGE_ID = '77777777-7777-7777-7777-777777777777';

const approveIntake: DecisionAction = {
  code: 'approve-intake',
  label: 'Approve',
  recordClass: 'Judgement',
  isRecommended: false,
  parameters: [{ code: 'note', label: 'Approval note', kind: 'TextArea', required: false }],
  effectLines: ['Continues the request: the output is returned to the requester'],
  excludes: ['reject-intake'],
};

const rejectIntake: DecisionAction = {
  code: 'reject-intake',
  label: 'Reject',
  recordClass: 'Judgement',
  isRecommended: false,
  parameters: [{ code: 'reason', label: 'Reason for rejecting', kind: 'TextArea', required: true }],
  effectLines: ['Moves the request back to In review'],
  excludes: [],
};

const completeTriage: DecisionAction = {
  code: 'complete-triage',
  label: 'Complete triage',
  recordClass: 'Judgement',
  isRecommended: false,
  parameters: [{ code: 'note', label: 'Triage note', kind: 'TextArea', required: false }],
  effectLines: ['Moves the request from Needs triage to In review'],
  excludes: [],
};

const requestCore = {
  recordType: 'sprk_servicerequest',
  recordId: 'req-1',
  typeLabel: 'Service Request',
  name: 'Request 12',
};

const approvalPlan: DecisionPlan = {
  signalId: INTAKE_ID,
  lane: 'Decide',
  policyVersionId: 'dddddddd-0000-0000-0000-0000000000a1',
  actions: [approveIntake, rejectIntake],
  nextSteps: [],
  dismissalReasons: [],
};

const triagePlan: DecisionPlan = { ...approvalPlan, signalId: TRIAGE_ID, actions: [completeTriage] };

const approvalItem: DecisionWizardItem = {
  row: {
    signalId: INTAKE_ID,
    lane: 'Decide',
    subjectName: 'Request 12',
    workType: 'reviewIntake',
    ruleShortName: 'Awaiting approval',
  },
  core: requestCore,
  sentence: 'A request is waiting for approval.',
  evidence: [],
  otherOpenItems: [],
};

const triageItem: DecisionWizardItem = {
  row: {
    signalId: TRIAGE_ID,
    lane: 'Decide',
    subjectName: 'Request 13',
    workType: 'reviewIntake',
    ruleShortName: 'Needs triage',
  },
  core: { ...requestCore, recordId: 'req-2' },
  sentence: 'A request needs triage.',
  evidence: [],
  otherOpenItems: [],
};

const plans = { [INTAKE_ID]: approvalPlan, [TRIAGE_ID]: triagePlan, [PATH_B_ID]: pathBPlan };

const exact = (name: string) => new RegExp(`^${name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`, 'i');
const button = (name: string) => screen.getByRole('button', { name: exact(name) });
const maybeButton = (name: string) => screen.queryByRole('button', { name: exact(name) });
const click = (element: Element) => {
  fireEvent.click(element);
};

function setup(items: DecisionWizardItem[], props: Partial<Parameters<typeof renderWizard>[0]> = {}) {
  const service = makeService({ plans });
  const view = renderWizard({
    service,
    loadItem: makeLoader(items),
    itemIds: items.map(i => i.row.signalId),
    startItemId: items[0].row.signalId,
    ...props,
  });
  return { service, ...view };
}

describe('(A) an empty dismissalReasons list means no dismissal path', () => {
  async function skipEverything(count: number) {
    await screen.findByTestId('step-found');
    click(button('Next'));
    for (let i = 0; i < count; i++) click(await screen.findByRole('button', { name: /^skip$/i }));
    // The last Skip lands on Confirm when the plan has no Next steps; a plan with Next steps needs one more Next.
    const more = maybeButton('Next');
    if (more) click(more);
    return screen.findByTestId('step-confirm');
  }

  it('with every action skipped, Confirm says to take an action: no reason to pick, no dismissal button, nothing recorded', async () => {
    const { service } = setup([approvalItem]);

    const confirm = await skipEverything(2);

    expect(within(confirm).getByTestId('choose-action')).toHaveTextContent('This item cannot be dismissed');
    expect(within(confirm).queryByRole('combobox', { name: /reason for dismissing/i })).toBeNull();
    expect(maybeButton('Dismiss and record')).toBeNull();
    expect(button('Record decision')).toBeDisabled();
    expect(within(confirm).queryByTestId('record-class')).toBeNull();
    expect(service.commit).not.toHaveBeenCalled();
  });

  it('records once an action is taken: the review names the taken action and carries no dismissal', async () => {
    const { service } = setup([approvalItem]);
    await screen.findByTestId('step-found');
    click(button('Next'));
    await screen.findByTestId('step-action-approve-intake');
    click(button('Next'));

    const confirm = await screen.findByTestId('step-confirm');
    expect(within(confirm).queryByTestId('choose-action')).toBeNull();
    expect(within(confirm).getByTestId('record-class')).toHaveTextContent('a judgement');
    click(button('Record decision'));

    await waitFor(() => expect(service.commit).toHaveBeenCalledTimes(1));
    const review = service.commit.mock.calls[0][1] as DecisionReview;
    expect(review.dismissal).toBeUndefined();
    expect(review.actions.map(a => [a.code, a.taken])).toEqual([
      ['approve-intake', true],
      ['reject-intake', false],
    ]);
  });

  it('an ordinary Decide plan with reasons still dismisses exactly as before', async () => {
    const { service } = setup([pathBItem]);

    const confirm = await skipEverything(3);

    expect(within(confirm).queryByTestId('choose-action')).toBeNull();
    fireEvent.change(within(confirm).getByRole('combobox', { name: /reason for dismissing/i }), {
      target: { value: decideReasons[0].code },
    });
    click(button('Dismiss and record'));
    await waitFor(() => expect(service.commit).toHaveBeenCalledTimes(1));
    expect((service.commit.mock.calls[0][1] as DecisionReview).dismissal).toMatchObject({
      code: decideReasons[0].code,
    });
  });
});

describe('(B) a per-action left-open note', () => {
  it('complete-triage records and says the item closes shortly, not that an inquiry was sent', async () => {
    const { service } = setup([triageItem]);
    service.commit.mockResolvedValueOnce(commitResult({ signals: [{ signalId: TRIAGE_ID, state: 'Acknowledged' }] }));
    await screen.findByTestId('step-found');
    click(button('Next'));
    await screen.findByTestId('step-action-complete-triage');
    click(button('Next'));
    await screen.findByTestId('step-confirm');
    click(button('Record decision'));

    const bar = await screen.findByTestId('status-bar');
    expect(bar).toHaveAttribute('data-state', 'Open');
    expect(bar).toHaveTextContent('Triage completed; the item closes shortly');
    expect(bar).not.toHaveTextContent('Inquiry sent');
  });
});

describe('(C) the plan-described claim prerequisite', () => {
  const planWith = (prerequisites: DecisionPrerequisite[] | undefined): DecisionPlan => ({
    ...approvalPlan,
    ...(prerequisites ? { prerequisites } : {}),
  });

  /** A service whose plan read answers from `answers` in turn (the last answer repeats): the first read is the open, the next the reload. */
  function claimService(
    answers: Array<DecisionPrerequisite[] | undefined>,
    claim?: jest.Mock<Promise<SignalClaimResult>, [string]>
  ) {
    const base = makeService({ plans });
    let reads = 0;
    base.getPlan.mockImplementation(async id => {
      if (id !== INTAKE_ID) return plans[id];
      const answer = answers[Math.min(reads, answers.length - 1)];
      reads += 1;
      return planWith(answer);
    });
    return Object.assign(base, claim ? { claim } : {});
  }

  function setupWith(service: ReturnType<typeof claimService>) {
    return renderWizard({
      service,
      loadItem: makeLoader([approvalItem]),
      itemIds: [INTAKE_ID],
      startItemId: INTAKE_ID,
    });
  }

  it('absent: a plan with no prerequisites shows no claim UI and Next is available at once', async () => {
    setupWith(claimService([undefined]));

    await screen.findByTestId('step-found');

    expect(screen.queryByTestId('claim-prerequisite')).toBeNull();
    expect(button('Next')).toBeEnabled();
  });

  it('an unknown prerequisite kind is ignored: no UI and no block', async () => {
    setupWith(claimService([[{ kind: 'review', satisfied: false }]]));

    await screen.findByTestId('step-found');

    expect(screen.queryByTestId('claim-prerequisite')).toBeNull();
    expect(button('Next')).toBeEnabled();
  });

  it('unsatisfied: shows the prompt and Claim, holds Next; the claim reloads the plan and Next unlocks when it says satisfied', async () => {
    const claim = jest.fn().mockResolvedValue({ ok: true });
    const service = claimService(
      [[{ kind: 'claim', satisfied: false, canClaim: true }], [{ kind: 'claim', satisfied: true }]],
      claim
    );
    setupWith(service);

    const found = await screen.findByTestId('step-found');
    expect(within(found).getByTestId('claim-prerequisite')).toHaveTextContent('Claim this item before you decide it.');
    expect(button('Next')).toBeDisabled();
    expect(service.getPlan).toHaveBeenCalledTimes(1);

    await act(async () => click(screen.getByTestId('claim-button')));

    await waitFor(() => expect(button('Next')).toBeEnabled());
    expect(claim).toHaveBeenCalledTimes(1);
    expect(claim).toHaveBeenCalledWith(INTAKE_ID);
    expect(service.getPlan).toHaveBeenCalledTimes(2);
    expect(screen.getByTestId('claim-held')).toHaveTextContent('Claimed by you');
    expect(screen.queryByTestId('claim-button')).toBeNull();
    expect(screen.queryByTestId('claim-failure')).toBeNull();
  });

  it('tells the host after every claim answer, claimed or refused, so its worklist is read again (ontology-r1 review finding 3)', async () => {
    const claim = jest
      .fn()
      .mockResolvedValueOnce({ ok: false, message: 'Someone else has claimed this item.' })
      .mockResolvedValueOnce({ ok: true });
    const onClaimChanged = jest.fn();
    const service = claimService([[{ kind: 'claim', satisfied: false, canClaim: true }]], claim);
    renderWizard({
      service,
      loadItem: makeLoader([approvalItem]),
      itemIds: [INTAKE_ID],
      startItemId: INTAKE_ID,
      onClaimChanged,
    });
    await screen.findByTestId('step-found');
    expect(onClaimChanged).not.toHaveBeenCalled();

    await act(async () => click(screen.getByTestId('claim-button')));
    await waitFor(() => expect(onClaimChanged).toHaveBeenCalledTimes(1));
    expect(onClaimChanged).toHaveBeenLastCalledWith({ signalId: INTAKE_ID });

    await act(async () => click(screen.getByTestId('claim-button')));
    await waitFor(() => expect(onClaimChanged).toHaveBeenCalledTimes(2));
  });

  it('a claim whose reloaded plan is still unsatisfied does not unlock Next (the server decides, not the click)', async () => {
    const claim = jest.fn().mockResolvedValue({ ok: true });
    const service = claimService([[{ kind: 'claim', satisfied: false, canClaim: true }]], claim);
    setupWith(service);
    await screen.findByTestId('step-found');

    await act(async () => click(screen.getByTestId('claim-button')));

    await waitFor(() => expect(service.getPlan).toHaveBeenCalledTimes(2));
    expect(button('Next')).toBeDisabled();
  });

  it('a refusal shows the sentence, keeps Next held, reads the plan again and lets the person try again while it still says they can', async () => {
    const claim = jest
      .fn()
      .mockResolvedValueOnce({ ok: false, message: 'Try again in a moment.' })
      .mockResolvedValueOnce({ ok: true });
    const service = claimService(
      [
        [{ kind: 'claim', satisfied: false, canClaim: true }],
        [{ kind: 'claim', satisfied: false, canClaim: true }],
        [{ kind: 'claim', satisfied: true }],
      ],
      claim
    );
    setupWith(service);
    await screen.findByTestId('step-found');

    await act(async () => click(screen.getByTestId('claim-button')));
    const failure = await screen.findByTestId('claim-failure');
    expect(failure).toHaveTextContent('Try again in a moment.');
    expect(failure).toHaveAttribute('role', 'status');
    expect(button('Next')).toBeDisabled();
    expect(service.getPlan).toHaveBeenCalledTimes(2);

    await act(async () => click(screen.getByTestId('claim-button')));
    await waitFor(() => expect(button('Next')).toBeEnabled());
    expect(claim).toHaveBeenCalledTimes(2);
  });

  it('a refusal because someone else claimed it first: the plan read again shows who, the sentence stays and the button is gone', async () => {
    const claim = jest.fn().mockResolvedValue({ ok: false, message: 'Someone else has claimed this item.' });
    const service = claimService(
      [
        [{ kind: 'claim', satisfied: false, canClaim: true }],
        [{ kind: 'claim', satisfied: false, claimedByOther: true, claimedByName: 'Pat Doe' }],
      ],
      claim
    );
    setupWith(service);
    await screen.findByTestId('step-found');

    await act(async () => click(screen.getByTestId('claim-button')));

    await waitFor(() => expect(screen.getByTestId('claim-other')).toHaveTextContent('Claimed by Pat Doe.'));
    expect(screen.getByTestId('claim-failure')).toHaveTextContent('Someone else has claimed this item.');
    expect(screen.queryByTestId('claim-button')).toBeNull();
    expect(service.getPlan).toHaveBeenCalledTimes(2);
    expect(button('Next')).toBeDisabled();
  });

  // Client-contract coverage only: the service double here returns a plan with no claim block, so this passes with or without the
  // server fix of #3449 (a request past approval has no claim state). The server side is guarded by the BFF tests of that issue.
  it('client contract: a refused claim re-reads the plan, and a plan that carries no claim block drops the button and the hold', async () => {
    const claim = jest
      .fn()
      .mockResolvedValue({ ok: false, message: 'The request is not waiting for approval or triage.' });
    const service = claimService([[{ kind: 'claim', satisfied: false, canClaim: true }], undefined], claim);
    setupWith(service);
    await screen.findByTestId('step-found');

    await act(async () => click(screen.getByTestId('claim-button')));

    await waitFor(() => expect(screen.queryByTestId('claim-button')).toBeNull());
    expect(service.getPlan).toHaveBeenCalledTimes(2);
    expect(screen.queryByTestId('claim-failure')).toBeNull(); // the sentence belongs to the claim block, which is gone with the prerequisite
    expect(button('Next')).toBeEnabled();
  });

  it('a refusal whose plan read also fails keeps the refusal sentence and the button', async () => {
    const claim = jest.fn().mockResolvedValue({ ok: false, message: 'Someone else has claimed this item.' });
    const service = claimService([[{ kind: 'claim', satisfied: false, canClaim: true }]], claim);
    setupWith(service);
    await screen.findByTestId('step-found');
    service.getPlan.mockRejectedValueOnce(new Error('down'));

    await act(async () => click(screen.getByTestId('claim-button')));

    expect(await screen.findByTestId('claim-failure')).toHaveTextContent('Someone else has claimed this item.');
    expect(screen.getByTestId('claim-button')).toBeEnabled();
  });

  it('a claim that throws is shown as a plain retryable sentence, never its text', async () => {
    const claim = jest.fn().mockRejectedValue(new Error('network down: secret detail'));
    setupWith(claimService([[{ kind: 'claim', satisfied: false, canClaim: true }]], claim));
    await screen.findByTestId('step-found');

    await act(async () => click(screen.getByTestId('claim-button')));

    const failure = await screen.findByTestId('claim-failure');
    expect(failure).toHaveTextContent('The item could not be claimed right now. Try again.');
    expect(failure.textContent).not.toContain('secret detail');
    expect(button('Next')).toBeDisabled();
  });

  it('is disabled while the claim is in flight, and a double click sends one call', async () => {
    let finish: (v: SignalClaimResult) => void = () => undefined;
    const claim = jest.fn(() => new Promise<SignalClaimResult>(resolve => (finish = resolve)));
    const service = claimService(
      [[{ kind: 'claim', satisfied: false, canClaim: true }], [{ kind: 'claim', satisfied: true }]],
      claim
    );
    setupWith(service);
    await screen.findByTestId('step-found');

    const claimButton = screen.getByTestId('claim-button');
    click(claimButton);
    click(claimButton);

    expect(claimButton).toBeDisabled();
    expect(claim).toHaveBeenCalledTimes(1);
    await act(async () => finish({ ok: true }));
    await waitFor(() => expect(button('Next')).toBeEnabled());
    expect(claim).toHaveBeenCalledTimes(1);
  });

  it('claimed by someone else (named): shows who, offers no button and holds Next', async () => {
    const claim = jest.fn();
    setupWith(claimService([[{ kind: 'claim', satisfied: false, claimedByName: 'Pat Doe' }]], claim));

    await screen.findByTestId('step-found');

    expect(screen.getByTestId('claim-other')).toHaveTextContent('Claimed by Pat Doe.');
    expect(screen.queryByTestId('claim-button')).toBeNull();
    expect(button('Next')).toBeDisabled();
    expect(claim).not.toHaveBeenCalled();
  });

  it('claimed by someone else whose name is masked: says so with no name, offers no button and holds Next', async () => {
    const claim = jest.fn();
    setupWith(claimService([[{ kind: 'claim', satisfied: false, claimedByOther: true }]], claim));

    await screen.findByTestId('step-found');

    expect(screen.getByTestId('claim-other')).toHaveTextContent('Claimed by someone else.');
    expect(screen.queryByTestId('claim-button')).toBeNull();
    expect(button('Next')).toBeDisabled();
    expect(claim).not.toHaveBeenCalled();
  });

  it('already held (satisfied): a small note, no button, Next available', async () => {
    setupWith(claimService([[{ kind: 'claim', satisfied: true }]], jest.fn()));

    await screen.findByTestId('step-found');

    expect(screen.getByTestId('claim-held')).toHaveTextContent('Claimed by you');
    expect(screen.queryByTestId('claim-button')).toBeNull();
    expect(button('Next')).toBeEnabled();
  });

  it.each([
    ['absent', { kind: 'claim', satisfied: false }],
    ['false', { kind: 'claim', satisfied: false, canClaim: false }],
  ])(
    'unclaimed and the plan says canClaim is %s: no Claim button and no invitation to claim, even with a claim route; Next stays held',
    async (_label, prerequisite) => {
      const claim = jest.fn();
      setupWith(claimService([[prerequisite as DecisionPrerequisite]], claim));

      const found = await screen.findByTestId('step-found');

      const text = within(found).getByTestId('claim-prerequisite').textContent ?? '';
      expect(text).toContain("Someone in the request's legal team must claim this item before it is decided.");
      expect(text).not.toContain('Claim this item');
      expect(screen.queryByTestId('claim-button')).toBeNull();
      expect(button('Next')).toBeDisabled();
      expect(claim).not.toHaveBeenCalled();
    }
  );

  it('a service with no claim method: the prompt says to claim in Spaarke, with no button, and Next stays held', async () => {
    setupWith(claimService([[{ kind: 'claim', satisfied: false, canClaim: true }]]));

    const found = await screen.findByTestId('step-found');

    // ontology-r1 F1 (task 025): a host with no claim route (the Copilot widget) points the user to Spaarke instead of a dead button.
    expect(within(found).getByTestId('claim-prerequisite')).toHaveTextContent(
      'Claim this item in Spaarke before you decide it.'
    );
    expect(screen.queryByTestId('claim-button')).toBeNull();
    expect(button('Next')).toBeDisabled();
  });
});
