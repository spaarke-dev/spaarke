/**
 * R4 task 035 (FR-22, #2453): the pure grouping of the record's messages into threads. The only key is the server's `threadId`;
 * nothing else (subject, sender, direction, `inReplyTo`, time) may ever group two messages.
 */
import { describe, expect, it } from 'vitest';
import type { ExternalMessage } from '../src/api/messages-client';
import { groupMessagesByThread, threadsToOpen, UNNAMED_THREAD } from '../src/components/detail/groupMessagesByThread';

const msg = (id: string, over: Partial<ExternalMessage> & Record<string, unknown> = {}): ExternalMessage => ({
  sprk_communicationid: id,
  isMine: false,
  createdon: '2026-03-01T10:00:00Z',
  ...over,
});

const ids = (groups: ReturnType<typeof groupMessagesByThread>): string[][] =>
  groups.map(g => g.messages.map(m => m.sprk_communicationid));

describe('groupMessagesByThread', () => {
  it('groups messages that share a threadId, oldest first inside, the most recently active thread first', () => {
    const groups = groupMessagesByThread([
      msg('a', { threadId: 'T1' }),
      msg('b', { threadId: 'T2' }),
      msg('c', { threadId: 'T1' }),
      msg('d'),
      msg('e', { threadId: 'T1' }),
    ]);

    expect(ids(groups)).toEqual([['a', 'c', 'e'], ['d'], ['b']]);
    expect(groups.map(g => g.threadId)).toEqual(['T1', null, 'T2']);
  });

  it('a list with no threadId is one entry per message, newest first', () => {
    const groups = groupMessagesByThread([msg('a'), msg('b', { threadId: null }), msg('c', { threadId: '' })]);

    expect(ids(groups)).toEqual([['c'], ['b'], ['a']]);
    expect(groups.every(g => g.threadId === null)).toBe(true);
  });

  it('never groups on subject, sender, direction, inReplyTo or time (must-not-fire)', () => {
    const same = {
      sprk_subject: 'Re: Budget',
      sendername: 'Pat',
      sprk_direction: 100000000,
      createdon: '2026-03-01T10:00:00Z',
      inReplyTo: '<m1@example>',
    };

    expect(ids(groupMessagesByThread([msg('a', same), msg('b', same), msg('c', same)]))).toEqual([['c'], ['b'], ['a']]);
  });

  it('groups on a shared threadId whatever else differs (must-fire)', () => {
    const groups = groupMessagesByThread([
      msg('a', { threadId: 'T1', sprk_subject: 'One', sendername: 'Pat', createdon: '2026-03-01T10:00:00Z' }),
      msg('b', { threadId: 'T1', sprk_subject: 'Other', sendername: 'Sam', createdon: '2026-04-09T08:00:00Z' }),
    ]);

    expect(ids(groups)).toEqual([['a', 'b']]);
  });

  it('is headed by the subject of its oldest message, trimmed; else "Conversation", never a later subject', () => {
    const heading = (...subjects: (string | null | undefined)[]): string =>
      groupMessagesByThread(subjects.map((s, i) => msg(String(i), { threadId: 'T1', sprk_subject: s })))[0].heading;

    expect(heading('Budget', 'Re: Budget')).toBe('Budget');
    expect(heading(' Budget ')).toBe('Budget');
    expect(heading(null, 'Re: Budget')).toBe(UNNAMED_THREAD);
    expect(heading('  ', 'Re: Budget')).toBe(UNNAMED_THREAD);
    expect(heading(null, undefined)).toBe(UNNAMED_THREAD);
    // The server's own placeholder is not a subject.
    expect(heading('(No Subject)', '(No Subject)')).toBe(UNNAMED_THREAD);
    expect(heading('(No Subject)', 'Re: Budget')).toBe(UNNAMED_THREAD);
  });

  it('two answers with different messages of the same thread are each headed from their own messages', () => {
    const first = msg('a', { threadId: 'T1', sprk_subject: 'Budget' });
    const second = msg('b', { threadId: 'T1', sprk_subject: 'Hearing date' });

    expect(groupMessagesByThread([first, second])[0].heading).toBe('Budget');
    expect(groupMessagesByThread([second])[0].heading).toBe('Hearing date');
    expect(groupMessagesByThread([first, second])[0].heading).toBe('Budget');
  });

  it('is empty for an empty list and does not mutate its input', () => {
    expect(groupMessagesByThread([])).toEqual([]);
    const input = [msg('a', { threadId: 'T1' }), msg('b', { threadId: 'T1' })];
    const copy = [...input];

    groupMessagesByThread(input);

    expect(input).toEqual(copy);
  });
});

describe('threadsToOpen', () => {
  const a = msg('a', { threadId: 'T1' });
  const b = msg('b', { threadId: 'T2' });
  const c = msg('c', { threadId: null });

  it('first read: only the most recently active thread, also when a message with no thread is newer', () => {
    expect(threadsToOpen([a, b, c], [])).toEqual(['T2']);
    expect(threadsToOpen([c], [])).toEqual([]);
  });

  it('later reads: each thread that holds a message that was not on screen, and no other', () => {
    expect(threadsToOpen([a, b, msg('d', { threadId: 'T1' }), msg('e', { threadId: 'T1' })], [a, b])).toEqual(['T1']);
    expect(threadsToOpen([a, b], [a, b])).toEqual([]);
    expect(threadsToOpen([a, b, c], [a, b])).toEqual([]);
  });
});
