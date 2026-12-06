/**
 * Task 145 review: a cloud-link attachment is never saved by any path (the pane skips it on every save), so once the saved
 * names are known it is `notSaveable`: never "saved", never "unsaved", never counted toward the saved bar's warning. A cloud
 * link sharing its name with a real attachment leaves that attachment's marks as they were.
 */
import { classifySavedAttachments, hasUnsavedAttachments, partialSavedNotes } from '../savedEmailAttachments';
import type { AttachmentInfo } from '@shared/adapters/types';

const att = (id: string, name: string, extra: Partial<AttachmentInfo> = {}): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/pdf',
  size: 20_000,
  isInline: false,
  attachmentType: 'file',
  ...extra,
});
const cloud = (id: string, name: string) => att(id, name, { attachmentType: 'cloud', size: 120 });

describe('a cloud-link attachment is notSaveable (task 145 review)', () => {
  it('a cloud-only email: the link is notSaveable and the saved bar does not warn (nothing saved yet)', () => {
    const states = classifySavedAttachments([cloud('c1', 'Plan.docx')], [], undefined, undefined, {});
    expect(states.get('c1')).toBe('notSaveable');
    expect(hasUnsavedAttachments(states)).toBe(false);
  });

  it('without counts (name rule) it is notSaveable too, and does not warn', () => {
    const states = classifySavedAttachments([cloud('c1', 'Plan.docx')], []);
    expect(states.get('c1')).toBe('notSaveable');
    expect(hasUnsavedAttachments(states)).toBe(false);
  });

  it('a cloud link with the name of a saved file is not "saved" either', () => {
    const states = classifySavedAttachments([cloud('c1', 'Plan.docx')], ['Plan.docx']);
    expect(states.get('c1')).toBe('notSaveable');
  });

  it('a real same-name counterpart keeps its marks: saved once, it is saved and nothing warns', () => {
    const attachments = [att('real', 'Plan.docx'), cloud('link', 'Plan.docx')];
    const counts = { 'Plan.docx': 1 };
    const states = classifySavedAttachments(attachments, ['Plan.docx'], undefined, undefined, counts);
    expect(states.get('real')).toBe('saved');
    expect(states.get('link')).toBe('notSaveable');
    expect(hasUnsavedAttachments(states)).toBe(false);
    expect(partialSavedNotes(attachments, states, counts)).toEqual([]);
  });

  it('negative: a real same-name counterpart not yet saved is unsaved (and warns), the link still notSaveable', () => {
    const attachments = [att('real', 'Plan.docx'), cloud('link', 'Plan.docx')];
    const states = classifySavedAttachments(attachments, [], undefined, undefined, { 'Plan.docx': 0 });
    expect(states.get('real')).toBe('unsaved');
    expect(states.get('link')).toBe('notSaveable');
    expect(hasUnsavedAttachments(states)).toBe(true);
  });

  it('negative: with the saved names not determined it stays unknown (no claim either way)', () => {
    const states = classifySavedAttachments([cloud('c1', 'Plan.docx')], undefined);
    expect(states.get('c1')).toBe('unknown');
  });
});
