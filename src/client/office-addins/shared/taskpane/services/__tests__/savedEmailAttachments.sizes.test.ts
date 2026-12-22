/**
 * Task 157c (S17, POML: "an attachment already saved as an email document of C (same name and size) is not saved again
 * by the email save; a different file with the same name is"): `classifySavedAttachments` with the server's
 * `savedAttachmentFiles` (`{ name, size? }`).
 *
 * - Same name AND same size → `saved` (not tickable, not sent again).
 * - Same name, different size → `unsaved` (tickable, saved).
 * - The server's list is the only source: it holds only documents the caller can Read, so a saved document the caller
 *   cannot Read is simply absent and never makes an attachment "saved".
 * - A name whose listed entries carry no size keeps today's name rule (names, then counts).
 * - Two same-name attachments are matched one-to-one by size.
 */
import { classifySavedAttachments as classifyWithLengths, type SavedAttachmentFile } from '../savedEmailAttachments';
import type { AttachmentInfo } from '@shared/adapters/types';

/**
 * Fix round 1 (D-R3): the size compared is the attachment's MEASURED decoded content length (never Outlook's `size`).
 * Here each attachment's content length is taken to be its `size`; savedEmailAttachments.contentLength.test.ts pins
 * that Outlook's size itself is not used.
 */
const classifySavedAttachments = (
  attachments: AttachmentInfo[],
  savedNames: string[] | undefined,
  notSaveableNames?: string[],
  addingNames?: string[],
  savedCounts?: Record<string, number>,
  savedFiles?: SavedAttachmentFile[]
) =>
  classifyWithLengths(
    attachments,
    savedNames,
    notSaveableNames,
    addingNames,
    savedCounts,
    savedFiles,
    new Map(attachments.map(attachment => [attachment.id, attachment.size]))
  );

const file = (id: string, name: string, size: number): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/pdf',
  size,
  isInline: false,
});

const A = file('a', 'Exhibit A.pdf', 20_000);

describe('classifySavedAttachments with savedAttachmentFiles (name + size)', () => {
  it('same name and same size → saved', () => {
    const states = classifySavedAttachments([A], ['Exhibit A.pdf'], undefined, undefined, undefined, [
      { name: 'exhibit a.pdf', size: 20_000 },
    ]);
    expect(states.get('a')).toBe('saved');
  });

  it('same name, different size → unsaved (a different file is saved)', () => {
    const states = classifySavedAttachments([A], ['Exhibit A.pdf'], undefined, undefined, { 'Exhibit A.pdf': 1 }, [
      { name: 'Exhibit A.pdf', size: 19_999 },
    ]);
    expect(states.get('a')).toBe('unsaved');
  });

  it('only the server-listed files count: a document the caller cannot Read is not listed, so nothing is skipped', () => {
    // The server saved "Exhibit A.pdf" twice; the caller can Read only the other-sized one, so only it is listed.
    const states = classifySavedAttachments([A], ['Exhibit A.pdf'], undefined, undefined, undefined, [
      { name: 'Exhibit A.pdf', size: 1_234 },
    ]);
    expect(states.get('a')).toBe('unsaved');
    // And with nothing listed at all, nothing is saved.
    expect(classifySavedAttachments([A], [], undefined, undefined, undefined, []).get('a')).toBe('unsaved');
  });

  it('a name listed without a size keeps the name rule (saved by name, as before)', () => {
    const states = classifySavedAttachments([A], ['Exhibit A.pdf'], undefined, undefined, undefined, [
      { name: 'Exhibit A.pdf' },
    ]);
    expect(states.get('a')).toBe('saved');
  });

  it('a name with one sized and one unsized entry keeps the name rule (sizes cannot prove it for every copy)', () => {
    const states = classifySavedAttachments(
      [A],
      ['Exhibit A.pdf'],
      undefined,
      undefined,
      { 'Exhibit A.pdf': 2 },
      [{ name: 'Exhibit A.pdf', size: 1 }, { name: 'Exhibit A.pdf' }]
    );
    expect(states.get('a')).toBe('saved');
  });

  it('two same-name attachments: matched one-to-one by size', () => {
    const small = file('s', 'image.pdf', 10_000);
    const large = file('l', 'image.pdf', 90_000);
    const states = classifySavedAttachments([small, large], ['image.pdf'], undefined, undefined, { 'image.pdf': 1 }, [
      { name: 'image.pdf', size: 90_000 },
    ]);
    expect(states.get('s')).toBe('unsaved');
    expect(states.get('l')).toBe('saved');
  });

  it('two identical attachments and one listed copy: one saved, the other unsaved', () => {
    const one = file('1', 'same.pdf', 5_000);
    const two = file('2', 'same.pdf', 5_000);
    const states = classifySavedAttachments([one, two], ['same.pdf'], undefined, undefined, undefined, [
      { name: 'same.pdf', size: 5_000 },
    ]);
    expect([states.get('1'), states.get('2')].sort()).toEqual(['saved', 'unsaved']);
  });

  it('an attached Outlook item (its stored .eml size is not Outlook’s size) keeps the name rule', () => {
    const item: AttachmentInfo = { ...file('i', 'Fwd note', 777), attachmentType: 'item', contentType: 'message/rfc822' };
    const states = classifySavedAttachments([item], ['Fwd note.eml'], undefined, undefined, undefined, [
      { name: 'Fwd note.eml', size: 12_345 },
    ]);
    expect(states.get('i')).toBe('saved');
  });

  it('without files (an older server) nothing changes: the name rule', () => {
    expect(classifySavedAttachments([A], ['Exhibit A.pdf']).get('a')).toBe('saved');
  });
});
