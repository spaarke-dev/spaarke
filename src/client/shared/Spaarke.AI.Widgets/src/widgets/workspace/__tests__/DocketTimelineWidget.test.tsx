/**
 * DocketTimelineWidget (spaarke-rules-engine-r1 task 601, FR-12, FR-20, FR-27, FR-37): the timeline of a right or a family over a fake
 * read client, and the host's mount-data parsing.
 *
 * Pinned:
 *  - projected items are visually distinct (dashed card, data-projected) AND labelled "Projected" in text; an estimated one says
 *    "Estimated"; one dated before the as-of date says "Check: may be overdue" and is never "overdue" or "Date passed";
 *  - real wins: a projected item with the rule key and member key of a real engine Task of the same right is not shown;
 *  - the "Show projected items" switch reads the route again without projected items;
 *  - the family view merges its members' rows in the server's date order and names each row's member;
 *  - the family route's 503 before an IP family source exists is "not available yet", never an empty timeline;
 *  - a 403/404 is "not available" with no rows and no counts;
 *  - an engine Task opens the provenance side panel for that Task; a projected item has no provenance button;
 *  - Tasks a person left out are a group of their own, in no count; the reason is asked for on request, is plain text, and is gone when
 *    the row closes or the timeline is read again; every failure is one sentence;
 *  - diagnostics (NotStarted and ExpectedMilestoneRecorded included) are notes, never errors; "Missed" is never shown.
 */
import '@testing-library/jest-dom';
import * as fs from 'fs';
import * as path from 'path';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

// jsdom does not implement ResizeObserver; Fluent's MessageBar uses it for reflow.
class ResizeObserverStub {
  observe() {}
  unobserve() {}
  disconnect() {}
}
(global as unknown as { ResizeObserver: typeof ResizeObserverStub }).ResizeObserver = ResizeObserverStub;

import {
  FAMILY_NOT_AVAILABLE_YET_MESSAGE,
  FAMILY_UNAVAILABLE_CODE,
  RULES_NOT_AVAILABLE_MESSAGE,
  RULE_ASSURANCE_NOT_VERIFIED,
  RULE_LEFT_OUT_TEXT,
  createRulesReadService,
  type RuleFamilyTimeline,
  type RuleRightTimeline,
  type RuleTimelineEntry,
  type RuleTimelineLeftOutTask,
  type RulesReadService,
} from '@spaarke/ui-components';

jest.mock('../../../providers/useAiSession', () => ({
  __esModule: true,
  useAiSession: () => ({ authenticatedFetch: jest.fn(), bffBaseUrl: 'https://bff.example' }),
}));

import { DocketTimelineWidget, NO_TARGET_MESSAGE, targetOf } from '../DocketTimelineWidget';
import { DocketTimelineWidgetView, EMPTY_TIMELINE_MESSAGE, SHOW_PROJECTED_LABEL } from '../DocketTimelineWidgetView';
import { buildNotes, buildRows, createdWhen, diagnosticTitle } from '../DocketTimelineWidgetModel';

const RIGHT = '20000000-0000-4000-8000-000000000001';
const RIGHT_B = '20000000-0000-4000-8000-000000000002';
const FAMILY = '30000000-0000-4000-8000-000000000001';
const TASK = '10000000-0000-4000-8000-000000000001';

const actualTask = (overrides: Partial<RuleTimelineEntry> = {}): RuleTimelineEntry => ({
  source: 'Actual',
  kind: 'Task',
  status: 'Open',
  rightId: RIGHT,
  date: '2026-12-01',
  eventId: TASK,
  typeCode: 'OA-RESP',
  name: 'Respond to Office Action',
  ruleKey: 'US-PAT-OA',
  ruleVersion: 2,
  memberKey: 'respond',
  ...overrides,
});

const projected = (overrides: Partial<RuleTimelineEntry> = {}): RuleTimelineEntry => ({
  source: 'Projected',
  kind: 'Task',
  status: 'Projected',
  rightId: RIGHT,
  date: '2027-06-01',
  typeCode: 'MAINT-FEE-1',
  ruleKey: 'US-PAT-MAINT',
  ruleVersion: 1,
  memberKey: 'fee-3_5',
  dateBasis: 'Computed',
  ...overrides,
});

const rightTimeline = (
  entries: RuleTimelineEntry[],
  overrides: Partial<RuleRightTimeline> = {}
): RuleRightTimeline => ({
  rightId: RIGHT,
  asOf: '2026-12-21',
  includeProjected: true,
  entries,
  suppressedProjected: 0,
  projection: {
    schemaVersion: '1',
    asOf: '2026-12-21',
    horizonEnd: '2031-12-21',
    maxSteps: 50,
    stepsTaken: 3,
    stepLimitReached: false,
    release: 'rel-1',
    engineVersion: '1.0.0',
    calendarVersions: [],
    nextSteps: [
      {
        kind: 'CompleteTask',
        blockId: 'b1',
        rule: { ruleKey: 'US-PAT-OA', version: 2 },
        taskTypeCode: 'OA-RESP',
        outcome: 'Completed',
        actionTypeCode: 'RESPONSE-FILED',
      },
    ],
    diagnostics: [
      { kind: 'ExpectedMilestoneRecorded', message: 'Grant is recorded.' },
      { kind: 'NotStarted', message: 'Not started.', stageCode: 'EXAM', startStageCodes: ['FILED'] },
    ],
  },
  diagnostics: [
    {
      code: 'rules.timeline.caller_scoped_facts',
      message: 'Computed from the rights you can see; the docket is set by the background run.',
    },
  ],
  ...overrides,
});

type FakeService = { [K in keyof RulesReadService]: jest.Mock };

const fakeService = (overrides: Partial<FakeService> = {}): FakeService => ({
  getTaskProvenance: jest.fn().mockResolvedValue({ ok: true, value: { taskId: TASK, source: 'manual', sources: [] } }),
  getRightTimeline: jest.fn().mockResolvedValue({ ok: true, value: rightTimeline([actualTask(), projected()]) }),
  getFamilyTimeline: jest.fn(),
  getLeftOutReason: jest.fn(),
  ...overrides,
});

const renderView = (
  service: FakeService,
  target: { kind: 'right' | 'family'; id: string } = { kind: 'right', id: RIGHT }
) =>
  render(
    <FluentProvider theme={webLightTheme}>
      <DocketTimelineWidgetView target={target} service={service} />
    </FluentProvider>
  );

const rows = () => screen.queryAllByTestId('docket-timeline-row');

beforeEach(() => jest.spyOn(console, 'warn').mockImplementation(() => undefined));
afterEach(() => jest.restoreAllMocks());

describe('DocketTimelineWidgetView - right', () => {
  it('labels projected items "Projected" in text and draws them apart from actual Tasks', async () => {
    renderView(fakeService());
    await waitFor(() => expect(rows()).toHaveLength(2));
    const [actual, proj] = rows();
    expect(actual).toHaveAttribute('data-projected', 'false');
    expect(proj).toHaveAttribute('data-projected', 'true');
    expect(within(proj).getByText('Projected')).toBeInTheDocument();
    expect(within(actual).queryByText('Projected')).not.toBeInTheDocument();
    // Distinct styling, not colour alone: the projected card's class differs from the actual card's.
    const cardOf = (row: HTMLElement) => row.querySelector('div')!;
    expect(cardOf(proj).className).not.toBe(cardOf(actual).className);
  });

  it('an estimated item says "Estimated"; one dated before as-of says only "Check: may be overdue"', async () => {
    const service = fakeService({
      getRightTimeline: jest.fn().mockResolvedValue({
        ok: true,
        value: rightTimeline([
          projected({ date: '2026-11-01', memberKey: 'late' }),
          projected({ dateBasis: 'Estimated', memberKey: 'est' }),
        ]),
      }),
    });
    renderView(service);
    await waitFor(() => expect(rows()).toHaveLength(2));
    const [late, est] = rows();
    expect(within(late).getByText('Check: may be overdue')).toBeInTheDocument();
    expect(within(late).queryByText(/^overdue$/i)).not.toBeInTheDocument();
    expect(within(late).queryByText('Date passed')).not.toBeInTheDocument();
    expect(within(est).getByText('Estimated')).toBeInTheDocument();
  });

  it('FR-12/FR-37: rule-made rows carry the draft label; a projected row shows its rule and what creates it; a manual row has no label', async () => {
    const service = fakeService({
      getRightTimeline: jest.fn().mockResolvedValue({
        ok: true,
        value: rightTimeline([
          actualTask(),
          actualTask({
            eventId: '10000000-0000-4000-8000-000000000009',
            ruleKey: null,
            memberKey: null,
            name: 'Manual reminder',
          }),
          projected({
            projected: {
              rule: { ruleKey: 'US-PAT-MAINT', version: 4, contentHash: `sha256:${'b'.repeat(64)}` },
              trigger: { origin: 'PreviousPeriod', previousPeriodNumber: 2 },
            },
          }),
        ]),
      }),
    });
    renderView(service);
    await waitFor(() => expect(rows()).toHaveLength(3));
    const [engine, manual, proj] = rows();
    expect(within(engine).getByTestId('docket-timeline-draft')).toHaveTextContent(RULE_ASSURANCE_NOT_VERIFIED);
    expect(within(proj).getByTestId('docket-timeline-draft')).toHaveTextContent(RULE_ASSURANCE_NOT_VERIFIED);
    expect(within(manual).queryByTestId('docket-timeline-draft')).not.toBeInTheDocument();
    expect(within(proj).getByTestId('docket-timeline-created-when')).toHaveTextContent(
      'Created when period 2 is completed'
    );
    expect(proj).toHaveTextContent('Rule US-PAT-MAINT v4 (sha256:bbbbbbbbbbbb');
  });

  it('a corrected Action says so in words, and one that could not be checked says that; no other row does', async () => {
    const corrected = 'Corrected: the outcome of this renewal period was changed afterwards.';
    const notChecked = 'It could not be checked whether this Action was corrected. Try again.';
    const base = fakeService();
    const read = await base.getRightTimeline(RIGHT, true);
    if (!read.ok) throw new Error('the fixture is a successful read');
    const service = fakeService({
      getRightTimeline: jest.fn().mockResolvedValue({
        ok: true,
        value: {
          ...read.value,
          entries: [
            actualTask({
              eventId: 'a-1',
              kind: 'Action',
              memberKey: null,
              correction: { code: 'rules.timeline.action_corrected', message: corrected },
            }),
            actualTask({
              eventId: 'a-2',
              kind: 'Action',
              memberKey: null,
              correction: { code: 'rules.timeline.correction_not_read', message: notChecked },
            }),
            actualTask({ eventId: 'a-3', kind: 'Action', memberKey: null }),
          ],
        },
      }),
    });
    renderView(service);
    await waitFor(() => expect(rows()).toHaveLength(3));
    expect(rows()[0]).toHaveTextContent(corrected);
    expect(rows()[1]).toHaveTextContent(notChecked);
    expect(screen.getAllByTestId('docket-timeline-correction')).toHaveLength(2);
  });

  it('real wins: a projected item of the same rule key and member key as a real engine Task is not shown', async () => {
    const service = fakeService({
      getRightTimeline: jest.fn().mockResolvedValue({
        ok: true,
        value: rightTimeline([actualTask(), projected({ ruleKey: 'US-PAT-OA', memberKey: 'respond' })]),
      }),
    });
    renderView(service);
    await waitFor(() => expect(rows()).toHaveLength(1));
    expect(rows()[0]).toHaveAttribute('data-projected', 'false');
  });

  it('the switch reads the route again without projected items', async () => {
    const service = fakeService();
    renderView(service);
    await waitFor(() => expect(rows()).toHaveLength(2));
    expect(service.getRightTimeline).toHaveBeenLastCalledWith(RIGHT, true);

    service.getRightTimeline.mockResolvedValue({
      ok: true,
      value: rightTimeline([actualTask()], { includeProjected: false, projection: null, diagnostics: [] }),
    });
    fireEvent.click(screen.getByRole('switch', { name: SHOW_PROJECTED_LABEL }));
    await waitFor(() => expect(service.getRightTimeline).toHaveBeenLastCalledWith(RIGHT, false));
    await waitFor(() => expect(rows()).toHaveLength(1));
    expect(screen.queryByText('Projected')).not.toBeInTheDocument();
  });

  it('shows possible next steps and diagnostics as notes, never as errors', async () => {
    renderView(fakeService());
    const steps = await screen.findByTestId('docket-timeline-next-steps');
    expect(steps).toHaveTextContent('Close OA-RESP as Completed, which records RESPONSE-FILED');
    const notes = screen.getByTestId('docket-timeline-notes');
    expect(notes).toHaveTextContent('About projected items');
    expect(notes).toHaveTextContent(diagnosticTitle('ExpectedMilestoneRecorded'));
    expect(notes).toHaveTextContent(diagnosticTitle('NotStarted'));
    expect(notes).toHaveTextContent('Stage: EXAM. Starts at: FILED.');
    expect(screen.queryByTestId('docket-timeline-failure')).not.toBeInTheDocument();
  });

  it('an engine Task opens the provenance side panel for that Task; a projected item has no provenance button', async () => {
    const service = fakeService();
    renderView(service);
    await waitFor(() => expect(rows()).toHaveLength(2));
    const [actual, proj] = rows();
    expect(within(proj).queryByRole('button', { name: /where did this come from/i })).not.toBeInTheDocument();
    fireEvent.click(within(actual).getByRole('button', { name: /where did this come from/i }));
    await waitFor(() => expect(service.getTaskProvenance).toHaveBeenCalledWith(TASK));
    expect(await screen.findByTestId('rule-provenance-origin')).toHaveTextContent('manual');
    expect(document.querySelector('[aria-modal="true"]')).toBeNull();
  });

  it('a right the caller may not read is "not available": no rows, no empty sentence, no retry', async () => {
    renderView(
      fakeService({
        getRightTimeline: jest
          .fn()
          .mockResolvedValue({ ok: false, status: 404, errorCode: null, message: RULES_NOT_AVAILABLE_MESSAGE }),
      })
    );
    expect(await screen.findByText(RULES_NOT_AVAILABLE_MESSAGE)).toBeInTheDocument();
    expect(rows()).toHaveLength(0);
    expect(screen.queryByText(EMPTY_TIMELINE_MESSAGE)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });

  it('a server fault offers a retry that reads again', async () => {
    const service = fakeService({
      getRightTimeline: jest.fn().mockResolvedValue({ ok: false, status: 503, errorCode: null, message: 'Try again.' }),
    });
    renderView(service);
    fireEvent.click(await screen.findByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(service.getRightTimeline).toHaveBeenCalledTimes(2));
  });

  it('an empty timeline says so only after a successful read', async () => {
    renderView(
      fakeService({
        getRightTimeline: jest
          .fn()
          .mockResolvedValue({ ok: true, value: rightTimeline([], { projection: null, diagnostics: [] }) }),
      })
    );
    expect(await screen.findByText(EMPTY_TIMELINE_MESSAGE)).toBeInTheDocument();
  });
});

describe('DocketTimelineWidgetView - family', () => {
  const family = (): RuleFamilyTimeline => ({
    familyId: FAMILY,
    asOf: '2026-12-21',
    includeProjected: true,
    members: [
      { rightId: RIGHT, suppressedProjected: 0, projection: null },
      { rightId: RIGHT_B, suppressedProjected: 0, projection: null },
    ],
    entries: [
      actualTask({ date: '2026-12-01' }),
      projected({ rightId: RIGHT_B, date: '2027-01-15', name: 'Annuity B', memberKey: 'b' }),
      projected({ rightId: RIGHT, date: '2027-06-01', name: 'Annuity A', memberKey: 'a' }),
    ],
    diagnostics: [],
  });

  it('merges the members into one date-ordered list and names each row member', async () => {
    const service = fakeService({ getFamilyTimeline: jest.fn().mockResolvedValue({ ok: true, value: family() }) });
    renderView(service, { kind: 'family', id: FAMILY });
    await waitFor(() => expect(rows()).toHaveLength(3));
    expect(service.getFamilyTimeline).toHaveBeenCalledWith(FAMILY, true);
    expect(service.getRightTimeline).not.toHaveBeenCalled();
    const text = rows().map(r => r.textContent ?? '');
    expect(text[0]).toContain('Member 1');
    expect(text[1]).toContain('Annuity B');
    expect(text[1]).toContain('Member 2');
    expect(text[2]).toContain('Annuity A');
    expect(text[2]).toContain('Member 1');
    expect(screen.getByText('Family timeline')).toBeInTheDocument();
  });

  it("real wins only within the same right: another member's projected item of the same rule and member key stays", () => {
    const shown = buildRows(
      [actualTask(), projected({ ruleKey: 'US-PAT-OA', memberKey: 'respond', rightId: RIGHT_B })],
      {
        asOf: '2026-12-21',
        includeProjected: true,
        memberOrder: [RIGHT, RIGHT_B],
      }
    );
    expect(shown).toHaveLength(2);
  });

  it('the 503 before an IP family source exists is "not available yet", never an empty timeline', async () => {
    renderView(
      fakeService({
        getFamilyTimeline: jest.fn().mockResolvedValue({
          ok: false,
          status: 503,
          errorCode: FAMILY_UNAVAILABLE_CODE,
          message: FAMILY_NOT_AVAILABLE_YET_MESSAGE,
        }),
      }),
      { kind: 'family', id: FAMILY }
    );
    expect(await screen.findByText(FAMILY_NOT_AVAILABLE_YET_MESSAGE)).toBeInTheDocument();
    expect(screen.queryByText(EMPTY_TIMELINE_MESSAGE)).not.toBeInTheDocument();
    expect(rows()).toHaveLength(0);
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });
});

describe('DocketTimelineWidgetView - Tasks left out', () => {
  const ACTION = '40000000-0000-4000-8000-000000000001';
  const PERSON = '50000000-0000-4000-8000-000000000001';
  const REASON = 'Agreed with <b>the client</b>\n**by phone**';

  const leftOut = (overrides: Partial<RuleTimelineLeftOutTask> = {}): RuleTimelineLeftOutTask => ({
    actionId: ACTION,
    ruleKey: 'US-PAT-IDS',
    ruleVersion: 3,
    memberKey: 'due',
    typeCode: 'PAT.IDS.FILE',
    date: '2027-02-02',
    seenDate: '2027-02-02',
    leftOutBy: PERSON,
    leftOutByName: 'Ada Example',
    leftOutAt: '2026-12-09T12:00:00Z',
    hasReason: true,
    ...overrides,
  });

  const withLeftOut = (tasks: RuleTimelineLeftOutTask[], overrides: Partial<FakeService> = {}): FakeService =>
    fakeService({
      getRightTimeline: jest.fn().mockImplementation(async () => ({
        ok: true,
        value: rightTimeline([actualTask(), projected()], { leftOutByPerson: tasks }),
      })),
      getLeftOutReason: jest.fn().mockResolvedValue({ state: 'shown', reason: REASON }),
      ...overrides,
    });

  const group = () => screen.findByRole('region', { name: RULE_LEFT_OUT_TEXT.heading });
  const show = () => screen.getByRole('button', { name: /^Show reason: PAT\.IDS\.FILE, 2027-02-02$/ });
  const hide = () => screen.getByRole('button', { name: /^Hide reason: PAT\.IDS\.FILE, 2027-02-02$/ });

  it('are a group of their own under the entries, with name, date and who; never a row of the timeline', async () => {
    renderView(withLeftOut([leftOut()]));
    const section = await group();
    expect(within(section).getByRole('heading', { name: 'Tasks left out' })).toBeInTheDocument();
    expect(section).toHaveTextContent('2027-02-02');
    expect(section).toHaveTextContent('PAT.IDS.FILE');
    expect(section).toHaveTextContent('Left out by Ada Example on 2026-12-09');
    expect(rows()).toHaveLength(2);
    const entries = screen.getByRole('list', { name: 'Timeline' });
    expect(entries).not.toHaveTextContent('PAT.IDS.FILE');
    expect(entries.compareDocumentPosition(section) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('there is no group when none is given', async () => {
    renderView(withLeftOut([]));
    await waitFor(() => expect(rows()).toHaveLength(2));
    expect(screen.queryByText(RULE_LEFT_OUT_TEXT.heading)).not.toBeInTheDocument();
  });

  it('without a name the line has the date only, and never the id', async () => {
    renderView(withLeftOut([leftOut({ leftOutByName: undefined })]));
    const section = await group();
    expect(within(section).getByText('Left out on 2026-12-09')).toBeInTheDocument();
    expect(document.body.innerHTML).not.toContain(PERSON);
  });

  it('without a reason it says so, has no button and asks nothing', async () => {
    const service = withLeftOut([leftOut({ hasReason: false })]);
    renderView(service);
    expect(within(await group()).getByText('No reason given.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /reason/i })).not.toBeInTheDocument();
    expect(service.getLeftOutReason).not.toHaveBeenCalled();
  });

  it('the reason is asked for when the reader opens it, and is plain text', async () => {
    let answer: (value: unknown) => void = () => undefined;
    const service = withLeftOut([leftOut()], {
      getLeftOutReason: jest.fn().mockReturnValue(new Promise(resolve => (answer = resolve))),
    });
    renderView(service);
    await group();
    expect(service.getLeftOutReason).not.toHaveBeenCalled();
    expect(show()).toHaveAttribute('aria-expanded', 'false');

    fireEvent.click(show());
    expect(service.getLeftOutReason).toHaveBeenCalledTimes(1);
    expect(service.getLeftOutReason).toHaveBeenCalledWith({
      actionId: ACTION,
      rightId: RIGHT,
      ruleKey: 'US-PAT-IDS',
      memberKey: 'due',
    });
    expect(screen.getByRole('status')).toHaveTextContent('Reading...');
    expect(hide()).toHaveAttribute('aria-expanded', 'true');

    answer({ state: 'shown', reason: REASON });
    await waitFor(() => expect(screen.getByRole('status').textContent).toBe(`Reason: ${REASON}`));
    expect(screen.getByRole('status').querySelector('*')).toBeNull();
  });

  it('closing the row takes the reason away, and opening it again asks again; nothing is stored', async () => {
    const stored = jest.spyOn(Storage.prototype, 'setItem');
    const service = withLeftOut([leftOut()]);
    renderView(service);
    await group();
    fireEvent.click(show());
    await screen.findByText(/Agreed with/);

    fireEvent.click(hide());
    expect(document.body.innerHTML).not.toContain('Agreed with');

    service.getLeftOutReason.mockReturnValue(new Promise(() => undefined));
    fireEvent.click(show());
    expect(service.getLeftOutReason).toHaveBeenCalledTimes(2);
    expect(screen.getByRole('status')).toHaveTextContent('Reading...');
    expect(document.body.innerHTML).not.toContain('Agreed with');
    expect(stored).not.toHaveBeenCalled();
  });

  it('an answer that arrives after the row was closed is not kept', async () => {
    let answer: (value: unknown) => void = () => undefined;
    const service = withLeftOut([leftOut()], {
      getLeftOutReason: jest
        .fn()
        .mockReturnValueOnce(new Promise(resolve => (answer = resolve)))
        .mockReturnValue(new Promise(() => undefined)),
    });
    renderView(service);
    await group();
    fireEvent.click(show());
    fireEvent.click(hide());
    fireEvent.click(show());
    await act(async () => answer({ state: 'shown', reason: REASON }));
    expect(screen.getByRole('status')).toHaveTextContent('Reading...');
  });

  it('reading the timeline again closes the row', async () => {
    const service = withLeftOut([leftOut()]);
    renderView(service);
    await group();
    fireEvent.click(show());
    await screen.findByText(/Agreed with/);

    fireEvent.click(screen.getByRole('switch', { name: SHOW_PROJECTED_LABEL }));
    await waitFor(() => expect(service.getRightTimeline).toHaveBeenCalledTimes(2));
    await group();
    expect(show()).toHaveAttribute('aria-expanded', 'false');
    expect(document.body.innerHTML).not.toContain('Agreed with');
    expect(service.getLeftOutReason).toHaveBeenCalledTimes(1);
  });

  const answered = (status: number, body: unknown) => async () =>
    ({ ok: status === 200, status, json: async () => body }) as unknown as Response;

  it.each<[string, () => Promise<Response>]>([
    ['404', answered(404, { reasonCode: 'sdap.access.deny.record_unavailable' })],
    ['503', answered(503, { errorCode: 'rules.timeline.left_out_unavailable' })],
    ['a network fault', () => Promise.reject(new TypeError('Failed to fetch'))],
    ['cannotBeShown', answered(200, { state: 'cannotBeShown' })],
  ])('%s: the one sentence', async (_, fetchFn) => {
    const { getLeftOutReason } = createRulesReadService({ fetch: fetchFn, baseUrl: 'https://bff.example' });
    renderView(withLeftOut([leftOut()], { getLeftOutReason: jest.fn(getLeftOutReason) }));
    const section = await group();
    fireEvent.click(show());
    await waitFor(() => expect(screen.getByRole('status').textContent).toBe("The reason can't be shown now."));
    expect(section.textContent).toBe(
      "Tasks left out2027-02-02PAT.IDS.FILELeft out by Ada Example on 2026-12-09Hide reasonThe reason can't be shown now."
    );
    expect(console.warn).not.toHaveBeenCalled();
  });

  it('a family lists them in date order, each with its member, and asks with the right of that member', async () => {
    const service = withLeftOut([], {
      getFamilyTimeline: jest.fn().mockResolvedValue({
        ok: true,
        value: {
          familyId: FAMILY,
          asOf: '2026-12-21',
          includeProjected: true,
          members: [
            { rightId: RIGHT, suppressedProjected: 0, leftOutByPerson: [leftOut({ date: '2027-05-05' })] },
            { rightId: RIGHT_B, suppressedProjected: 0, leftOutByPerson: [leftOut()] },
          ],
          entries: [actualTask()],
          diagnostics: [],
        },
      }),
    });
    renderView(service, { kind: 'family', id: FAMILY });
    await group();
    const tasks = screen.getAllByTestId('docket-timeline-left-out-task');
    expect(tasks.map(t => /Member \d/.exec(t.textContent ?? '')?.[0])).toEqual(['Member 2', 'Member 1']);
    fireEvent.click(show());
    expect(service.getLeftOutReason).toHaveBeenCalledWith(expect.objectContaining({ rightId: RIGHT_B }));
    await screen.findByText(/Agreed with/);
  });
});

describe('DocketTimelineWidgetModel', () => {
  it('FR-37: a projected item says what creates it', () => {
    expect(createdWhen({ trigger: { origin: 'PreviousPeriod', previousPeriodNumber: 1 } })).toBe(
      'Created when period 1 is completed'
    );
    expect(
      createdWhen({ trigger: { origin: 'ExpectedAction', actionTypeCode: 'GRANT', actionDate: '2027-03-01' } })
    ).toBe('Created when GRANT is recorded (expected 2027-03-01)');
    expect(
      createdWhen({ trigger: { origin: 'RecordedAction', actionTypeCode: 'GRANT', actionDate: '2026-01-05' } })
    ).toBe('Created from GRANT recorded on 2026-01-05');
    expect(createdWhen({ trigger: { origin: 'SomethingNew' } })).toBeNull();
    expect(createdWhen(null)).toBeNull();
  });

  it('wave 4b fix A: an item from an expected Action whose date is Computed is not "Estimated"', () => {
    const [row] = buildRows(
      [
        projected({
          dateBasis: 'Computed',
          projected: { trigger: { origin: 'ExpectedAction', actionTypeCode: 'GRANT' } },
        }),
      ],
      { asOf: '2026-12-21', includeProjected: true }
    );
    expect(row.estimated).toBe(false);
    expect(row.createdWhen).toBe('Created when GRANT is recorded');
  });

  it('never shows "Missed": a missed status reads "Date passed"', () => {
    const [row] = buildRows([actualTask({ status: 'Missed' })], { asOf: '2026-12-21', includeProjected: true });
    expect(row.statusLabel).toBe('Date passed');
  });

  it('every diagnostic kind is a note with its own title, and an unknown kind is a note too', () => {
    const kinds = [
      'MissingFact',
      'HitPolicyConflict',
      'OutsideCalendarCoverage',
      'ContentDefect',
      'ExpectedDateElapsed',
      'StepLimitReached',
      'UnknownRule',
      'UnknownTaskType',
      'CatalogMissing',
      'ExpectedMilestoneRecorded',
      'FirstApplicationTypeNotCounted',
      'RenewalPeriodPassedOver',
      'NoRenewalRule',
      'NotStarted',
    ];
    const titles = kinds.map(diagnosticTitle);
    expect(new Set(titles).size).toBe(kinds.length);
    expect(titles).not.toContain(diagnosticTitle('SomethingNew'));
    const notes = buildNotes(
      [],
      [
        {
          rightId: RIGHT,
          projection: { ...rightTimeline([]).projection!, diagnostics: [{ kind: 'SomethingNew', message: 'x' }] },
        },
      ]
    );
    expect(notes).toHaveLength(1);
  });

  it('every kind the server can send has its own title (source scan of ProjectionDiagnosticKind)', () => {
    const source = fs
      .readFileSync(
        path.resolve(__dirname, '../../../../../../../server/shared/Spaarke.Rules/Timeline/TimelineProjection.cs'),
        'utf8'
      )
      .replace(/\r\n/g, '\n');
    const start = source.indexOf('public enum ProjectionDiagnosticKind');
    expect(start).toBeGreaterThanOrEqual(0);
    const body = source.slice(start, source.indexOf('\n}', start));
    const kinds = Array.from(body.matchAll(/^ {4}(\w+),$/gm), m => m[1]);
    expect(kinds).toEqual(expect.arrayContaining(['MissingFact', 'RenewalPeriodPassedOver']));
    expect(kinds.filter(kind => diagnosticTitle(kind) === diagnosticTitle('SomethingNew'))).toEqual([]);
  });

  it('405al: a period without a record and a first application the rule does not count from say so, with their text', () => {
    const notes = buildNotes(
      [],
      [
        {
          rightId: RIGHT,
          projection: {
            ...rightTimeline([]).projection!,
            diagnostics: [
              { kind: 'RenewalPeriodPassedOver', message: 'Renewal period 6 of the right has no record.' },
              { kind: 'FirstApplicationTypeNotCounted', message: 'The first application is of another type.' },
              { kind: 'KindOfALaterServer', message: 'Text of a later server.' },
            ],
          },
        },
      ]
    );
    expect(notes.map(n => [n.title, n.message])).toEqual([
      ['Renewal period without a record', 'Renewal period 6 of the right has no record.'],
      ['First application of a type the rule does not count from', 'The first application is of another type.'],
      // A kind this client does not know: a neutral title, and the server's text.
      ['Note', 'Text of a later server.'],
    ]);
    expect(notes.map(n => n.title).join(' ')).not.toMatch(/missed/i);
  });

  it('405am: a right no renewal rule applies to says so, with the server text', () => {
    const message =
      'No renewal rule was found for this right (IT, XX-PAT-VAL), so no renewal dates are projected. Please check with the office whether a renewal fee is due.';
    const notes = buildNotes(
      [],
      [
        {
          rightId: RIGHT,
          projection: { ...rightTimeline([]).projection!, diagnostics: [{ kind: 'NoRenewalRule', message }] },
        },
      ]
    );
    expect(notes.map(n => [n.title, n.message])).toEqual([['No renewal rule found', message]]);
  });

  it('projected items are left out when not asked for', () => {
    expect(buildRows([actualTask(), projected()], { asOf: '2026-12-21', includeProjected: false })).toHaveLength(1);
  });
});

describe('DocketTimelineWidget host', () => {
  it('reads the target from ids-only mount data', () => {
    expect(targetOf({ rightId: RIGHT })).toEqual({ kind: 'right', id: RIGHT });
    expect(targetOf({ familyId: FAMILY })).toEqual({ kind: 'family', id: FAMILY });
    expect(targetOf({ rightId: RIGHT, familyId: FAMILY })).toBeNull();
    expect(targetOf({ rightId: 'not-a-guid' })).toBeNull();
    expect(targetOf(null)).toBeNull();
    // Xrm's braced, upper-case form.
    expect(targetOf({ rightId: `{${RIGHT.toUpperCase()}}` })).toEqual({ kind: 'right', id: RIGHT });
  });

  it('without a target it reads nothing and says where to open it from', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <DocketTimelineWidget data={{} as never} widgetType="docket-timeline" />
      </FluentProvider>
    );
    expect(screen.getByText(NO_TARGET_MESSAGE)).toBeInTheDocument();
  });
});
