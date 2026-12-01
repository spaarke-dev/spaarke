/**
 * Document Upload wizard - Add Files step shows what it refuses (#3176).
 *
 * Renders the wizard's real `AddFilesStep` (`src/solutions/DocumentUploadWizard/src/components/AddFilesStep.tsx`) inside a
 * parent that holds state the way `DocumentUploadWizardDialog` does (`addSelectedFiles` is the dialog reducer's own
 * ADD_FILES logic), then picks files through the shared drop zone. It is here, not in the wizard's own suite, because
 * the wizard's Jest runs in a node environment and the DOM tests of code pages live in this package (see
 * `recordFamilyPage.test.tsx`).
 *
 *   - a TXT / PPTX / MSG / EML pick - the four types the wizard lists but the zone did not classify - is added;
 *   - an .exe, or a file over 25 MB, is NOT added, and its name and reason are on screen (it used to vanish);
 *   - a selection that mixes an accepted and a refused file adds the one and shows the other.
 *
 * Classification (ADR-038 section 7): MAINTAIN - the wizard's file-acceptance contract.
 */
import * as React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import {
  AddFilesStep,
  MAX_FILE_SIZE_BYTES,
} from '../../../../../solutions/DocumentUploadWizard/src/components/AddFilesStep';
import { addSelectedFiles } from '../../../../../solutions/DocumentUploadWizard/src/fileSelection';
import type { IFileValidationError, IUploadedFile } from '../components/FileUpload/fileUploadTypes';

// This package's Jest compiles JSX with the classic runtime (`React.createElement`); the wizard's sources are built with
// the automatic runtime and do not import React. Provide it as a global so they run here unchanged (read at render time).
(globalThis as { React?: typeof React }).React = React;

/** Stands in for DocumentUploadWizardDialog: same wiring of the step's callbacks to the same state transitions. */
const Parent: React.FC = () => {
  const [files, setFiles] = React.useState<IUploadedFile[]>([]);
  const [errors, setErrors] = React.useState<IFileValidationError[]>([]);
  return (
    <FluentProvider theme={webLightTheme}>
      <AddFilesStep
        files={files}
        onFilesAdded={(incoming, rejected) => {
          const next = addSelectedFiles(files, incoming, rejected);
          setFiles(next.selectedFiles);
          setErrors(next.validationErrors);
        }}
        onValidationErrors={setErrors}
        onFileRemoved={id => setFiles(f => f.filter(x => x.id !== id))}
        parentEntityName="Matter 1"
        parentEntityType="sprk_matter"
        validationErrors={errors}
        onClearErrors={() => setErrors([])}
      />
    </FluentProvider>
  );
};

function pick(...picked: File[]): void {
  const { container } = render(<Parent />);
  const input = container.querySelector('input[type="file"]') as HTMLInputElement;
  fireEvent.change(input, { target: { files: picked } });
}

describe('DocumentUploadWizard AddFilesStep - file types and rejection messages (#3176)', () => {
  it.each([
    ['notes.txt', 'text/plain'],
    ['deck.pptx', 'application/vnd.openxmlformats-officedocument.presentationml.presentation'],
    ['memo.msg', 'application/vnd.ms-outlook'],
    ['thread.eml', 'message/rfc822'],
  ])('adds %s to the list and shows no error', (name, mime) => {
    pick(new File(['x'], name, { type: mime }));

    expect(screen.getByRole('list', { name: /Uploaded files \(1\)/ })).toBeTruthy();
    expect(screen.getByText(name)).toBeTruthy();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('shows the file name and reason for an unsupported type instead of dropping it silently', () => {
    pick(new File(['x'], 'setup.exe', { type: 'application/x-msdownload' }));

    expect(screen.queryByRole('list', { name: /Uploaded files/ })).toBeNull();
    expect(screen.getByText('setup.exe')).toBeTruthy();
    expect(screen.getByText(/File type not supported/)).toBeTruthy();
  });

  it('shows the size limit for a file over 25 MB', () => {
    const big = new File(['x'], 'huge.pdf', { type: 'application/pdf' });
    Object.defineProperty(big, 'size', { value: MAX_FILE_SIZE_BYTES + 1 });
    pick(big);

    expect(screen.queryByRole('list', { name: /Uploaded files/ })).toBeNull();
    expect(screen.getByText('huge.pdf')).toBeTruthy();
    expect(screen.getByText(/exceeds the 25\.0 MB limit/)).toBeTruthy();
  });

  it('adds the accepted file and still shows the refused one when a selection mixes them', () => {
    pick(
      new File(['x'], 'ok.eml', { type: 'message/rfc822' }),
      new File(['x'], 'bad.exe', { type: 'application/x-msdownload' })
    );

    expect(screen.getByRole('list', { name: /Uploaded files \(1\)/ })).toBeTruthy();
    expect(screen.getByText('ok.eml')).toBeTruthy();
    expect(screen.getByText('bad.exe')).toBeTruthy();
    expect(screen.getByText(/File type not supported/)).toBeTruthy();
  });

  it('dismisses the error message on request', () => {
    pick(new File(['x'], 'setup.exe', { type: 'application/x-msdownload' }));

    fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));

    expect(screen.queryByText('setup.exe')).toBeNull();
  });
});
