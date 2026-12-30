/**
 * #4478: a caller who is not given the changes left to make by hand reads the server's one line in their place, as plain text on the first
 * step. The line is the server's own; absent, nothing shows; and it never stands beside the list itself.
 */

import '@testing-library/jest-dom';
import { screen, within } from '@testing-library/react';
import type { DecisionPlan } from '../decisionWizardTypes';
import { pathBItem, pathBPlan, PATH_B_ID } from '../__fixtures__/decisionWizardFixtures';
import { makeLoader, makeService, renderWizard } from './decisionTestKit';

const NOTE = 'Proposed changes that were not accepted are not listed here.';

async function found(extra: Partial<DecisionPlan>) {
  renderWizard({
    service: makeService({ plans: { [PATH_B_ID]: { ...pathBPlan, ...extra } } }),
    loadItem: makeLoader([pathBItem]),
    itemIds: [PATH_B_ID],
    startItemId: PATH_B_ID,
  });
  return within(await screen.findByTestId('step-found'));
}

describe('4478: the line that stands for the changes left to make by hand', () => {
  it('shows the server line as plain text, with no heading, count or list', async () => {
    const step = await found({ refusedEditsNote: NOTE });

    expect(step.getByTestId('by-hand-not-listed')).toHaveTextContent(NOTE);
    expect(step.getByTestId('by-hand-not-listed').textContent).toBe(NOTE);
    expect(step.queryByTestId('by-hand')).toBeNull();
  });

  it.each([
    ['absent', {}],
    ['null', { refusedEditsNote: null }],
  ])('shows nothing when the line is %s', async (_name, extra) => {
    const step = await found(extra);

    expect(step.queryByTestId('by-hand-not-listed')).toBeNull();
  });
});
