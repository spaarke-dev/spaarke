/**
 * DI-186 (#3416): display defects in the Decision wizard.
 *
 *  1. What was found, Evidence: a line never shows the predicate path it tested (`all[0]`); the plan's description of that clause is shown
 *     in words. A witness line's date is the date of the record it names, so it reads "dated" (not "as of"), and a line with no value
 *     shows no date at all.
 *  2. After Record decision (and on a closed item), the stepper keeps the skipped mark (dashed ring) for the actions the person left out;
 *     it does not tick them. Visiting a skipped step and leaving it does not tick it either.
 *  3. Confirm and the replayed action step keep the paragraph breaks of a plain-text message (Fluent's Text sets `white-space: normal` on
 *     its own element, so the wrap has to be on the Text itself). The text is never parsed as HTML.
 */

import '@testing-library/jest-dom';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import {
  DECIDED_ID,
  decidedItem,
  decidedResolution,
  pathBItem,
  pathBPlan,
} from '../__fixtures__/decisionWizardFixtures';
import type { DecisionAction, DecisionEvidenceRef, DecisionPlan, DecisionWizardItem } from '../decisionWizardTypes';
import { makeLoader, makeService, renderWizard } from './decisionTestKit';

const exact = (name: string) => new RegExp('^' + name + '$', 'i');
const button = (name: string) => screen.getByRole('button', { name: exact(name) });
const click = (element: Element) => fireEvent.click(element);
const enter = (element: HTMLElement, value: string) => fireEvent.change(element, { target: { value } });

/** The stepper's rows as "label, status" (the accessible name WizardStepper gives each). */
const stepStatuses = () =>
  within(screen.getByRole('navigation', { name: 'Wizard steps' }))
    .getAllByRole('listitem')
    .map(li => li.querySelector('[aria-label]')?.getAttribute('aria-label') ?? '');

const BODY = 'Hello,\n\nWe received notice of a fee change.\n\nPlease send a revised budget.\n\nThank you,\nDana';

function open(item: DecisionWizardItem, plan: DecisionPlan = pathBPlan) {
  const id = item.row.signalId;
  return renderWizard({
    service: makeService({ plans: { [id]: plan } }),
    loadItem: makeLoader([item]),
    itemIds: [id],
    startItemId: id,
  });
}

// ---------------------------------------------------------------------------------------------------------------------
// 1. Evidence
// ---------------------------------------------------------------------------------------------------------------------

const planWithClauses: DecisionPlan = {
  ...pathBPlan,
  ruleDescription: {
    clauses: [
      {
        clauseId: 'all[0]',
        kind: 'Exists',
        text: 'A communication was classified as a fee or scope change.',
        formal: 'f0',
      },
      { clauseId: 'all[1]', kind: 'NotExists', text: 'No budget revision has been recorded since.', formal: 'f1' },
    ],
  },
};

const line = (extra: Partial<DecisionEvidenceRef>): DecisionEvidenceRef => ({
  kind: 'sprk_communication',
  ref: 'sprk_communication:aaaaaaaa-0000-4000-8000-000000000001',
  tier: 'Fact',
  text: null,
  ...extra,
});

async function evidenceLines(evidence: DecisionEvidenceRef[]) {
  open({ ...pathBItem, evidence }, planWithClauses);
  const found = await screen.findByTestId('step-found');
  return within(within(found).getByTestId('evidence')).getAllByTestId('evidence-line');
}

describe('What was found: evidence lines', () => {
  it('shows the clause in words, never its predicate path', async () => {
    const [row] = await evidenceLines([
      line({ text: 'Fee increase notice', clause: 'all[0]', asOf: '2026-11-11T09:00:00Z' }),
    ]);
    expect(row).toHaveTextContent('tested: A communication was classified as a fee or scope change.');
    expect(row.textContent).not.toContain('all[0]');
  });

  it('a path the rule description does not hold reads as a generic condition, not as the path', async () => {
    const [row] = await evidenceLines([line({ text: 'Fee increase notice', clause: 'all[7]' })]);
    expect(row).toHaveTextContent('tested: a condition of this rule');
    expect(row.textContent).not.toContain('all[7]');
  });

  it('a line with no value shows no date (a date on "No value recorded" says nothing true about this item)', async () => {
    // No row ref: nothing exists to be blank, so this is a genuinely missing fact.
    const [row] = await evidenceLines([
      line({ text: null, ref: 'snapshot', clause: 'all[0]', asOf: '2026-11-11T09:00:00Z' }),
    ]);
    expect(row).toHaveAttribute('data-tier', 'Missing');
    expect(row).toHaveTextContent('No value recorded');
    expect(row.textContent).not.toMatch(/as of|dated/i);
    expect(row.textContent).not.toContain('2026');
    expect(row.textContent).not.toContain('all[0]');
  });

  it('a nested predicate path with no description never shows raw', async () => {
    const [row] = await evidenceLines([line({ text: 'Fee increase notice', clause: 'all[2].filter.sprk_class' })]);
    expect(row).toHaveTextContent('tested: a condition of this rule');
    expect(row.textContent).not.toContain('all[2]');
  });

  describe('a witness that exists but has no display text', () => {
    const dated = '2026-11-11T09:00:00Z';

    it.each([
      ['sprk_communication', '(no subject)'],
      ['sprk_budgetrevision', '(no name)'],
      ['sprk_invoice', '(no title)'],
    ])('%s with a row ref reads %s, with its date, not Missing', async (kind, placeholder) => {
      const ref = `${kind}:aaaaaaaa-0000-4000-8000-000000000001`;
      const [row] = await evidenceLines([line({ kind, ref, text: null, clause: 'all[0]', asOf: dated })]);
      expect(row).toHaveAttribute('data-tier', 'Fact');
      expect(row).toHaveTextContent(placeholder);
      expect(row.textContent).not.toContain('No value recorded');
      expect(row.textContent).toMatch(/dated .*2026/);
    });

    it('an empty-string text is blank too', async () => {
      const [row] = await evidenceLines([line({ text: '   ', asOf: dated })]);
      expect(row).toHaveTextContent('(no subject)');
      expect(row).toHaveAttribute('data-tier', 'Fact');
    });

    it('must-not-fire: tier Missing, no row ref, or a named missing subject still reads Missing', async () => {
      const [missingTier, noRef, withSubject] = await evidenceLines([
        line({ tier: 'Missing', text: null, asOf: dated }),
        line({ ref: 'snapshot', text: null, asOf: dated }),
        line({ text: null, subject: 'Spend snapshot', asOf: dated }),
      ]);
      for (const row of [missingTier, noRef, withSubject]) {
        expect(row).toHaveAttribute('data-tier', 'Missing');
        expect(row.textContent).not.toMatch(/\(no (subject|name|title)\)/);
        expect(row.textContent).not.toContain('2026');
      }
      expect(withSubject).toHaveTextContent('Spend snapshot: no value recorded');
    });

    it('must-not-fire: a withheld line still reads withheld', async () => {
      const [row] = await evidenceLines([line({ text: null, withheld: true, asOf: dated })]);
      expect(row).toHaveTextContent('Details withheld (restricted record)');
      expect(row.textContent).not.toMatch(/\(no (subject|name|title)\)/);
    });
  });

  it('a line with a value dates itself as the record it names (dated), not "as of"', async () => {
    const [row] = await evidenceLines([
      line({ text: 'Fee increase notice', clause: 'all[0]', asOf: '2026-11-11T09:00:00Z' }),
    ]);
    expect(row.textContent).toMatch(/dated .*2026/);
    expect(row.textContent).not.toMatch(/as of/i);
  });

  it('must-not-fire: a clause that is already words is shown as it is, and a line with no clause is still context', async () => {
    const [words, none] = await evidenceLines([
      line({ text: 'A', clause: 'A communication was classified fee or scope change' }),
      line({ text: 'B', ref: 'x' }),
    ]);
    expect(words).toHaveTextContent('tested: A communication was classified fee or scope change');
    expect(none).toHaveTextContent('context, not tested');
  });

  it('a closed item shows its snapshot lines the same way', async () => {
    const snapshot = [line({ text: 'Fee increase notice', clause: 'all[1]', asOf: '2026-11-11T09:00:00Z' })];
    open(
      { ...decidedItem, resolution: { ...decidedResolution, factSnapshot: snapshot } },
      { ...planWithClauses, signalId: DECIDED_ID }
    );
    await screen.findByTestId('step-confirm');
    for (let i = 0; i < 5; i++) click(button('Back'));
    const found = await screen.findByTestId('step-found');
    const row = within(found).getByTestId('evidence-line');
    expect(row).toHaveTextContent('tested: No budget revision has been recorded since.');
    expect(row.textContent).not.toContain('all[1]');
  });
});

// ---------------------------------------------------------------------------------------------------------------------
// 2. Skipped steps stay skipped after recording
// ---------------------------------------------------------------------------------------------------------------------

describe('the stepper keeps the skipped mark', () => {
  it('a closed item shows the actions the person left out as skipped, and the taken ones as completed', async () => {
    open(decidedItem, { ...pathBPlan, signalId: DECIDED_ID });
    await screen.findByTestId('step-confirm');
    expect(stepStatuses()).toEqual([
      'What was found, completed',
      'Send budget inquiry, completed',
      'Revise budget, completed',
      'Approve variance, skipped',
      'Next steps, completed',
      'Confirm, active',
    ]);
  });

  it('visiting a skipped step in the replay and leaving it does not tick it', async () => {
    open(decidedItem, { ...pathBPlan, signalId: DECIDED_ID });
    await screen.findByTestId('step-confirm');
    click(button('Back')); // Next steps
    click(button('Back')); // Approve variance (skipped, now active)
    await screen.findByTestId('step-action-approve-variance');
    expect(stepStatuses()).toContain('Approve variance, active');
    click(button('Next'));
    await screen.findByTestId('step-next');
    expect(stepStatuses()).toContain('Approve variance, skipped');
    click(button('Back'));
    click(button('Back')); // Revise budget
    await screen.findByTestId('step-action-revise-budget');
    expect(stepStatuses()).toContain('Approve variance, skipped');
  });

  it('after Record decision, the actions skipped before recording are still skipped (not ticked)', async () => {
    open(pathBItem);
    await screen.findByTestId('step-found');
    click(button('Next'));
    await screen.findByTestId('step-action-send-budget-inquiry');
    enter(screen.getByRole('textbox', { name: /^To\b/ }), 'budgets@acme.example');
    click(button('Next'));
    await screen.findByTestId('step-action-revise-budget');
    click(button('Skip'));
    await screen.findByTestId('step-action-approve-variance');
    click(button('Skip'));
    await screen.findByTestId('step-next');
    // Before recording: the two skipped actions show the dashed ring.
    expect(stepStatuses()).toEqual(
      expect.arrayContaining(['Revise budget, skipped', 'Approve variance, skipped', 'Send budget inquiry, completed'])
    );
    click(button('Next'));
    await screen.findByTestId('step-confirm');
    click(button('Record decision'));
    await screen.findByTestId('status-bar');
    await waitFor(() => expect(screen.queryByRole('button', { name: /^record decision$/i })).toBeNull());
    expect(stepStatuses()).toEqual([
      'What was found, completed',
      'Send budget inquiry, completed',
      'Revise budget, skipped',
      'Approve variance, skipped',
      'Confirm, active',
    ]);
  });
});

// ---------------------------------------------------------------------------------------------------------------------
// 3. Paragraph breaks in the message
// ---------------------------------------------------------------------------------------------------------------------

/** The element whose own text is the whole message (its text nodes are not split by markup). */
function messageElement(root: HTMLElement, body: string): HTMLElement {
  const found = Array.from(root.querySelectorAll<HTMLElement>('*')).filter(
    el => el.children.length === 0 && el.textContent?.endsWith(body)
  );
  expect(found).toHaveLength(1);
  return found[0];
}

describe('the message keeps its paragraph breaks', () => {
  it('Confirm (before recording) shows the message with white-space pre-wrap on the text itself', async () => {
    open(pathBItem);
    await screen.findByTestId('step-found');
    click(button('Next'));
    await screen.findByTestId('step-action-send-budget-inquiry');
    enter(screen.getByRole('textbox', { name: /^To\b/ }), 'budgets@acme.example');
    enter(screen.getByRole('textbox', { name: /^Message/ }), BODY);
    click(button('Next'));
    await screen.findByTestId('step-action-revise-budget');
    click(button('Skip'));
    await screen.findByTestId('step-action-approve-variance');
    click(button('Skip'));
    await screen.findByTestId('step-next');
    click(button('Next'));
    const confirm = await screen.findByTestId('step-confirm');
    const text = messageElement(within(confirm).getByTestId('offered-actions'), BODY);
    expect(text.textContent).toBe(BODY);
    expect(getComputedStyle(text).whiteSpace).toBe('pre-wrap');
  });

  it('a closed item shows the message with its breaks, on Confirm and on the sent action step', async () => {
    const withBody = {
      ...decidedItem,
      resolution: {
        ...decidedResolution,
        steps: decidedResolution.steps!.map(s =>
          s.code === 'send-budget-inquiry' ? { ...s, values: { ...s.values, body: BODY } } : s
        ),
      },
    };
    open(withBody, { ...pathBPlan, signalId: DECIDED_ID });
    const confirm = await screen.findByTestId('step-confirm');
    const onConfirm = messageElement(within(confirm).getByTestId('offered-actions'), BODY);
    expect(getComputedStyle(onConfirm).whiteSpace).toBe('pre-wrap');

    for (let i = 0; i < 4; i++) click(button('Back'));
    const step = await screen.findByTestId('step-action-send-budget-inquiry');
    const onStep = messageElement(within(step).getByTestId('sent-values'), BODY);
    expect(getComputedStyle(onStep).whiteSpace).toBe('pre-wrap');
  });

  it('Confirm keeps the breaks of a message in "Next steps added"', async () => {
    const notifyEmail: DecisionAction = {
      code: 'send-notification-email',
      label: 'Send Notification Email',
      recordClass: 'Judgement',
      isRecommended: false,
      parameters: [
        { code: 'to', label: 'To', kind: 'Text', required: true },
        { code: 'body', label: 'Message', kind: 'TextArea', required: true },
      ],
      effectLines: ['Sends the message when the decision is recorded'],
      excludes: [],
    };
    open(pathBItem, { ...pathBPlan, nextSteps: [notifyEmail] });
    await screen.findByTestId('step-found');
    click(button('Next'));
    await screen.findByTestId('step-action-send-budget-inquiry');
    enter(screen.getByRole('textbox', { name: /^To\b/ }), 'budgets@acme.example');
    click(button('Next'));
    await screen.findByTestId('step-action-revise-budget');
    click(button('Skip'));
    await screen.findByTestId('step-action-approve-variance');
    click(button('Skip'));
    await screen.findByTestId('step-next');
    click(screen.getByRole('checkbox', { name: /send notification email/i }));
    await waitFor(() => expect(button('Next')).toBeEnabled());
    click(button('Next'));
    await screen.findByTestId('step-next-send-notification-email');
    enter(screen.getByRole('textbox', { name: /^To\b/ }), 'dana@acme.example');
    enter(screen.getByRole('textbox', { name: /^Message/ }), BODY);
    click(button('Next'));
    const confirm = await screen.findByTestId('step-confirm');
    const text = messageElement(within(confirm).getByTestId('next-steps-added'), BODY);
    expect(text.textContent).toBe(`Message: ${BODY}`);
    expect(getComputedStyle(text).whiteSpace).toBe('pre-wrap');
  });

  it('must-not-fire: markup in the message is shown as text, never rendered', async () => {
    const html = 'Hello <b>bold</b>\n\n<img src=x onerror=alert(1)>';
    const withBody = {
      ...decidedItem,
      resolution: {
        ...decidedResolution,
        steps: decidedResolution.steps!.map(s =>
          s.code === 'send-budget-inquiry' ? { ...s, values: { ...s.values, body: html } } : s
        ),
      },
    };
    open(withBody, { ...pathBPlan, signalId: DECIDED_ID });
    const confirm = await screen.findByTestId('step-confirm');
    const offered = within(confirm).getByTestId('offered-actions');
    expect(offered).toHaveTextContent('<b>bold</b>');
    expect(offered.querySelector('b')).toBeNull();
    expect(offered.querySelector('img')).toBeNull();
  });
});
