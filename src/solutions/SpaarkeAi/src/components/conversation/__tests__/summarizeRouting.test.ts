/**
 * summarizeRouting — the transcript lines about the session files of a dispatched result.
 */

import { addSourceFileLines } from '../summarizeRouting';

describe('addSourceFileLines', () => {
  it('heads a summary with the files it was made from and follows it with each note', () => {
    expect(
      addSourceFileLines('The summary.', {
        consumerType: 'chat-summarize',
        sourceFiles: ['lease.pdf', 'annex.pdf'],
        fileNotes: ['First note.', 'Second note.'],
      })
    ).toBe('Summary of **lease.pdf**, **annex.pdf**\n\nThe summary.\n\nFirst note.\n\nSecond note.');
  });

  it('keeps the markdown characters of a file name as they are written', () => {
    expect(
      addSourceFileLines('Text.', { consumerType: 'chat-summarize', sourceFiles: ['a*b_[1].pdf'] })
    ).toBe('Summary of **a\\*b\\_\\[1\\].pdf**\n\nText.');
  });

  it('shows only the notes for another consumer type', () => {
    expect(
      addSourceFileLines('Text.', { consumerType: 'draft-memo', sourceFiles: ['lease.pdf'], fileNotes: ['A note.'] })
    ).toBe('Text.\n\nA note.');
  });

  it('leaves a result without session files as it is', () => {
    expect(addSourceFileLines('Text.', { consumerType: 'chat-summarize' })).toBe('Text.');
  });
});
