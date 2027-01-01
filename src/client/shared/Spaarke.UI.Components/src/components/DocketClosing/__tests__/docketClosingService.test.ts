/**
 * docketClosingService (spaarke-rules-engine-r1 task 602, FR-19): the wire contract of the closure routes and the plain sentence for
 * every documented error code.
 *
 * Pinned:
 *  - each call posts the contract's body to the contract's route (task 409);
 *  - every documented errorCode of the closure routes (read from the server's `ClosureCodes`, a source scan so a new server code fails here)
 *    and every filter reason code has its own plain sentence, and the server's `detail` is shown only for
 *    `right_link_mismatch`, which the server words per case (task 405ag);
 *  - a failure arrives both ways: a thrown ApiError / AuthError and a returned non-2xx Response; a network fault is its own sentence;
 *  - a 200 that is not the contract's shape is never a success;
 *  - "Missed" is never user wording;
 *  - Tasks left out at a close (task 408b-2): the request names them only when there are some; the preview is accepted only in its shape; no
 *    reason is logged; which failures say that the Task is closed;
 *  - a held renewal item (task 405n): the version is sent only when given; the members of a 409 are kept only in their expected shape; every
 *    `RenewalItemCodes` code has its own sentence, and a confirmation's note has wording of its own.
 */

import * as fs from 'fs';
import * as path from 'path';
import {
  bulkItemState,
  createDocketClosingService,
  messageForBulkItem,
  messageForConfirmNote,
  messageForFailure,
  outcomeLabel,
  closeNotes,
  closePreviewFailure,
  readsTasksAgain,
  saysTaskIsClosed,
} from '../docketClosingService';
import type { DocketBulkItemResult, DocketFailure } from '../docketClosingService';
import { preview } from '../../DocketTaskChoice/__tests__/taskChoiceKit';

const BASE = 'https://bff.example.test/';
const TASK = '10000000-0000-4000-8000-000000000001';
const RIGHT = '20000000-0000-4000-8000-000000000001';

const json = (status: number, body: unknown): Response =>
  ({ ok: status >= 200 && status < 300, status, json: async () => body }) as unknown as Response;

const thrown = (name: string, extra: Record<string, unknown>): Error =>
  Object.assign(new Error('boom'), { name }, extra);

describe('docketClosingService wire contract', () => {
  it('close posts { outcome, rightId } to /api/rules/tasks/{id}/close (and the date only when given)', async () => {
    const fetchFn = jest.fn().mockResolvedValue(
      json(200, {
        taskId: TASK,
        outcome: 'Completed',
        status: 'Completed',
        siblingsClosed: 0,
        siblingsAwaitingConfirmation: 0,
        completion: 'Enqueued',
        repeated: false,
      })
    );
    const service = createDocketClosingService({ fetch: fetchFn, baseUrl: BASE });
    const answer = await service.close({ taskId: TASK, outcome: 'Completed', rightId: RIGHT });
    expect(answer.ok).toBe(true);
    const [url, init] = fetchFn.mock.calls[0];
    expect(url).toBe(`https://bff.example.test/api/rules/tasks/${TASK}/close`);
    expect(init.method).toBe('POST');
    expect(JSON.parse(init.body)).toEqual({ outcome: 'Completed', rightId: RIGHT });

    await service.close({ taskId: TASK, outcome: 'Waived', rightId: RIGHT, completedDate: '2026-12-10' });
    expect(JSON.parse(fetchFn.mock.calls[1][1].body)).toEqual({
      outcome: 'Waived',
      rightId: RIGHT,
      completedDate: '2026-12-10',
    });
  });

  it('close names the Tasks to leave out only when there are some', async () => {
    const fetchFn = jest.fn().mockResolvedValue(json(200, {}));
    const service = createDocketClosingService({ fetch: fetchFn, baseUrl: BASE });
    const close = { taskId: TASK, outcome: 'Completed', rightId: RIGHT };
    const leaveOut = [{ taskId: 'a', dueDate: '2099-03-01', reason: 'Settled' }];
    await service.close({ ...close, leaveOut });
    await service.close({ ...close, leaveOut: [] });
    expect(fetchFn.mock.calls.map(([, init]) => JSON.parse(init.body))).toEqual([
      { outcome: 'Completed', rightId: RIGHT, leaveOut },
      { outcome: 'Completed', rightId: RIGHT },
    ]);
  });

  it('previewClose posts the outcome, the right and the date to the preview of that close', async () => {
    const plan = preview();
    const fetchFn = jest.fn().mockResolvedValue(json(200, plan));
    const service = createDocketClosingService({ fetch: fetchFn, baseUrl: BASE });
    const ask = { taskId: TASK, outcome: 'Completed', rightId: RIGHT };
    expect(await service.previewClose(ask)).toEqual({ ok: true, value: plan });
    await service.previewClose({ ...ask, completedDate: '2026-12-10' });
    expect(fetchFn.mock.calls.map(([url]) => url)).toEqual(
      Array(2).fill(`https://bff.example.test/api/rules/tasks/${TASK}/close/preview`)
    );
    expect(fetchFn.mock.calls.map(([, init]) => JSON.parse(init.body))).toEqual([
      { outcome: 'Completed', rightId: RIGHT },
      { outcome: 'Completed', rightId: RIGHT, completedDate: '2026-12-10' },
    ]);
  });

  it('closeBulk posts { items } to /api/rules/tasks/close-bulk', async () => {
    const fetchFn = jest.fn().mockResolvedValue(json(200, { items: [], succeeded: 0, failed: 0 }));
    const service = createDocketClosingService({ fetch: fetchFn, baseUrl: 'https://bff.example.test' });
    const items = [{ taskId: TASK, outcome: 'Completed', rightId: RIGHT }];
    expect((await service.closeBulk(items)).ok).toBe(true);
    expect(fetchFn.mock.calls[0][0]).toBe('https://bff.example.test/api/rules/tasks/close-bulk');
    expect(JSON.parse(fetchFn.mock.calls[0][1].body)).toEqual({ items });
  });

  it('confirm posts { rightId } to /api/rules/tasks/{id}/confirm', async () => {
    const fetchFn = jest
      .fn()
      .mockResolvedValue(json(200, { taskId: TASK, confirmationState: 'Confirmed', repeated: false }));
    const service = createDocketClosingService({ fetch: fetchFn, baseUrl: BASE });
    const answer = await service.confirm({ itemId: TASK, rightId: RIGHT });
    expect(answer).toEqual({ ok: true, value: { taskId: TASK, confirmationState: 'Confirmed', repeated: false } });
    expect(fetchFn.mock.calls[0][0]).toBe(`https://bff.example.test/api/rules/tasks/${TASK}/confirm`);
    expect(JSON.parse(fetchFn.mock.calls[0][1].body)).toEqual({ rightId: RIGHT });
  });

  it('confirm sends the version only when given, and hands the note back', async () => {
    const value = { taskId: TASK, confirmationState: 'Confirmed', repeated: false, note: 'rules.renewal.unavailable' };
    const fetchFn = jest.fn().mockResolvedValue(json(200, value));
    const service = createDocketClosingService({ fetch: fetchFn, baseUrl: BASE });
    expect(await service.confirm({ itemId: TASK, rightId: RIGHT, version: '4815162342' })).toEqual({
      ok: true,
      value,
    });
    expect(JSON.parse(fetchFn.mock.calls[0][1].body)).toEqual({ rightId: RIGHT, version: '4815162342' });
    await service.confirm({ itemId: TASK, rightId: RIGHT, version: undefined });
    expect(Object.keys(JSON.parse(fetchFn.mock.calls[1][1].body))).toEqual(['rightId']);
  });
});

describe('docketClosingService: the members of a held renewal item refusal', () => {
  beforeEach(() => jest.spyOn(console, 'warn').mockImplementation(() => undefined));
  afterEach(() => jest.restoreAllMocks());

  const MEMBERS = ['currentVersion', 'dueDate', 'finalDueDate', 'baseDate', 'periodTaskId', 'periodTaskName'];
  const ALL = {
    currentVersion: '90210',
    dueDate: '2027-03-01',
    finalDueDate: '2027-09-01',
    baseDate: '2026-09-01',
    periodTaskId: TASK,
    periodTaskName: 'Pay the renewal fee',
  };

  const answerTo = async (fetchFn: jest.Mock) => {
    const answer = await createDocketClosingService({ fetch: fetchFn, baseUrl: BASE }).confirm({
      itemId: TASK,
      rightId: RIGHT,
      version: '1',
    });
    if (answer.ok) throw new Error('expected a failure');
    return answer;
  };
  const membersOf = async (status: number, code: string, extensions: Record<string, unknown>) => {
    const answer = await answerTo(jest.fn().mockResolvedValue(json(status, { errorCode: code, ...extensions })));
    return Object.fromEntries(Object.entries(answer).filter(([name]) => MEMBERS.includes(name)));
  };
  const UPDATED = 'rules.renewal.item_updated';
  const UPDATED_MEMBERS = {
    currentVersion: '90210',
    dueDate: '2027-03-01',
    finalDueDate: '2027-09-01',
    baseDate: '2026-09-01',
  };

  it('item_updated carries the current version and the dates, from a returned response or a thrown error', async () => {
    expect(await membersOf(409, UPDATED, ALL)).toEqual(UPDATED_MEMBERS);
    const fetchFn = jest
      .fn()
      .mockRejectedValue(thrown('ApiError', { status: 409, problemDetails: { errorCode: UPDATED, ...ALL } }));
    expect(await answerTo(fetchFn)).toMatchObject(UPDATED_MEMBERS);
  });

  it('item_updated leaves out what did not come', async () => {
    expect(await membersOf(409, UPDATED, {})).toEqual({});
    expect(await membersOf(409, UPDATED, { currentVersion: '7', dueDate: '2027-03-01' })).toEqual({
      currentVersion: '7',
      dueDate: '2027-03-01',
    });
  });

  it.each([
    ['a number', 90210],
    ['text that is not digits', '90210a'],
    ['an empty string', ''],
    ['null', null],
    ['an object', { value: '1' }],
  ])('a current version that is %s is left out', async (_what, currentVersion) => {
    expect(await membersOf(409, UPDATED, { currentVersion })).toEqual({});
  });

  it.each([
    ['a number', 20270301],
    ['a date with a time', '2027-03-01T00:00:00Z'],
    ['another format', '03/01/2027'],
    ['not a day of the calendar', '2027-02-30'],
    ['other text', 'soon'],
    ['null', null],
    ['a list', ['2027-03-01']],
  ])('a date that is %s is left out', async (_what, date) => {
    expect(await membersOf(409, UPDATED, { dueDate: date, finalDueDate: date, baseDate: date })).toEqual({});
  });

  it.each(['rules.renewal.period_task_exists', 'rules.renewal.period_task_unproven'])(
    '%s carries the Task when it came, and only in its expected shape',
    async code => {
      expect(await membersOf(409, code, ALL)).toEqual({ periodTaskId: TASK, periodTaskName: 'Pay the renewal fee' });
      expect(await membersOf(409, code, {})).toEqual({});
      expect(await membersOf(409, code, { periodTaskId: 12, periodTaskName: { name: 'x' } })).toEqual({});
      expect(await membersOf(409, code, { periodTaskId: '', periodTaskName: null })).toEqual({});
    }
  );

  it('no members are read from another status or another code', async () => {
    expect(await membersOf(422, UPDATED, ALL)).toEqual({});
    expect(await membersOf(409, 'rules.closure.row_changed', ALL)).toEqual({});
  });
});

describe('docketClosingService failures', () => {
  beforeEach(() => jest.spyOn(console, 'warn').mockImplementation(() => undefined));
  afterEach(() => jest.restoreAllMocks());

  const failureOf = async (fetchFn: jest.Mock) => {
    const answer = await createDocketClosingService({ fetch: fetchFn, baseUrl: BASE }).close({
      taskId: TASK,
      outcome: 'Completed',
      rightId: RIGHT,
    });
    if (answer.ok) throw new Error('expected a failure');
    return answer;
  };

  it('a returned non-2xx response reads its errorCode and shows the fixed sentence, not the server detail', async () => {
    const answer = await failureOf(
      jest
        .fn()
        .mockResolvedValue(
          json(409, { errorCode: 'rules.closure.already_closed', detail: 'Task Contoso Ltd patent 123 is closed' })
        )
    );
    expect(answer).toMatchObject({
      ok: false,
      status: 409,
      errorCode: 'rules.closure.already_closed',
      message: 'This Task is already closed with another outcome.',
    });
    expect(JSON.stringify(answer)).not.toContain('Contoso');
  });

  it('a thrown ApiError is read the same way (status and problem details)', async () => {
    const answer = await failureOf(
      jest.fn().mockRejectedValue(
        thrown('ApiError', {
          status: 403,
          problemDetails: { reasonCode: 'sdap.access.deny.insufficient_rights', detail: 'secret' },
        })
      )
    );
    expect(answer.status).toBe(403);
    expect(answer.message).toBe("You can see this item but you don't have permission to change it.");
    expect(JSON.stringify(answer)).not.toContain('secret');
  });

  it('an exhausted sign-in is its own sentence; a network fault is another', async () => {
    expect((await failureOf(jest.fn().mockRejectedValue(thrown('AuthError', { code: 'no_token' })))).message).toBe(
      'Your sign-in has expired. Sign in again and retry.'
    );
    const network = await failureOf(jest.fn().mockRejectedValue(new TypeError('Failed to fetch')));
    expect(network.status).toBeNull();
    expect(network.message).toBe('The server could not be reached. Check your connection and try again.');
  });

  it("a 200 that is not the contract's shape is a failure, never a success", async () => {
    expect((await failureOf(jest.fn().mockResolvedValue(json(200, { unexpected: true })))).ok).toBe(false);
    const bulk = await createDocketClosingService({
      fetch: jest.fn().mockResolvedValue(json(200, 'ok')),
      baseUrl: BASE,
    }).closeBulk([]);
    expect(bulk.ok).toBe(false);
  });

  it('an answer that is not a preview is no preview', async () => {
    const answer = await createDocketClosingService({
      fetch: jest.fn().mockResolvedValue(json(200, { canLeaveOut: true, tasks: 'none' })),
      baseUrl: BASE,
    }).previewClose({ taskId: TASK, outcome: 'Completed', rightId: RIGHT });
    expect(answer.ok).toBe(false);
  });

  it('no reason for a Task left out is in a log line or in an address', async () => {
    const logs = (['log', 'info', 'warn', 'error', 'debug'] as const).map(level =>
      jest.spyOn(console, level).mockImplementation(() => undefined)
    );
    const fetchFn = jest
      .fn()
      .mockResolvedValueOnce(json(422, { errorCode: 'rules.closure.leave_out_too_large' }))
      .mockRejectedValueOnce(new TypeError('Failed to fetch'));
    const service = createDocketClosingService({ fetch: fetchFn, baseUrl: BASE });
    const leaveOut = [{ taskId: 'a', dueDate: '2099-03-01', reason: 'Words-of-a-person' }];
    for (let call = 0; call < 2; call += 1)
      await service.close({ taskId: TASK, outcome: 'Completed', rightId: RIGHT, leaveOut });
    expect(fetchFn.mock.calls[0][1].body).toContain('Words-of-a-person');
    expect(logs[2]).toHaveBeenCalledTimes(2);
    for (const log of logs) expect(JSON.stringify(log.mock.calls)).not.toContain('Words-of-a-person');
    for (const [url] of fetchFn.mock.calls) expect(url).not.toContain('Words-of-a-person');
  });

  it("a body that is not JSON still gives the status's sentence", async () => {
    const response = {
      ok: false,
      status: 503,
      json: async () => {
        throw new SyntaxError('not json');
      },
    } as unknown as Response;
    expect((await failureOf(jest.fn().mockResolvedValue(response))).message).toBe(
      'The server could not finish this right now. Try again.'
    );
  });
});

describe('docketClosingService: a code the server words per case', () => {
  beforeEach(() => jest.spyOn(console, 'warn').mockImplementation(() => undefined));
  afterEach(() => jest.restoreAllMocks());

  const MISMATCH = 'rules.closure.right_link_mismatch';
  const GENERAL =
    "This item and the Action it came from don't agree on what they are about, so nothing was changed. Ask an administrator to check them.";
  const MOVED =
    'The Action this Task was made from is about another right right now. Move the Action back, and record a new Action on the right it belongs to.';
  const NO_RIGHT =
    'This Action has no right any more. Its Tasks were left as they are. Check whether they are still needed.';

  const service = (fetchFn: jest.Mock) => createDocketClosingService({ fetch: fetchFn, baseUrl: BASE });
  const returned = (body: unknown) => jest.fn().mockResolvedValue(json(422, body));
  const thrownWith = (body: Record<string, unknown>) =>
    jest.fn().mockRejectedValue(thrown('ApiError', { status: 422, problemDetails: body }));
  const close = (fetchFn: jest.Mock) => service(fetchFn).close({ taskId: TASK, outcome: 'Completed', rightId: RIGHT });
  const confirm = (fetchFn: jest.Mock) => service(fetchFn).confirm({ itemId: TASK, rightId: RIGHT });

  it.each([MOVED, NO_RIGHT])('a close and a confirmation show the sentence the server sent: %s', async detail => {
    const body = { errorCode: MISMATCH, detail };
    for (const answer of [
      await close(returned(body)),
      await close(thrownWith(body)),
      await confirm(returned(body)),
      await confirm(thrownWith(body)),
    ]) {
      expect(answer).toMatchObject({ ok: false, status: 422, errorCode: MISMATCH, message: detail });
    }
  });

  it.each([
    ['no detail', {}],
    ['an empty detail', { detail: '' }],
    ['a blank detail', { detail: '   ' }],
    ['a detail that is not text', { detail: { text: 'x' } }],
  ])('with %s the general sentence is shown', async (_what, extra) => {
    const body = { errorCode: MISMATCH, ...extra };
    for (const answer of [await close(returned(body)), await close(thrownWith(body))]) {
      expect(answer).toMatchObject({ errorCode: MISMATCH, message: GENERAL });
    }
  });

  it.each([
    'rules.closure.stamp_mismatch',
    'rules.closure.source_action_unproven',
    'rules.renewal.period_task_unproven',
  ])('%s shows its own sentence, never the server detail', async code => {
    const answer = await close(returned({ errorCode: code, detail: MOVED }));
    expect(answer).toMatchObject({ message: messageForFailure(422, code, null) });
    expect(JSON.stringify(answer)).not.toContain(MOVED);
  });

  it('a bulk row carries no sentence, so it shows the general one', () => {
    expect(messageForBulkItem({ taskId: TASK, result: 'failed', status: 422, errorCode: MISMATCH })).toBe(GENERAL);
  });
});

describe('docketClosingService: a close whose recorded Action a person deleted', () => {
  beforeEach(() => jest.spyOn(console, 'warn').mockImplementation(() => undefined));
  afterEach(() => jest.restoreAllMocks());

  const REFUSED = 'rules.closure.completion_refused';
  const DELETED = 'rules.completion.deleted_by_person';
  const SENTENCE =
    "The Task is closed. The Action that recorded its outcome was deleted by a person, so no next steps start from it. Closing it again won't help; create the Tasks that are still needed by hand.";
  const GENERAL =
    "The Task was closed, but its next steps can't be started from it. Closing it again won't help; check the Action it came from.";
  const close = (fetchFn: jest.Mock) =>
    createDocketClosingService({ fetch: fetchFn, baseUrl: BASE }).close({
      taskId: TASK,
      outcome: 'Completed',
      rightId: RIGHT,
    });

  it('a single close, returned or thrown, says that a person deleted it, that closing again does not help and what to do', async () => {
    const body = { errorCode: REFUSED, reasonCode: DELETED, detail: 'server text' };
    for (const answer of [
      await close(jest.fn().mockResolvedValue(json(422, body))),
      await close(jest.fn().mockRejectedValue(thrown('ApiError', { status: 422, problemDetails: body }))),
    ]) {
      expect(answer).toMatchObject({ ok: false, status: 422, errorCode: REFUSED, message: SENTENCE });
    }
    expect(SENTENCE).not.toMatch(/missed/i);
  });

  it('a bulk row with that reason says the same, and is closed, not finished, with no retry', async () => {
    const answer = await createDocketClosingService({
      fetch: jest.fn().mockResolvedValue(
        json(200, {
          items: [
            { taskId: TASK, result: 'failed', status: 422, errorCode: REFUSED, reasonCode: DELETED, close: null },
          ],
          succeeded: 0,
          failed: 1,
        })
      ),
      baseUrl: BASE,
    }).closeBulk([{ taskId: TASK, outcome: 'Completed', rightId: RIGHT }]);
    if (!answer.ok) throw new Error('expected an answer per item');
    const [item] = answer.value.items;
    expect(messageForBulkItem(item)).toBe(SENTENCE);
    expect(bulkItemState(item)).toEqual({ state: 'unfinished', retry: false });
  });

  it.each([null, 'rules.completion.stamp_mismatch'])('with the reason %s the sentence of the code stays', reason => {
    expect(messageForFailure(422, REFUSED, reason)).toBe(GENERAL);
    expect(
      messageForBulkItem({ taskId: TASK, result: 'failed', status: 422, errorCode: REFUSED, reasonCode: reason })
    ).toBe(GENERAL);
  });

  it('the reason alone changes no other code', () => {
    expect(messageForFailure(422, 'rules.closure.stamp_mismatch', DELETED)).toBe(
      messageForFailure(422, 'rules.closure.stamp_mismatch', null)
    );
  });
});

describe('documented codes', () => {
  const closuresDir = path.resolve(__dirname, '../../../../../../../server/api/Sprk.Bff.Api/Services/Rules/Closures');
  const serverFile = path.join(closuresDir, 'ClosureModels.cs');
  const hasServerSource = fs.existsSync(serverFile);

  // The codes the closure routes can answer with in an errorCode (the server's own list), plus the close catalog's two and the
  // filters' reason codes. A code with no sentence falls to the status's generic one; the test pins that none does.
  const closureCodes = [
    'invalid_request',
    'invalid_outcome',
    'future_completion',
    'completion_before_task',
    'completed_date_mismatch',
    'completed_date_required',
    'bulk_over_cap',
    'decision_member',
    'needs_confirm',
    'unavailable',
    'completion_not_enqueued',
    'already_closed',
    'sibling_not_writable',
    'not_engine_task',
    'no_source_action',
    'no_task_type',
    'release_unavailable',
    'member_unknown',
    'block_mismatch',
    'row_changed',
    'write_refused',
    'not_configured',
    'not_found',
    'stamp_mismatch',
    'block_plan_untrusted',
    'not_pending',
    'not_confirmable',
    'plan_not_stored',
    'plan_untrusted',
    'intent_not_in_plan',
    'synthetic_facts',
    'fact_source_unknown',
    'source_action_not_writable',
    'completion_refused',
    'renewal_decision_required',
    'renewal_state_unavailable',
    'renewal_missing',
    'renewal_untrusted',
    'renewal_already_paid',
    'renewal_ended',
    'renewal_not_recorded',
    'renewal_refused',
    'record_mismatch',
    'record_missing',
    'record_untrusted',
    'closed_task_reopened',
    'closed_without_renewal_record',
    'source_action_deleted',
    'finish_changed',
    'close_unconfirmed',
    'right_link_mismatch',
    'right_unavailable',
    'source_action_unproven',
    'closed_by_mistake',
    'renewal_mistake_stated',
    'leave_out_not_available',
    'leave_out_not_accepted',
    'right_not_writable',
    'leave_out_invalid',
    'leave_out_duplicate',
    'leave_out_not_as_planned',
    'leave_out_reason_needed',
    'leave_out_too_large',
    'leave_out_owner_not_decided',
    'leave_out_too_late',
    'leave_out_already_closed',
    'leave_out_unavailable',
  ].map(code => `rules.closure.${code}`);
  const others = ['rules.close.outcome_not_in_catalog', 'rules.close.task_type_not_in_catalog'];
  const reasons = [
    'sdap.access.deny.insufficient_rights',
    'sdap.access.deny.internal_callers_only',
    'sdap.access.error.system_failure',
  ];

  const renewalCodes = [
    'version_required',
    'item_updated',
    'item_out_of_date',
    'period_task_exists',
    'period_task_unproven',
    'unavailable',
    'held_item_not_needed',
    'held_item_not_planned',
    'outcome_cannot_tell',
    'source_action_deleted',
  ].map(code => `rules.renewal.${code}`);

  // Status 500 has no sentence of its own, so a code that is registered answers differently from the catch-all.
  const catchAll = messageForFailure(500, null, null);

  it.each([...closureCodes, ...others, ...renewalCodes])('%s has its own plain sentence', code => {
    const message = messageForFailure(500, code, null);
    expect(message).not.toBe(catchAll);
    expect(message).not.toMatch(/rules\.|errorCode|_/);
  });

  it.each(reasons)('%s has its own plain sentence', reason => {
    expect(messageForFailure(500, null, reason)).not.toBe(catchAll);
  });

  it('every ClosureCodes member the server defines is covered here (a new server code fails this test until it gets a sentence)', () => {
    if (!hasServerSource) return; // a consumer build without the server tree
    const source = fs.readFileSync(serverFile, 'utf8');
    const defined = [...source.matchAll(/internal const string \w+ = "(rules\.closure\.[a-z_]+)"/g)].map(m => m[1]);
    expect(defined.length).toBeGreaterThan(20);
    // Codes that only ride a 200's siblingsNotClosedCode are worded in `closeNotes`, not as an error sentence.
    const notErrors = [
      'rules.closure.block_plan_unavailable',
      'rules.closure.sibling_not_found',
      'rules.closure.sibling_not_in_plan',
      'rules.closure.sibling_right_mismatch',
    ];
    const missing = defined.filter(code => !notErrors.includes(code) && !closureCodes.includes(code));
    expect(missing).toEqual([]);
  });

  it('every RenewalItemCodes code the server defines is covered here', () => {
    if (!hasServerSource) return;
    const source = fs.readFileSync(path.join(closuresDir, '../Evaluation/HeldRenewalItem.cs'), 'utf8');
    const defined = [...source.matchAll(/internal const string \w+ = "(rules\.renewal\.[a-z_]+)"/g)].map(m => m[1]);
    expect([...defined].sort()).toEqual([...renewalCodes].sort());
  });

  it.each([
    ['item_out_of_date', 'OutOfDateText'],
    ['held_item_not_needed', 'ReinstatedText'],
    ['outcome_cannot_tell', 'CannotTellText'],
    ['source_action_deleted', 'SourceActionDeletedText'],
  ])("the refusal %s reads as the server's %s", (code, constant) => {
    if (!hasServerSource) return;
    const source = fs.readFileSync(path.join(closuresDir, '../Evaluation/HeldRenewalItem.cs'), 'utf8');
    const text = new RegExp(`internal const string ${constant} =\\s*"([^"]+)"`).exec(source)?.[1];
    expect(text).toBeTruthy();
    expect(messageForFailure(409, `rules.renewal.${code}`, null)).toBe(text);
  });

  it("a confirmation's note says it was confirmed and to check the dates, never that nothing was written", () => {
    expect(messageForConfirmNote('rules.renewal.item_out_of_date')).toBe(
      'This item was confirmed, but what it was planned from has changed. Check its dates.'
    );
    expect(messageForConfirmNote('rules.renewal.unavailable')).toBe(
      'This item was confirmed, but whether what it was planned from has changed could not be checked. Check its dates.'
    );
  });

  it.each([undefined, null, '', 'rules.renewal.something_new', 'toString', 7])('no note sentence for %p', note => {
    expect(messageForConfirmNote(note)).toBeNull();
  });

  it.each([
    'renewal_not_recorded',
    'renewal_refused',
    'record_mismatch',
    'record_missing',
    'closed_without_renewal_record',
  ])('%s says the Task is closed and its payment is not recorded', code => {
    const message = messageForFailure(500, `rules.closure.${code}`, null);
    expect(message).toMatch(/Task (was|is) (already )?(closed|completed)/);
    expect(message).toMatch(/isn't recorded|wasn't recorded/);
  });

  it.each(['renewal_missing', 'renewal_untrusted'])(
    '%s says nothing was closed and the renewal record needs correcting',
    code => {
      const message = messageForFailure(409, `rules.closure.${code}`, null);
      expect(message).toMatch(/nothing was closed/);
      expect(message).toMatch(/needs correcting before this can be recorded as paid/);
    }
  );

  it('an Action whose own source cannot be proven says what is known and what to do, never that rights disagree', () => {
    const message = messageForFailure(422, 'rules.closure.source_action_unproven', null);
    expect(message).toBe(
      "The Action this item was raised by no longer names the Action it came from and couldn't be verified, so nothing was changed. Ask an administrator to check that Action."
    );
    expect(message).not.toMatch(/agree|deleted/);
  });

  it('an item that could not be verified says what to do next', () => {
    expect(messageForFailure(422, 'rules.closure.stamp_mismatch', 'rules.exec.seal_refused')).toBe(
      "This item couldn't be verified against the record it came from, so it can't be changed here. Ask an administrator to check it."
    );
  });

  it('422 rules.closure.no_source_action says to record the Action again, and advises no delete', () => {
    expect(messageForFailure(422, 'rules.closure.no_source_action', null)).toBe(
      "This item doesn't name the Action it came from, so it can't be closed or confirmed here. If its date still matters, record the Action again."
    );
  });

  it('a period with something unverified beside it says to ask an administrator', () => {
    expect(messageForFailure(409, 'rules.renewal.period_task_unproven', null)).toBe(
      'This renewal period has another item or Task whose rules marking could not be verified, so nothing was written. Ask an administrator to check it.'
    );
  });

  it('a period that ended without a payment, and a missing date, each say what the person can do', () => {
    expect(messageForFailure(409, 'rules.closure.renewal_ended', null)).toMatch(
      /nothing was closed.*another outcome, or ask an administrator/
    );
    expect(messageForFailure(400, 'rules.closure.completed_date_required', null)).toMatch(/Enter the completion date/);
  });

  const NO_LEAVE_OUT = "You can't leave out Tasks when closing this Task. Nothing was closed.";
  const INCOMPLETE = 'This request is incomplete. Reload the page and try again.';
  it.each([
    ['leave_out_not_available', NO_LEAVE_OUT],
    ['leave_out_not_accepted', NO_LEAVE_OUT],
    ['right_not_writable', NO_LEAVE_OUT],
    ['leave_out_owner_not_decided', NO_LEAVE_OUT],
    ['leave_out_too_late', 'The next Tasks were already created. Nothing was changed.'],
    ['leave_out_not_as_planned', 'The Tasks changed since you opened this. Nothing was closed. Check them again.'],
    ['leave_out_unavailable', "The Tasks can't be shown now. Nothing was closed. Try again."],
    ['leave_out_reason_needed', 'Give a reason. This Task has a legal deadline.'],
    ['leave_out_already_closed', 'This Task was already closed, so this selection changed nothing.'],
    ['leave_out_invalid', INCOMPLETE],
    ['leave_out_duplicate', INCOMPLETE],
    ['invalid_request', INCOMPLETE],
    ['leave_out_too_large', 'This is too long to store. Shorten the values.'],
  ])('%s reads: %s', (code, sentence) => {
    expect(messageForFailure(409, `rules.closure.${code}`, null)).toBe(sentence);
  });

  it('a list for a closed Task reads as the server says it', () => {
    if (!hasServerSource) return;
    const source = fs.readFileSync(path.join(closuresDir, 'ClosureService.LeaveOut.cs'), 'utf8');
    const text = /AlreadyClosedTakesNoListText = "([^"]+)"/.exec(source)?.[1];
    expect(text).toBeTruthy();
    expect(messageForFailure(409, 'rules.closure.leave_out_already_closed', null)).toBe(text);
  });

  const failureWith = (status: number | null, errorCode: string | null): DocketFailure => ({
    ok: false,
    status,
    errorCode,
    message: '',
  });

  it('these failed closes say that the Task is closed, and no other does', () => {
    const says = closureCodes.filter(code => saysTaskIsClosed(failureWith(409, code)));
    expect(says.map(code => code.replace('rules.closure.', '')).sort()).toEqual([
      'closed_without_renewal_record',
      'completed_date_mismatch',
      'completion_not_enqueued',
      'completion_refused',
      'leave_out_already_closed',
      'record_mismatch',
      'record_missing',
      'record_untrusted',
      'renewal_not_recorded',
      'renewal_refused',
    ]);
    // Found after the close with this status only.
    expect(saysTaskIsClosed(failureWith(422, 'rules.closure.renewal_mistake_stated'))).toBe(true);
    for (const status of [null, 500, 503]) expect(saysTaskIsClosed(failureWith(status, null))).toBe(false);
  });

  it.each([
    [400, 'rules.closure.leave_out_not_accepted', 'cannotLeaveOut'],
    [403, 'rules.closure.right_not_writable', 'cannotLeaveOut'],
    [503, 'rules.closure.leave_out_unavailable', 'unavailable'],
    [500, null, 'unavailable'],
    [null, null, 'unavailable'],
    // A 200 that is not a preview.
    [200, null, 'unavailable'],
    [401, null, 'later'],
    [408, null, 'later'],
    [429, null, 'later'],
    [503, 'rules.closure.release_unavailable', 'later'],
    [400, 'rules.closure.completed_date_required', 'date'],
    [400, 'rules.closure.future_completion', 'date'],
    [400, 'rules.closure.completion_before_task', 'date'],
    [409, 'rules.closure.leave_out_too_late', 'other'],
    [503, 'rules.closure.not_configured', 'other'],
    [404, 'rules.closure.not_found', 'other'],
  ])('a preview answered %s %s is %s', (status, code, shown) => {
    expect(closePreviewFailure(failureWith(status, code))).toBe(shown);
  });

  it('three refusals make the Tasks that would come be read again', () => {
    expect(closureCodes.filter(code => readsTasksAgain(failureWith(409, code))).sort()).toEqual([
      'rules.closure.already_closed',
      'rules.closure.leave_out_not_as_planned',
      'rules.closure.leave_out_too_late',
    ]);
  });

  // Each code whose sentence says the Task is closed is shown as closed and not finished, and no other code is. The five codes that are already
  // closed or not confirmed are pinned below.
  const ownState = [
    'completed_date_mismatch',
    'already_closed',
    'leave_out_already_closed',
    'close_unconfirmed',
    'finish_changed',
  ].map(c => `rules.closure.${c}`);
  it.each(closureCodes.filter(code => !ownState.includes(code)))(
    '%s: a bulk row says "closed, not finished" exactly when its sentence says the Task is, or may be, closed',
    code => {
      const item: DocketBulkItemResult = { taskId: 't', result: 'failed', status: 409, errorCode: code };
      const saysClosed =
        /^The Task (was|is already) (closed|completed)|^This Task was closed without|^The record of this Task's close/.test(
          messageForBulkItem(item)
        );
      expect(bulkItemState(item).state).toBe(saysClosed ? 'unfinished' : 'notClosed');
    }
  );

  it.each([
    [
      'completed_date_mismatch',
      'This Task is already closed, with another completion date. This attempt changed nothing.',
    ],
    ['already_closed', 'This Task is already closed with another outcome.'],
    ['leave_out_already_closed', 'This Task was already closed, so this selection changed nothing.'],
  ])('%s: the Task was closed before another way: it is already closed, and there is no retry', (code, sentence) => {
    const item: DocketBulkItemResult = {
      taskId: 't',
      result: 'failed',
      status: 409,
      errorCode: `rules.closure.${code}`,
    };
    expect(messageForBulkItem(item)).toBe(sentence);
    expect(bulkItemState(item)).toEqual({ state: 'alreadyClosed', retry: false });
  });

  it.each([
    ['close_unconfirmed', "We couldn't confirm that the task was closed. Try again; it won't be closed twice."],
    [
      'finish_changed',
      "The Task may be closed, but its next steps aren't confirmed. Close it again with the same outcome to retry.",
    ],
  ])(
    '%s: the Task may be closed: not confirmed, never said to be closed or not closed, with a retry',
    (code, sentence) => {
      const item: DocketBulkItemResult = {
        taskId: 't',
        result: 'failed',
        status: 503,
        errorCode: `rules.closure.${code}`,
      };
      expect(messageForBulkItem(item)).toBe(sentence);
      expect(bulkItemState(item)).toEqual({ state: 'unconfirmed', retry: true });
    }
  );

  it('a period stated as closed by mistake: 409 closed nothing, 422 was found after the close; neither is retried', () => {
    const code = 'rules.closure.renewal_mistake_stated';
    const row = (status: number): DocketBulkItemResult => ({ taskId: 't', result: 'failed', status, errorCode: code });
    expect(messageForFailure(409, code, null)).toMatch(/Nothing was closed\.$/);
    expect(bulkItemState(row(409))).toEqual({ state: 'notClosed', retry: false });
    for (const sentence of [messageForFailure(422, code, null), messageForBulkItem(row(422))]) {
      expect(sentence).toMatch(/^The Task was closed\..*Record the true outcome on the renewal\.$/);
      expect(sentence).not.toMatch(/Nothing was closed/);
    }
    expect(bulkItemState(row(422))).toEqual({ state: 'unfinished', retry: false });
  });

  it('only the four codes whose sentence offers a retry can be retried', () => {
    const retried = closureCodes.filter(
      code => bulkItemState({ taskId: 't', result: 'failed', status: 503, errorCode: code }).retry
    );
    expect(retried).toEqual([
      'rules.closure.completion_not_enqueued',
      'rules.closure.renewal_not_recorded',
      'rules.closure.finish_changed',
      'rules.closure.close_unconfirmed',
    ]);
    for (const code of retried)
      expect(messageForFailure(503, code, null)).toMatch(
        /Close it again .* to retry|Try again; it won't be closed twice/
      );
  });

  it('a change before the write is a plain refusal, and one after it says the Task may be closed', () => {
    expect(messageForFailure(409, 'rules.closure.row_changed', null)).toBe(
      'This item changed while you were working on it. Reload it and try again.'
    );
    expect(messageForFailure(409, 'rules.closure.finish_changed', null)).toBe(
      "The Task may be closed, but its next steps aren't confirmed. Close it again with the same outcome to retry."
    );
  });

  it('a Task that no longer names its Action says so, that it cannot be closed any more, and who can delete it', () => {
    expect(messageForFailure(422, 'rules.closure.source_action_deleted', null)).toBe(
      "This task no longer names the Action it came from (deleted or removed). It can't be closed any more; someone who may delete records can delete it."
    );
  });

  it('a paid period says so, and that the Task can only be closed as Completed', () => {
    expect(messageForFailure(409, 'rules.closure.renewal_already_paid', null)).toBe(
      'The fee for this period is already recorded as paid, so this Task can only be closed as Completed.'
    );
  });

  it('a Task closed without a renewal record says to reopen it, and gives no reason that may not be the real one', () => {
    const message = messageForFailure(409, 'rules.closure.closed_without_renewal_record', null);
    expect(message).toMatch(/Reopen it and close it again, or ask an administrator/);
    expect(message).not.toMatch(/switched on|before renewals/);
  });

  it('no renewal or close-record sentence asks for a reload, which would not change the answer', () => {
    for (const code of closureCodes.filter(c => /renewal|record_|reopened/.test(c))) {
      expect({ code, reload: /reload|refresh/i.test(messageForFailure(500, code, null)) }).toEqual({
        code,
        reload: false,
      });
    }
  });

  it("falls back to the status's sentence for a code it does not know, and never to the server's text", () => {
    expect(messageForFailure(422, 'rules.closure.something_new', null)).toBe("This item can't be changed here.");
    expect(messageForFailure(500, null, null)).toBe('This could not be done right now. Try again.');
  });
});

describe('wording', () => {
  it('never shows "Missed": the outcome is "Date passed" in any case or spelling', () => {
    for (const wire of ['Missed', 'missed', 'MISSED']) expect(outcomeLabel(wire)).toBe('Date passed');
    expect(outcomeLabel('NotApplicable')).toBe('Not applicable');
    expect(outcomeLabel('Not applicable')).toBe('Not applicable');
    expect(outcomeLabel('Completed')).toBe('Completed');
  });

  it('no user-facing sentence in the closing components mentions "Missed"', () => {
    const dir = path.resolve(__dirname, '..');
    const files = fs.readdirSync(dir).filter(f => /\.(ts|tsx)$/.test(f));
    expect(files.length).toBeGreaterThan(4);
    for (const file of files) {
      // Strip comments (they may name the server's wire value) and the one wire-name key of the label map.
      const code = fs
        .readFileSync(path.join(dir, file), 'utf8')
        .replace(/\/\*[\s\S]*?\*\//g, '')
        .replace(/\/\/.*$/gm, '');
      const strings = [...code.matchAll(/(['"`])((?:\\.|(?!\1).)*)\1/g)].map(m => m[2]);
      const offending = strings.filter(s => /missed/i.test(s) && s !== 'missed');
      expect({ file, offending }).toEqual({ file, offending: [] });
    }
  });

  it('closeNotes says when the renewal was already recorded as paid', () => {
    const paid = {
      taskId: TASK,
      outcome: 'Completed',
      status: 'Completed',
      siblingsClosed: 0,
      siblingsAwaitingConfirmation: 0,
      completion: 'Enqueued',
      repeated: false,
      renewalAlreadyPaid: true,
    };
    expect(closeNotes(paid)).toEqual([
      'The renewal was already recorded as paid, so its payment date was not changed.',
    ]);
  });

  it('closeNotes says when the renewal record needs correcting and the period is still open', () => {
    const closed = {
      taskId: TASK,
      outcome: 'Waived',
      status: 'Closed',
      siblingsClosed: 0,
      siblingsAwaitingConfirmation: 0,
      completion: 'NothingToRecord',
      repeated: false,
    };
    expect(closeNotes({ ...closed, renewalRecordNeedsCorrection: true })).toEqual([
      'The renewal record for this period needs correcting, and the period is still open. Ask an administrator to check the renewal.',
    ]);
    expect(closeNotes(closed)).toEqual([]);
  });

  it('closeNotes words the siblings the close touched', () => {
    const base = {
      taskId: TASK,
      outcome: 'Completed',
      status: 'Completed',
      siblingsClosed: 0,
      siblingsAwaitingConfirmation: 0,
      completion: 'Enqueued',
      repeated: false,
    };
    expect(closeNotes(base)).toEqual([]);
    expect(
      closeNotes({
        ...base,
        siblingsClosed: 1,
        siblingsAwaitingConfirmation: 2,
        siblingsNotClosed: 1,
        siblingsNotClosedCode: 'rules.closure.block_plan_unavailable',
        repeated: true,
      })
    ).toEqual([
      'It was already closed with this outcome.',
      '1 related Task was closed with it.',
      '2 related Tasks were left open until they are confirmed.',
      '1 related Task was left open because it could not be checked.',
    ]);
  });

  it.each([
    [
      'rules.exec.seal_refused',
      '1 related Task was left open because it could not be verified. Ask an administrator to check it.',
      '3 related Tasks were not closed. At least one of them could not be verified. Ask an administrator to check them.',
    ],
    [
      'rules.closure.sibling_not_found',
      '1 related Task was not closed because it is no longer in the group. It may have been deleted.',
      '3 related Tasks were not closed. At least one of them is no longer in the group. It may have been deleted.',
    ],
    [
      'rules.closure.sibling_not_in_plan',
      '1 related Task was left open because it was not planned in the same group.',
      '3 related Tasks were not closed. At least one of them was not planned in the same group.',
    ],
    [
      'rules.closure.sibling_right_mismatch',
      '1 related Task was left open because it could not be confirmed that it is about the same right.',
      '3 related Tasks were not closed. For at least one of them it could not be confirmed that it is about the same right.',
    ],
    [
      'rules.closure.block_plan_unavailable',
      '1 related Task was left open because it could not be checked.',
      '3 related Tasks were left open because they could not be checked.',
    ],
  ])('closeNotes says why related Tasks were not closed: %s', (code, one, several) => {
    const close = {
      taskId: TASK,
      outcome: 'Completed',
      status: 'Completed',
      siblingsClosed: 0,
      siblingsAwaitingConfirmation: 0,
      completion: 'Enqueued',
      repeated: false,
      siblingsNotClosedCode: code,
    };
    expect(closeNotes({ ...close, siblingsNotClosed: 1 })).toEqual([one]);
    expect(closeNotes({ ...close, siblingsNotClosed: 3 })).toEqual([several]);
    expect(closeNotes({ ...close, siblingsNotClosed: 0 })).toEqual([]);
  });
});
