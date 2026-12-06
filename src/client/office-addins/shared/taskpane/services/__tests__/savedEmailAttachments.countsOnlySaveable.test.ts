/**
 * Task 145 review (P2): the number of same-name attachments the marks compare the server's count with (N) counts only the
 * attachments the server can save. The server never saves an inline part, an attachment its filter drops (blocked type,
 * calendar file, tracking pixel, signature image, over the size limit, no content) or a cloud link the pane cannot carry.
 * Counting them left K (saved count) below N for ever: "1 of 2 files named x is already saved" never cleared, the saved bar
 * warned for ever, and ticking the one real attachment got "nothing to add".
 *
 * The add's "send a hash when the name repeats" rule is deliberately NOT narrowed (it stays over ALL the email's
 * attachments): an extra hash is harmless, a missing one would make the server refuse a real pick.
 */
import {
  classifySavedAttachments,
  fullySavedNames,
  hasUnsavedAttachments,
  partialSavedNotes,
} from '../savedEmailAttachments';
import { selectAddAttachments } from '../../hooks/useSaveFlow';
import type { CaptureEmailContent } from '../../hooks/emailContentCaptureContext';
import type { EmailContentCapture } from '../emailContentCapture';
import type { AttachmentInfo } from '@shared/adapters/types';

const file = (id: string, name: string, extra: Partial<AttachmentInfo> = {}): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/pdf',
  size: 20_000,
  isInline: false,
  attachmentType: 'file',
  ...extra,
});

const stateOf = (states: Map<string, string>, ...ids: string[]) => ids.map(id => states.get(id));

describe('marks count only the attachments the server can save (task 145 review P2)', () => {
  it('a same-name INLINE part is not counted: the one real attachment, saved once, is saved', () => {
    const attachments = [
      file('real', 'chart.png', { contentType: 'image/png' }),
      file('inline', 'chart.png', { contentType: 'image/png', isInline: true }),
    ];
    const states = classifySavedAttachments(attachments, ['chart.png'], undefined, undefined, { 'chart.png': 1 });

    expect(states.get('real')).toBe('saved');
    // The inline part is never saved by the server: it is not "saved" and not tickable.
    expect(states.get('inline')).toBe('notSaveable');
    expect(hasUnsavedAttachments(states)).toBe(false);
    expect(partialSavedNotes(attachments, states, { 'chart.png': 1 })).toEqual([]);
    expect(fullySavedNames(attachments, ['chart.png'], { 'chart.png': 1 })).toEqual(['chart.png']);
  });

  it('a same-name attachment the server filter drops (no content) is not counted', () => {
    const attachments = [file('real', 'Exhibit.pdf'), file('empty', 'Exhibit.pdf', { size: 0 })];
    const states = classifySavedAttachments(attachments, ['Exhibit.pdf'], undefined, undefined, { 'Exhibit.pdf': 1 });

    expect(states.get('real')).toBe('saved');
    expect(states.get('empty')).toBe('notSaveable');
    expect(hasUnsavedAttachments(states)).toBe(false);
  });

  it('a same-name cloud link is not counted: the saved file is saved, and no "1 of 2" note stays up', () => {
    const attachments = [file('real', 'Plan.docx'), file('link', 'Plan.docx', { attachmentType: 'cloud' })];
    const states = classifySavedAttachments(attachments, ['Plan.docx'], undefined, undefined, { 'Plan.docx': 1 });

    expect(states.get('real')).toBe('saved');
    expect(partialSavedNotes(attachments, states, { 'Plan.docx': 1 })).toEqual([]);
  });

  it('the note counts the savable ones only: two real copies and an inline one, one saved, says "1 of 2"', () => {
    const attachments = [
      file('a1', 'chart.png', { contentType: 'image/png' }),
      file('a2', 'chart.png', { contentType: 'image/png' }),
      file('in', 'chart.png', { contentType: 'image/png', isInline: true }),
    ];
    const counts = { 'chart.png': 1 };
    const states = classifySavedAttachments(attachments, ['chart.png'], undefined, undefined, counts);

    expect(stateOf(states, 'a1', 'a2', 'in')).toEqual(['unsaved', 'unsaved', 'notSaveable']);
    expect(partialSavedNotes(attachments, states, counts)).toEqual(['1 of 2 files named chart.png is already saved']);
  });

  it('negative: two real same-name attachments with one saved still say "1 of 2" and both stay tickable', () => {
    const attachments = [file('a1', 'Exhibit.pdf'), file('a2', 'Exhibit.pdf')];
    const counts = { 'Exhibit.pdf': 1 };
    const states = classifySavedAttachments(attachments, ['Exhibit.pdf'], undefined, undefined, counts);

    expect(stateOf(states, 'a1', 'a2')).toEqual(['unsaved', 'unsaved']);
    expect(partialSavedNotes(attachments, states, counts)).toEqual(['1 of 2 files named Exhibit.pdf is already saved']);
    expect(hasUnsavedAttachments(states)).toBe(true);
  });

  it('negative: nothing saved of a repeated name with an inline copy: the one real attachment is unsaved (K = 0)', () => {
    const attachments = [
      file('real', 'chart.png', { contentType: 'image/png' }),
      file('in', 'chart.png', { contentType: 'image/png', isInline: true }),
    ];
    const states = classifySavedAttachments(attachments, [], undefined, undefined, { 'chart.png': 0 });

    expect(stateOf(states, 'real', 'in')).toEqual(['unsaved', 'notSaveable']);
  });
});

describe('the add still sends a hash when the name repeats among ALL the email attachments (task 145 review P2)', () => {
  const capture = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>(
    async (atts): Promise<EmailContentCapture> => ({
      body: '',
      isBodyHtml: true,
      attachments: atts.map(a => ({
        attachmentId: a.id,
        fileName: a.name,
        size: a.size,
        contentType: a.contentType,
        contentBase64: Buffer.from(`BYTES-${a.id}`).toString('base64'),
        isInline: false,
      })),
      selectedAttachmentFileNames: undefined,
      skipped: [],
    })
  );

  beforeEach(() => capture.mockClear());

  it('the one real attachment sharing its name with an inline part is sent with its hash', async () => {
    Object.defineProperty(global.crypto, 'subtle', {
      configurable: true,
      value: { digest: jest.fn(async () => new Uint8Array(32).fill(7).buffer) },
    });
    const attachments = [
      file('real', 'chart.png', { contentType: 'image/png' }),
      file('inline', 'chart.png', { contentType: 'image/png', isInline: true }),
    ];

    const result = await selectAddAttachments(
      { attachmentFileNames: ['chart.png'], attachmentIds: ['real'] },
      attachments,
      capture
    );

    expect(capture).toHaveBeenCalledTimes(1);
    expect(result.selected).toEqual([{ fileName: 'chart.png', contentSha256: '07'.repeat(32) }]);
  });

  it('negative: a name that appears once is still sent by name alone, nothing read', async () => {
    const result = await selectAddAttachments(
      { attachmentFileNames: ['Exhibit.pdf'], attachmentIds: ['only'] },
      [file('only', 'Exhibit.pdf')],
      capture
    );

    expect(capture).not.toHaveBeenCalled();
    expect(result.selected).toEqual([{ fileName: 'Exhibit.pdf' }]);
  });
});
