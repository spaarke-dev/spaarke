/**
 * Task 157 fix round 1 (D-R3): the "already saved" skip compares the attachment's DECODED content length with the stored
 * size (`sprk_filesize`), never Outlook's `AttachmentDetails.size` (the Exchange attachment size, with property overhead).
 *
 * - Content is read only for attachments whose name matches a listed entry with a size (`attachmentsToMeasure`).
 * - Equal length → saved; different → not saved; not measured (read failed) → today's name rule.
 */
import {
  attachmentsToMeasure,
  classifySavedAttachments,
  decodedBase64Length,
} from '../savedEmailAttachments';
import type { AttachmentInfo } from '@shared/adapters/types';

const file = (id: string, name: string, size: number): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/pdf',
  size,
  isInline: false,
});

// Outlook reports 20 512 (property overhead); the stored decoded length is 20 000.
const A = file('a', 'Exhibit A.pdf', 20_512);
const FILES = [{ name: 'Exhibit A.pdf', size: 20_000 }];

describe('decodedBase64Length', () => {
  it.each([
    ['', 0],
    ['QQ==', 1],
    ['QUI=', 2],
    ['QUJD', 3],
    ['QUJD\r\nREVG', 6],
  ])('%j → %d bytes', (base64, bytes) => {
    expect(decodedBase64Length(base64)).toBe(bytes);
  });

  it('not base64 → undefined', () => {
    expect(decodedBase64Length('not base64!')).toBeUndefined();
    expect(decodedBase64Length('QUJ')).toBeUndefined();
  });
});

describe('attachmentsToMeasure: content is read only for a name match with sized entries', () => {
  it('a listed, sized name is measured', () => {
    expect(attachmentsToMeasure([A], FILES).map(a => a.id)).toEqual(['a']);
  });

  it('must not fire: no name match → never read', () => {
    expect(attachmentsToMeasure([file('b', 'Other.pdf', 1)], FILES)).toEqual([]);
  });

  it('must not fire: a name with an unsized entry, an attached item and a cloud link → never read', () => {
    expect(attachmentsToMeasure([A], [{ name: 'Exhibit A.pdf' }])).toEqual([]);
    expect(attachmentsToMeasure([{ ...A, attachmentType: 'item' }], FILES)).toEqual([]);
    expect(attachmentsToMeasure([{ ...A, attachmentType: 'cloud' }], FILES)).toEqual([]);
    expect(attachmentsToMeasure([A], undefined)).toEqual([]);
  });
});

describe('classifySavedAttachments compares the measured content length', () => {
  it('content length equal to the stored size → saved, although Outlook’s size differs', () => {
    const states = classifySavedAttachments([A], ['Exhibit A.pdf'], undefined, undefined, undefined, FILES, new Map([['a', 20_000]]));
    expect(states.get('a')).toBe('saved');
  });

  it('content length different from the stored size → unsaved, although Outlook’s size equals it', () => {
    const outlookSaysEqual = file('a', 'Exhibit A.pdf', 20_000);
    const states = classifySavedAttachments(
      [outlookSaysEqual],
      ['Exhibit A.pdf'],
      undefined,
      undefined,
      undefined,
      FILES,
      new Map([['a', 19_000]])
    );
    expect(states.get('a')).toBe('unsaved');
  });

  it('not measured (the read failed) → the name rule: saved by name', () => {
    const states = classifySavedAttachments([A], ['Exhibit A.pdf'], undefined, undefined, undefined, FILES, new Map());
    expect(states.get('a')).toBe('saved');
    expect(classifySavedAttachments([A], ['Exhibit A.pdf'], undefined, undefined, undefined, FILES).get('a')).toBe('saved');
  });
});
