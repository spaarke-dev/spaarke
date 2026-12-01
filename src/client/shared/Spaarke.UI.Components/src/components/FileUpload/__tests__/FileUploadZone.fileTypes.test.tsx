/**
 * FileUploadZone.fileTypes.test.tsx - a type a caller configures is a type the zone accepts (#3176).
 *
 * The Document Upload wizard lists PDF, DOCX, XLSX, PPTX, TXT, MSG and EML, but the zone only knew how to classify
 * the first three: a TXT file failed `resolveFileType`, came back as a validation error and, because the wizard did
 * not show those, vanished. These tests pin the three halves of the contract:
 *   1. every extension a caller configures and the zone recognizes is accepted, and carries its own fileType;
 *   2. a type the caller did NOT configure is rejected through `onValidationErrors` - including by MIME type, so
 *      widening the MIME map does not widen the default (PDF/DOCX/XLSX) zone;
 *   3. size and unrecognized-extension rejections still reach `onValidationErrors` with a reason.
 *
 * Classification (ADR-038 section 7): MAINTAIN - the shared drop zone's acceptance contract.
 */
import * as React from 'react';
import { render, fireEvent } from '@testing-library/react';
import { FileUploadZone } from '../FileUploadZone';
import type { IFileValidationConfig, IFileValidationError, IUploadedFile, UploadedFileType } from '../fileUploadTypes';

const WIZARD_CONFIG: IFileValidationConfig = {
  maxFileSizeBytes: 25 * 1024 * 1024,
  acceptedExtensions: ['.pdf', '.docx', '.xlsx', '.pptx', '.txt', '.msg', '.eml'],
};

function pick(file: File, config?: IFileValidationConfig) {
  const accepted: IUploadedFile[][] = [];
  const errors: IFileValidationError[][] = [];
  const { container } = render(
    <FileUploadZone
      onFilesAccepted={f => accepted.push(f)}
      onValidationErrors={e => errors.push(e)}
      {...(config ? { validationConfig: config } : {})}
    />
  );
  const input = container.querySelector('input[type="file"]') as HTMLInputElement;
  fireEvent.change(input, { target: { files: [file] } });
  return { accepted, errors };
}

describe('FileUploadZone - configured file types (#3176)', () => {
  const cases: Array<[string, string, UploadedFileType]> = [
    ['notes.txt', 'text/plain', 'txt'],
    ['deck.pptx', 'application/vnd.openxmlformats-officedocument.presentationml.presentation', 'pptx'],
    ['memo.msg', 'application/vnd.ms-outlook', 'msg'],
    ['thread.eml', 'message/rfc822', 'eml'],
    // Browsers often report no MIME type for .msg / .eml - the extension alone must resolve them.
    ['memo-no-mime.msg', '', 'msg'],
    ['thread-no-mime.eml', '', 'eml'],
    ['plain-no-mime.txt', '', 'txt'],
    ['slides-no-mime.pptx', '', 'pptx'],
    ['brief.pdf', 'application/pdf', 'pdf'],
  ];

  it.each(cases)('accepts %s (%s) when configured and tags it %s', (name, mime, expected) => {
    const { accepted, errors } = pick(new File(['x'], name, { type: mime }), WIZARD_CONFIG);

    expect(errors).toEqual([]);
    expect(accepted).toHaveLength(1);
    expect(accepted[0]).toHaveLength(1);
    expect(accepted[0][0].fileType).toBe(expected);
    expect(accepted[0][0].name).toBe(name);
  });

  it('rejects a type the caller did not configure, by extension, with a reason naming the accepted types', () => {
    const { accepted, errors } = pick(new File(['x'], 'notes.txt', { type: 'text/plain' }), {
      acceptedExtensions: ['.pdf'],
    });

    expect(accepted).toEqual([]);
    expect(errors).toHaveLength(1);
    expect(errors[0][0].fileName).toBe('notes.txt');
    expect(errors[0][0].reason).toContain('not supported');
    expect(errors[0][0].reason).toContain('PDF');
  });

  it.each([
    ['notes.txt', 'text/plain'],
    ['deck.pptx', 'application/vnd.openxmlformats-officedocument.presentationml.presentation'],
    ['memo.msg', 'application/vnd.ms-outlook'],
    ['thread.eml', 'message/rfc822'],
  ])('keeps %s out of the default (PDF/DOCX/XLSX) zone even though its MIME type is recognized', (name, mime) => {
    const { accepted, errors } = pick(new File(['x'], name, { type: mime }));

    expect(accepted).toEqual([]);
    expect(errors).toHaveLength(1);
    expect(errors[0][0].fileName).toBe(name);
  });

  it('still accepts the default types in the default zone', () => {
    const { accepted, errors } = pick(new File(['x'], 'a.docx', { type: '' }));

    expect(errors).toEqual([]);
    expect(accepted[0][0].fileType).toBe('docx');
  });

  it('rejects an unlisted extension (.exe) with an error', () => {
    const { accepted, errors } = pick(
      new File(['x'], 'setup.exe', { type: 'application/x-msdownload' }),
      WIZARD_CONFIG
    );

    expect(accepted).toEqual([]);
    expect(errors[0][0].fileName).toBe('setup.exe');
    expect(errors[0][0].reason).toContain('not supported');
  });

  it('rejects a file over the configured size limit with the limit in the reason', () => {
    const big = new File(['x'], 'big.txt', { type: 'text/plain' });
    Object.defineProperty(big, 'size', { value: 26 * 1024 * 1024 });
    const { accepted, errors } = pick(big, WIZARD_CONFIG);

    expect(accepted).toEqual([]);
    expect(errors[0][0].fileName).toBe('big.txt');
    expect(errors[0][0].reason).toContain('25.0 MB');
  });

  it('reports refused and accepted files of one selection through their own callbacks', () => {
    const accepted: IUploadedFile[][] = [];
    const errors: IFileValidationError[][] = [];
    const { container } = render(
      <FileUploadZone
        onFilesAccepted={f => accepted.push(f)}
        onValidationErrors={e => errors.push(e)}
        validationConfig={WIZARD_CONFIG}
      />
    );
    const input = container.querySelector('input[type="file"]') as HTMLInputElement;
    fireEvent.change(input, {
      target: {
        files: [
          new File(['x'], 'ok.eml', { type: 'message/rfc822' }),
          new File(['x'], 'bad.exe', { type: 'application/x-msdownload' }),
        ],
      },
    });

    expect(accepted[0].map(f => f.name)).toEqual(['ok.eml']);
    expect(errors[0].map(e => e.fileName)).toEqual(['bad.exe']);
  });
});
