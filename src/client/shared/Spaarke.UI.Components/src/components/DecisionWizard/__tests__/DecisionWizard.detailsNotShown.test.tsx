/**
 * #4478: a closed item whose Decision Record came without its details (the server's form for a reader it does not give them to: each
 * step's code and whether it was taken, with `values` and `status` null, no Next steps, no reason, no decider). The wizard says they are
 * not shown, or leaves the line out; it never says that nothing was sent, that no Next step was created or that an inquiry went out.
 * The records are read through the worklist's own parser, so the shape is the route's.
 */

import { fireEvent, screen, within } from '@testing-library/react';
import { parseWorklistResponse } from '../../Worklist/worklistService';
import { resolutionFor } from '../../Worklist/worklistWizardItem';
import { DECIDED_ID, TODAY, decidedItem, pathBPlan } from '../__fixtures__/decisionWizardFixtures';
import type { DecisionPlan, DecisionResolution } from '../decisionWizardTypes';
import { makeLoader, makeService, renderWizard } from './decisionTestKit';

const NONE_SENT = 'No values were sent for this step.';
const NOT_SHOWN = 'The values are not shown here.';
const CREATED = 'This decision created Next steps. They are not shown here.';
const ANY = 'Any Next steps this decision created are not shown here.';

const step = (code: string, taken: boolean) => ({ code, taken, values: null, status: null });

/** The record as the route returns it to a reader who is not given its details. */
const withoutDetails = {
  recordId: 'r1',
  number: 'DR-00042',
  recordClass: 'Judgement',
  outcome: 'Authorized',
  decidedOn: '2026-10-07T09:00:00Z',
  decidedByName: null,
  reason: null,
  steps: [step('send-budget-inquiry', true), step('revise-budget', true), step('approve-variance', false)],
  followOns: [],
  summary: 'Judgement: Send budget inquiry, Revise budget',
};

const onlyNextSteps = {
  ...withoutDetails,
  steps: [step('send-budget-inquiry', false), step('revise-budget', false), step('approve-variance', false)],
  summary: 'Judgement: next steps',
};

/** The same record as a reader who is given its details gets it: every stored step has its status, every taken one its values. */
const withDetails = {
  ...withoutDetails,
  decidedByName: 'Pat Reviewer',
  steps: [
    { code: 'send-budget-inquiry', taken: true, values: {}, status: 'Done' },
    { code: 'revise-budget', taken: true, values: { reason: 'Appeal added' }, status: 'Done' },
    { code: 'approve-variance', taken: false, values: null, status: 'Skipped' },
  ],
};

function resolutionOf(
  decision: Record<string, unknown>,
  resolutionType: number | null = 100000000
): DecisionResolution {
  const item = { signalId: DECIDED_ID, lane: 'Decide', resolvedOn: '2026-10-07T09:00:00Z', resolutionType, decision };
  const data = parseWorklistResponse(
    {
      lanes: [
        { lane: 'Decide', groups: [{ core: null, notFiled: true, items: [item] }] },
        { lane: 'Do', groups: [] },
      ],
    },
    'decided'
  );
  return resolutionFor(data.Decide[0].items[0], 'decided', TODAY)!;
}

async function openClosed(resolution: DecisionResolution, plan: DecisionPlan = pathBPlan) {
  renderWizard({
    service: makeService({ plans: { [DECIDED_ID]: plan } }),
    loadItem: makeLoader([{ ...decidedItem, resolution }]),
    itemIds: [DECIDED_ID],
    startItemId: DECIDED_ID,
  });
  return screen.findByTestId('step-confirm');
}

const back = () => fireEvent.click(screen.getByRole('button', { name: 'Back' }));

async function backTo(testId: string): Promise<HTMLElement> {
  for (let i = 0; i < 6 && !screen.queryByTestId(testId); i++) back();
  return screen.findByTestId(testId);
}

describe('the values of a taken step', () => {
  it('not given: the step says they are not shown, never that none were sent', async () => {
    await openClosed(resolutionOf(withoutDetails));
    const revise = await backTo('step-action-revise-budget');
    expect(within(revise).getByTestId('taken-badge')).toHaveTextContent('Taken');
    expect(revise).toHaveTextContent(NOT_SHOWN);
    expect(revise).not.toHaveTextContent(NONE_SENT);
  });

  it('given and empty: none were sent, as before', async () => {
    await openClosed(resolutionOf(withDetails));
    const inquiry = await backTo('step-action-send-budget-inquiry');
    expect(inquiry).toHaveTextContent(NONE_SENT);
    expect(inquiry).not.toHaveTextContent(NOT_SHOWN);
  });

  it('a skipped step, and a taken step that has no fields, had none to send', async () => {
    const plan: DecisionPlan = {
      ...pathBPlan,
      actions: pathBPlan.actions.map(a => (a.code === 'revise-budget' ? { ...a, parameters: [] } : a)),
    };
    await openClosed(resolutionOf(withoutDetails), plan);
    expect(await backTo('step-action-approve-variance')).toHaveTextContent(NONE_SENT);
    expect(await backTo('step-action-revise-budget')).toHaveTextContent(NONE_SENT);
  });
});

describe('the Next steps', () => {
  it('a decision that only created Next steps says so, on Confirm and on its Next steps step', async () => {
    const confirm = await openClosed(resolutionOf(onlyNextSteps));
    expect(confirm).toHaveTextContent('Recorded as a judgement.');
    expect(within(confirm).getByTestId('next-steps-not-shown')).toHaveTextContent(CREATED);
    back();
    const next = await screen.findByTestId('step-next');
    expect(next).toHaveTextContent(CREATED);
    expect(next).not.toHaveTextContent('No Next steps were added');
  });

  it('a judgement that took an action may have created some: neither claimed nor denied', async () => {
    const confirm = await openClosed(resolutionOf(withoutDetails));
    expect(within(confirm).getByTestId('next-steps-not-shown')).toHaveTextContent(ANY);
    back();
    expect(await screen.findByTestId('step-next')).toHaveTextContent(ANY);
  });

  it.each([
    ['a dismissal', { ...onlyNextSteps, recordClass: 'Dismissal', outcome: 'Dismissed' }],
    ['a denied decision', { ...onlyNextSteps, outcome: 'Denied' }],
    ['routine work', { ...withoutDetails, recordClass: 'Routine' }],
    ['a record given with its details', withDetails],
  ])('%s created none, or lists them: nothing is said', async (_name, decision) => {
    const confirm = await openClosed(resolutionOf(decision));
    expect(within(confirm).queryByTestId('next-steps-not-shown')).toBeNull();
    back();
    expect(await screen.findByTestId('step-action-approve-variance')).toBeInTheDocument();
  });

  it('a plan that offers no Next steps says nothing about them', async () => {
    const confirm = await openClosed(resolutionOf(withoutDetails), { ...pathBPlan, nextSteps: [] });
    expect(within(confirm).queryByTestId('next-steps-not-shown')).toBeNull();
  });
});

describe('a decision that left its item open', () => {
  it('without the details, does not say an inquiry was sent', async () => {
    const confirm = await openClosed(resolutionOf(onlyNextSteps, null));
    expect(within(confirm).getByTestId('left-open')).toHaveTextContent(
      'The decision was recorded. This item is still open.'
    );
    expect(confirm).not.toHaveTextContent('inquiry was sent');
  });

  it('with the details, says it as before', async () => {
    const confirm = await openClosed(resolutionOf(withDetails, null));
    expect(within(confirm).getByTestId('left-open')).toHaveTextContent('The inquiry was sent');
  });
});

describe('the reason and who decided', () => {
  it('are left out, not replaced by a statement', async () => {
    const confirm = await openClosed(
      resolutionOf({ ...onlyNextSteps, recordClass: 'Dismissal', outcome: 'Dismissed' })
    );
    const bar = screen.getByTestId('status-bar');
    expect(bar).toHaveTextContent('DR-00042');
    expect(bar).not.toHaveTextContent(/\bby\b|reason|unknown/i);
    expect(within(confirm).queryByTestId('dismissal-reason')).toBeNull();
  });
});
