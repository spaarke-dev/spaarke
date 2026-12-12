/**
 * Document Upload wizard - Add Files step shows what it refuses (#3176).
 *
 * Renders the wizard's real `AddFilesStep` (`src/solutions/DocumentUploadWizard/src/components/AddFilesStep.tsx`) inside a
 * parent that holds state the way `DocumentUploadWizardDialog` does: the wizard's real `fileReducer`, with the dialog's own
 * dispatches for the step's callbacks. It then picks files through the shared drop zone. It is here, not in the wizard's
 * own suite, because the wizard's Jest runs in a node environment and the DOM tests of code pages live in this package
 * (see `recordFamilyPage.test.tsx`). The dialog's four one-line `useCallback` wrappers are copied below, not imported:
 * importing the dialog pulls in auth and the BFF client.
 *
 *   - a TXT / PPTX / MSG / EML pick - the four types the wizard lists but the zone did not classify - is added;
 *   - an .exe, or a file over 25 MB, is NOT added, and its name and reason are on screen (it used to vanish);
 *   - a selection that mixes an accepted and a refused file adds the one and shows the other;
 *   - a refusal does not outlive the selection it described (next selection, Remove, Dismiss).
 *
 * Classification (ADR-038 section 7): MAINTAIN - the wizard's file-acceptance contract.
 */
import * as React from 'react';
import { render, screen, fireEvent, act } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import {
  AddFilesStep,
  MAX_FILE_SIZE_BYTES,
} from '../../../../../solutions/DocumentUploadWizard/src/components/AddFilesStep';
import { fileReducer, INITIAL_FILE_STATE } from '../../../../../solutions/DocumentUploadWizard/src/fileReducer';
import type { IFileValidationError, IUploadedFile } from '../components/FileUpload/fileUploadTypes';

// This package's Jest compiles JSX with the classic runtime (`React.createElement`); the wizard's sources are built with
// the automatic runtime and do not import React. Provide it as a global so they run here unchanged (read at render time).
(globalThis as { React?: typeof React }).React = React;

/** Stands in for DocumentUploadWizardDialog: the same reducer, the same dispatches for the step's callbacks. */
const Parent: React.FC = () => {
  const [state, dispatch] = React.useReducer(fileReducer, INITIAL_FILE_STATE);
  return (
    <FluentProvider theme={webLightTheme}>
      <AddFilesStep
        files={state.selectedFiles}
        onFilesAdded={(files, rejected) => dispatch({ type: 'ADD_FILES', files, ...(rejected ? { rejected } : {}) })}
        onValidationErrors={errors => dispatch({ type: 'SET_VALIDATION_ERRORS', errors })}
        onFileRemoved={fileId => dispatch({ type: 'REMOVE_FILE', fileId })}
        parentEntityName="Matter 1"
        parentEntityType="sprk_matter"
        validationErrors={state.validationErrors}
        onClearErrors={() => dispatch({ type: 'CLEAR_VALIDATION_ERRORS' })}
      />
    </FluentProvider>
  );
};

const EXE = () => new File(['x'], 'setup.exe', { type: 'application/x-msdownload' });
const EML = () => new File(['x'], 'ok.eml', { type: 'message/rfc822' });

/** The zone remounts its input after every selection, so look it up each time. */
function chooseFiles(container: HTMLElement, ...picked: File[]): void {
  const input = container.querySelector('input[type="file"]') as HTMLInputElement;
  fireEvent.change(input, { target: { files: picked } });
}

function pick(...picked: File[]): HTMLElement {
  const { container } = render(<Parent />);
  chooseFiles(container, ...picked);
  return container;
}

/** Lets the step's end-of-event microtask run. */
const flushMicrotasks = () => act(async () => undefined);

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
    expect(screen.queryByRole('button', { name: 'Dismiss' })).toBeNull();
    expect(screen.queryByText(/not supported/)).toBeNull();
  });

  it('shows the file name and reason for an unsupported type instead of dropping it silently', () => {
    pick(EXE());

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
    pick(EML(), EXE());

    expect(screen.getByRole('list', { name: /Uploaded files \(1\)/ })).toBeTruthy();
    expect(screen.getByText('ok.eml')).toBeTruthy();
    expect(screen.getByText('setup.exe')).toBeTruthy();
    expect(screen.getByText(/File type not supported/)).toBeTruthy();
  });

  it('refuses a server log the browser reports as text/plain', () => {
    pick(new File(['x'], 'server.log', { type: 'text/plain' }));

    expect(screen.queryByRole('list', { name: /Uploaded files/ })).toBeNull();
    expect(screen.getByText('server.log')).toBeTruthy();
  });

  it('dismisses the error message on request', () => {
    pick(EXE());

    fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));

    expect(screen.queryByText('setup.exe')).toBeNull();
  });

  it('removing a file clears a refusal that described an earlier selection', () => {
    const container = pick(EML(), EXE());
    expect(screen.getByText('setup.exe')).toBeTruthy();

    fireEvent.click(screen.getByRole('button', { name: 'Remove ok.eml' }));

    expect(screen.queryByText('setup.exe')).toBeNull();
    expect(container.querySelector('ol')).toBeNull();
  });

  it('a refusal does not leak into the next, fully accepted selection (the end-of-event reset)', async () => {
    const container = pick(EXE());
    expect(screen.getByText('setup.exe')).toBeTruthy();
    await flushMicrotasks();

    chooseFiles(container, EML());

    expect(screen.getByRole('list', { name: /Uploaded files \(1\)/ })).toBeTruthy();
    expect(screen.queryByText('setup.exe')).toBeNull();
  });
});

describe('DocumentUploadWizard AddFilesStep - the optional onValidationErrors prop', () => {
  const renderStep = (onFilesAdded: jest.Mock) =>
    render(
      <FluentProvider theme={webLightTheme}>
        <AddFilesStep
          files={[]}
          onFilesAdded={onFilesAdded}
          onFileRemoved={() => undefined}
          parentEntityName="Matter 1"
          parentEntityType="sprk_matter"
        />
      </FluentProvider>
    ).container;

  it('does not throw when the parent omits it, and still hands the refusals over with the accepted files', () => {
    const onFilesAdded = jest.fn();
    const container = renderStep(onFilesAdded);

    expect(() => chooseFiles(container, EML(), EXE())).not.toThrow();

    const [accepted, rejected] = onFilesAdded.mock.calls[0] as [IUploadedFile[], IFileValidationError[]];
    expect(accepted.map(f => f.name)).toEqual(['ok.eml']);
    expect(rejected.map(e => e.fileName)).toEqual(['setup.exe']);
  });

  it('does not throw for a selection that was only refused', () => {
    const onFilesAdded = jest.fn();
    const container = renderStep(onFilesAdded);

    expect(() => chooseFiles(container, EXE())).not.toThrow();
    expect(onFilesAdded).not.toHaveBeenCalled();
  });
});
