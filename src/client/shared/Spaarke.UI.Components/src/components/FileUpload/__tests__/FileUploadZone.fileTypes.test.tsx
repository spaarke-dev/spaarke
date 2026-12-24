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
import { render, fireEvent, cleanup } from '@testing-library/react';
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

describe('FileUploadZone - the extension decides, MIME only for a file with no extension (#3176)', () => {
  it.each([
    ['server.log', 'text/plain'],
    ['Program.cs', 'text/plain'],
    ['page.mht', 'message/rfc822'],
    ['notes.md', 'text/plain'],
  ])('refuses %s even though the browser reports %s', (name, mime) => {
    const { accepted, errors } = pick(new File(['x'], name, { type: mime }), WIZARD_CONFIG);

    expect(accepted).toEqual([]);
    expect(errors[0][0].fileName).toBe(name);
    expect(errors[0][0].reason).toContain('not supported');
  });

  it('accepts a file with no extension when its MIME type is an accepted type', () => {
    const { accepted, errors } = pick(new File(['x'], 'README', { type: 'text/plain' }), WIZARD_CONFIG);

    expect(errors).toEqual([]);
    expect(accepted[0][0].fileType).toBe('txt');
  });

  it('refuses a file with no extension when its MIME type is not an accepted type', () => {
    const textOnDefaultZone = pick(new File(['x'], 'README', { type: 'text/plain' }));

    expect(textOnDefaultZone.accepted).toEqual([]);
    expect(textOnDefaultZone.errors[0][0].fileName).toBe('README');
  });

  it('accepts a PDF with no extension on the default zone (its MIME type is a default type)', () => {
    const { accepted, errors } = pick(new File(['x'], 'statement', { type: 'application/pdf' }));

    expect(errors).toEqual([]);
    expect(accepted[0][0].fileType).toBe('pdf');
  });

  it('refuses a file whose extension is not accepted even when its MIME type is a default type', () => {
    const { accepted, errors } = pick(new File(['x'], 'statement.bin', { type: 'application/pdf' }));

    expect(accepted).toEqual([]);
    expect(errors[0][0].fileName).toBe('statement.bin');
  });

  it('tags a file by its extension, not by the MIME type the browser reports', () => {
    const { accepted } = pick(new File(['x'], 'brief.pdf', { type: 'text/plain' }), WIZARD_CONFIG);

    expect(accepted[0][0].fileType).toBe('pdf');
  });

  it('keeps a PDF-only zone (the invoice zone) refusing a .docx and a .txt', () => {
    const config = { acceptedExtensions: ['.pdf'], inputAccept: '.pdf,application/pdf' };

    expect(
      pick(
        new File(['x'], 'a.docx', { type: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document' }),
        config
      ).accepted
    ).toEqual([]);
    cleanup();
    expect(pick(new File(['x'], 'a.txt', { type: 'text/plain' }), config).accepted).toEqual([]);
  });
});

describe('FileUploadZone - the size text', () => {
  const textOf = (maxFileSizeBytes?: number) =>
    render(
      <FileUploadZone
        onFilesAccepted={() => undefined}
        onValidationErrors={() => undefined}
        validationConfig={{ acceptedExtensions: ['.xlsx'], maxFileSizeBytes }}
      />
    ).container.textContent;

  it('shows the limit, or no size at all when the caller leaves it to the server', () => {
    expect(textOf(25 * 1024 * 1024)).toContain('Supported: XLSX (max 25.0 MB each)');
    cleanup();
    expect(textOf()).toContain('(max 10.0 MB each)');
    cleanup();
    expect(textOf(Infinity)).toContain('Supported: XLSX');
    expect(textOf(Infinity)).not.toContain('max');
  });

  it('refuses no file for its size with no limit', () => {
    const { accepted, errors } = pick(new File(['x'.repeat(2048)], 'rates.xlsx'), {
      acceptedExtensions: ['.xlsx'],
      maxFileSizeBytes: Infinity,
    });
    expect(errors).toEqual([]);
    expect(accepted).toHaveLength(1);
  });
});

describe('FileUploadZone - the file picker filter (inputAccept)', () => {
  const acceptOf = (config?: IFileValidationConfig): string => {
    const { container } = render(
      <FileUploadZone
        onFilesAccepted={() => undefined}
        onValidationErrors={() => undefined}
        {...(config ? { validationConfig: config } : {})}
      />
    );
    return (container.querySelector('input[type="file"]') as HTMLInputElement).getAttribute('accept') ?? '';
  };

  it('is derived from acceptedExtensions when no inputAccept is given', () => {
    expect(acceptOf({ acceptedExtensions: ['.pdf', '.TXT', '.eml'] })).toBe('.pdf,.txt,.eml');
  });

  it("uses the caller's inputAccept as given", () => {
    expect(acceptOf({ acceptedExtensions: ['.pdf'], inputAccept: '.pdf,application/pdf' })).toBe(
      '.pdf,application/pdf'
    );
  });

  it('keeps the default list when nothing is configured', () => {
    expect(acceptOf()).toContain('.docx');
    expect(acceptOf()).not.toContain('.txt');
    cleanup();
    expect(acceptOf({ maxFileSizeBytes: 5 })).toContain('.xlsx');
  });
});
