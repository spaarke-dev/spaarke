/**
 * DecisionWizard: the budget inquiry's Addressee firm starts with the firm whose contact supplied To (issue #3549, DI-194).
 *  - A plan whose action carries `prefillFirm` starts the `outsideFirm` lookup with that firm, named; committing without touching it
 *    sends the firm's id. It is a STARTING value: opening with it is not a choice (the discard check stays quiet), clearing it sends
 *    no firm and IS a choice.
 *  - Must-not-fire: no `prefillFirm` leaves the field empty, and an optional lookup is still never auto-selected; a value the user
 *    already typed or cleared is never overwritten by the starting value.
 *  - Confirm names the firm.
 */

import '@testing-library/jest-dom';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { DecisionAction, DecisionPlan, DecisionReview } from '../decisionWizardTypes';
import { PATH_B_ID, pathBItem, pathBPlan, sendInquiry } from '../__fixtures__/decisionWizardFixtures';
import { actionScope, emptyDraft, fieldLabel, fieldValue, hasUnrecordedChoices, withLookup } from '../decisionDraft';
import { withTemplatedDefaults } from '../templatedDrafts';
import { makeLoader, makeService, renderWizard } from './decisionTestKit';

const FIRM = { id: 'ffffffff-0000-0000-0000-0000000000f1', name: 'Acme Law LLP' };
const LEAD = { contactId: 'cccccccc-0000-0000-0000-0000000000aa', name: 'Lead Counsel', email: 'lead@firm.example' };

const inquiry = (overrides: Partial<DecisionAction> = {}): DecisionAction => ({
  ...sendInquiry,
  composer: 'email',
  prefillTo: [LEAD],
  prefillFirm: FIRM,
  ...overrides,
});

const planOf = (action: DecisionAction): DecisionPlan => ({ ...pathBPlan, actions: [action], nextSteps: [] });

const click = (element: Element) => fireEvent.click(element);
const button = (name: RegExp) => screen.getByRole('button', { name });
/** The empty field is the lookup's search box; a field with a value shows the firm's name as its chip instead. */
const firmField = () => screen.getByRole('textbox', { name: /^Addressee firm/ });
const firmChip = () => within(screen.getByTestId('field-outsideFirm')).getByText(FIRM.name);

function setup(plan: DecisionPlan, props: Partial<Parameters<typeof renderWizard>[0]> = {}) {
  const service = makeService({ plans: { [PATH_B_ID]: plan } });
  const view = renderWizard({
    service,
    loadItem: makeLoader([pathBItem]),
    itemIds: [PATH_B_ID],
    startItemId: PATH_B_ID,
    ...props,
  });
  return { service, ...view };
}

async function toInquiry() {
  await screen.findByTestId('step-found');
  click(button(/^next$/i));
  return screen.findByTestId('step-action-send-budget-inquiry');
}

async function toConfirm() {
  click(button(/^next$/i));
  await screen.findByTestId('step-confirm');
}

async function record(service: ReturnType<typeof makeService>) {
  await toConfirm();
  click(button(/^record decision$/i));
  await waitFor(() => expect(service.commit).toHaveBeenCalledTimes(1));
  const review = service.commit.mock.calls[0][1] as DecisionReview;
  return review.actions.find(a => a.code === 'send-budget-inquiry');
}

describe('the Addressee firm pre-fill (issue #3549)', () => {
  it('shows the firm by name and commits its id when left alone', async () => {
    const { service } = setup(planOf(inquiry()));
    await toInquiry();

    expect(firmChip()).toBeInTheDocument();
    expect(await record(service)).toMatchObject({ taken: true, values: { outsideFirm: FIRM.id } });
  }, 30000);

  it('Confirm names the firm', async () => {
    setup(planOf(inquiry()));
    await toInquiry();
    await toConfirm();

    const confirm = screen.getByTestId('step-confirm');
    expect(within(confirm).getByText(/Addressee firm/)).toBeInTheDocument();
    expect(within(confirm).getByText(new RegExp(FIRM.name))).toBeInTheDocument();
  }, 30000);

  it('opening with the pre-fill is not a choice: closing asks nothing', async () => {
    const { onClose } = setup(planOf(inquiry()), { closeOnEscape: true });
    const step = await toInquiry();
    expect(firmChip()).toBeInTheDocument();

    fireEvent.keyDown(step, { key: 'Escape', code: 'Escape' });

    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(screen.queryByText('Discard unrecorded choices?')).toBeNull();
  }, 30000);

  it('clearing it sends no firm, and the cleared pre-fill is a choice the discard check asks about', async () => {
    const { service, onClose } = setup(planOf(inquiry()), { closeOnEscape: true });
    const step = await toInquiry();

    click(screen.getByRole('button', { name: 'Clear Addressee firm' }));
    expect(firmField()).toHaveValue('');

    fireEvent.keyDown(step, { key: 'Escape', code: 'Escape' });
    expect(await screen.findByText('Discard unrecorded choices?')).toBeInTheDocument();
    expect(onClose).not.toHaveBeenCalled();
    fireEvent.click(await screen.findByRole('button', { name: 'Keep deciding', hidden: true }));
    await waitFor(() => expect(screen.queryByText('Discard unrecorded choices?')).toBeNull());

    const taken = await record(service);
    expect(taken?.taken).toBe(true);
    expect(taken?.values).not.toHaveProperty('outsideFirm');
  }, 30000);

  it('must-not-fire: a plan without prefillFirm leaves the optional lookup empty and unselected', async () => {
    const { service } = setup(planOf(inquiry({ prefillFirm: null })));
    await toInquiry();

    expect(firmField()).toHaveValue('');
    // An optional lookup is never auto-selected, even though the host's search would offer exactly one firm.
    await new Promise(resolve => setTimeout(resolve, 50));
    expect(firmField()).toHaveValue('');
    expect((await record(service))?.values).not.toHaveProperty('outsideFirm');
  }, 30000);
});

describe('withTemplatedDefaults: the firm starting value', () => {
  const scope = actionScope('send-budget-inquiry');
  const apply = (action: DecisionAction, draft = emptyDraft('r1')) =>
    withTemplatedDefaults(draft, planOf(action), pathBItem);

  it('sets the firm as a default with its label, and the draft stays clean', () => {
    const draft = apply(inquiry());
    expect(fieldValue(draft, scope, 'outsideFirm')).toBe(FIRM.id);
    expect(fieldLabel(draft, scope, 'outsideFirm')).toBe(FIRM.name);
    expect(draft.values).toEqual({});
    expect(hasUnrecordedChoices(draft)).toBe(false);
  });

  it('a value the user already picked or cleared is not overwritten by the starting value', () => {
    const picked = withLookup(emptyDraft('r1'), scope, 'outsideFirm', { id: 'other-firm', name: 'Other LLP' });
    expect(fieldValue(apply(inquiry(), picked), scope, 'outsideFirm')).toBe('other-firm');
    // The typed value always wins in fieldValue, so the label is what proves the guard: without it the field would name the
    // pre-filled firm next to the other firm's id.
    expect(fieldLabel(apply(inquiry(), picked), scope, 'outsideFirm')).toBe('Other LLP');

    const cleared = withLookup(emptyDraft('r1'), scope, 'outsideFirm', null);
    expect(fieldValue(apply(inquiry(), cleared), scope, 'outsideFirm')).toBe('');
    expect(fieldLabel(apply(inquiry(), cleared), scope, 'outsideFirm')).toBeNull();
  });

  it('a firm the user cleared makes the draft dirty; one left alone does not', () => {
    const left = apply(inquiry());
    expect(hasUnrecordedChoices(left)).toBe(false);
    expect(hasUnrecordedChoices(withLookup(left, scope, 'outsideFirm', null))).toBe(true);
  });

  it.each([
    ['no prefillFirm', inquiry({ prefillFirm: undefined })],
    ['a null prefillFirm', inquiry({ prefillFirm: null })],
    ['a blank name', inquiry({ prefillFirm: { id: FIRM.id, name: '' } })],
    ['no outsideFirm parameter', inquiry({ parameters: sendInquiry.parameters.filter(p => p.code !== 'outsideFirm') })],
    [
      'an outsideFirm that is not a Lookup',
      inquiry({
        parameters: sendInquiry.parameters.map(p => (p.code === 'outsideFirm' ? { ...p, kind: 'Text' as const } : p)),
      }),
    ],
  ])('must-not-fire: %s sets no firm', (_name, action) => {
    const draft = apply(action);
    expect(fieldValue(draft, scope, 'outsideFirm')).toBe('');
    expect(fieldLabel(draft, scope, 'outsideFirm')).toBeNull();
  });
});
