/**
 * SendEmailFollowOnStep.wizardFiles.test.tsx - #3897.
 *
 * The create wizards' Send Email step lists the files the user added in the wizard's files step, each with an include
 * box (default included), and lifts the choice (`excludedWizardFileIds`) so the wizard's Finish can attach the chosen
 * ones. The composer is replaced by a probe, so the test states what the composer reports.
 */
import * as React from 'react';
import { act, fireEvent, screen } from '@testing-library/react';
import { renderWithProviders } from '../../../../__mocks__/pcfMocks';
import type { EmailComposerState, IEmailComposerProps } from '../../../EmailComposer/EmailComposer.types';
import { EMPTY_COMPOSED_EMAIL } from '../../../EmailComposer/composeOnlySend';
import type { IComposedEmail, IWizardEmailFile } from '../../../EmailComposer/composeOnlySend';

const probe: { props: IEmailComposerProps[] } = { props: [] };
jest.mock('../../../EmailComposer/EmailComposer', () => ({
  EmailComposer: (props: IEmailComposerProps) => {
    probe.props.push(props);
    return null;
  },
}));

// Imported after the mock so the step renders the probe.
import { SendEmailFollowOnStep } from '../SendEmailFollowOnStep';

const FILES: IWizardEmailFile[] = [
  { id: 'f-1', name: 'brief.pdf', sizeBytes: 10 },
  { id: 'f-2', name: 'terms.docx', sizeBytes: 20 },
];

const BASE: IComposedEmail = {
  ...EMPTY_COMPOSED_EMAIL,
  to: [{ email: 'client@acme.example', resolved: false }],
  subject: 'New matter',
  body: 'Hello',
  bodyFormat: 'HTML',
};

const Host: React.FC<{
  initial: IComposedEmail;
  files?: IWizardEmailFile[];
  onChange: jest.Mock;
}> = ({ initial, files, onChange }) => {
  const [value, setValue] = React.useState(initial);
  return (
    <SendEmailFollowOnStep
      value={value}
      onChange={next => {
        setValue(next);
        onChange(next);
      }}
      wizardFiles={files}
    />
  );
};

function render(initial: IComposedEmail, files: IWizardEmailFile[] | undefined, onChange = jest.fn()) {
  renderWithProviders(<Host initial={initial} files={files} onChange={onChange} />);
  return onChange;
}

// Fluent's Checkbox puts extra props (the test id) on its <input>.
const box = (id: string) => screen.getByTestId(`wizard-file-${id}`) as HTMLInputElement;

beforeEach(() => {
  probe.props = [];
});

describe('SendEmailFollowOnStep wizard files (#3897)', () => {
  it('lists each file the wizard holds, all included by default', () => {
    render(BASE, FILES);

    expect(screen.getByTestId('wizard-files')).toBeInTheDocument();
    expect(screen.getByText('brief.pdf')).toBeInTheDocument();
    expect(screen.getByText('terms.docx')).toBeInTheDocument();
    expect(box('f-1').checked).toBe(true);
    expect(box('f-2').checked).toBe(true);
  });

  it('shows no list when the wizard has no files', () => {
    render(BASE, []);
    expect(screen.queryByTestId('wizard-files')).toBeNull();
  });

  it('unticking a file lifts the exclusion; ticking it again clears it', () => {
    const onChange = render(BASE, FILES);

    fireEvent.click(box('f-2'));
    expect(onChange).toHaveBeenLastCalledWith(expect.objectContaining({ excludedWizardFileIds: ['f-2'] }));
    expect(box('f-2').checked).toBe(false);
    expect(box('f-1').checked).toBe(true);

    fireEvent.click(box('f-2'));
    expect(onChange).toHaveBeenLastCalledWith(expect.objectContaining({ excludedWizardFileIds: [] }));
    expect(box('f-2').checked).toBe(true);
  });

  it('restores the choice when the step opens again (Back then Next)', () => {
    render({ ...BASE, excludedWizardFileIds: ['f-1'] }, FILES);

    expect(box('f-1').checked).toBe(false);
    expect(box('f-2').checked).toBe(true);
  });

  it('keeps the choice when the composer reports a change', () => {
    const onChange = render(BASE, FILES);
    fireEvent.click(box('f-1'));

    // The composer reports an edit: the lifted email carries the choice along.
    act(() => {
      lastProps().onStateChange?.({
        ...BASE,
        subject: 'Edited',
        attachments: [],
      } as unknown as EmailComposerState);
    });

    expect(onChange).toHaveBeenLastCalledWith(
      expect.objectContaining({ subject: 'Edited', excludedWizardFileIds: ['f-1'] })
    );
  });

  it('leaves the composer starting values alone: wizard files are not composer attachments', () => {
    render(BASE, FILES);
    expect(lastProps().initialAttachments).toEqual([]);
  });
});

const lastProps = () => probe.props[probe.props.length - 1];
