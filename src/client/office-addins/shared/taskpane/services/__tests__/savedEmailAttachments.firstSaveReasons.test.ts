/**
 * Task 151: right after an email save the server may not list the attachments it is still creating, so the pane keeps
 * the ones the save SENT as "Adding…" until the server lists them (`sentAttachmentsNotYetListed`). An attachment that
 * really is unsaved is named with its reason and the next step (`unsavedAttachmentReasons` + `describeUnsavedAttachments`).
 * Never "already in Spaarke": the email save does no content dedup on its attachments.
 */
import {
  classifySavedAttachments,
  describeUnsavedAttachments,
  sentAttachmentsNotYetListed,
  unsavedAttachmentReasons,
  SAVED_ATTACHMENTS_MAX_REREADS,
  SAVED_ATTACHMENTS_REREAD_INTERVAL_MS,
} from '../savedEmailAttachments';
import type { AttachmentInfo } from '@shared/adapters/types';

const pdf = (name: string, id = `att-${name}`): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/pdf',
  size: 20_000,
  isInline: false,
});
const A = pdf('Exhibit A.pdf');
const B = pdf('Exhibit B.pdf');
const C = pdf('Exhibit C.pdf');
const item: AttachmentInfo = {
  id: 'att-item',
  name: 'Forwarded note',
  contentType: 'message/rfc822',
  size: 9_000,
  isInline: false,
  attachmentType: 'item',
};

describe('sentAttachmentsNotYetListed (task 151)', () => {
  it('returns every sent attachment while the server lists none of them', () => {
    expect(sentAttachmentsNotYetListed([A, B, C], [A.id, B.id], [])).toEqual([A.id, B.id]);
  });

  it('returns every sent attachment while the saved names are not known', () => {
    expect(sentAttachmentsNotYetListed([A, B], [A.id], undefined)).toEqual([A.id]);
  });

  it('drops a sent attachment once the server lists its name (case-insensitive)', () => {
    expect(sentAttachmentsNotYetListed([A, B], [A.id, B.id], ['exhibit a.PDF'])).toEqual([B.id]);
  });

  it('matches an attached item through its stored name ({name}.eml)', () => {
    expect(sentAttachmentsNotYetListed([item], [item.id], ['Forwarded note.eml'])).toEqual([]);
  });

  it('with counts, two same-name sent attachments wait until the count covers both', () => {
    const first = pdf('scan.pdf', 'att-scan-1');
    const second = pdf('scan.pdf', 'att-scan-2');
    expect(
      sentAttachmentsNotYetListed([first, second], [first.id, second.id], ['scan.pdf'], { 'scan.pdf': 1 })
    ).toEqual([first.id, second.id]);
    expect(
      sentAttachmentsNotYetListed([first, second], [first.id, second.id], ['scan.pdf'], { 'scan.pdf': 2 })
    ).toEqual([]);
  });

  it('with counts, one of two same-name attachments sent is listed once the count reaches one', () => {
    const first = pdf('scan.pdf', 'att-scan-1');
    const second = pdf('scan.pdf', 'att-scan-2');
    expect(sentAttachmentsNotYetListed([first, second], [first.id], ['scan.pdf'], { 'scan.pdf': 1 })).toEqual([]);
  });

  it('the bound is about half a minute of re-reads, a few seconds apart', () => {
    expect(SAVED_ATTACHMENTS_REREAD_INTERVAL_MS).toBeGreaterThanOrEqual(2_000);
    expect(SAVED_ATTACHMENTS_REREAD_INTERVAL_MS).toBeLessThanOrEqual(5_000);
    const total = SAVED_ATTACHMENTS_REREAD_INTERVAL_MS * (SAVED_ATTACHMENTS_MAX_REREADS - 1);
    expect(total).toBeGreaterThanOrEqual(20_000);
    expect(total).toBeLessThanOrEqual(45_000);
  });
});

describe('unsavedAttachmentReasons + describeUnsavedAttachments (task 151)', () => {
  it('an attachment left unticked when this pane saved the email: "not selected when the email was saved"', () => {
    const states = classifySavedAttachments([A, B], ['Exhibit A.pdf']);
    const groups = unsavedAttachmentReasons([A, B], states, [A.id], undefined);

    expect(groups).toEqual([{ reason: 'notSelected', names: ['Exhibit B.pdf'] }]);
    expect(describeUnsavedAttachments(groups, true)).toEqual([
      'Not selected when the email was saved: Exhibit B.pdf. Tick it below and select Save to add it.',
    ]);
  });

  it('an attachment the save sent that the server never listed: "not added after the email was saved"', () => {
    const states = classifySavedAttachments([A, B], []);
    const groups = unsavedAttachmentReasons([A, B], states, [A.id, B.id], undefined);

    expect(groups).toEqual([{ reason: 'notAdded', names: ['Exhibit A.pdf', 'Exhibit B.pdf'] }]);
    expect(describeUnsavedAttachments(groups, true)).toEqual([
      'Not added after the email was saved: Exhibit A.pdf, Exhibit B.pdf. Tick them below and select Save to add them.',
    ]);
  });

  it('an attachment the stored email does not hold: "could not be stored", and it cannot be added from here', () => {
    const states = classifySavedAttachments([A, B], ['Exhibit A.pdf']);
    const groups = unsavedAttachmentReasons([A, B], states, undefined, ['Exhibit B.pdf']);

    expect(groups).toEqual([{ reason: 'notStored', names: ['Exhibit B.pdf'] }]);
    expect(describeUnsavedAttachments(groups, true)).toEqual([
      "Could not be stored with this email: Exhibit B.pdf. It can't be added from here.",
    ]);
  });

  it('known only from a later open: "not saved with this email"', () => {
    const states = classifySavedAttachments([A, B, C], ['Exhibit A.pdf']);
    const groups = unsavedAttachmentReasons([A, B, C], states, undefined, undefined);

    expect(groups).toEqual([{ reason: 'notSavedWithEmail', names: ['Exhibit B.pdf', 'Exhibit C.pdf'] }]);
    expect(describeUnsavedAttachments(groups, true)).toEqual([
      'Not saved with this email: Exhibit B.pdf, Exhibit C.pdf. Tick them below and select Save to add them.',
    ]);
  });

  it('when the pane cannot add here, it says so and offers no next step', () => {
    const states = classifySavedAttachments([A, B], ['Exhibit A.pdf']);
    const groups = unsavedAttachmentReasons([A, B], states, undefined, undefined);

    expect(describeUnsavedAttachments(groups, false)).toEqual([
      "Not saved with this email: Exhibit B.pdf. It can't be added from here.",
    ]);
  });

  it('several attachments that cannot be added: one line, plural', () => {
    const states = classifySavedAttachments([A, B, C], ['Exhibit A.pdf']);
    const groups = unsavedAttachmentReasons([A, B, C], states, [A.id], undefined);

    expect(describeUnsavedAttachments(groups, false)).toEqual([
      "Not selected when the email was saved: Exhibit B.pdf, Exhibit C.pdf. They can't be added from here.",
    ]);
  });

  it('several reasons: one line each, in a fixed order, each naming its files', () => {
    const states = classifySavedAttachments([A, B, C], []);
    const groups = unsavedAttachmentReasons([A, B, C], states, [A.id], ['Exhibit C.pdf']);

    expect(groups.map(g => g.reason)).toEqual(['notSelected', 'notAdded', 'notStored']);
    expect(groups.map(g => g.names)).toEqual([['Exhibit B.pdf'], ['Exhibit A.pdf'], ['Exhibit C.pdf']]);
  });

  it('negative: never says "already in Spaarke", and names nothing that is saved, adding or not saveable', () => {
    const invite: AttachmentInfo = { ...pdf('Meeting.ics'), contentType: 'text/calendar', size: 4_000 };
    const states = classifySavedAttachments([A, B, invite], ['Exhibit A.pdf'], undefined, ['Exhibit B.pdf']);
    const groups = unsavedAttachmentReasons([A, B, invite], states, [A.id, B.id], undefined);

    expect(groups).toEqual([]);
    const lines = describeUnsavedAttachments(
      unsavedAttachmentReasons([A, B], classifySavedAttachments([A, B], []), undefined, undefined),
      true
    );
    expect(lines.join(' ')).not.toMatch(/already in spaarke/i);
  });
});
