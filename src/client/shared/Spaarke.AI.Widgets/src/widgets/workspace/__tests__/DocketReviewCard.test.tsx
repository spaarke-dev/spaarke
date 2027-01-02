/**
 * DocketReviewCard (spaarke-rules-engine-r1 task 600, FR-36, NFR-13): the review card over the review queue routes' own client and a
 * fake BFF.
 *
 * Pinned: the three parts; confirm sends once per click and shows nothing as recorded before the server says so; every decision carries
 * the version of the card shown, and a card without one offers none; events already on the right are listed and the second confirmation
 * names exactly them; a changed list is shown again and never repeated by itself; an open correction turns confirm off; the correction
 * form, what it needs and what it sends; typed values stay on screen until the person drops them; dismissing is asked first; a running
 * recording offers nothing and a stopped one says why; withheld values or a withheld plan, also in a state the screen does not know,
 * turn confirm and correct off with the reason;
 * the sentences of the refusals; keyboard focus is never left on a control that has gone; and every action is reachable with the
 * keyboard.
 */
import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { RULE_ASSURANCE_NOT_VERIFIED } from '@spaarke/ui-components';
import { DocketReviewCard, type ReviewHost } from '../DocketReviewCard';
import { forgetAllDrafts } from '../DocketReviewQueueWidgetDrafts';
import {
  CANDIDATE,
  COLLEAGUE,
  DOCUMENT,
  EMAIL,
  EVENT_A,
  EVENT_B,
  EVENT_C,
  ME,
  RIGHT,
  VERSION,
  card,
  disposition,
  fakeBff,
  hostOf,
  plan,
  problem,
  stubResizeObserver,
  type Reply,
} from './DocketReviewQueueWidget.fixtures';

beforeAll(stubResizeObserver);
beforeEach(() => {
  forgetAllDrafts();
  jest.spyOn(console, 'warn').mockImplementation(() => {});
});
afterEach(() => jest.restoreAllMocks());

const ONE = `/${CANDIDATE}`;
const CONFIRM = `POST ${ONE}/confirm`;
const CORRECT = `POST ${ONE}/correct`;

function setup(routes: Record<string, Reply | Reply[]>, overrides: Partial<ReviewHost> = {}) {
  const bff = fakeBff({ [`GET ${ONE}`]: { body: card() }, ...routes });
  const host = hostOf(bff, overrides);
  const onDecided = jest.fn();
  const onGone = jest.fn();
  const view = render(
    <FluentProvider theme={webLightTheme}>
      <DocketReviewCard candidateId={CANDIDATE} host={host} onDecided={onDecided} onGone={onGone} />
    </FluentProvider>
  );
  return { bff, host, onDecided, onGone, ...view };
}

const loaded = () => screen.findByRole('article', { name: 'Review card' });
const button = (name: string | RegExp) => screen.getByRole('button', { name });
const queryButton = (name: string | RegExp) => screen.queryByRole('button', { name });
const notice = () => screen.getByTestId('docket-review-notice');
const click = async (name: string | RegExp) => {
  await act(async () => {
    fireEvent.click(button(name));
  });
};
const dialog = () => screen.getByRole('alertdialog');
const asked = () => screen.queryByRole('alertdialog');
const answer = async (name: string) => {
  await act(async () => {
    fireEvent.click(within(dialog()).getByRole('button', { name }));
  });
};
const dismiss = async () => {
  await click('Dismiss');
  await answer('Dismiss suggestion');
};
const off = (name: string) => expect(button(name)).toHaveAttribute('aria-disabled', 'true');
const on = (name: string) => expect(button(name)).not.toHaveAttribute('aria-disabled', 'true');
const date = () => screen.getByLabelText('Office date') as HTMLInputElement;
const asset = () => screen.getByLabelText('Asset number') as HTMLInputElement;
const typeCode = () => screen.getByLabelText('Event type code') as HTMLInputElement;
const type = (field: HTMLInputElement, value: string) => fireEvent.change(field, { target: { value } });

describe('the three parts of the card', () => {
  it('shows the source with its evidence positions, the facts with their grounding and the Tasks as a preview', async () => {
    const { host } = setup({});
    await loaded();

    const source = screen.getByRole('region', { name: 'Source' });
    // Once for the source, once beside the evidence position.
    expect(within(source).getAllByText('Email received 2026-12-02')).toHaveLength(2);
    const highlighted = within(source).getByText('characters 1 to 7');
    expect(highlighted.tagName).toBe('MARK');
    fireEvent.click(within(source).getByRole('button', { name: 'Open the email' }));
    expect(host.openRecord).toHaveBeenCalledWith('sprk_communication', EMAIL);
    fireEvent.click(within(source).getByRole('button', { name: 'Open the source document' }));
    expect(host.openRecord).toHaveBeenCalledWith('sprk_document', DOCUMENT);

    const fact = screen.getByTestId('docket-review-fact');
    expect(fact).toHaveTextContent('Asset number');
    expect(fact).toHaveTextContent('7654321');
    expect(fact).toHaveTextContent('Email received 2026-12-02, characters 1 to 7');
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();

    const preview = screen.getByRole('region', { name: 'Deadlines this would create' });
    expect(preview).toHaveTextContent('Preview.');
    expect(await within(preview).findByText('Respond to Office Action')).toBeInTheDocument();
    expect(preview).toHaveTextContent('Due 2099-03-01');
    expect(preview).toHaveTextContent('Final date 2099-06-01');
    expect(preview).toHaveTextContent('Rule US-PAT-OA v2');
    expect(preview).toHaveTextContent(RULE_ASSURANCE_NOT_VERIFIED);
    expect(within(preview).getAllByTestId('docket-review-planned-task')).toHaveLength(1);

    expect(await screen.findByRole('heading', { name: 'Non-final Office Action mailed' })).toBeInTheDocument();
    expect(await screen.findByText('P-100 Widget patent')).toBeInTheDocument();
  });

  it.each([
    ['an empty plan', { label: 'preview', planHash: 'h', releaseId: 'r', planState: 'shown', plan: {} }],
    ['no plan', null],
    ['a plan it cannot read', { label: 'preview', planHash: 'h', releaseId: 'r', planState: 'shown', plan: [1, 2] }],
  ])('says "No preview." for %s', async (_, plan) => {
    setup({ [`GET ${ONE}`]: { body: card({ plan }) } });
    await loaded();
    expect(screen.getByText('No preview.')).toBeInTheDocument();
  });

  it.each([
    [[{ kind: 'CloseTask' }], 'No new deadlines. It would close Tasks that are open now.'],
    [[{ kind: 'UpdateField' }], 'This would create no new deadlines.'],
    [
      [{ kind: 'CreateTask', eventKind: 'Task', typeCode: 'PAT.RESP.OA' }, { kind: 'CloseTask' }],
      'It would also close Tasks that are open now.',
    ],
  ])('says what a plan of %j does', async (intents, words) => {
    const plan = { label: 'preview', releaseId: 'r', planState: 'shown', plan: { intents } };
    setup({ [`GET ${ONE}`]: { body: card({ plan }) } });
    await loaded();
    expect(screen.getByText(words)).toBeInTheDocument();
    expect(screen.queryByText('No preview.')).not.toBeInTheDocument();
  });

  it('numbers facts of one name, in the facts, the evidence and the correction form', async () => {
    const sourceRef = `email:${EMAIL}`;
    const fact = (value: string, start: number) => ({
      name: 'assetNumber',
      value,
      valueState: 'shown',
      grounding: { sourceRef, start, length: 7 },
    });
    const evidence = (start: number) => ({ factName: 'assetNumber', sourceRef, start, length: 7 });
    const twice = card({ facts: [fact('111', 0), fact('222', 20)], evidence: [evidence(20), evidence(0)] });
    setup({ [`GET ${ONE}`]: { body: twice } });
    await loaded();
    const facts = screen.getAllByTestId('docket-review-fact');
    expect(facts[0]).toHaveTextContent('Asset number (1)');
    expect(facts[1]).toHaveTextContent('Asset number (2)');
    const positions = within(screen.getByRole('list', { name: 'Evidence' })).getAllByRole('listitem');
    expect(positions[0]).toHaveTextContent('Asset number (2)');
    expect(positions[1]).toHaveTextContent('Asset number (1)');
    await click('Correct');
    expect(screen.getByLabelText('Asset number (1)')).toHaveValue('111');
    expect(screen.getByLabelText('Asset number (2)')).toHaveValue('222');
  });

  it('marks a date that has passed "Date passed"', async () => {
    const old = {
      intents: [{ kind: 'CreateTask', eventKind: 'Task', typeCode: 'PAT.RESP.OA', dueDate: '2001-01-01' }],
    };
    setup({
      [`GET ${ONE}`]: { body: card({ plan: { label: 'preview', releaseId: 'r', planState: 'shown', plan: old } }) },
    });
    await loaded();
    expect(screen.getByText('Date passed')).toBeInTheDocument();
    expect(document.body.textContent).not.toMatch(/missed/i);
  });

  it('shows how it was recognised only when the server says', async () => {
    setup({ [`GET ${ONE}`]: { body: card({ method: 'Ai', confidence: 0.82 }) } });
    await loaded();
    expect(screen.getByTestId('docket-review-method')).toHaveTextContent('AI suggestion');
    expect(screen.getByTestId('docket-review-method')).toHaveTextContent('82%');
  });

  it('says of a document of a request the day it was filed in Spaarke, not that it was received', async () => {
    const source = { channel: 'Request', signalRef: null, receivedOn: '2026-12-10' };
    const request = card({ sources: [source] }, { channels: ['Request'], receivedOn: '2026-12-10' });
    setup({ [`GET ${ONE}`]: { body: request } });
    await loaded();
    expect(screen.getByText(/ · Filed in Spaarke on 2026-12-10 · /)).toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Source' })).toHaveTextContent('Request filed in Spaarke on 2026-12-10');
    expect(screen.queryByText(/received/i)).not.toBeInTheDocument();
  });

  it('shows no method and no confidence for an office feed suggestion', async () => {
    const feed = card(
      {
        method: null,
        confidence: null,
        sourceDocumentId: null,
        sources: [{ channel: 'OfficeFeed', signalRef: null, receivedOn: '2026-12-01' }],
        facts: [],
        evidence: [],
      },
      { channels: ['OfficeFeed'] }
    );
    setup({ [`GET ${ONE}`]: { body: feed } });
    await loaded();
    expect(screen.queryByTestId('docket-review-method')).not.toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Source' })).toHaveTextContent('Office feed received 2026-12-01');
    expect(queryButton(/^Open the (email|document|source document)$/)).not.toBeInTheDocument();
  });

  it.each([
    ['none', { needsOwner: true, ownerId: null }, 'Needs a reviewer'],
    ['unknown', { needsOwner: true, ownerId: null }, 'The reviewer could not be checked'],
  ])('says who reviews: %s', async (reviewerState, candidate, text) => {
    setup({ [`GET ${ONE}`]: { body: card({ reviewerState }, candidate) } });
    await loaded();
    expect(screen.getByTestId('docket-review-reviewer')).toHaveTextContent(text);
    if (reviewerState === 'unknown') expect(screen.queryByText('Needs a reviewer')).not.toBeInTheDocument();
  });

  it('names the reviewer of an assigned suggestion, read as the signed-in user', async () => {
    setup({
      [`GET ${ONE}`]: { body: card({ reviewerState: 'assigned' }, { ownerId: COLLEAGUE, needsOwner: false }) },
    });
    await loaded();
    expect(await screen.findByText('Reviewer: Casey Colleague')).toBeInTheDocument();
  });

  it('says why a suggestion is red, each sentence once', async () => {
    const red = card(
      {},
      {
        band: 'red',
        bandReasons: ['rules.review.check_right_and_type', 'rules.gate.facts_conflict', 'x.new_one', 'x.new_two'],
      }
    );
    setup({ [`GET ${ONE}`]: { body: red } });
    await loaded();
    const reasons = within(screen.getByRole('list', { name: 'Why it is red' })).getAllByRole('listitem');
    expect(reasons.map(r => r.textContent)).toEqual([
      'Compare the right, the event type and the date with the source before you confirm.',
      'The sources do not agree.',
      'Check this suggestion.',
    ]);
  });

  it.each([
    [404, 'sdap.access.deny.record_unavailable', 'This suggestion is not available.'],
    [503, 'rules.candidate.unavailable', 'The review queue is not available in this environment right now.'],
  ])('says so when the card cannot be read (%s)', async (status, code, text) => {
    const { onGone } = setup({ [`GET ${ONE}`]: problem(status, code) });
    expect(await screen.findByText(text)).toBeInTheDocument();
    expect(queryButton('Confirm')).not.toBeInTheDocument();
    expect(onGone).toHaveBeenCalledTimes(status === 404 ? 1 : 0);
  });
});

describe('confirm', () => {
  it('sends one request per click, shows nothing as recorded before the answer, then reads the card again', async () => {
    let release = () => {};
    const wait = new Promise<void>(resolve => (release = resolve));
    const confirmed = card({ actionEventId: EVENT_C }, { status: 'confirmed' });
    const { bff, host, onDecided } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: confirmed }],
      [CONFIRM]: { body: disposition(), wait },
    });
    await loaded();

    fireEvent.click(button('Confirm'));
    fireEvent.click(button('Confirm'));
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(1);
    expect(screen.queryByText(/^Recorded/)).not.toBeInTheDocument();
    expect(onDecided).not.toHaveBeenCalled();

    await act(async () => release());

    await waitFor(() => expect(queryButton('Confirm')).not.toBeInTheDocument());
    expect(notice()).toHaveTextContent('Recorded. The deadlines are being calculated.');
    expect(notice()).toHaveFocus();
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(1);
    expect(bff.calls('POST', `${ONE}/confirm`)[0].body).toEqual({ version: VERSION });
    expect(bff.calls('GET', ONE)).toHaveLength(2);
    expect(onDecided).toHaveBeenCalledTimes(1);
    await click('Open the timeline');
    expect(host.openTimeline).toHaveBeenCalledWith(RIGHT);
  });

  it('says "This was already done." when the decision had been taken', async () => {
    setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card({}, { status: 'confirmed' }) }],
      [CONFIRM]: { body: disposition({ outcome: 'alreadyDone' }) },
    });
    await loaded();
    await click('Confirm');
    expect(notice()).toHaveTextContent('This was already done.');
  });

  it('says it was recorded as corrected when a confirm finds a correction', async () => {
    setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card({}, { status: 'corrected' }) }],
      [CONFIRM]: { body: disposition({ outcome: 'alreadyDone', status: 'corrected' }) },
    });
    await loaded();
    await click('Confirm');
    expect(notice()).toHaveTextContent('This was already done. It was recorded as corrected.');
  });

  it('lists the events already on the right, records nothing, and names exactly those the second time', async () => {
    const { bff, host } = setup({
      [CONFIRM]: [
        problem(409, 'rules.candidate.action_exists', { actionEventIds: [EVENT_A, EVENT_B] }),
        { body: disposition() },
      ],
    });
    await loaded();
    await click('Confirm');

    const events = screen.getByRole('list', { name: 'Events already on the right' });
    expect(await within(events).findByText('Office action 5c4a, 2026-12-01')).toBeInTheDocument();
    expect(await within(events).findByText('Office action 8007, 2026-12-01')).toBeInTheDocument();
    expect(notice()).toHaveTextContent('Nothing was recorded.');
    expect(screen.queryByText(/^Recorded/)).not.toBeInTheDocument();
    expect(queryButton('Confirm')).not.toBeInTheDocument();
    expect(button('Correct')).toBeEnabled();
    expect(button('Dismiss')).toBeEnabled();
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(1);
    fireEvent.click(within(events).getByRole('button', { name: /Open Office action 5c4a/ }));
    expect(host.openRecord).toHaveBeenCalledWith('sprk_event', EVENT_A);

    await click('Record another one');

    const sent = bff.calls('POST', `${ONE}/confirm`);
    expect(sent).toHaveLength(2);
    expect(sent[1].body).toEqual({ version: VERSION, knownActionEventIds: [EVENT_A, EVENT_B] });
  });

  it('shows a changed list again and does not repeat the call by itself', async () => {
    const { bff } = setup({
      [CONFIRM]: [
        problem(409, 'rules.candidate.action_exists', { actionEventIds: [EVENT_A] }),
        problem(409, 'rules.candidate.action_exists', { actionEventIds: [EVENT_A, EVENT_B] }),
      ],
    });
    await loaded();
    await click('Confirm');
    await click('Record another one');

    const events = screen.getByRole('list', { name: 'Events already on the right' });
    expect(within(events).getAllByRole('listitem')).toHaveLength(2);
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(2);
    expect(queryButton('Record another one')).toBeInTheDocument();
  });

  it('offers the call again without ids when the named events were not found', async () => {
    const { bff } = setup({
      [CONFIRM]: [problem(409, 'rules.candidate.action_exists', { actionEventIds: [] }), { body: disposition() }],
    });
    await loaded();
    await click('Confirm');
    expect(screen.queryByRole('list', { name: 'Events already on the right' })).not.toBeInTheDocument();
    await click('Record it');
    expect(bff.calls('POST', `${ONE}/confirm`)[1].body).toEqual({ version: VERSION });
  });
});

describe('correct', () => {
  it('opens an edit form and posts a corrected date alone, without the facts', async () => {
    const { bff } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card({}, { status: 'corrected', officeDate: '2026-12-03' }) }],
      [CORRECT]: { body: disposition({ status: 'corrected' }) },
    });
    await loaded();
    await click('Correct');
    expect(typeCode()).toHaveFocus();
    expect(button('Save correction and record')).toHaveAttribute('aria-disabled', 'true');
    await click('Save correction and record');
    expect(bff.calls('POST', `${ONE}/correct`)).toHaveLength(0);

    fireEvent.change(date(), { target: { value: '2026-12-03' } });
    await click('Save correction and record');

    const sent = bff.calls('POST', `${ONE}/correct`);
    expect(sent).toHaveLength(1);
    expect(sent[0].body).toEqual({
      actionTypeCode: null,
      officeDate: '2026-12-03',
      facts: null,
      knownActionEventIds: null,
      version: VERSION,
    });
    expect(notice()).toHaveTextContent('Recorded. The deadlines are being calculated.');
    expect(screen.queryByRole('form', { name: 'Correction' })).not.toBeInTheDocument();
    expect(screen.getByText(/Office date 2026-12-03/)).toBeInTheDocument();
  });

  it('drops the typed correction when it is answered as already done', async () => {
    setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card({}, { status: 'corrected', officeDate: '2026-12-03' }) }],
      [CORRECT]: { body: disposition({ outcome: 'alreadyDone', status: 'corrected' }) },
    });
    await loaded();
    await click('Correct');
    type(date(), '2026-12-03');
    await click('Save correction and record');
    expect(notice()).toHaveTextContent('This was already done.');
    expect(screen.queryByRole('form', { name: 'Correction' })).not.toBeInTheDocument();
  });

  it('sends a typed fact value without a span', async () => {
    const { bff } = setup({ [CORRECT]: { body: disposition({ status: 'corrected' }) } });
    await loaded();
    await click('Correct');
    fireEvent.change(asset(), { target: { value: '7654999' } });
    await click('Save correction and record');
    expect(bff.calls('POST', `${ONE}/correct`)[0].body).toEqual({
      actionTypeCode: null,
      officeDate: null,
      facts: [{ name: 'assetNumber', value: '7654999', span: null }],
      knownActionEventIds: null,
      version: VERSION,
    });
  });

  it.each([
    ['the date is cleared', date, '', 'Enter a complete date.'],
    ['the year is typed only in part', date, '0026-12-03', 'Enter a complete date.'],
    ['the type is cleared', typeCode, '  ', 'Enter the event type code.'],
    ['a fact value is cleared', asset, '', 'Enter a value.'],
  ])('sends nothing and says so at the field when %s', async (_, field, value, message) => {
    const { bff } = setup({ [CORRECT]: { body: disposition({ status: 'corrected' }) } });
    await loaded();
    await click('Correct');
    // Another field is changed as well: the rest must not be recorded without the field that is missing.
    if (field === asset) type(date(), '2026-12-03');
    else type(asset(), '7654999');
    type(field(), value);

    expect(screen.getByText(message)).toBeInTheDocument();
    off('Save correction and record');
    await click('Save correction and record');
    await act(async () => {
      fireEvent.submit(screen.getByRole('form', { name: 'Correction' }));
    });
    expect(bff.calls('POST', `${ONE}/correct`)).toHaveLength(0);
  });

  it('repeats a correction with exactly the ids shown', async () => {
    const { bff } = setup({
      [CORRECT]: [
        problem(409, 'rules.candidate.action_exists', { actionEventIds: [EVENT_A] }),
        { body: disposition({ status: 'corrected' }) },
      ],
    });
    await loaded();
    await click('Correct');
    fireEvent.change(date(), { target: { value: '2026-12-03' } });
    await click('Save correction and record');
    expect(date().value).toBe('2026-12-03');
    await click('Record another one');

    const sent = bff.calls('POST', `${ONE}/correct`);
    expect(sent).toHaveLength(2);
    expect(sent[1].body).toEqual({ ...(sent[0].body as object), knownActionEventIds: [EVENT_A] });
  });

  it('starts a new correction when the typed one no longer fits, after asking', async () => {
    setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card({ version: 'v2' }, { officeDate: '2026-12-05' }) }],
      [CORRECT]: problem(422, 'rules.candidate.record_refused'),
    });
    await loaded();
    await click('Correct');
    type(date(), '2026-12-03');
    await click('Save correction and record');
    expect(date()).toHaveAttribute('readonly');

    await click('Correct');
    expect(dialog()).toHaveTextContent('Start the correction again?');
    await answer('Keep what I typed');
    expect(date().value).toBe('2026-12-03');

    await click('Correct');
    await answer('Start again');
    expect(date().value).toBe('2026-12-05');
    expect(date()).not.toHaveAttribute('readonly');
    await waitFor(() => expect(typeCode()).toHaveFocus());
  });

  it('brings the person to the open form when Correct is pressed again', async () => {
    setup({});
    await loaded();
    await click('Correct');
    type(date(), '2026-12-03');
    button('Correct').focus();
    await click('Correct');
    expect(typeCode()).toHaveFocus();
    expect(date().value).toBe('2026-12-03');
    expect(asked()).not.toBeInTheDocument();
  });

  it('does not offer to record another one once the values no longer fit the card', async () => {
    const { bff } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card({ version: 'v2' }, { officeDate: '2026-12-05' }) }],
      [CORRECT]: problem(409, 'rules.candidate.action_exists', { actionEventIds: [EVENT_A] }),
    });
    await loaded();
    await click('Correct');
    type(date(), '2026-12-03');
    await click('Save correction and record');

    off('Record another one');
    await click('Record another one');
    expect(bff.calls('POST', `${ONE}/correct`)).toHaveLength(1);
  });

  it('turns confirm off while the form is open, with the reason, until it is closed', async () => {
    const { bff } = setup({ [CONFIRM]: { body: disposition() } });
    await loaded();
    await click('Correct');

    off('Confirm');
    const reason = screen.getByTestId('docket-review-form-open');
    expect(reason).toHaveTextContent('Close the correction first to confirm.');
    expect(button('Confirm')).toHaveAttribute('aria-describedby', reason.id);
    await click('Confirm');
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(0);

    await click('Close correction');
    expect(asked()).not.toBeInTheDocument();
    expect(button('Correct')).toHaveFocus();
    on('Confirm');
  });

  it('keeps confirm off after a correction that met a conflict', async () => {
    const { bff } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card({ version: 'v2' }) }],
      [CORRECT]: problem(409, 'rules.candidate.conflict'),
    });
    await loaded();
    await click('Correct');
    type(date(), '2026-12-03');
    await click('Save correction and record');
    off('Confirm');
    await click('Confirm');
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(0);
  });

  it('turns "Record another one" of a confirmation off while the form is open', async () => {
    const { bff } = setup({
      [CONFIRM]: problem(409, 'rules.candidate.action_exists', { actionEventIds: [EVENT_A] }),
    });
    await loaded();
    await click('Confirm');
    await click('Correct');
    off('Record another one');
    await click('Record another one');
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(1);
  });

  it('asks before a typed correction is closed', async () => {
    setup({});
    await loaded();
    await click('Correct');
    type(date(), '2026-12-03');
    await click('Close correction');
    expect(dialog()).toHaveTextContent('Drop what you typed?');
    await answer('Keep typing');
    expect(date().value).toBe('2026-12-03');
    await click('Close correction');
    await answer('Drop it');
    expect(screen.queryByRole('form', { name: 'Correction' })).not.toBeInTheDocument();
    await waitFor(() => expect(button('Correct')).toHaveFocus());
  });

  it.each([
    [409, 'rules.candidate.earlier_correction'],
    [503, 'rules.candidate.finishing'],
  ])('shows the server words for %s %s and keeps the typed values on screen', async (status, code) => {
    const { bff } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card({}, { status: 'corrected', officeDate: '2026-12-04' }) }],
      [CORRECT]: problem(status, code),
    });
    await loaded();
    await click('Correct');
    fireEvent.change(date(), { target: { value: '2026-12-03' } });
    await click('Save correction and record');

    expect(notice()).toHaveTextContent(`Server detail for ${code}`);
    expect(date().value).toBe('2026-12-03');
    expect(date()).toHaveAttribute('readonly');
    expect(queryButton('Save correction and record')).not.toBeInTheDocument();
    expect(bff.calls('POST', `${ONE}/correct`)).toHaveLength(1);
    await click('Close correction');
    await answer('Drop it');
    expect(screen.queryByRole('form', { name: 'Correction' })).not.toBeInTheDocument();
  });

  it.each([
    ['what the person changed', '2026-12-03', 1, 'What you typed.'],
    ['nothing when nothing was changed', '2026-12-01', 0, 'You had changed nothing.'],
  ])('shows only %s once the card that is read again withholds a value', async (_, value, left, said) => {
    const withheld = { facts: [{ name: 'assetNumber', value: null, valueState: 'withheld', grounding: null }] };
    const { container } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card(withheld) }],
      [`POST ${ONE}/reassign`]: { body: disposition() },
    });
    await loaded();
    await click('Correct');
    fireEvent.change(date(), { target: { value } });
    expect(screen.getByDisplayValue('7654321')).toBeInTheDocument();
    await click('Assign to me');

    expect(screen.queryByDisplayValue('7654321')).not.toBeInTheDocument();
    expect(container).not.toHaveTextContent('7654321');
    expect(screen.queryAllByLabelText('Office date')).toHaveLength(left);
    expect(screen.getByRole('form', { name: 'Correction' })).toHaveTextContent(said);
  });

  it('shows the server words for a date that belongs on the right, with the way there', async () => {
    const { host } = setup({ [CORRECT]: problem(422, 'rules.candidate.date_on_right') });
    await loaded();
    await click('Correct');
    fireEvent.change(date(), { target: { value: '2026-12-03' } });
    await click('Save correction and record');
    expect(notice()).toHaveTextContent('Server detail for rules.candidate.date_on_right');
    const open = screen.getAllByRole('button', { name: 'Open the right' });
    fireEvent.click(open[open.length - 1]);
    expect(host.openRecord).toHaveBeenCalledWith('sprk_ipright', RIGHT);
  });
});

describe('the correction fields while a decision is being saved', () => {
  const fields = () => [typeCode(), date(), asset()];
  const typeThree = async () => {
    await click('Correct');
    type(typeCode(), 'US.PAT.OA.FINAL.MAILED');
    type(date(), '2026-12-03');
    type(asset(), '7654322');
  };
  const held = () => {
    let letGo = () => {};
    const wait = new Promise<void>(resolve => (letGo = resolve));
    return { wait, release: () => act(async () => letGo()) };
  };

  it('are read-only, keep the focus and take no typing until the answer is there', async () => {
    const user = userEvent.setup();
    const { wait, release } = held();
    const { bff } = setup({ [CORRECT]: { body: disposition({ status: 'corrected' }), wait } });
    await loaded();
    await typeThree();
    for (const field of fields()) expect(field).not.toHaveAttribute('readonly');
    asset().focus();
    await user.keyboard('{Enter}');

    expect(bff.calls('POST', `${ONE}/correct`)).toHaveLength(1);
    for (const field of fields()) {
      expect(field).toHaveAttribute('readonly');
      expect(field).not.toBeDisabled();
    }
    expect(asset()).toHaveFocus();
    await user.type(asset(), '9');
    expect(asset()).toHaveValue('7654322');

    await release();
    expect(screen.queryByRole('form', { name: 'Correction' })).not.toBeInTheDocument();
  });

  it.each([
    ['the card is read again', { body: card() }],
    ['the card cannot be read again', problem(503, 'rules.candidate.unavailable')],
  ])('are editable again, with what was typed, after a save that failed and %s', async (_, secondRead) => {
    const { wait, release } = held();
    setup({
      [`GET ${ONE}`]: [{ body: card() }, secondRead],
      [CORRECT]: { ...problem(422, 'rules.candidate.record_refused'), wait },
    });
    await loaded();
    await typeThree();
    await click('Save correction and record');
    for (const field of fields()) expect(field).toHaveAttribute('readonly');
    // Closing would drop what a refused save still needs.
    await click('Close correction');
    expect(asked()).not.toBeInTheDocument();

    await release();
    for (const field of fields()) expect(field).not.toHaveAttribute('readonly');
    expect(typeCode()).toHaveValue('US.PAT.OA.FINAL.MAILED');
    expect(date()).toHaveValue('2026-12-03');
    expect(asset()).toHaveValue('7654322');
  });
});

describe('a decision that is not taken', () => {
  const later = (candidate: Record<string, unknown> = {}) => card({ version: 'v2' }, candidate);

  it.each([
    [409, 'rules.candidate.conflict', later(), 'Someone changed this in the meantime.'],
    [
      409,
      'rules.candidate.key_held',
      card(),
      'There is already a suggestion with this type and date. Decide that one.',
    ],
    [403, 'rules.review.source_withheld', card(), 'Some values come from a source you cannot open'],
    [403, 'rules.candidate.not_permitted', card(), 'You cannot record events on this right.'],
    [422, 'rules.candidate.record_refused', card(), 'This could not be recorded. Correct it or dismiss it.'],
    [422, 'rules.candidate.action_id_held', card(), 'Tell your docketing administrator.'],
    [
      503,
      'rules.candidate.finishing',
      later({ status: 'finishing' }),
      'Your decision is stored and is being finished.',
    ],
    [503, 'rules.candidate.unavailable', card(), 'It is not known whether this was saved.'],
    [422, 'rules.candidate.something_new', card(), 'This could not be recorded.'],
  ])('says why (%s %s), reads the card again and sends nothing more', async (status, code, after, text) => {
    const { bff, onDecided } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: after }],
      [CONFIRM]: problem(status, code),
    });
    await loaded();
    await click('Confirm');

    expect(notice()).toHaveTextContent(text);
    expect(notice()).not.toHaveTextContent('Server detail');
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(1);
    expect(bff.calls('GET', ONE)).toHaveLength(2);
    expect(onDecided).not.toHaveBeenCalled();
    expect(queryButton('Confirm') !== null).toBe(after.candidate.status === 'open');
  });

  it('says it once when the suggestion is gone after a decision', async () => {
    setup({
      [`GET ${ONE}`]: [{ body: card() }, problem(404, 'sdap.access.deny.record_unavailable')],
      [CONFIRM]: problem(404, 'sdap.access.deny.record_unavailable'),
    });
    await loaded();
    await click('Confirm');
    expect(screen.getAllByText('This suggestion is not available.')).toHaveLength(1);
  });

  it.each([
    [401, problem(401, ''), 'Sign in again.'],
    [403, problem(403, 'sdap.access.error.system_failure'), 'It could not be checked whether you may use this.'],
  ])('offers "Load again" when the card is answered as the decision was (%s)', async (_, refused, words) => {
    setup({ [`GET ${ONE}`]: [{ body: card() }, refused, { body: card() }], [CONFIRM]: refused });
    await loaded();
    await click('Confirm');
    expect(notice()).toHaveTextContent(words);

    await click('Load again');
    on('Confirm');
    expect(queryButton('Load again')).not.toBeInTheDocument();
  });

  it('never lets the answer to an older "Load again" replace a newer one', async () => {
    let release = () => {};
    const wait = new Promise<void>(resolve => (release = resolve));
    setup({
      [`GET ${ONE}`]: [
        { body: card() },
        problem(503, 'rules.candidate.unavailable'),
        { body: card({}, { officeDate: '2026-12-08' }), wait },
        { body: card({ version: 'v2' }, { officeDate: '2026-12-09' }) },
      ],
      [CONFIRM]: { network: true },
    });
    await loaded();
    await click('Confirm');
    await click('Load again');
    await click('Load again');
    expect(screen.getByText(/Office date 2026-12-09/)).toBeInTheDocument();

    await act(async () => release());
    expect(screen.getByText(/Office date 2026-12-09/)).toBeInTheDocument();
    expect(screen.queryByText(/Office date 2026-12-08/)).not.toBeInTheDocument();
  });

  it('offers no further decision until the card has been read again', async () => {
    const { bff } = setup({
      [`GET ${ONE}`]: [{ body: card() }, problem(503, 'rules.candidate.unavailable'), { body: card() }],
      [CONFIRM]: { network: true },
    });
    await loaded();
    await click('Confirm');

    expect(notice()).toHaveTextContent('It is not known whether this was saved.');
    expect(button('Confirm')).toHaveAttribute('aria-disabled', 'true');
    await click('Confirm');
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(1);

    await click('Load again');
    on('Confirm');
  });
});

describe('the version of the card', () => {
  const later = card({ version: 'v2' });

  const corrected = async () => {
    await click('Correct');
    type(date(), '2026-12-03');
    await click('Save correction and record');
  };

  it.each([
    ['confirm', () => click('Confirm'), { version: '3' }],
    [
      'correct',
      corrected,
      { actionTypeCode: null, officeDate: '2026-12-03', facts: null, knownActionEventIds: null, version: '3' },
    ],
    ['reassign', () => click('Assign to me'), { ownerId: ME, version: '3' }],
    ['dismiss', dismiss, { version: '3' }],
  ])('goes with %s', async (route, decide, body) => {
    const { bff } = setup({
      [`GET ${ONE}`]: { body: card({ version: '3' }) },
      [`POST ${ONE}/${route}`]: { body: disposition() },
    });
    await loaded();
    await decide();
    expect(bff.calls('POST', `${ONE}/${route}`)[0].body).toEqual(body);
  });

  it('is read again after a refused recording, which changes it, before the next try', async () => {
    let release = () => {};
    const wait = new Promise<void>(resolve => (release = resolve));
    const { bff } = setup({
      [`GET ${ONE}`]: [{ body: card({ version: '3' }) }, { body: card({ version: '4' }), wait }],
      [CONFIRM]: [problem(422, 'rules.candidate.record_refused'), { body: disposition() }],
    });
    await loaded();
    await click('Confirm');
    // Not before the card has been read again.
    await click('Confirm');
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(1);
    await act(async () => release());
    await click('Confirm');
    expect(bff.calls('POST', `${ONE}/confirm`).map(c => c.body)).toEqual([{ version: '3' }, { version: '4' }]);
  });

  it('that moved on is a conflict: the card is read again and the person decides anew', async () => {
    const { bff } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: later }],
      [CONFIRM]: [problem(409, 'rules.candidate.conflict'), { body: disposition() }],
    });
    await loaded();
    await click('Confirm');
    expect(notice()).toHaveTextContent('Someone changed this in the meantime.');
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(1);
    await click('Confirm');
    expect(bff.calls('POST', `${ONE}/confirm`).map(c => c.body)).toEqual([{ version: 'v1' }, { version: 'v2' }]);
  });

  it('of the card the refused call was made on goes with "Record another one"', async () => {
    const { bff } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: later }],
      [CONFIRM]: [
        problem(409, 'rules.candidate.action_exists', { actionEventIds: [EVENT_A] }),
        { body: disposition() },
      ],
    });
    await loaded();
    await click('Confirm');
    await click('Record another one');
    expect(bff.calls('POST', `${ONE}/confirm`)[1].body).toEqual({ version: 'v1', knownActionEventIds: [EVENT_A] });
  });

  it.each([
    ['a waiting suggestion', card({ version: null })],
    ['a stopped recording', card({ version: null, stopReason: 'tries_spent' }, { status: 'finishing' })],
  ])('that is missing offers no decision on %s', async (_, shown) => {
    setup({ [`GET ${ONE}`]: { body: shown } }, { pickReviewer: async () => null });
    await loaded();
    expect(screen.getByTestId('docket-review-undecidable')).toHaveTextContent(
      "This suggestion can't be decided at the moment."
    );
    for (const name of ['Confirm', 'Correct', 'Dismiss', 'Assign to me', 'Choose a reviewer', 'Confirm again']) {
      expect(queryButton(name)).not.toBeInTheDocument();
    }
  });
});

describe('a recording that is being finished', () => {
  const finishing = (stopReason: string | null) => card({ stopReason }, { status: 'finishing' });

  it('offers nothing while it runs and says it is being recorded', async () => {
    setup({ [`GET ${ONE}`]: { body: finishing(null) } });
    await loaded();
    expect(screen.getByText('Being recorded. Do not enter it again.')).toBeInTheDocument();
    for (const name of ['Confirm', 'Confirm again', 'Correct', 'Dismiss', 'Assign to me']) {
      expect(queryButton(name)).not.toBeInTheDocument();
    }
    expect(screen.getByRole('article')).not.toHaveTextContent(/confirmed|corrected/i);
  });

  const CLOSED_TEXT =
    'Recording stopped because the right was closed. If it is open again, check it, then confirm again.';
  const UNKNOWN_TEXT = 'Recording stopped. Check the right. Confirm again only if this should still be recorded.';
  const NOT_FOUND_TEXT =
    'Recording stopped: it is not known whether the Action was recorded or was deleted. Check the right. Confirm again only if it should be recorded. For another type or date, enter it on the right yourself.';

  it.each([
    ['right_changed', /the right changed after the decision/],
    ['tries_spent', /after several tries without success/],
    ['no_person', /it is not stored who made the decision/],
    ['right_closed', CLOSED_TEXT],
    ['action_not_found', NOT_FOUND_TEXT],
    ['stopped', UNKNOWN_TEXT],
    ['something_new', UNKNOWN_TEXT],
  ])('says why it stopped (%s) and offers to confirm again', async (stopReason, words) => {
    const { bff } = setup({
      [`GET ${ONE}`]: { body: finishing(stopReason) },
      [CONFIRM]: { body: disposition() },
    });
    await loaded();
    expect(screen.getByText(words)).toBeInTheDocument();
    expect(screen.queryByText(/^Being recorded/)).not.toBeInTheDocument();
    await click('Confirm again');
    expect(bff.calls('POST', `${ONE}/confirm`)[0].body).toEqual({ version: VERSION });
  });

  it('says a refused "Confirm again" like every other refused decision', async () => {
    const { bff } = setup({
      [`GET ${ONE}`]: { body: finishing('right_closed') },
      [CONFIRM]: problem(422, 'rules.candidate.something_new'),
    });
    await loaded();
    await click('Confirm again');
    expect(notice()).toHaveTextContent('This could not be recorded.');
    expect(bff.calls('GET', ONE)).toHaveLength(2);
    on('Confirm again');
  });

  it('says why it stopped (right_gone) and what to do, without a confirmation', async () => {
    setup({ [`GET ${ONE}`]: { body: finishing('right_gone') } });
    await loaded();
    expect(screen.getByText(/the right is not there any more.*Tell your docketing administrator/)).toBeInTheDocument();
    expect(queryButton(/^Confirm/)).not.toBeInTheDocument();
  });

  it('confirms again past events already on the right', async () => {
    const { bff } = setup({
      [`GET ${ONE}`]: { body: finishing('tries_spent') },
      [CONFIRM]: [
        problem(409, 'rules.candidate.action_exists', { actionEventIds: [EVENT_A] }),
        { body: disposition() },
      ],
    });
    await loaded();
    await click('Confirm again');
    expect(queryButton('Confirm again')).not.toBeInTheDocument();
    await click('Record another one');
    expect(bff.calls('POST', `${ONE}/confirm`)[1].body).toEqual({ version: VERSION, knownActionEventIds: [EVENT_A] });
  });
});

describe('a waiting suggestion that has a stop reason', () => {
  const stopped = (stopReason: string, version = VERSION) => card({ stopReason, version });
  /** True when the words stand before the decisions in the reading order. */
  const aboveDecisions = (words: RegExp | string) =>
    Boolean(
      screen.getByText(words).compareDocumentPosition(screen.getByRole('group', { name: 'Decisions' })) &
      Node.DOCUMENT_POSITION_FOLLOWING
    );
  /** True when the words stand next to the decisions, after everything the card shows of the suggestion. */
  const atDecisions = (words: RegExp | string) =>
    Boolean(
      screen
        .getByRole('region', { name: 'Deadlines this would create' })
        .compareDocumentPosition(screen.getByText(words)) & Node.DOCUMENT_POSITION_FOLLOWING
    );

  it('says it above the decisions', async () => {
    const words = /after several tries without success/;
    setup({ [`GET ${ONE}`]: { body: stopped('tries_spent') } });
    await loaded();
    expect(screen.getAllByText(words)).toHaveLength(1);
    expect(aboveDecisions(words)).toBe(true);
    expect(atDecisions(words)).toBe(true);
  });

  it('says it on the card read again after a conflict', async () => {
    const words = /after several tries without success/;
    setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: stopped('tries_spent', 'v2') }],
      [CONFIRM]: problem(409, 'rules.candidate.conflict'),
    });
    await loaded();
    expect(screen.queryByText(words)).not.toBeInTheDocument();
    await click('Confirm');
    expect(notice()).toHaveTextContent('Someone changed this in the meantime.');
    expect(atDecisions(words)).toBe(true);
    expect(aboveDecisions(words)).toBe(true);
  });

  it('says it above "Record another one" too', async () => {
    const words = /after several tries without success/;
    setup({
      [`GET ${ONE}`]: { body: stopped('tries_spent') },
      [CONFIRM]: problem(409, 'rules.candidate.action_exists', { actionEventIds: [EVENT_A] }),
    });
    await loaded();
    await click('Confirm');
    expect(
      screen.getByText(words).compareDocumentPosition(button('Record another one')) & Node.DOCUMENT_POSITION_FOLLOWING
    ).toBeTruthy();
  });

  it('says that the Action was deleted and offers to confirm, correct or dismiss', async () => {
    setup({ [`GET ${ONE}`]: { body: stopped('action_deleted') } });
    await loaded();
    expect(
      screen.getByText(
        'The Action of this confirmation was deleted. Nothing was recorded again. Confirm only if it should be recorded again. If not, dismiss the suggestion.'
      )
    ).toBeInTheDocument();
    for (const name of ['Confirm', 'Correct', 'Dismiss']) on(name);
    expect(queryButton('Confirm again')).not.toBeInTheDocument();
  });

  it('says that no Action was found, without the words for a recording that has only stopped', async () => {
    setup({ [`GET ${ONE}`]: { body: stopped('action_not_found') } });
    await loaded();
    expect(
      screen.getByText(
        'It is not known whether the Action of this confirmation was recorded or was deleted. None was found. Check the right. Confirm or correct only if it should be recorded. If not, dismiss the suggestion.'
      )
    ).toBeInTheDocument();
    expect(screen.queryByText(/^Recording stopped/)).not.toBeInTheDocument();
    for (const name of ['Confirm', 'Correct', 'Dismiss']) on(name);
  });
});

describe('keyboard focus after a control has gone', () => {
  const refused = problem(422, 'rules.candidate.record_refused');
  const exists = problem(409, 'rules.candidate.action_exists', { actionEventIds: [EVENT_A] });

  it('goes to what happened when "Confirm" gives way to the events already there', async () => {
    const user = userEvent.setup();
    setup({ [CONFIRM]: exists });
    await loaded();
    await user.click(button('Confirm'));
    expect(queryButton('Confirm')).not.toBeInTheDocument();
    expect(notice()).toHaveFocus();
  });

  it('goes to what happened when "Record another one" goes away with a refusal', async () => {
    const user = userEvent.setup();
    setup({ [CONFIRM]: [exists, refused] });
    await loaded();
    await user.click(button('Confirm'));
    await user.click(button('Record another one'));
    expect(queryButton('Record another one')).not.toBeInTheDocument();
    expect(notice()).toHaveFocus();
  });

  it('goes to what happened when "Confirm again" goes away', async () => {
    const user = userEvent.setup();
    setup({
      [`GET ${ONE}`]: [
        { body: card({ stopReason: 'tries_spent' }, { status: 'finishing' }) },
        { body: card({}, { status: 'finishing' }) },
      ],
      [CONFIRM]: problem(503, 'rules.candidate.finishing'),
    });
    await loaded();
    await user.click(button('Confirm again'));
    expect(queryButton('Confirm again')).not.toBeInTheDocument();
    expect(notice()).toHaveFocus();
  });

  it('stays in the card when "Load again" goes away', async () => {
    const user = userEvent.setup();
    setup({
      [`GET ${ONE}`]: [{ body: card() }, problem(503, 'rules.candidate.unavailable'), { body: card() }],
      [CONFIRM]: { network: true },
    });
    await loaded();
    await user.click(button('Confirm'));
    await user.click(button('Load again'));
    await waitFor(() => expect(queryButton('Load again')).not.toBeInTheDocument());
    await waitFor(() => expect(notice()).toHaveFocus());
  });
});

describe('withheld values', () => {
  const withheldFact = {
    facts: [{ name: 'kindCode', value: null, valueState: 'withheld', grounding: null }],
    plan: { label: 'preview', planHash: null, releaseId: 'release-1', planState: 'withheld', plan: null },
  };
  const withheldPlanOnly = {
    plan: { label: 'preview', planHash: null, releaseId: 'release-1', planState: 'withheld', plan: null },
  };

  it.each([
    ['a fact', withheldFact],
    ['the plan alone', withheldPlanOnly],
  ])('turn confirm and correct off with the reason when %s is withheld', async (_, parts) => {
    const { bff } = setup({ [`GET ${ONE}`]: { body: card(parts) } });
    await loaded();

    const reason = screen.getByTestId('docket-review-withheld');
    expect(reason).toHaveTextContent(
      'Some values come from a source you cannot open, so someone else has to decide this.'
    );
    for (const name of ['Confirm', 'Correct']) {
      expect(button(name)).toHaveAttribute('aria-disabled', 'true');
      expect(button(name)).toHaveAttribute('aria-describedby', reason.id);
      await click(name);
    }
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(0);
    expect(screen.queryByRole('form', { name: 'Correction' })).not.toBeInTheDocument();
    on('Dismiss');
    expect(
      screen.getByText('The preview is not shown. It uses a value from a source you cannot open.')
    ).toBeInTheDocument();
    expect(screen.queryByText('No preview.')).not.toBeInTheDocument();
  });

  it('says so in place of the value', async () => {
    setup({ [`GET ${ONE}`]: { body: card(withheldFact) } });
    await loaded();
    expect(screen.getByTestId('docket-review-fact')).toHaveTextContent(
      'This value comes from a source you cannot open.'
    );
  });
});

describe('a state this screen does not know', () => {
  const unknownFact = { facts: [{ name: 'kindCode', value: 'B2', valueState: 'redacted', grounding: null }] };
  const unknownPlan = {
    plan: { label: 'preview', planHash: 'sha256:abc', releaseId: 'release-1', planState: 'redacted', plan },
  };

  async function expectNoDecisionOnTheValues(bff: ReturnType<typeof fakeBff>) {
    const reason = screen.getByTestId('docket-review-withheld');
    for (const name of ['Confirm', 'Correct']) {
      expect(button(name)).toHaveAttribute('aria-disabled', 'true');
      expect(button(name)).toHaveAttribute('aria-describedby', reason.id);
      await click(name);
    }
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(0);
    expect(screen.queryByRole('form', { name: 'Correction' })).not.toBeInTheDocument();
  }

  it('of a fact counts as withheld: the value is not shown, confirm and correct are off', async () => {
    const { bff } = setup({ [`GET ${ONE}`]: { body: card(unknownFact) } });
    await loaded();

    expect(screen.getByTestId('docket-review-fact')).toHaveTextContent(
      'This value comes from a source you cannot open.'
    );
    expect(screen.getByTestId('docket-review-fact')).not.toHaveTextContent('B2');
    await expectNoDecisionOnTheValues(bff);
  });

  it('of the plan counts as withheld: no deadline is shown, confirm and correct are off', async () => {
    const { bff } = setup({ [`GET ${ONE}`]: { body: card(unknownPlan) } });
    await loaded();

    expect(screen.queryByTestId('docket-review-planned-task')).not.toBeInTheDocument();
    expect(
      screen.getByText('The preview is not shown. It uses a value from a source you cannot open.')
    ).toBeInTheDocument();
    await expectNoDecisionOnTheValues(bff);
  });
});

describe('reassign and dismiss', () => {
  const owned = card({ reviewerState: 'assigned' }, { ownerId: ME, needsOwner: false });
  const reassigned = { body: disposition({ status: 'open', ownerId: ME, actionEventId: null }) };

  it('assigns the suggestion to the signed-in user and shows it once the card says so', async () => {
    const { bff, onDecided } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: owned }],
      [`POST ${ONE}/reassign`]: reassigned,
    });
    await loaded();
    await click('Assign to me');

    expect(bff.calls('POST', `${ONE}/reassign`)[0].body).toEqual({ ownerId: ME, version: VERSION });
    expect(await screen.findByText('Reviewer: Robin Reader')).toBeInTheDocument();
    expect(notice()).toHaveTextContent('The reviewer was changed.');
    expect(queryButton('Assign to me')).not.toBeInTheDocument();
    expect(onDecided).toHaveBeenCalledTimes(1);
  });

  it('sends the person the picker answers, and nothing when the person chooses nobody', async () => {
    const pickReviewer = jest.fn<Promise<string | null>, []>().mockResolvedValueOnce(null).mockResolvedValue(COLLEAGUE);
    const { bff } = setup({ [`POST ${ONE}/reassign`]: reassigned }, { pickReviewer });
    await loaded();
    await click('Choose a reviewer');
    expect(bff.calls('POST', `${ONE}/reassign`)).toHaveLength(0);
    await click('Choose a reviewer');
    expect(bff.calls('POST', `${ONE}/reassign`)[0].body).toEqual({ ownerId: COLLEAGUE, version: VERSION });
  });

  it('asks for another person when the server refuses the one chosen', async () => {
    setup({ [`POST ${ONE}/reassign`]: problem(422, 'rules.candidate.assignee_invalid') });
    await loaded();
    await click('Assign to me');
    expect(notice()).toHaveTextContent('Choose another person.');
  });

  it('asks before it dismisses, and sends nothing when the person keeps the suggestion', async () => {
    const user = userEvent.setup();
    const { bff } = setup({ [`POST ${ONE}/dismiss`]: { body: disposition({ status: 'dismissed' }) } });
    await loaded();
    await user.click(button('Dismiss'));
    expect(dialog()).toHaveTextContent('This cannot be undone.');
    expect(bff.calls('POST', `${ONE}/dismiss`)).toHaveLength(0);
    await user.click(within(dialog()).getByRole('button', { name: 'Keep it' }));
    await waitFor(() => expect(asked()).not.toBeInTheDocument());
    await waitFor(() => expect(button('Dismiss')).toHaveFocus());
    expect(bff.calls('POST', `${ONE}/dismiss`)).toHaveLength(0);
  });

  it('dismisses once and shows no decision buttons afterwards', async () => {
    const { bff } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card({}, { status: 'dismissed' }) }],
      [`POST ${ONE}/dismiss`]: { body: disposition({ status: 'dismissed', actionEventId: null }) },
    });
    await loaded();
    await dismiss();
    expect(bff.calls('POST', `${ONE}/dismiss`)).toHaveLength(1);
    expect(notice()).toHaveTextContent('Dismissed. Nothing was created.');
    await waitFor(() => expect(notice()).toHaveFocus());
    expect(screen.queryByRole('group', { name: 'Decisions' })).not.toBeInTheDocument();
    expect(queryButton('Open the timeline')).not.toBeInTheDocument();
  });
});

describe('keyboard', () => {
  it('reaches every action with Tab, including the ones that are turned off, and acts with Enter', async () => {
    const user = userEvent.setup();
    const { bff } = setup(
      { [CONFIRM]: problem(409, 'rules.candidate.action_exists', { actionEventIds: [EVENT_A] }) },
      { pickReviewer: async () => null }
    );
    await loaded();

    const reached = new Set<Element>();
    for (let i = 0; i < 25; i += 1) {
      await user.tab();
      if (document.activeElement) reached.add(document.activeElement);
    }
    const every = within(screen.getByRole('article')).getAllByRole('button');
    for (const action of every) expect(reached).toContain(action);
    for (const name of ['Confirm', 'Correct', 'Assign to me', 'Choose a reviewer', 'Dismiss']) {
      expect(every).toContain(button(name));
    }

    const tabTo = async (name: string) => {
      for (let i = 0; i < 25 && document.activeElement !== button(name); i += 1) await user.tab();
      expect(button(name)).toHaveFocus();
    };
    await tabTo('Confirm');
    await user.keyboard('{Enter}');
    await waitFor(() => expect(button('Record another one')).toBeInTheDocument());
    await tabTo('Record another one');
    await user.keyboard(' ');
    await waitFor(() => expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(2));
  });
});
