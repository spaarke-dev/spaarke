import { THREAD_PRIVACY_PRIVATE } from '@spaarke/communication-components/logic/pcf-host';
import {
  describeSendOutcome,
  resolveMessageTarget,
  resolveInternalOnlySeed,
  COMMUNICATION_TYPE_MESSAGE,
} from '../hostContext';

describe('describeSendOutcome (#4502)', () => {
  it('says sent only when everyone was reached and every file went along', () => {
    expect(describeSendOutcome('respond', {})).toEqual({ kind: 'success', message: 'Reply sent.' });
    expect(describeSendOutcome('thread', { recipientsNotReached: [], attachmentsNotAttached: [] })).toEqual({
      kind: 'success',
      message: 'Message sent.',
    });
  });

  it('names every recipient the message did not reach, with each reason once', () => {
    const detail = 'A message filed under no record reaches one person.';
    expect(
      describeSendOutcome('respond', {
        recipientsNotReached: [
          { address: 'a@b.co', detail },
          { address: 'c@d.co', detail },
        ],
      })
    ).toEqual({
      kind: 'warning',
      message: `The message was saved, but it did not reach a@b.co, c@d.co. ${detail}`,
    });
  });

  it('names the files that were not attached, alone and beside an unreached recipient without a reason text', () => {
    const attachmentsNotAttached = [{ fileName: 'Lease.pdf' }, { fileName: '' }];
    expect(describeSendOutcome('thread', { attachmentsNotAttached })).toEqual({
      kind: 'warning',
      message: 'Sent, but not attached: Lease.pdf, A file.',
    });
    expect(
      describeSendOutcome('respond', {
        attachmentsNotAttached,
        recipientsNotReached: [{ address: 'a@b.co', detail: '' }],
      }).message
    ).toBe('The message was saved, but it did not reach a@b.co. Not attached: Lease.pdf, A file.');
  });
});

describe('resolveMessageTarget', () => {
  it('placed on sprk_communicationthread → mode "thread", threadId = the host record id', () => {
    const result = resolveMessageTarget('sprk_communicationthread', 'thread-guid-1', null, null);
    expect(result).toEqual({ mode: 'thread', threadId: 'thread-guid-1' });
  });

  it('placed on a Message-typed sprk_communication → mode "respond" with threadId + inReplyToMessageId', () => {
    const result = resolveMessageTarget(
      'sprk_communication',
      'comm-guid-1',
      COMMUNICATION_TYPE_MESSAGE,
      'thread-guid-2'
    );
    expect(result).toEqual({ mode: 'respond', threadId: 'thread-guid-2', inReplyToMessageId: 'comm-guid-1' });
  });

  it('placed on a Message-typed sprk_communication with no thread lookup yet → threadId undefined (not null)', () => {
    const result = resolveMessageTarget('sprk_communication', 'comm-guid-1', COMMUNICATION_TYPE_MESSAGE, null);
    expect(result.mode).toBe('respond');
    expect(result.threadId).toBeUndefined();
  });

  it('placed on an Email-typed sprk_communication → mode "notMessage"', () => {
    const result = resolveMessageTarget('sprk_communication', 'comm-guid-1', 100000000, 'thread-guid-3');
    expect(result).toEqual({ mode: 'notMessage' });
  });

  it('a sprk_communication whose type is not known → mode "unsupported", never "notMessage"', () => {
    expect(resolveMessageTarget('sprk_communication', 'comm-guid-1', null, null).mode).toBe('unsupported');
  });

  it('placed on an unrecognized entity → mode "unsupported"', () => {
    const result = resolveMessageTarget('sprk_matter', 'matter-guid-1', null, null);
    expect(result.mode).toBe('unsupported');
  });

  it('host entity undefined (Xrm frame-walk failed) → mode "unsupported"', () => {
    const result = resolveMessageTarget(undefined, undefined, null, null);
    expect(result.mode).toBe('unsupported');
  });
});

describe('resolveInternalOnlySeed (task 068 - "Internal Only" switch seed)', () => {
  it('thread placement on a Private thread form -> threadIsPrivate (switch on + disabled), not started by source', () => {
    expect(resolveInternalOnlySeed('thread', false, THREAD_PRIVACY_PRIVATE)).toEqual({
      threadIsPrivate: true,
      startInternalOnly: false,
    });
  });

  it('thread placement on an Open thread, or a form without the privacy field -> off and unlocked', () => {
    expect(resolveInternalOnlySeed('thread', false, 100000000)).toEqual({
      threadIsPrivate: false,
      startInternalOnly: false,
    });
    expect(resolveInternalOnlySeed('thread', false, undefined)).toEqual({
      threadIsPrivate: false,
      startInternalOnly: false,
    });
  });

  it('respond placement to an internal-only source -> the switch starts on, never locked', () => {
    expect(resolveInternalOnlySeed('respond', true, undefined)).toEqual({
      threadIsPrivate: false,
      startInternalOnly: true,
    });
  });

  it('respond placement to a normal source (or one not loaded yet) -> off', () => {
    expect(resolveInternalOnlySeed('respond', false, undefined).startInternalOnly).toBe(false);
    expect(resolveInternalOnlySeed('respond', null, undefined).startInternalOnly).toBe(false);
  });

  it('respond placement ignores a stray privacy value (the thread is not known there)', () => {
    expect(resolveInternalOnlySeed('respond', false, THREAD_PRIVACY_PRIVATE).threadIsPrivate).toBe(false);
  });

  it('an unsupported placement seeds nothing', () => {
    expect(resolveInternalOnlySeed('unsupported', true, THREAD_PRIVACY_PRIVATE)).toEqual({
      threadIsPrivate: false,
      startInternalOnly: false,
    });
  });
});
