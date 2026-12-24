/**
 * #4478: the wizard over a server that does not send the members this change added (a plan without `refusedEditsNote`; a commit answer
 * whose records all carry their entity and id). The bodies go through the real service, so the shapes are the routes'.
 */

import '@testing-library/jest-dom';
import { fireEvent, screen, within } from '@testing-library/react';
import { THRESHOLD_ID, approveFirstPlan, suppression, thresholdItem } from '../__fixtures__/decisionWizardFixtures';
import { createDecisionWizardService } from '../decisionWizardService';
import { makeLoader, renderWizard } from './decisionTestKit';

const REFUSED = { count: 1, listed: 1, edits: [{ index: 3, code: 'not_found', topicId: 'nda.term' }] };
const revision = { entity: 'sprk_budgetrevision', id: 'rev-1' };
const todo = { entity: 'sprk_todo', id: 'todo-1' };

const step = (code: string, written: object[]) => ({
  key: `action:${code}`,
  code,
  phase: 3,
  status: 'Done',
  written,
  possiblyWritten: [],
  reasonCode: null,
  detail: null,
  warning: null,
});

const recorded = {
  status: 0,
  reviewId: 'r-1',
  decisionRecordId: 'dr-1',
  recordClass: 'Judgement',
  gateTier: 'Tier2b',
  steps: [step('approve-variance', []), step('add-todo', [todo])],
  followOns: [todo],
  signals: [{ signalId: THRESHOLD_ID, state: 'Acted', warning: null }],
  warnings: [],
  replayed: false,
};

const failed = {
  title: 'The decision was not recorded',
  detail: 'Step 3 failed.',
  reasonCode: 'ontology.decision.step_failed',
  correlationId: 'trace-1',
  failedStep: 3,
  landed: [revision],
  possiblyLanded: [],
  steps: [step('revise-budget', [revision])],
  recordMayExist: false,
  sentButNotRecorded: false,
  resumable: true,
  replayed: false,
};

// A Response-shaped double (jsdom has no Response): the service reads `ok`, `status` and `json()`.
const json = (body: unknown, status = 200): Response =>
  ({ ok: status < 300, status, json: async () => body }) as unknown as Response;

const button = (name: string) => screen.getByRole('button', { name });

/** Opens the item, checks its first step, takes the approval, skips the inquiry and records. */
async function record(commitStatus: number, commitBody: object) {
  const plan = { ...approveFirstPlan, refusedEdits: REFUSED };
  const fetch = jest.fn(async (url: string, init?: RequestInit) => {
    if (init?.method === 'POST') return json(commitBody, commitStatus);
    return json(url.endsWith('/decision-plan') ? plan : suppression({ signalId: THRESHOLD_ID }));
  });
  renderWizard({
    service: createDecisionWizardService({ fetch, baseUrl: 'https://bff.example/' }),
    loadItem: makeLoader([thresholdItem]),
    itemIds: [THRESHOLD_ID],
    startItemId: THRESHOLD_ID,
  });
  const found = within(await screen.findByTestId('step-found'));
  expect(found.getByTestId('by-hand')).toBeInTheDocument();
  expect(found.queryByTestId('by-hand-not-listed')).toBeNull();
  fireEvent.click(button('Next'));
  fireEvent.change(screen.getByRole('textbox', { name: /^Approved overage/ }), { target: { value: '10' } });
  fireEvent.click(button('Next'));
  fireEvent.click(button('Skip'));
  fireEvent.click(button('Next'));
  await screen.findByTestId('step-confirm');
  fireEvent.click(button('Record decision'));
}

describe('4478: a server that does not send the new members', () => {
  it('a recorded decision finishes, and nothing is said to be not shown', async () => {
    await record(200, recorded);

    expect(await screen.findByTestId('decision-finish')).toBeInTheDocument();
    expect(screen.getByTestId('status-bar')).toHaveTextContent('Recorded');
    expect(document.body).not.toHaveTextContent(/not shown|with warnings/);
    fireEvent.click(button('Review decision'));
    expect(await screen.findByTestId('step-confirm')).toHaveTextContent('Recorded as a judgement.');
    expect(document.body).not.toHaveTextContent(/not shown/);
  });

  it('a failure names what landed by its action and can be retried', async () => {
    await record(500, failed);

    const panel = await screen.findByTestId('commit-failure');
    expect(within(panel).getByTestId('landed-writes')).toHaveTextContent('Revise budget');
    expect(panel).toHaveTextContent('Step 3 failed.');
    expect(panel).not.toHaveTextContent(/sprk_|rev-1|A record/);
    expect(button('Retry recording')).toBeEnabled();
  });
});
