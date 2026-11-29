/**
 * Task 145 (follow-up): an attached Outlook ITEM is stored as `{name}.eml` (or `{name}.ics` for a calendar item), so the
 * server's saved names and counts carry the converted name while the pane's attachment carries the raw one ("Meeting").
 * The marks match an attachment against the server's names through its stored-name candidates.
 */
import {
  classifySavedAttachments,
  partialSavedNotes,
  storedNameCandidates,
  storedNameKey,
  storedNameOf,
} from '../savedEmailAttachments';
import type { AttachmentInfo } from '@shared/adapters/types';

const item = (id: string, name: string): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/octet-stream',
  size: 20_000,
  isInline: false,
  attachmentType: 'item',
});
const file = (id: string, name: string): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/pdf',
  size: 20_000,
  isInline: false,
  attachmentType: 'file',
});
const stateOf = (states: Map<string, string>, ...ids: string[]) => ids.map(id => states.get(id));

describe('storedNameCandidates / storedNameOf (task 145)', () => {
  it('a file attachment is stored under its own name; an item without an extension as .eml or .ics; one with it as itself', () => {
    expect(storedNameCandidates(file('f', 'Meeting'))).toEqual(['Meeting']);
    expect(storedNameCandidates(item('i', 'Meeting'))).toEqual(['Meeting.eml', 'Meeting.ics']);
    expect(storedNameCandidates(item('i', 'Meeting.EML'))).toEqual(['Meeting.EML']);
    expect(storedNameCandidates(item('i', 'Invite.ics'))).toEqual(['Invite.ics']);
  });

  it('an item with no saved name is sent as {name}.eml; with a candidate the server lists, that one', () => {
    expect(storedNameOf(item('i', 'Meeting'), undefined)).toBe('Meeting.eml');
    expect(storedNameOf(item('i', 'Meeting'), ['Other.pdf'])).toBe('Meeting.eml');
    expect(storedNameOf(item('i', 'Meeting'), ['MEETING.ICS'])).toBe('Meeting.ics');
    expect(storedNameOf(file('f', 'Meeting'), ['Meeting.eml'])).toBe('Meeting');
  });

  it('an item and a file that are stored under the same name share a key', () => {
    expect(storedNameKey(item('i', 'Meeting'))).toBe(storedNameKey(file('f', 'meeting.EML')));
  });
});

describe('classifySavedAttachments with attached items (task 145)', () => {
  it('an item saved as Meeting.eml shows saved; saved as Meeting.ics shows saved too', () => {
    expect(stateOf(classifySavedAttachments([item('i', 'Meeting')], ['Meeting.eml']), 'i')).toEqual(['saved']);
    expect(stateOf(classifySavedAttachments([item('i', 'Meeting')], ['Meeting.ics']), 'i')).toEqual(['saved']);
  });

  it('an item nothing is saved for is unsaved (before: it was never matched, and an item saved as .eml showed unsaved)', () => {
    expect(stateOf(classifySavedAttachments([item('i', 'Meeting')], ['Other.pdf']), 'i')).toEqual(['unsaved']);
  });

  it('negative: a FILE attachment named "Meeting" is unaffected — only a saved "Meeting" marks it', () => {
    expect(stateOf(classifySavedAttachments([file('f', 'Meeting')], ['Meeting.eml']), 'f')).toEqual(['unsaved']);
    expect(stateOf(classifySavedAttachments([file('f', 'Meeting')], ['Meeting']), 'f')).toEqual(['saved']);
  });

  it('an item a queued add names by its stored name shows "Adding…"', () => {
    expect(stateOf(classifySavedAttachments([item('i', 'Meeting')], [], undefined, ['Meeting.eml']), 'i')).toEqual([
      'adding',
    ]);
  });

  it('counts: two items of one name with one saved are both tickable with the note; with two saved, both saved', () => {
    const items = [item('i1', 'Meeting'), item('i2', 'Meeting')];
    const partial = { 'Meeting.eml': 1 };
    const states = classifySavedAttachments(items, ['Meeting.eml'], undefined, undefined, partial);
    expect(stateOf(states, 'i1', 'i2')).toEqual(['unsaved', 'unsaved']);
    expect(partialSavedNotes(items, states, partial)).toEqual(['1 of 2 files named Meeting is already saved']);
    const all = { 'Meeting.eml': 2 };
    expect(stateOf(classifySavedAttachments(items, ['Meeting.eml'], undefined, undefined, all), 'i1', 'i2')).toEqual([
      'saved',
      'saved',
    ]);
  });

  it('counts: an item and a file stored under the same name are counted together', () => {
    const mixed = [item('i', 'Meeting'), file('f', 'Meeting.eml')];
    const states = classifySavedAttachments(mixed, ['Meeting.eml'], undefined, undefined, { 'Meeting.eml': 1 });
    expect(stateOf(states, 'i', 'f')).toEqual(['unsaved', 'unsaved']);
    expect(partialSavedNotes(mixed, states, { 'Meeting.eml': 1 })).toHaveLength(1);
  });
});
