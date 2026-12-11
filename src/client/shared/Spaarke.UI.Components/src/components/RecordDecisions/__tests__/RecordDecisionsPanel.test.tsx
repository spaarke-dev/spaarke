/**
 * RecordDecisionsPanel (spaarke-intake-pipeline-r1 task 018, FR-11): one record's open Decide items, decided in the embedded wizard.
 *
 * Pinned (both sides):
 *  - the list is exactly this record's open Decide items: another record's item, a Do-lane row, a "Not filed" row and a billing item
 *    (decided only in Invoice Review) never appear; the record id matches with braces and any case; nothing else reads a table name;
 *  - the empty state; a read failure shows one fixed sentence (never the error's text) and a retry;
 *  - an item opens the wizard `embedded` (no dialog envelope) on the item the person picked;
 *  - Claim comes only from the plan's claim prerequisite (server-described, task 025): with none, no Claim renders; the panel never claims
 *    by itself;
 *  - a recorded decision reads the list again, and the wizard keeps browsing the snapshot it was opened with;
 *  - the panel names no table and detects no kind of item (a source scan, with a control that must fire).
 */

import '@testing-library/jest-dom';
import * as fs from 'fs';
import * as path from 'path';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { RecordDecisionsPanel, itemsOfRecord, waitingOfRecord } from '../RecordDecisionsPanel';
import type { RecordDecisionsPanelProps } from '../RecordDecisionsPanel';
import type { DecisionAction, DecisionPlan, DecisionPrerequisite } from '../../DecisionWizard/decisionWizardTypes';
import type { WorklistData, WorklistRouteItem } from '../../Worklist/worklistService';
import { commitResult } from '../../DecisionWizard/__fixtures__/decisionWizardFixtures';
import { makeService } from '../../DecisionWizard/__tests__/decisionTestKit';

const TODAY = new Date(2026, 9, 9, 10, 30);
const RECORD_ID = 'a1b2c3d4-0000-4000-8000-000000000001';
const OTHER_RECORD_ID = 'a1b2c3d4-0000-4000-8000-000000000002';
const RECORD = { recordType: 'sprk_widget', recordId: RECORD_ID };

const ALPHA = '10000000-0000-4000-8000-000000000001';
const BETA = '10000000-0000-4000-8000-000000000002';
const ELSEWHERE = '10000000-0000-4000-8000-000000000003';
const DO_ITEM = '10000000-0000-4000-8000-000000000004';
const NOT_FILED = '10000000-0000-4000-8000-000000000005';
const BILLING = '10000000-0000-4000-8000-000000000006';

const row = (signalId: string, subjectName: string, extra: Partial<WorklistRouteItem> = {}): WorklistRouteItem => ({
  signalId,
  lane: 'Decide',
  subjectName,
  ruleShortName: 'Needs a decision',
  raisedOn: '2026-10-07T09:00:00Z',
  status: 'Open',
  ...extra,
});

const core = (recordType: string, recordId: string, name: string) => ({
  recordType,
  recordId,
  typeLabel: 'Widget',
  name,
});

function worklistData(): WorklistData {
  return {
    set: 'lanes',
    Decide: [
      {
        core: core('sprk_widget', RECORD_ID, 'Widget 1'),
        items: [
          row(ALPHA, 'Alpha item'),
          row(BETA, 'Beta item'),
          row(BILLING, 'Billing item', { invoiceReview: { invoiceId: 'inv-1' } }),
        ],
      },
      { core: core('sprk_widget', OTHER_RECORD_ID, 'Widget 2'), items: [row(ELSEWHERE, 'Other record item')] },
      { core: null, items: [row(NOT_FILED, 'Not filed item')] },
    ],
    Do: [
      {
        core: core('sprk_widget', RECORD_ID, 'Widget 1'),
        items: [row(DO_ITEM, 'Do lane item', { lane: 'Do', dueDate: '2026-10-12' })],
      },
    ],
  };
}

const confirmAction: DecisionAction = {
  code: 'confirm-action',
  label: 'Confirm it',
  recordClass: 'Judgement',
  isRecommended: true,
  parameters: [],
  effectLines: ['Does the thing'],
  excludes: [],
};

const planFor = (signalId: string, prerequisites?: DecisionPrerequisite[]): DecisionPlan => ({
  signalId,
  lane: 'Decide',
  policyVersionId: 'dddddddd-0000-0000-0000-0000000000a1',
  actions: [confirmAction],
  nextSteps: [],
  dismissalReasons: [],
  ...(prerequisites ? { prerequisites } : {}),
});

const exact = (name: string) => new RegExp(`^${name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`, 'i');
const button = (name: string) => screen.getByRole('button', { name: exact(name) });

function setup(
  over: Partial<RecordDecisionsPanelProps> & { reads?: WorklistData[]; plans?: Record<string, DecisionPlan> } = {}
) {
  const { reads, plans, ...props } = over;
  const answers = reads ?? [worklistData()];
  let n = 0;
  const read = jest.fn(async () => answers[Math.min(n++, answers.length - 1)]);
  const service = makeService({ plans: plans ?? { [ALPHA]: planFor(ALPHA), [BETA]: planFor(BETA) } });
  const view = render(
    <FluentProvider theme={webLightTheme}>
      <RecordDecisionsPanel record={RECORD} worklist={{ read }} service={service} today={TODAY} {...props} />
    </FluentProvider>
  );
  return { read, service, ...view };
}

describe('itemsOfRecord', () => {
  it("keeps only this record's open Decide items, matching the id with braces and any case", () => {
    const braced = { recordType: 'SPRK_Widget', recordId: `{${RECORD_ID.toUpperCase()}}` };
    expect(itemsOfRecord(worklistData(), braced).map(l => l.item.signalId)).toEqual([ALPHA, BETA]);
  });

  it('does not match another table that happens to share the record id', () => {
    const data = worklistData();
    data.Decide.push({
      core: core('sprk_other', RECORD_ID, 'Other table'),
      items: [row(ELSEWHERE, 'Same id, other table')],
    });
    expect(itemsOfRecord(data, RECORD).map(l => l.item.signalId)).toEqual([ALPHA, BETA]);
  });

  it('is empty for a record with no id or table (never matches a "Not filed" group)', () => {
    expect(itemsOfRecord(worklistData(), { recordType: 'sprk_widget', recordId: '' })).toEqual([]);
    expect(itemsOfRecord(worklistData(), { recordType: '', recordId: RECORD_ID })).toEqual([]);
  });
});

describe('the list', () => {
  it('lists this record\'s open Decide items only: no other record, Do-lane row, "Not filed" row or billing item', async () => {
    const { read } = setup();

    expect(await screen.findByText('Alpha item')).toBeInTheDocument();
    expect(screen.getByText('Beta item')).toBeInTheDocument();
    expect(screen.getByTestId('open-decisions-count')).toHaveTextContent('2 open decisions');
    for (const hidden of ['Other record item', 'Do lane item', 'Not filed item', 'Billing item']) {
      expect(screen.queryByText(hidden)).toBeNull();
    }
    expect(read).toHaveBeenCalledTimes(1);
    expect(read).toHaveBeenCalledWith('lanes');
  });

  it('does not read again when the host re-renders with new (equal) record and reader objects', async () => {
    const { read, rerender, service } = setup();
    await screen.findByText('Alpha item');
    rerender(
      <FluentProvider theme={webLightTheme}>
        <RecordDecisionsPanel record={{ ...RECORD }} worklist={{ read }} service={service} today={TODAY} />
      </FluentProvider>
    );
    expect(screen.getByText('Alpha item')).toBeInTheDocument();
    expect(screen.queryByText('Loading decisions')).toBeNull();
    expect(read).toHaveBeenCalledTimes(1);
  });

  it('says there are no open decisions when the record has none, even though other records do', async () => {
    const data = worklistData();
    data.Decide[0].items = [];
    setup({ reads: [data] });

    expect(await screen.findByTestId('no-open-decisions')).toHaveTextContent('No open decisions on this record');
    expect(screen.queryByText('Other record item')).toBeNull();
    expect(screen.queryByRole('list')).toBeNull();
  });

  it("shows one fixed sentence and a retry when the read fails, never the error's own text", async () => {
    const read = jest
      .fn()
      .mockRejectedValueOnce(new Error('boom: secret detail'))
      .mockResolvedValueOnce(worklistData());
    const service = makeService({ plans: {} });
    render(
      <FluentProvider theme={webLightTheme}>
        <RecordDecisionsPanel record={RECORD} worklist={{ read }} service={service} today={TODAY} />
      </FluentProvider>
    );

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('The decisions on this record could not be loaded.');
    expect(alert.textContent).not.toContain('secret detail');

    fireEvent.click(within(alert).getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Alpha item')).toBeInTheDocument();
    expect(read).toHaveBeenCalledTimes(2);
  });
});

describe('the wizard', () => {
  it('opens embedded on the picked item: no dialog envelope, the plan of that item read, the other item not', async () => {
    const { service } = setup();
    fireEvent.click(await screen.findByRole('button', { name: /beta item/i }));

    const found = await screen.findByTestId('step-found');
    expect(found).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(service.getPlan).toHaveBeenCalledWith(BETA);
    expect(service.getPlan).not.toHaveBeenCalledWith(ALPHA);
    // The list gives way to the wizard: one surface at a time.
    expect(screen.queryByTestId('open-decisions-count')).toBeNull();
  });

  it('draws no second header (ADR-050): a Back row with the item headline as the one level-1 heading, and no title-bar Close or counter', async () => {
    setup();
    fireEvent.click(await screen.findByRole('button', { name: /beta item/i }));
    await screen.findByTestId('step-found');

    const row = screen.getByTestId('record-decisions-back-row');
    expect(within(row).getByRole('button', { name: 'Back to decisions' })).toBeInTheDocument();
    const headings = screen.getAllByRole('heading', { level: 1 });
    expect(headings).toHaveLength(1);
    expect(row).toContainElement(headings[0]);
    expect(headings[0]).toHaveTextContent(/beta item/i);
    // The wizard's own title bar (a Close) and its N-of-M counter are not drawn; no window controls.
    expect(screen.queryByRole('button', { name: /^close$/i })).toBeNull();
    expect(screen.queryByText(/\b1 of 2\b|\b2 of 2\b/)).toBeNull();
    expect(screen.queryByRole('button', { name: /maximi[sz]e|restore/i })).toBeNull();
  });

  it('Back to decisions returns to the list at once when nothing is unrecorded, and writes nothing', async () => {
    const { service } = setup();
    fireEvent.click(await screen.findByRole('button', { name: /beta item/i }));
    await screen.findByTestId('step-found');

    fireEvent.click(button('Back to decisions'));

    expect(await screen.findByTestId('open-decisions-count')).toBeInTheDocument();
    expect(screen.queryByTestId('record-decisions-back-row')).toBeNull();
    expect(service.commit).not.toHaveBeenCalled();
  });

  it('Back to decisions goes through the wizard discard check when a choice was made', async () => {
    const { service } = setup();
    fireEvent.click(await screen.findByRole('button', { name: /beta item/i }));
    await screen.findByTestId('step-found');
    fireEvent.click(button('Next')); // to the action
    await screen.findByTestId('step-action-confirm-action');
    fireEvent.click(button('Next')); // takes it: an unrecorded choice
    await screen.findByTestId('step-confirm');

    fireEvent.click(button('Back to decisions'));
    expect(await screen.findByText('Discard unrecorded choices?')).toBeInTheDocument();
    expect(screen.queryByTestId('open-decisions-count')).toBeNull();

    fireEvent.click(await screen.findByRole('button', { name: 'Keep deciding', hidden: true }));
    await waitFor(() => expect(screen.queryByText('Discard unrecorded choices?')).toBeNull());
    expect(screen.getByTestId('step-confirm')).toBeInTheDocument();

    fireEvent.click(button('Back to decisions'));
    fireEvent.click(await screen.findByRole('button', { name: 'Discard and close', hidden: true }));
    expect(await screen.findByTestId('open-decisions-count')).toBeInTheDocument();
    expect(service.commit).not.toHaveBeenCalled();
  });

  it('offers Claim only when the plan carries a claim prerequisite, and never claims by itself', async () => {
    const claim = jest.fn().mockResolvedValue({ ok: true });
    const plans = {
      [ALPHA]: planFor(ALPHA, [{ kind: 'claim', satisfied: false, canClaim: true }]),
      [BETA]: planFor(BETA),
    };
    const { service } = setup({ plans });
    Object.assign(service, { claim });

    fireEvent.click(await screen.findByRole('button', { name: /alpha item/i }));
    await screen.findByTestId('step-found');
    expect(screen.getByTestId('claim-prerequisite')).toBeInTheDocument();
    expect(screen.getByTestId('claim-button')).toBeInTheDocument();
    expect(claim).not.toHaveBeenCalled();

    // The same panel on an item whose plan has no prerequisite: no Claim anywhere.
    fireEvent.click(button('Back to decisions'));
    fireEvent.click(await screen.findByRole('button', { name: /beta item/i }));
    await screen.findByTestId('step-found');
    expect(screen.queryByTestId('claim-prerequisite')).toBeNull();
    expect(screen.queryByTestId('claim-button')).toBeNull();
    expect(screen.queryByRole('button', { name: /claim/i })).toBeNull();
    expect(claim).not.toHaveBeenCalled();
  });

  it('claims through the wizard service, once per click, when the plan asks for it', async () => {
    const claim = jest.fn().mockResolvedValue({ ok: true });
    const plans = { [ALPHA]: planFor(ALPHA, [{ kind: 'claim', satisfied: false, canClaim: true }]) };
    const { service } = setup({ plans });
    Object.assign(service, { claim });

    fireEvent.click(await screen.findByRole('button', { name: /alpha item/i }));
    await screen.findByTestId('step-found');
    await act(async () => {
      fireEvent.click(screen.getByTestId('claim-button'));
    });

    expect(claim).toHaveBeenCalledTimes(1);
    expect(claim).toHaveBeenCalledWith(ALPHA);
  });

  it('a recorded decision reads the list again; the wizard keeps its snapshot, and the list shows the new answer on return', async () => {
    const after = worklistData();
    after.Decide[0].items = after.Decide[0].items.filter(i => i.signalId !== ALPHA);
    const { service, read } = setup({ reads: [worklistData(), after] });
    service.commit.mockResolvedValue(commitResult({ signals: [{ signalId: ALPHA, state: 'Acted' }] }));

    fireEvent.click(await screen.findByRole('button', { name: /alpha item/i }));
    await screen.findByTestId('step-found');
    fireEvent.click(button('Next'));
    await screen.findByTestId('step-action-confirm-action');
    fireEvent.click(button('Next'));
    await screen.findByTestId('step-confirm');
    fireEvent.click(button('Record decision'));

    await waitFor(() => expect(service.commit).toHaveBeenCalledTimes(1));
    expect(service.commit.mock.calls[0][0]).toBe(ALPHA);
    await waitFor(() => expect(read).toHaveBeenCalledTimes(2));
    // Still the wizard (not yet closed): the recorded item is shown as recorded, not swapped out by the reload.
    expect(await screen.findByTestId('status-bar')).toBeInTheDocument();
    expect(screen.queryByTestId('open-decisions-count')).toBeNull();

    fireEvent.click(button('Back to decisions'));
    expect(await screen.findByText('Beta item')).toBeInTheDocument();
    expect(screen.queryByText('Alpha item')).toBeNull();
    expect(screen.getByTestId('open-decisions-count')).toHaveTextContent('1 open decision');
  });

  it('keeps the list it has when the re-read after a decision fails, minus what the route closed', async () => {
    const read = jest.fn().mockResolvedValueOnce(worklistData()).mockRejectedValue(new Error('network'));
    const service = makeService({ plans: { [ALPHA]: planFor(ALPHA), [BETA]: planFor(BETA) } });
    service.commit.mockResolvedValue(commitResult({ signals: [{ signalId: ALPHA, state: 'Acted' }] }));
    render(
      <FluentProvider theme={webLightTheme}>
        <RecordDecisionsPanel record={RECORD} worklist={{ read }} service={service} today={TODAY} />
      </FluentProvider>
    );

    fireEvent.click(await screen.findByRole('button', { name: /alpha item/i }));
    await screen.findByTestId('step-found');
    fireEvent.click(button('Next'));
    await screen.findByTestId('step-action-confirm-action');
    fireEvent.click(button('Next'));
    await screen.findByTestId('step-confirm');
    fireEvent.click(button('Record decision'));
    await waitFor(() => expect(read).toHaveBeenCalledTimes(2));
    await screen.findByTestId('status-bar');

    fireEvent.click(button('Back to decisions'));
    expect(await screen.findByText('Beta item')).toBeInTheDocument();
    expect(screen.queryByText('Alpha item')).toBeNull();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('moves focus into the wizard on open and back to the opened row on close', async () => {
    setup();
    const alphaRow = await screen.findByRole('button', { name: /alpha item/i });
    alphaRow.focus();
    fireEvent.click(alphaRow);
    await screen.findByTestId('step-found');
    expect(screen.getByTestId('record-decisions-wizard').contains(document.activeElement)).toBe(true);

    fireEvent.click(button('Back to decisions'));
    const back = await screen.findByRole('button', { name: /alpha item/i });
    await waitFor(() => expect(document.activeElement).toBe(back));
  });

  it('writes nothing until the wizard records: opening an item sends no commit', async () => {
    const { service } = setup();
    fireEvent.click(await screen.findByRole('button', { name: /alpha item/i }));
    await screen.findByTestId('step-found');
    expect(service.commit).not.toHaveBeenCalled();
  });
});

describe('items waiting on someone else (owner 2026-12-11: the route lists them under `waiting`, out of the Decide lane)', () => {
  const HELD = '10000000-0000-4000-8000-000000000007';
  const UNCLAIMABLE = '10000000-0000-4000-8000-000000000008';
  const withWaiting = (decideItems: WorklistRouteItem[]): WorklistData => ({
    ...worklistData(),
    Decide: [{ core: core('sprk_widget', RECORD_ID, 'Widget 1'), items: decideItems }],
    waiting: [
      {
        core: core('sprk_widget', RECORD_ID, 'Widget 1'),
        items: [
          row(HELD, 'Held item', { claim: { state: 'other', claimedByName: 'Test User 1' } }),
          row(UNCLAIMABLE, 'Unclaimable item', { claim: { state: 'unclaimed' } }),
        ],
      },
      { core: core('sprk_widget', OTHER_RECORD_ID, 'Widget 2'), items: [row(ELSEWHERE, 'Other record waiting')] },
    ],
  });

  it("waitingOfRecord keeps only this record's waiting items", () => {
    expect(waitingOfRecord(withWaiting([]), RECORD).map(l => l.item.signalId)).toEqual([HELD, UNCLAIMABLE]);
    expect(waitingOfRecord(worklistData(), RECORD)).toEqual([]);
  });

  it('a record whose only item is held by someone else says who holds it, read-only, never "No open decisions"', async () => {
    setup({ reads: [withWaiting([])] });

    const lines = await screen.findAllByTestId('waiting-decision');
    expect(lines.map(l => l.textContent)).toEqual([
      expect.stringContaining('Claimed by Test User 1'),
      expect.stringContaining('Waiting for the owning team to claim it'),
    ]);
    expect(screen.getByTestId('waiting-decisions-heading')).toHaveTextContent('2 decisions waiting on someone else');
    expect(screen.queryByTestId('no-open-decisions')).not.toBeInTheDocument();
    expect(screen.queryByTestId('open-decisions-count')).not.toBeInTheDocument();
    // Read-only: nothing to open.
    expect(within(lines[0]).queryByRole('button')).not.toBeInTheDocument();
    expect(screen.queryByText('Other record waiting')).not.toBeInTheDocument();
  });

  it("an actionable item is still listed to open, with the record's waiting items below it", async () => {
    setup({ reads: [withWaiting([row(ALPHA, 'Alpha item')])] });

    expect(await screen.findByTestId('open-decisions-count')).toHaveTextContent('1 open decision');
    expect(screen.getByRole('button', { name: /alpha item/i })).toBeInTheDocument();
    expect(screen.getAllByTestId('waiting-decision')).toHaveLength(2);
  });
});

describe('the panel names no table and detects no kind of item (source scan)', () => {
  const FORBIDDEN: ReadonlyArray<[string, RegExp]> = [
    ['a named table', /sprk_servicerequest/],
    ['an intake work type', /reviewIntake/],
    ['Xrm', /\bXrm\b\./],
    ['a fetch', /\bfetch\s*\(/],
    ['a route', /\/api\//],
    ['the claim client', /claimSignal/],
    ['a modal envelope', /\b(SprkModal|WizardShell|DialogSurface)\b|<Dialog\b/],
  ];
  const scan = (source: string) => FORBIDDEN.filter(([, pattern]) => pattern.test(source)).map(([name]) => name);
  const SOURCE = fs.readFileSync(path.join(__dirname, '..', 'RecordDecisionsPanel.tsx'), 'utf8');
  const CODE = SOURCE.replace(/\/\*[\s\S]*?\*\//g, '').replace(/^\s*\/\/.*$/gm, '');

  it('finds none of them in the panel', () => {
    expect(scan(CODE)).toEqual([]);
  });

  it('control: the scan does fire on code that has each of them', () => {
    const bad = `const t = 'sprk_servicerequest'; const w = 'reviewIntake'; Xrm.WebApi.x(); fetch('/api/v1/x'); claimSignal(); <SprkModal/>; <Dialog open/>;`;
    expect(scan(bad)).toHaveLength(FORBIDDEN.length);
  });
});
