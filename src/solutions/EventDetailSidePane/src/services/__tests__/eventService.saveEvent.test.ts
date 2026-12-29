/**
 * saveEvent — the ORDER of the side pane's two writes (unified-access-control-r2 task 147 r1c-v1, verifier item 6).
 *
 * Owner round 36: an event's FILING (its `sprk_regarding…` lookups and regarding fields) is re-filed through the BFF's
 * one event filing route; every other field stays the caller's own Xrm.WebApi update. The filing goes FIRST — the seam's
 * order (`updateFilingThenRest` in `@spaarke/ui-components`) — so a refused or failed re-file writes nothing at all and
 * the pane never leaves the other fields saved around a filing the server refused.
 *
 * spaarke-rules-engine-r1 task 405ag (slice 1b): a changed event type (`sprk_eventtypecode`, `sprk_eventtype_ref`) goes
 * with the filing through that route, first, in the same request.
 */

import { ChildRecordWriteError } from '@spaarke/ui-components';
import { readFileSync } from 'fs';
import { join } from 'path';
import { saveEvent, saveFailureMessage } from '../eventService';
import { refileEventThroughBff } from '../childRecordWrites';

jest.mock('../childRecordWrites', () => ({
  refileEventThroughBff: jest.fn(),
}));

const EVENT_ID = '{0a1b2c3d-0000-4000-8000-000000000001}';
const ID = '0a1b2c3d-0000-4000-8000-000000000001';
const MATTER = '/sprk_matters(0a1b2c3d-0000-4000-8000-0000000000aa)';

const refile = refileEventThroughBff as jest.MockedFunction<typeof refileEventThroughBff>;
const calls: string[] = [];
const updateRecord = jest.fn();

beforeEach(() => {
  calls.length = 0;
  refile.mockReset();
  updateRecord.mockReset();
  refile.mockImplementation(async () => {
    calls.push('filing');
  });
  updateRecord.mockImplementation(async (entity: string, id: string) => {
    calls.push('rest');
    return { entityType: entity, id };
  });
  (globalThis as unknown as { window: unknown }).window = { parent: { Xrm: { WebApi: { updateRecord } } } };
});

afterAll(() => {
  delete (globalThis as unknown as { window?: unknown }).window;
});

describe('saveEvent', () => {
  it('writes the filing through the BFF FIRST, then every other field as the caller', async () => {
    const result = await saveEvent(EVENT_ID, {
      sprk_eventname: 'Hearing',
      'sprk_RegardingMatter@odata.bind': MATTER,
      'sprk_RegardingProject@odata.bind': null,
      sprk_regardingrecordname: 'Smith v. Jones',
      statuscode: 2,
    });

    expect(calls).toEqual(['filing', 'rest']);
    expect(refile).toHaveBeenCalledWith(ID, {
      'sprk_RegardingMatter@odata.bind': MATTER,
      'sprk_RegardingProject@odata.bind': null,
      sprk_regardingrecordname: 'Smith v. Jones',
    });
    expect(updateRecord).toHaveBeenCalledWith('sprk_event', ID, { sprk_eventname: 'Hearing', statuscode: 2 });
    expect(result.success).toBe(true);
    expect(result.savedFields).toEqual([
      'sprk_RegardingMatter@odata.bind',
      'sprk_RegardingProject@odata.bind',
      'sprk_regardingrecordname',
      'sprk_eventname',
      'statuscode',
    ]);
  });

  it('writes NOTHING when the re-file is refused, and shows the server message', async () => {
    refile.mockRejectedValue(new Error('Only someone with Full Access to the matter can move this event out of it.'));

    const result = await saveEvent(EVENT_ID, {
      sprk_eventname: 'Hearing',
      'sprk_RegardingMatter@odata.bind': null,
    });

    expect(updateRecord).not.toHaveBeenCalled();
    expect(result).toEqual({
      success: false,
      error: 'Only someone with Full Access to the matter can move this event out of it.',
      savedFields: [],
    });
  });

  it('names the saved filing when the other fields then fail', async () => {
    updateRecord.mockRejectedValue(new Error('Validation failed.'));

    const result = await saveEvent(EVENT_ID, {
      sprk_eventname: 'Hearing',
      'sprk_RegardingMatter@odata.bind': MATTER,
    });

    expect(calls).toEqual(['filing']);
    expect(result).toEqual({
      success: false,
      error: 'What the event is filed under was saved, but the other changes were not: Validation failed.',
      showErrorAsIs: true,
      savedFields: ['sprk_RegardingMatter@odata.bind'],
    });
  });

  it('makes no BFF call when nothing the event is filed under changed', async () => {
    const result = await saveEvent(EVENT_ID, { sprk_eventname: 'Hearing', sprk_duedate: undefined });

    expect(refile).not.toHaveBeenCalled();
    expect(updateRecord).toHaveBeenCalledWith('sprk_event', ID, { sprk_eventname: 'Hearing', sprk_duedate: null });
    expect(result.success).toBe(true);
  });

  it('makes no caller update when only the filing changed', async () => {
    const result = await saveEvent(EVENT_ID, { 'sprk_RegardingProject@odata.bind': undefined });

    expect(refile).toHaveBeenCalledWith(ID, { 'sprk_RegardingProject@odata.bind': null });
    expect(updateRecord).not.toHaveBeenCalled();
    expect(result).toEqual({ success: true, savedFields: ['sprk_RegardingProject@odata.bind'] });
  });

  it('a plain failure of the other fields (no filing) is reported as it is', async () => {
    updateRecord.mockRejectedValue(new Error('Record is locked.'));

    const result = await saveEvent(EVENT_ID, { statuscode: 2 });

    expect(result).toEqual({ success: false, error: 'Record is locked.', savedFields: [] });
  });
});

const TYPE_BIND = '/sprk_eventtype_refs(0a1b2c3d-0000-4000-8000-0000000000bb)';
const LOCKED =
  "Deadlines were already made from this Action, so its right, family and type can't be changed. Record a new Action on the right it belongs to.";

const refusedByRoute = (message: string, status = 409) =>
  new ChildRecordWriteError(message, status, 'record_update.regarding_locked.has_deadlines');

describe('saveEvent: a changed event type', () => {
  it.each([
    ['the type code', 'sprk_eventtypecode', 'Deadline', 'Deadline'],
    ['the type lookup', 'sprk_EventType_Ref@odata.bind', TYPE_BIND, TYPE_BIND],
    ['the type lookup, cleared', 'sprk_EventType_Ref@odata.bind', null, null],
    ['the type code, cleared', 'sprk_eventtypecode', undefined, null],
    ['a navigation name in lower case', 'sprk_eventtype_ref@odata.bind', TYPE_BIND, TYPE_BIND],
    ['a navigation name in upper case', 'SPRK_EVENTTYPE_REF@odata.bind', TYPE_BIND, TYPE_BIND],
  ])('goes through the BFF: %s', async (_what, key, value, sent) => {
    const result = await saveEvent(EVENT_ID, { [key]: value });

    expect(calls).toEqual(['filing']);
    expect(refile.mock.calls[0]).toEqual([ID, { [key]: sent }]);
    expect(updateRecord).not.toHaveBeenCalled();
    expect(result).toEqual({ success: true, savedFields: [key] });
  });

  it('is sent with the filing in one request, before the other fields, which stay the caller\'s own update', async () => {
    const result = await saveEvent(EVENT_ID, {
      sprk_eventname: 'Hearing',
      sprk_eventtypecode: 'Deadline',
      'sprk_EventType_Ref@odata.bind': TYPE_BIND,
      'sprk_RegardingMatter@odata.bind': MATTER,
      'sprk_CompletedBy@odata.bind': '/contacts(0a1b2c3d-0000-4000-8000-0000000000cc)',
    });

    expect(calls).toEqual(['filing', 'rest']);
    expect(refile).toHaveBeenCalledTimes(1);
    expect(refile.mock.calls[0][1]).toEqual({
      'sprk_RegardingMatter@odata.bind': MATTER,
      sprk_eventtypecode: 'Deadline',
      'sprk_EventType_Ref@odata.bind': TYPE_BIND,
    });
    expect(updateRecord).toHaveBeenCalledWith('sprk_event', ID, {
      sprk_eventname: 'Hearing',
      'sprk_CompletedBy@odata.bind': '/contacts(0a1b2c3d-0000-4000-8000-0000000000cc)',
    });
    expect(result.success).toBe(true);
  });

  it('writes NOTHING when the type is refused, and the person reads the server\'s own sentence', async () => {
    refile.mockRejectedValue(refusedByRoute(LOCKED));

    const result = await saveEvent(EVENT_ID, { sprk_eventname: 'Hearing', sprk_eventtypecode: 'Deadline' });

    expect(updateRecord).not.toHaveBeenCalled();
    expect(result).toEqual({ success: false, error: LOCKED, showErrorAsIs: true, savedFields: [] });
    expect(saveFailureMessage(result)).toBe(LOCKED);
  });

  it.each([
    'Write access to the matter is required to move this event.',
    'You do not hold the privilege to move this event.',
    'The event was not saved: it conflicts with a locked record.',
  ])('shows a refusal of the route word for word: %s', async sentence => {
    refile.mockRejectedValue(refusedByRoute(sentence, 403));

    const result = await saveEvent(EVENT_ID, { sprk_eventtypecode: 'Deadline' });

    expect(saveFailureMessage(result)).toBe(sentence);
  });

  it.each([
    ['a call that got no answer', new TypeError('Failed to fetch')],
    ['a call that was never sent', new ChildRecordWriteError('failed to fetch', 0)],
  ])('%s keeps the pane\'s own words', async (_what, fault) => {
    refile.mockRejectedValue(fault);

    const result = await saveEvent(EVENT_ID, { sprk_eventtypecode: 'Deadline' });

    expect(updateRecord).not.toHaveBeenCalled();
    expect(saveFailureMessage(result)).toBe('Network error. Please check your connection and try again.');
  });

  it.each([
    ['the type alone', { sprk_eventtypecode: 'Deadline' }, "The event's type was saved"],
    [
      'the type and the filing',
      { 'sprk_RegardingMatter@odata.bind': MATTER, sprk_eventtypecode: 'Deadline' },
      'What the event is filed under and its type were saved',
    ],
    [
      'the filing alone',
      { 'sprk_RegardingMatter@odata.bind': MATTER },
      'What the event is filed under was saved',
    ],
  ])('says what was saved and what was not: %s', async (_what, routed, saved) => {
    updateRecord.mockRejectedValue(new Error('Principal user is missing prvWritesprk_Event privilege.'));

    const result = await saveEvent(EVENT_ID, { ...routed, sprk_eventname: 'Hearing' });

    expect(result.success).toBe(false);
    expect(result.savedFields).toEqual(Object.keys(routed));
    expect(saveFailureMessage(result)).toBe(
      `${saved}, but the other changes were not: You do not have permission to save this record.`
    );
  });

  it('an unchanged type: no BFF call, and every field in the caller\'s one update, as before', async () => {
    const fields = {
      sprk_eventname: 'Hearing',
      statuscode: 2,
      statecode: 0,
      sprk_eventtype: 'other column',
      'sprk_CompletedBy@odata.bind': '/contacts(0a1b2c3d-0000-4000-8000-0000000000cc)',
    };

    const result = await saveEvent(EVENT_ID, fields);

    expect(refile).not.toHaveBeenCalled();
    expect(updateRecord).toHaveBeenCalledTimes(1);
    expect(updateRecord).toHaveBeenCalledWith('sprk_event', ID, fields);
    expect(result).toEqual({ success: true, savedFields: Object.keys(fields) });
  });

  it('an unchanged type beside a changed filing: the route gets the filing alone', async () => {
    await saveEvent(EVENT_ID, { sprk_eventname: 'Hearing', 'sprk_RegardingMatter@odata.bind': MATTER });

    expect(refile.mock.calls[0][1]).toEqual({ 'sprk_RegardingMatter@odata.bind': MATTER });
    expect(updateRecord).toHaveBeenCalledWith('sprk_event', ID, { sprk_eventname: 'Hearing' });
  });

  it('a failure of the caller\'s update alone is worded by the pane, as before', async () => {
    updateRecord.mockRejectedValue(new Error('Record is locked.'));

    const result = await saveEvent(EVENT_ID, { statuscode: 2 });

    expect(saveFailureMessage(result)).toBe('Record is locked by another user. Please try again later.');
  });
});

describe('App.tsx words a failed save with saveFailureMessage', () => {
  // The node harness does not render the pane, so both save paths (the Save button and save-before-close) are pinned at
  // the source.
  const app = readFileSync(join(__dirname, '..', '..', 'App.tsx'), 'utf8');

  it('on both save paths', () => {
    expect(app.match(/saveFailureMessage\(result\)/g)).toHaveLength(2);
    expect(app).not.toMatch(/parseWebApiError\(new Error\(result\.error\)\)/);
  });
});
