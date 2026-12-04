/**
 * The edits left to make by hand, on the intake approval item (spaarke-intake-pipeline-r1 task 015b, FR-09f). The shared decision wizard
 * shows the plan's server-described `refusedEdits` on its first step, before any action: a "Changes to make by hand (N)" heading with the
 * exact count, then one line per listed edit (topic id and a short reason label from the closed map; never the plan index, which is not the
 * clause table's row number), and a note when
 * the run listed fewer than it counted. Absent data: nothing shows. Codes and ids only: nothing but the labels the map holds is rendered
 * for a code, and a code outside the map shows the generic label, never the raw code.
 */

import '@testing-library/jest-dom';
import { screen, within } from '@testing-library/react';
import type { DecisionPlan, DecisionRefusedEdits, DecisionWizardItem } from '../decisionWizardTypes';
import { REFUSED_EDIT_FALLBACK_LABEL, REFUSED_EDIT_LABELS } from '../refusedEditLabels';
import { makeLoader, makeService, renderWizard } from './decisionTestKit';

const INTAKE_ID = '66666666-6666-6666-6666-666666666666';

const approvalPlan: DecisionPlan = {
  signalId: INTAKE_ID,
  lane: 'Decide',
  policyVersionId: 'dddddddd-0000-0000-0000-0000000000a1',
  actions: [
    {
      code: 'approve-intake',
      label: 'Approve',
      recordClass: 'Judgement',
      isRecommended: false,
      parameters: [{ code: 'note', label: 'Approval note', kind: 'TextArea', required: false }],
      effectLines: ['Continues the request: the output is returned to the requester'],
      excludes: [],
    },
  ],
  nextSteps: [],
  dismissalReasons: [],
};

const approvalItem: DecisionWizardItem = {
  row: {
    signalId: INTAKE_ID,
    lane: 'Decide',
    subjectName: 'Request 12',
    workType: 'reviewIntake',
    ruleShortName: 'Awaiting approval',
  },
  core: { recordType: 'sprk_servicerequest', recordId: 'req-1', typeLabel: 'Service Request', name: 'Request 12' },
  sentence: 'A request is waiting for approval.',
  evidence: [],
  otherOpenItems: [],
};

function setup(refusedEdits: DecisionRefusedEdits | null | undefined) {
  const plan: DecisionPlan = { ...approvalPlan, ...(refusedEdits !== undefined ? { refusedEdits } : {}) };
  return renderWizard({
    service: makeService({ plans: { [INTAKE_ID]: plan } }),
    loadItem: makeLoader([approvalItem]),
    itemIds: [INTAKE_ID],
    startItemId: INTAKE_ID,
  });
}

describe('the approval item shows the edits left to make by hand', () => {
  it('shows the exact count and each edit as topic and short reason label (never its plan index), before any action', async () => {
    setup({
      count: 2,
      shown: 2,
      edits: [
        { index: 19, code: 'not_found', topicId: 'nda.oral-disclosure' },
        { index: 4, code: 'edit_invalid' },
      ],
    });

    const found = await screen.findByTestId('step-found');
    const section = within(found).getByTestId('by-hand');

    expect(within(section).getByTestId('by-hand-heading')).toHaveTextContent('Changes to make by hand (2)');
    const rows = within(section).getAllByTestId('by-hand-edit');
    expect(rows).toHaveLength(2);
    expect(rows[0]).toHaveTextContent(`nda.oral-disclosure - ${REFUSED_EDIT_LABELS.not_found}`);
    expect(rows[1]).toHaveTextContent(`Topic not named - ${REFUSED_EDIT_LABELS.edit_invalid}`);
    // The plan's 0-based index is not the clause table's row number (1..N), so it is never shown as one.
    expect(rows[0].textContent).not.toMatch(/Edit\s*\d/);
    expect(rows[1].textContent).not.toMatch(/Edit\s*\d/);
    expect(section.textContent).not.toContain('19');
    expect(within(section).queryByTestId('by-hand-capped')).toBeNull();
  });

  it('says how many are shown when the run listed fewer than it counted: the count stays exact', async () => {
    setup({
      count: 40,
      shown: 25,
      edits: Array.from({ length: 25 }, (_, i) => ({ index: i, code: 'not_unique', topicId: `nda.topic-${i}` })),
    });

    const section = within(await screen.findByTestId('step-found')).getByTestId('by-hand');

    expect(within(section).getByTestId('by-hand-heading')).toHaveTextContent('Changes to make by hand (40)');
    expect(within(section).getAllByTestId('by-hand-edit')).toHaveLength(25);
    expect(within(section).getByTestId('by-hand-capped')).toHaveTextContent('Showing 25 of 40');
  });

  it.each([
    ['no member', undefined],
    ['a null member', null],
    ['a zero count', { count: 0, shown: 0, edits: [] }],
  ])('shows no section for %s', async (_name, refusedEdits) => {
    setup(refusedEdits as DecisionRefusedEdits | null | undefined);

    const found = await screen.findByTestId('step-found');

    expect(within(found).queryByTestId('by-hand')).toBeNull();
    expect(screen.queryByText(/changes to make by hand/i)).toBeNull();
  });

  it('a run with several documents names the document of each edit (1-based), and the same index in two documents shows twice', async () => {
    // Task 021c-3: each subject numbers its edits from 0; the server lists by subject, then index, and says which subject.
    setup({
      count: 3,
      shown: 3,
      edits: [
        { index: 3, code: 'not_unique', topicId: 'nda.term', subject: 0 },
        { index: 1, code: 'edit_invalid', topicId: 'nda.term', subject: 1 },
        { index: 3, code: 'not_found', topicId: 'nda.assignment', subject: 1 },
      ],
    });

    const rows = within(within(await screen.findByTestId('step-found')).getByTestId('by-hand')).getAllByTestId(
      'by-hand-edit'
    );

    expect(rows).toHaveLength(3);
    expect(rows[0]).toHaveTextContent(`Document 1: nda.term - ${REFUSED_EDIT_LABELS.not_unique}`);
    expect(rows[1]).toHaveTextContent(`Document 2: nda.term - ${REFUSED_EDIT_LABELS.edit_invalid}`);
    expect(rows[2]).toHaveTextContent(`Document 2: nda.assignment - ${REFUSED_EDIT_LABELS.not_found}`);
  });

  it.each([
    ['no subject member', undefined],
    ['a null subject', null],
  ])('an edit with %s shows no document label, exactly as a run with one document', async (_name, subject) => {
    setup({
      count: 1,
      shown: 1,
      edits: [{ index: 0, code: 'not_found', topicId: 'nda.a', ...(subject !== undefined ? { subject } : {}) }],
    });

    const row = within(await screen.findByTestId('step-found')).getByTestId('by-hand-edit');

    expect(row.textContent).toBe(`nda.a - ${REFUSED_EDIT_LABELS.not_found}`);
    expect(row).not.toHaveTextContent(/Document/);
  });

  it('a code the map does not hold shows the generic label, never the raw code or any other text', async () => {
    setup({ count: 1, shown: 1, edits: [{ index: 0, code: 'a_future_code', topicId: 'nda.a' }] });

    const row = within(await screen.findByTestId('step-found')).getByTestId('by-hand-edit');

    expect(row).toHaveTextContent(`nda.a - ${REFUSED_EDIT_FALLBACK_LABEL}`);
    expect(row).not.toHaveTextContent('a_future_code');
  });

  it('the map holds every engine reason code plus edit_invalid, each with a short label', () => {
    expect(Object.keys(REFUSED_EDIT_LABELS).sort()).toEqual(
      [
        'crosses_field_or_drawing',
        'crosses_markup',
        'edit_invalid',
        'in_existing_markup',
        'in_field_result',
        'nothing_after_heading',
        'not_found',
        'not_unique',
        'old_not_in_find',
        'para_not_found',
        'para_not_unique',
        'word_boundary',
      ].sort()
    );
    for (const label of Object.values(REFUSED_EDIT_LABELS)) expect(label.length).toBeLessThan(80);
  });
});
