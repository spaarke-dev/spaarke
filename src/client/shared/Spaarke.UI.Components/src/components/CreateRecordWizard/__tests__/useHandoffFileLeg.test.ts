/**
 * handoffFileToUploaded - an archived email handed off from the Assistant is tagged as an email (#3176).
 *
 * `.eml` used to be tagged 'docx' because the file-type union had no email member; `fileType` only picks the row's icon
 * (UploadedFileList), so the tag is now the real one. Extensions the Add file(s) step does not take stay skipped.
 *
 * Classification (ADR-038 section 7): MAINTAIN - the hand-off file leg's mapping.
 */
import { handoffFileToUploaded } from '../useHandoffFileLeg';

describe('handoffFileToUploaded', () => {
  it('tags a raw .eml as eml', () => {
    const out = handoffFileToUploaded(new File(['x'], 'Re: brief.EML', { type: 'message/rfc822' }));

    expect(out?.fileType).toBe('eml');
    expect(out?.name).toBe('Re: brief.EML');
  });

  it.each([
    ['a.pdf', 'pdf'],
    ['a.docx', 'docx'],
    ['a.xlsx', 'xlsx'],
  ])('still tags %s as %s', (name, expected) => {
    expect(handoffFileToUploaded(new File(['x'], name))?.fileType).toBe(expected);
  });

  it('skips an extension the step does not take', () => {
    expect(handoffFileToUploaded(new File(['x'], 'a.txt'))).toBeNull();
  });
});
