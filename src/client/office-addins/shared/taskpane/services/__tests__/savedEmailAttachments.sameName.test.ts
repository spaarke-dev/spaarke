/**
 * Task 145: two different attachments of one name in one email (two `image001.png`). The server lists how many saved
 * attachment documents of each name it holds (`savedAttachmentCounts`); the pane marks by COUNT:
 * - count >= attachments of that name → all of that name saved;
 * - count 0 / name not listed → unsaved;
 * - in between → every attachment of the name stays tickable, with one line "1 of 2 files named … is already saved";
 * - no counts (an older server) → the name marks of task 141, unchanged.
 */
import {
  classifySavedAttachments,
  countNotAdded,
  describePartiallySaved,
  partialSavedNotes,
} from '../savedEmailAttachments';
import type { AttachmentInfo } from '@shared/adapters/types';

const att = (id: string, name: string): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/pdf',
  size: 20_000,
  isInline: false,
  attachmentType: 'file',
});

const TWO = [att('a1', 'Exhibit.pdf'), att('a2', 'Exhibit.pdf'), att('b', 'Other.pdf')];
const stateOf = (states: Map<string, string>, ...ids: string[]) => ids.map(id => states.get(id));

describe('classifySavedAttachments with per-name counts (task 145)', () => {
  it('count >= attachments of the name: every attachment of that name is saved', () => {
    const states = classifySavedAttachments(TWO, ['Exhibit.pdf'], undefined, undefined, { 'Exhibit.pdf': 2 });
    expect(stateOf(states, 'a1', 'a2', 'b')).toEqual(['saved', 'saved', 'unsaved']);
  });

  it('count 0 (or a name the counts do not list): unsaved — nothing is saved', () => {
    expect(stateOf(classifySavedAttachments(TWO, [], undefined, undefined, { 'Exhibit.pdf': 0 }), 'a1', 'a2')).toEqual([
      'unsaved',
      'unsaved',
    ]);
    expect(stateOf(classifySavedAttachments(TWO, [], undefined, undefined, {}), 'a1', 'a2')).toEqual([
      'unsaved',
      'unsaved',
    ]);
  });

  it('a count between 0 and the number of attachments of that name: both stay unsaved (tickable), by the server count', () => {
    // Before task 145 the name alone said "saved" for both, so the unsaved one could never be ticked.
    const states = classifySavedAttachments(TWO, ['Exhibit.pdf'], undefined, undefined, { 'Exhibit.pdf': 1 });
    expect(stateOf(states, 'a1', 'a2')).toEqual(['unsaved', 'unsaved']);
  });

  it('the keys are case-insensitive, like the names', () => {
    const states = classifySavedAttachments(TWO, ['EXHIBIT.PDF'], undefined, undefined, { 'EXHIBIT.PDF': 2 });
    expect(stateOf(states, 'a1', 'a2')).toEqual(['saved', 'saved']);
  });

  it('no counts (an older server): the name marks of task 141, unchanged', () => {
    const states = classifySavedAttachments(TWO, ['Exhibit.pdf']);
    expect(stateOf(states, 'a1', 'a2', 'b')).toEqual(['saved', 'saved', 'unsaved']);
  });

  it('a name the counts do not mention keeps the name rule', () => {
    const states = classifySavedAttachments(TWO, ['Exhibit.pdf', 'Other.pdf'], undefined, undefined, {
      'Exhibit.pdf': 1,
    });
    expect(stateOf(states, 'a1', 'a2', 'b')).toEqual(['unsaved', 'unsaved', 'saved']);
  });

  it('counts without names are ignored: nothing is determined, so every attachment is unknown', () => {
    const states = classifySavedAttachments(TWO, undefined, undefined, undefined, { 'Exhibit.pdf': 2 });
    expect(stateOf(states, 'a1', 'a2', 'b')).toEqual(['unknown', 'unknown', 'unknown']);
  });

  it('a name an add is still creating stays "adding" for both while it is only partly saved', () => {
    const states = classifySavedAttachments(TWO, ['Exhibit.pdf'], undefined, ['Exhibit.pdf'], { 'Exhibit.pdf': 1 });
    expect(stateOf(states, 'a1', 'a2')).toEqual(['adding', 'adding']);
  });
});

describe('partialSavedNotes (task 145)', () => {
  it('words the note exactly: "{K} of {N} files named {name} is already saved"', () => {
    expect(describePartiallySaved('image001.png', 1, 2)).toBe('1 of 2 files named image001.png is already saved');
  });

  it('gives one note per name only partly saved, in the email order', () => {
    const attachments = [
      att('a1', 'image001.png'),
      att('a2', 'image001.png'),
      att('b1', 'Doc.pdf'),
      att('b2', 'doc.pdf'),
      att('b3', 'DOC.PDF'),
      att('c', 'Solo.pdf'),
    ];
    const counts = { 'image001.png': 1, 'Doc.pdf': 2, 'Solo.pdf': 1 };
    const states = classifySavedAttachments(attachments, Object.keys(counts), undefined, undefined, counts);
    expect(partialSavedNotes(attachments, states, counts)).toEqual([
      '1 of 2 files named image001.png is already saved',
      '2 of 3 files named Doc.pdf is already saved',
    ]);
  });

  it('negatives: all saved, none saved, no counts, and a name being added give no note', () => {
    const states = (counts: Record<string, number>, adding?: string[]) =>
      classifySavedAttachments(TWO, Object.keys(counts), undefined, adding, counts);
    expect(partialSavedNotes(TWO, states({ 'Exhibit.pdf': 2 }), { 'Exhibit.pdf': 2 })).toEqual([]);
    expect(partialSavedNotes(TWO, states({ 'Exhibit.pdf': 0 }), { 'Exhibit.pdf': 0 })).toEqual([]);
    expect(partialSavedNotes(TWO, states({ 'Exhibit.pdf': 1 }), undefined)).toEqual([]);
    expect(partialSavedNotes(TWO, states({ 'Exhibit.pdf': 1 }, ['Exhibit.pdf']), { 'Exhibit.pdf': 1 })).toEqual([]);
  });
});

describe('countNotAdded (task 145)', () => {
  it('with counts before and after, a name is added only when its count grew', () => {
    expect(countNotAdded(['Exhibit.pdf'], ['Exhibit.pdf'], { 'Exhibit.pdf': 1 }, { 'Exhibit.pdf': 1 })).toBe(1);
    expect(countNotAdded(['Exhibit.pdf'], ['Exhibit.pdf'], { 'Exhibit.pdf': 1 }, { 'Exhibit.pdf': 2 })).toBe(0);
    expect(countNotAdded(['New.pdf'], ['New.pdf'], { 'Exhibit.pdf': 1 }, { 'Exhibit.pdf': 1, 'New.pdf': 1 })).toBe(0);
  });

  it('without counts it is the name rule: a name the server does not list is not added', () => {
    expect(countNotAdded(['A.pdf', 'B.pdf'], ['A.pdf'], undefined, undefined)).toBe(1);
    expect(countNotAdded(['A.pdf'], ['a.pdf'], { 'A.pdf': 1 }, undefined)).toBe(0);
  });
});
