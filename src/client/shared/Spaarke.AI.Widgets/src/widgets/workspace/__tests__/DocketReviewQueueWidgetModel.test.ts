/**
 * DocketReviewQueueWidgetModel and DocketReviewQueueWidgetService (spaarke-rules-engine-r1 task 600): the sentence chosen for a code, the
 * correction that is sent, the plan read as a preview, and the client of the review queue routes.
 *
 * Pinned: an unknown code reads as the sentence for its status; the server's `detail` is shown only where it names what the screen cannot
 * know; a date that has passed is never called missed; every decision is one POST.
 */
import * as fs from 'fs';
import * as path from 'path';
import { messageForFailure } from '@spaarke/ui-components';
import {
  NO_FILTERS,
  bandReasonTexts,
  candidateNotices,
  caseHasCard,
  caseReason,
  caseText,
  correctionOf,
  decisionFailureText,
  draftOf,
  hasWithheld,
  plannedTasks,
  readFailureText,
  receivedText,
  sourceLabel,
  sourceRecord,
  type ReviewCard,
  type ReviewFailure,
} from '../DocketReviewQueueWidgetModel';
import { createReviewQueueService } from '../DocketReviewQueueWidgetService';
import { createReviewNames } from '../DocketReviewQueueWidgetNames';
import {
  BFF,
  CANDIDATE,
  EMAIL,
  ME,
  RIGHT,
  card,
  disposition,
  fakeBff,
  fakeWebApi,
  notice,
  problem,
} from './DocketReviewQueueWidget.fixtures';

beforeEach(() => jest.spyOn(console, 'warn').mockImplementation(() => {}));
afterEach(() => jest.restoreAllMocks());

const failure = (status: number | null, code: string | null, detail: string | null = null): ReviewFailure => ({
  ok: false,
  status,
  code,
  detail,
  actionEventIds: null,
});

describe('sentences', () => {
  it.each([
    [400, 'rules.review.invalid_request', 'This request was not accepted.'],
    [400, 'rules.candidate.correction_invalid', 'Check the values you changed.'],
    [400, 'rules.candidate.invalid', 'This could not be done. Sign in again.'],
    [401, null, 'Sign in again.'],
    [409, 'rules.candidate.dismissed', 'This was already dismissed.'],
    [409, 'rules.candidate.already_confirmed', 'This was already confirmed.'],
    [422, 'rules.candidate.payload_too_large', 'This is too long to store. Shorten the values.'],
    [403, 'sdap.access.deny.insufficient_rights', 'You can read this right but not change it.'],
    [403, 'sdap.access.deny.insufficient_privilege', 'Your role does not allow creating events.'],
    [403, 'sdap.access.error.system_failure', 'It could not be checked whether you may use this. Try again later.'],
    [403, 'rules.admin.system_failure', 'It could not be checked whether you may use this. Try again later.'],
    [
      422,
      'rules.candidate.right_closed',
      'The right is closed. Nothing was recorded. If the Action should be recorded, the right must be reopened first.',
    ],
    [404, 'sdap.access.deny.record_unavailable', 'This suggestion is not available.'],
    [null, null, 'It is not known whether this was saved.'],
    [500, 'something.else', 'It is not known whether this was saved.'],
  ])('a decision that fails with %s %s reads "%s"', (status, code, text) => {
    expect(decisionFailureText('confirm', failure(status, code, 'server words'))).toBe(text);
  });

  it("uses the server's words only for a date on the right and for an earlier correction", () => {
    const words = 'Server words.';
    expect(decisionFailureText('confirm', failure(422, 'rules.candidate.date_on_right', words))).toBe(words);
    expect(decisionFailureText('correct', failure(409, 'rules.candidate.earlier_correction', words))).toBe(words);
    expect(decisionFailureText('correct', failure(503, 'rules.candidate.finishing', words))).toBe(words);
    expect(decisionFailureText('confirm', failure(503, 'rules.candidate.finishing', words))).not.toBe(words);
    expect(decisionFailureText('correct', failure(409, 'rules.candidate.earlier_correction'))).toContain(
      'The values you just sent were not applied.'
    );
  });

  it('reads a failed read by its code, else by its status', () => {
    expect(readFailureText(failure(503, 'rules.candidate.unavailable'))).toBe(
      'The review queue is not available in this environment right now.'
    );
    expect(readFailureText(failure(null, null))).toBe('This could not be read right now. Try again.');
    expect(readFailureText(failure(403, 'toString'))).toBe('You cannot do this.');
  });

  it('gives each reason of a red suggestion one sentence', () => {
    expect(
      bandReasonTexts([
        'rules.gate.post_check_failed',
        'rules.gate.ai_below_threshold',
        'rules.gate.ai_confidence_unusable',
        'rules.dualpath.right_differs',
        'rules.dualpath.action_differs',
        'rules.dualpath.date_differs',
        'rules.dualpath.plan_differs',
        'rules.dualpath.facts_differ',
      ])
    ).toEqual([
      'A check of the values failed.',
      'The event type was suggested with low confidence.',
      'The event type was suggested without a usable confidence.',
      'The sources point to different rights.',
      'The sources point to different event types.',
      'The sources give different dates.',
      'The sources lead to different deadlines.',
      'The sources give different values.',
    ]);
    expect(bandReasonTexts(['a.b', 'c.d'])).toEqual(['Check this suggestion.']);
  });

  it('words the cases of the administrators and keeps an unknown reason readable', () => {
    const item = { candidateId: CANDIDATE, rightId: CANDIDATE, kind: 'confirmationStopped', reason: 'no_person' };
    expect(caseReason(item)?.text).toBe('It is not stored who confirmed it.');
    expect(caseReason({ ...item, reason: 'new_reason' })?.text).toBe('Reason: new_reason');
    expect(caseReason({ ...item, reason: null })).toBeNull();
    expect(caseText('newKind')).toBe('Check this suggestion.');
  });

  it('words an office update that could not be saved, with no card and no reason', () => {
    const item = { candidateId: null, rightId: CANDIDATE, kind: 'officeAnswerWaiting', reason: null };
    expect(caseText(item.kind, item.reason)).toBe(
      "An office update for this right could not be saved for more than 7 days. Check the office's record yourself."
    );
    expect(caseReason(item)).toBeNull();
    expect(caseHasCard(item.kind)).toBe(false);
  });

  it.each([
    [
      'action_deleted',
      'The Action of a confirmation was deleted. Check the right. Confirm it only if it should be recorded again.',
    ],
    [
      'action_not_found',
      'A confirmation could not be finished: it is not known whether the Action was recorded or was deleted. Check the right.',
    ],
  ])('words a confirmation stopped by %s, without its code', (reason, words) => {
    const item = { candidateId: CANDIDATE, rightId: CANDIDATE, kind: 'confirmationStopped', reason };
    expect(caseText(item.kind, reason)).toBe(words);
    expect(caseReason(item)).toBeNull();
  });

  const ALL_CREATED =
    "The choice of Tasks could not be used, so all Tasks were created. Open the Action and delete the ones that aren't needed.";
  const MAY_BE_MISSING = 'This Task was closed, but its next Tasks may be missing. Check them.';

  it.each([
    ['choiceNotUsed', 'not_trusted', ALL_CREATED],
    [
      'choiceNotUsed',
      'other_choice',
      'This Action already had a choice of Tasks from an earlier confirmation. That one was used.',
    ],
    ['choiceNotUsed', 'closed_again', ALL_CREATED],
    ['choiceNotUsed', 'already_recorded', MAY_BE_MISSING],
    ['closeNotFinished', 'not_trusted', ALL_CREATED],
    ['closeNotFinished', 'closed_again', ALL_CREATED],
    ['closeNotFinished', 'close_record_gone', ALL_CREATED],
    ['closeNotFinished', 'other_choice', MAY_BE_MISSING],
    ['closeNotFinished', 'tries_spent', MAY_BE_MISSING],
    ['closeNotFinished', 'task_gone', MAY_BE_MISSING],
    ['closeNotFinished', 'closer_may_not', MAY_BE_MISSING],
  ])('words %s with the reason %s, without its code', (kind, reason, words) => {
    expect(caseText(kind, reason)).toBe(words);
    expect(caseReason({ candidateId: null, rightId: RIGHT, kind, reason })).toBeNull();
  });

  it.each([
    ['choiceNotUsed', 'Check this suggestion.'],
    ['closeNotFinished', MAY_BE_MISSING],
  ])('shows a reason of %s it does not know in small print, and none where there is none', (kind, words) => {
    const item = { candidateId: null, rightId: RIGHT, kind };
    for (const reason of ['rules.completion.new_code', 'constructor']) {
      expect(caseText(kind, reason)).toBe(words);
      expect(caseReason({ ...item, reason })).toEqual({ text: `Reason: ${reason}`, support: true });
    }
    expect(caseText(kind, null)).toBe(words);
    expect(caseReason({ ...item, reason: null })).toBeNull();
  });

  it('a close has no suggestion to open, a confirmation has one', () => {
    expect(caseHasCard('closeNotFinished')).toBe(false);
    expect(caseHasCard('choiceNotUsed')).toBe(true);
  });

  it('knows every reason that the server has a name for', () => {
    const rules = path.resolve(__dirname, '../../../../../../../server/api/Sprk.Bff.Api/Services/Rules');
    const codesOf = (file: string, name: string): string[] => {
      const from = path.join(rules, file);
      if (!fs.existsSync(from)) return []; // a consumer build without the server tree
      const body = fs.readFileSync(from, 'utf8').split(`internal static class ${name}`)[1].split(/^}/m)[0];
      const codes = [...body.matchAll(/internal const string \w+ = "([a-z_]+)"/g)].map(m => m[1]);
      expect(codes.length).toBeGreaterThan(3);
      return codes;
    };
    const notUsed = codesOf('Evaluation/RunRecorder.Candidate.cs', 'TaskChoiceNotUsed');
    const finish = codesOf('Closures/ClosureService.Finish.cs', 'CloseFinishCodes');
    const shown = (kind: string, codes: string[]) =>
      codes.filter(reason => caseReason({ candidateId: null, rightId: RIGHT, kind, reason }) !== null);
    expect(shown('choiceNotUsed', notUsed)).toEqual([]);
    expect(shown('closeNotFinished', [...notUsed, ...finish])).toEqual([]);
  });

  it('a choice that is too large reads the same at a close as here', () => {
    expect(messageForFailure(422, 'rules.closure.leave_out_too_large', null)).toBe(
      decisionFailureText('confirm', failure(422, 'rules.candidate.payload_too_large'))
    );
  });

  it.each(['right_changed', 'tries_spent', 'no_person'])('asks to confirm again after %s', reason => {
    expect(caseText('confirmationStopped', reason)).toBe(
      'A confirmation could not be finished. Check the right, then confirm it again.'
    );
  });

  it.each(['right_gone', 'right_closed', 'stopped', 'something_new', 'constructor', null])(
    'does not ask to confirm again after %s',
    reason => {
      expect(caseText('confirmationStopped', reason)).toBe('A confirmation could not be finished. Check the right.');
    }
  );

  it.each([
    [
      'moved',
      'The Action was moved to another right. No Tasks are made from it now. Tasks made before are still there.',
    ],
    [
      'not_as_confirmed',
      'The Action is not as it was confirmed. No Tasks are made from it now. Tasks made before are still there.',
    ],
  ])('words an Action that is not as confirmed by its reason %s', (reason, words) => {
    expect(caseText('actionNotAsConfirmed', reason)).toBe(words);
  });

  it.each(['new_reason', 'constructor', null])(
    'says of an unknown reason (%s) of that kind only that, with no claim about its Tasks',
    reason => {
      const text = caseText('actionNotAsConfirmed', reason);
      expect(text).toBe("The Action isn't as it was confirmed. Please check it.");
      expect(text).not.toMatch(/task/i);
    }
  );

  it.each(['moved', 'not_as_confirmed'])('adds no code to the known reason %s', reason => {
    const item = { candidateId: CANDIDATE, rightId: CANDIDATE, kind: 'actionNotAsConfirmed', reason };
    expect(caseReason(item)).toBeNull();
  });

  it('shows the code of an unknown reason of that kind for support', () => {
    const item = { candidateId: CANDIDATE, rightId: CANDIDATE, kind: 'actionNotAsConfirmed', reason: 'new_reason' };
    expect(caseReason(item)).toEqual({ text: 'Reason: new_reason', support: true });
  });

  it("takes only this screen's notices from the pending notifications", () => {
    const stopped = notice('n-1', 'candidate-stopped');
    const rows = [
      notice('n-2', 'Notify'),
      notice('n-3', 'task-missed'),
      notice('n-4', 'constructor'),
      { ...notice('n-5', 'candidate-stopped'), kind: 'suggestion' },
      { outboxRowId: 'n-6', kind: 'rules-notice' },
      stopped,
      notice('n-7', 'candidate-deleted', { regardingRecordType: 'sprk_matter' }),
    ];
    expect(candidateNotices(rows)).toEqual([
      { outboxRowId: 'n-1', rightId: RIGHT, text: expect.stringContaining('could not be finished') },
      { outboxRowId: 'n-7', rightId: null, text: expect.stringContaining('was deleted') },
    ]);
  });

  it('never says "Missed"', () => {
    const folder = path.join(__dirname, '..');
    const sources = fs.readdirSync(folder).filter(name => /^DocketReview.*\.tsx?$/.test(name));
    expect(sources.length).toBeGreaterThan(5);
    for (const name of sources) {
      expect(fs.readFileSync(path.join(folder, name), 'utf8')).not.toMatch(/\bmissed\b/i);
    }
  });
});

describe('the correction', () => {
  const shown = card() as unknown as ReviewCard;

  it('is nothing until something was changed', () => {
    expect(correctionOf(draftOf(shown))).toBeNull();
  });

  it('sends only the changed type, without the facts', () => {
    expect(correctionOf({ ...draftOf(shown), actionTypeCode: 'US.PAT.OA.FINAL.MAILED' })).toEqual({
      actionTypeCode: 'US.PAT.OA.FINAL.MAILED',
      officeDate: null,
      facts: null,
      knownActionEventIds: null,
    });
  });

  it('sends every fact once one was changed, the unchanged ones with their span', () => {
    const span = { sourceRef: `email:${EMAIL}`, start: 0, length: 7 };
    const two = card({
      facts: [
        { name: 'assetNumber', value: '7654321', valueState: 'shown', grounding: span },
        { name: 'kindCode', value: 'A', valueState: 'shown', grounding: null },
      ],
    }) as unknown as ReviewCard;
    const draft = draftOf(two);
    draft.facts[1] = { ...draft.facts[1], value: 'B' };
    expect(correctionOf(draft)?.facts).toEqual([
      { name: 'assetNumber', value: '7654321', span },
      { name: 'kindCode', value: 'B', span: null },
    ]);
  });

  it.each([
    ['the date', { officeDate: '' }],
    ['the type', { actionTypeCode: ' ' }],
    ['a fact', { facts: [{ name: 'assetNumber', value: '', original: '7654321', grounding: null }] }],
  ])('is nothing while %s is missing, whatever else changed', (_, missing) => {
    const draft = { ...draftOf(shown), actionTypeCode: 'X', officeDate: '2026-12-09', ...missing };
    expect(correctionOf(draft)).toBeNull();
  });
});

describe('the plan', () => {
  const planOf = (plan: unknown, planState = 'shown') => ({
    label: 'preview',
    planHash: 'h',
    releaseId: 'r',
    planState,
    plan,
  });

  it('keeps the Tasks to do and leaves out system actions and Tasks created closed', () => {
    const tasks = plannedTasks(
      planOf({
        intents: [
          { kind: 'CreateTask', eventKind: 'Task', typeCode: 'A', dueDate: '2027-01-01' },
          { kind: 'CreateTask', eventKind: 'Task', typeCode: 'B', closedOutcome: 'Superseded' },
          { kind: 'CreateTask', eventKind: 'SystemAction', typeCode: 'C' },
          { kind: 'CancelTask', eventKind: 'Task', typeCode: 'D' },
        ],
      })
    );
    expect(tasks.map(t => t.typeCode)).toEqual(['A']);
  });

  it.each([null, {}, { intents: 'x' }, 'text', { intents: [null, 3, {}] }])('reads %j as nothing', value => {
    expect(plannedTasks(planOf(value))).toEqual([]);
  });

  it('shows nothing of a withheld plan', () => {
    expect(
      plannedTasks(planOf({ intents: [{ kind: 'CreateTask', eventKind: 'Task', typeCode: 'A' }] }, 'withheld'))
    ).toEqual([]);
  });

  it.each([
    ['a fact', { facts: [{ name: 'kindCode', value: 'B2', valueState: 'redacted', grounding: null }] }],
    ['the plan', { plan: planOf({ intents: [] }, 'redacted') }],
  ])('counts a state it does not know of %s as withheld', (_, parts) => {
    expect(hasWithheld(card(parts) as unknown as ReviewCard)).toBe(true);
  });

  it('counts nothing as withheld where every state is shown, or there is no plan', () => {
    expect(hasWithheld(card() as unknown as ReviewCard)).toBe(false);
    expect(hasWithheld(card({ plan: null }) as unknown as ReviewCard)).toBe(false);
  });

  it('reads the record a source names', () => {
    expect(sourceRecord(`email:${EMAIL}`)).toEqual({ entityName: 'sprk_communication', id: EMAIL });
    expect(sourceRecord(`document:${EMAIL}`)).toEqual({ entityName: 'sprk_document', id: EMAIL });
    expect(sourceRecord('feed:123')).toBeNull();
    expect(sourceRecord(null)).toBeNull();
  });
});

describe('the client of the routes', () => {
  const ONE = `/${CANDIDATE}`;

  it("asks for the preview with the values that are not the card's own", async () => {
    const answer = { canLeaveOut: true, tasks: [], stays: [], laterTasks: [], unavailableFacts: [] };
    const bff = fakeBff({ [`POST ${ONE}/preview`]: [{ body: answer }, { body: answer }, { body: { tasks: [] } }] });
    const service = createReviewQueueService({ fetch: bff.fetch, baseUrl: BFF });
    const ask = { version: 'v7', actionTypeCode: null, officeDate: null, action: 'X 2026-01-01', incomplete: false };
    expect(await service.preview(CANDIDATE, ask)).toEqual({ ok: true, value: answer });
    await service.preview(CANDIDATE, { ...ask, officeDate: '2026-01-02' });
    expect(bff.sent.map(s => s.body)).toEqual([{ version: 'v7' }, { version: 'v7', officeDate: '2026-01-02' }]);
    // An answer of another shape is no preview.
    expect((await service.preview(CANDIDATE, ask)).ok).toBe(false);
  });

  it('sends each decision as one POST', async () => {
    const bff = fakeBff({
      'GET ': { body: { items: [], continuation: null, incomplete: false } },
      [`POST ${ONE}/confirm`]: { body: disposition() },
      [`POST ${ONE}/correct`]: { body: disposition() },
      [`POST ${ONE}/reassign`]: { body: disposition() },
      [`POST ${ONE}/dismiss`]: { body: disposition() },
    });
    const service = createReviewQueueService({ fetch: bff.fetch, baseUrl: `${BFF}/` });
    await service.confirm(CANDIDATE, 'v7', null);
    await service.correct(CANDIDATE, 'v7', {
      actionTypeCode: 'X',
      officeDate: null,
      facts: null,
      knownActionEventIds: null,
    });
    await service.reassign(CANDIDATE, 'v7', ME);
    await service.dismiss(CANDIDATE, 'v7');
    await service.list(NO_FILTERS, ME, null);

    const posts = bff.sent.filter(s => s.method === 'POST');
    expect(posts).toHaveLength(4);
    expect(posts.every(p => (p.body as { version?: string }).version === 'v7')).toBe(true);
    expect(bff.calls('GET', '')[0].query.toString()).toBe('');
    expect(bff.fetch.mock.calls[0][0]).toBe(`${BFF}/api/rules/review-queue/${CANDIDATE}/confirm`);
  });

  it('reads the status, the code and the ids of a refusal, thrown or returned', async () => {
    const thrown = fakeBff({
      [`POST ${ONE}/confirm`]: problem(409, 'rules.candidate.action_exists', { actionEventIds: ['a'] }),
    });
    const service = createReviewQueueService({ fetch: thrown.fetch, baseUrl: BFF });
    const fromThrown = await service.confirm(CANDIDATE, 'v1', null);
    expect(fromThrown).toMatchObject({ ok: false, status: 409, actionEventIds: ['a'] });

    const returned = jest.fn(
      async () =>
        ({
          ok: false,
          status: 404,
          json: async () => ({ reasonCode: 'sdap.access.deny.record_unavailable' }),
        }) as unknown as Response
    );
    const fromReturned = await createReviewQueueService({ fetch: returned, baseUrl: BFF }).card(CANDIDATE);
    expect(fromReturned).toMatchObject({ ok: false, status: 404, code: 'sdap.access.deny.record_unavailable' });
  });

  it.each([
    ['AuthError', 'auth_exhausted', 401],
    ['AuthError', 'not_initialized', null],
    ['TypeError', undefined, null],
  ])('reads a thrown %s (%s) as status %s', async (name, code, status) => {
    const fetch = jest.fn(async () => {
      throw Object.assign(new Error('x'), { name, code });
    });
    const result = await createReviewQueueService({ fetch, baseUrl: BFF }).card(CANDIDATE);
    expect(result).toMatchObject({ ok: false, status });
  });

  it('does not show an answer that is not the shape asked for', async () => {
    const bff = fakeBff({ 'GET ': { body: { items: 'no' } } });
    const result = await createReviewQueueService({ fetch: bff.fetch, baseUrl: BFF }).list(NO_FILTERS, null, null);
    expect(result).toMatchObject({ ok: false, status: null });
  });

  it.each([
    ['officeAnswerWaiting', null, true],
    ['officeAnswerWaiting', undefined, false],
    ['closeNotFinished', null, true],
    ['closeNotFinished', undefined, false],
    ['choiceNotUsed', CANDIDATE, true],
    ['choiceNotUsed', null, false],
    ['deleted', CANDIDATE, true],
    ['deleted', null, false],
    ['newKind', null, false],
  ])('takes a case of the kind %s with the candidate %s: %s', async (kind, candidateId, isTaken) => {
    const body = {
      cases: [{ candidateId, kind, reason: null, rightId: CANDIDATE }],
      continuation: null,
      notAllShown: false,
    };
    const bff = fakeBff({ 'GET /attention': { body } });
    const result = await createReviewQueueService({ fetch: bff.fetch, baseUrl: BFF }).attention(null);
    expect(result.ok).toBe(isTaken);
  });
});

describe('names', () => {
  it('reads a name once and asks again after it could not be read', async () => {
    const webApi = fakeWebApi();
    webApi.retrieveRecord.mockRejectedValueOnce(new Error('no'));
    const names = createReviewNames(webApi);
    expect(await names.user(ME)).toBeNull();
    expect(await names.user(ME)).toBe('Robin Reader');
    expect(await names.user(ME)).toBe('Robin Reader');
    expect(webApi.retrieveRecord).toHaveBeenCalledTimes(2);
  });

  it('answers null without Xrm, and for a value that is not an id', async () => {
    expect(await createReviewNames(undefined).right(ME)).toBeNull();
    const webApi = fakeWebApi();
    expect(await createReviewNames(webApi).right("x' or 1")).toBeNull();
    expect(webApi.retrieveRecord).not.toHaveBeenCalled();
  });
});

describe('the day of a source', () => {
  const day = '2026-12-10';

  it.each([
    [['Request'], 'Filed in Spaarke on 2026-12-10'],
    [['Email'], 'Received 2026-12-10'],
    [['Email', 'Request'], 'Received 2026-12-10'],
    [[], 'Received 2026-12-10'],
  ])('reads for the channels %j as "%s"', (channels, text) => {
    expect(receivedText({ channels, receivedOn: day })).toBe(text);
  });

  it('is nothing without a day', () => {
    expect(receivedText({ channels: ['Request'], receivedOn: null })).toBeNull();
  });

  it.each([
    ['Request', day, 'Request filed in Spaarke on 2026-12-10'],
    ['Request', null, 'Request'],
    ['Email', day, 'Email received 2026-12-10'],
  ])('reads for evidence in a source of the channel %s on %s as "%s"', (channel, receivedOn, text) => {
    expect(sourceLabel('ref', [{ channel, signalRef: 'ref', receivedOn }])).toBe(text);
  });
});
