/**
 * DocumentSubjectPicker - unit tests (spaarke-intake-pipeline-r1 task 021c-6, design notes/021c-design.md section 8).
 *
 * Covers: one row per file with type / confidence / status; a spinner for a pending row and no tick for it; "Couldn't classify"
 * for unreadable and unavailable rows; the inline warning and the optional reason box only for a ticked classifier row that
 * did not match; the 4th tick refused with a message; the reason capped at 1000 characters; and the pure pre-tick rule. Task 021
 * review: a row the review cannot read (`reviewable` false) cannot be ticked, is never pre-ticked and says why.
 */
import '@testing-library/jest-dom';
import * as React from 'react';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import {
  DocumentSubjectPicker,
  DEFAULT_NOT_REVIEWABLE_MESSAGE,
  MAX_REASON_LENGTH,
  storedReasonLength,
  fitReason,
  applySuggestedSelection,
  needsAssertion,
  type DocumentSubjectPickerProps,
  type DocumentSubjectRow,
} from '../index';

const row = (over: Partial<DocumentSubjectRow> & { documentId: string }): DocumentSubjectRow => ({
  fileName: `${over.documentId}.docx`,
  status: 'classified',
  typeLabel: 'Non-Disclosure Agreement',
  confidence: 0.93,
  matchesRequestType: true,
  suggested: true,
  source: 'classifier',
  reviewable: true,
  ...over,
});

const NDA = row({ documentId: 'd1', fileName: 'Contoso NDA.docx' });
const MSA = row({
  documentId: 'd2',
  fileName: 'Contoso MSA.docx',
  typeLabel: 'Contract',
  confidence: 0.81,
  matchesRequestType: false,
  suggested: false,
});

/** Renders with state held by the test, as a host would. */
function Harness(props: Partial<DocumentSubjectPickerProps> & Pick<DocumentSubjectPickerProps, 'rows'>) {
  const {
    rows,
    selectedIds: initialSelected = [],
    reasons: initialReasons = {},
    onSelectionChange,
    onReasonChange,
    ...rest
  } = props;
  const [selected, setSelected] = React.useState<string[]>(initialSelected as string[]);
  const [reasons, setReasons] = React.useState<Record<string, string>>(initialReasons as Record<string, string>);
  return (
    <FluentProvider theme={webLightTheme}>
      <DocumentSubjectPicker
        requestTypeLabel="non-disclosure agreement"
        onSelectionChange={ids => {
          onSelectionChange?.(ids);
          setSelected(ids);
        }}
        onReasonChange={(id, text) => {
          onReasonChange?.(id, text);
          setReasons(r => ({ ...r, [id]: text }));
        }}
        {...rest}
        rows={rows}
        selectedIds={selected}
        reasons={reasons}
      />
    </FluentProvider>
  );
}

const box = (fileName: string): HTMLInputElement => screen.getByRole('checkbox', { name: `Choose ${fileName}` });

describe('DocumentSubjectPicker', () => {
  it('shows one row per file with its type, confidence and status', () => {
    render(<Harness rows={[NDA, MSA]} selectedIds={['d1']} />);
    expect(screen.getByText('Contoso NDA.docx')).toBeInTheDocument();
    expect(screen.getByText('Non-Disclosure Agreement')).toBeInTheDocument();
    expect(screen.getByText('93%')).toBeInTheDocument();
    expect(screen.getByText('Suggested')).toBeInTheDocument();
    expect(screen.getByText('Contract')).toBeInTheDocument();
    expect(screen.getByText('81%')).toBeInTheDocument();
    expect(screen.getByText('1 of 3 selected')).toBeInTheDocument();
  });

  it('shows a ticked row ticked and an unticked row unticked', () => {
    render(<Harness rows={[NDA, MSA]} selectedIds={['d1']} />);
    expect(box('Contoso NDA.docx')).toBeChecked();
    expect(box('Contoso MSA.docx')).not.toBeChecked();
  });

  it('a pending row shows a spinner and cannot be ticked', () => {
    const pending = row({
      documentId: 'p1',
      fileName: 'Draft.docx',
      status: 'pending',
      typeLabel: null,
      confidence: null,
    });
    render(<Harness rows={[pending]} />);
    expect(screen.getByText('Checking…')).toBeInTheDocument();
    expect(box('Draft.docx')).toBeDisabled();
    fireEvent.click(box('Draft.docx'));
    expect(box('Draft.docx')).not.toBeChecked();
  });

  it.each(['unreadable', 'unavailable'] as const)(
    'a %s row says "Couldn’t classify" and can still be ticked',
    status => {
      const r = row({
        documentId: 'u1',
        fileName: 'Scan.pdf',
        status,
        typeLabel: null,
        confidence: null,
        matchesRequestType: false,
        suggested: false,
      });
      render(<Harness rows={[r]} />);
      expect(screen.getByText('Couldn’t classify')).toBeInTheDocument();
      fireEvent.click(box('Scan.pdf'));
      expect(box('Scan.pdf')).toBeChecked();
    }
  );

  it('ticking a classifier row that did not match shows the warning and an optional reason box', () => {
    render(<Harness rows={[NDA, MSA]} selectedIds={['d1']} />);
    expect(screen.queryByText(/Not recognised as a/)).toBeNull();
    fireEvent.click(box('Contoso MSA.docx'));
    expect(
      screen.getByText('Not recognised as a non-disclosure agreement — it will still be reviewed')
    ).toBeInTheDocument();
    expect(screen.getByLabelText('Why is this a non-disclosure agreement? (optional)')).toBeInTheDocument();
    // unticking removes both
    fireEvent.click(box('Contoso MSA.docx'));
    expect(screen.queryByText(/Not recognised as a/)).toBeNull();
  });

  it('a ticked, matching row has no warning and no reason box', () => {
    render(<Harness rows={[NDA]} selectedIds={['d1']} />);
    expect(screen.queryByText(/Not recognised as a/)).toBeNull();
    expect(screen.queryByLabelText(/Why is this a/)).toBeNull();
  });

  it('a profile-sourced row (a request type with no classifier) never shows the warning', () => {
    const generic = row({
      documentId: 'g1',
      fileName: 'Notes.docx',
      typeLabel: 'Letter',
      confidence: null,
      matchesRequestType: false,
      suggested: false,
      source: 'profile',
    });
    render(<Harness rows={[generic]} />);
    fireEvent.click(box('Notes.docx'));
    expect(box('Notes.docx')).toBeChecked();
    expect(screen.queryByText(/Not recognised as a/)).toBeNull();
  });

  it('typing a reason reports it by document id and caps it at the limit', () => {
    const onReasonChange = jest.fn();
    render(<Harness rows={[MSA]} selectedIds={['d2']} onReasonChange={onReasonChange} />);
    const textarea = screen.getByLabelText(/Why is this a/) as HTMLTextAreaElement;
    expect(textarea.maxLength).toBe(MAX_REASON_LENGTH);
    fireEvent.change(textarea, { target: { value: 'x'.repeat(MAX_REASON_LENGTH + 5) } });
    expect(onReasonChange).toHaveBeenCalledWith('d2', 'x'.repeat(MAX_REASON_LENGTH));
  });

  it('counts a note as the server stores it: an apostrophe or non-ASCII letter is 1, a quote is 2', () => {
    const note = 'don\'t ’café’ & "x"';
    expect(storedReasonLength(note)).toBe(note.length + 2);
    expect(storedReasonLength('  ' + note + '  ')).toBe(note.length + 2);
    // An emoji is stored as two six-character escapes, so it counts 12, as the server counts it.
    expect(storedReasonLength('ok \u{1F600}')).toBe(3 + 12);
    render(<Harness rows={[MSA]} selectedIds={['d2']} reasons={{ d2: note }} />);
    expect(screen.getByText(`${note.length + 2} / ${MAX_REASON_LENGTH}`)).toBeInTheDocument();
  });

  it('keeps 150 apostrophes whole but cuts quotes at 75, so a note it allows is never cut by the server', () => {
    const onReasonChange = jest.fn();
    render(<Harness rows={[MSA]} selectedIds={['d2']} onReasonChange={onReasonChange} />);
    const textarea = screen.getByLabelText(/Why is this a/) as HTMLTextAreaElement;
    fireEvent.change(textarea, { target: { value: "'".repeat(MAX_REASON_LENGTH) } });
    expect(onReasonChange).toHaveBeenLastCalledWith('d2', "'".repeat(MAX_REASON_LENGTH));
    fireEvent.change(textarea, { target: { value: '"'.repeat(MAX_REASON_LENGTH) } });
    expect(onReasonChange).toHaveBeenLastCalledWith('d2', '"'.repeat(MAX_REASON_LENGTH / 2));
    expect(fitReason('x'.repeat(149) + '"')).toBe('x'.repeat(149));
  });

  it('shows the reason it was given', () => {
    render(<Harness rows={[MSA]} selectedIds={['d2']} reasons={{ d2: 'It is the NDA annex.' }} />);
    expect((screen.getByLabelText(/Why is this a/) as HTMLTextAreaElement).value).toBe('It is the NDA annex.');
  });

  it('blocks a 4th tick with a message and leaves the selection unchanged', () => {
    const rows = ['a', 'b', 'c', 'd'].map(id => row({ documentId: id, fileName: `${id}.docx`, suggested: false }));
    const onSelectionChange = jest.fn();
    render(<Harness rows={rows} selectedIds={['a', 'b', 'c']} onSelectionChange={onSelectionChange} />);
    fireEvent.click(box('d.docx'));
    expect(screen.getByRole('status')).toHaveTextContent('You can choose up to 3 documents');
    expect(box('d.docx')).not.toBeChecked();
    expect(onSelectionChange).not.toHaveBeenCalled();
    // unticking one clears the message and frees a place
    fireEvent.click(box('a.docx'));
    expect(screen.queryByRole('status')).toBeNull();
    fireEvent.click(box('d.docx'));
    expect(box('d.docx')).toBeChecked();
  });

  it('honours a different maxSelected', () => {
    const rows = ['a', 'b'].map(id => row({ documentId: id, fileName: `${id}.docx`, suggested: false }));
    render(<Harness rows={rows} maxSelected={1} />);
    fireEvent.click(box('a.docx'));
    fireEvent.click(box('b.docx'));
    expect(box('b.docx')).not.toBeChecked();
    expect(screen.getByRole('status')).toHaveTextContent('You can choose up to 1 document.');
  });

  it('a failed row cannot be ticked and offers Retry', () => {
    const onRetry = jest.fn();
    const failed = row({
      documentId: 'f1',
      fileName: 'Big.docx',
      status: 'failed',
      typeLabel: null,
      confidence: null,
      suggested: false,
      matchesRequestType: false,
      message: 'This file is too large.',
    });
    render(<Harness rows={[failed]} onRetry={onRetry} />);
    expect(screen.getByText('This file is too large.')).toBeInTheDocument();
    expect(box('Big.docx')).toBeDisabled();
    fireEvent.click(within(screen.getByTestId('document-subject-picker')).getByRole('button', { name: 'Retry' }));
    expect(onRetry).toHaveBeenCalledWith('f1');
  });

  it.each(['classified', 'unreadable', 'unavailable'] as const)(
    'a %s row the review cannot read cannot be ticked and says only Word files can be reviewed',
    status => {
      const onSelectionChange = jest.fn();
      const pdf = row({ documentId: 'x1', fileName: 'Contoso NDA.pdf', status, suggested: false, reviewable: false });
      render(<Harness rows={[pdf]} onSelectionChange={onSelectionChange} />);
      expect(screen.getByText('Only Word (.docx) files can be reviewed')).toBeInTheDocument();
      expect(screen.queryByText('Couldn’t classify')).toBeNull();
      expect(box('Contoso NDA.pdf')).toBeDisabled();
      fireEvent.click(box('Contoso NDA.pdf'));
      expect(box('Contoso NDA.pdf')).not.toBeChecked();
      expect(onSelectionChange).not.toHaveBeenCalled();
    }
  );

  it('shows the host’s own not-reviewable message when it gives one', () => {
    const pdf = row({ documentId: 'x2', fileName: 'Plan.pdf', suggested: false, reviewable: false });
    render(<Harness rows={[pdf]} notReviewableMessage="Only spreadsheets can be reviewed" />);
    expect(screen.getByText('Only spreadsheets can be reviewed')).toBeInTheDocument();
    expect(screen.queryByText(DEFAULT_NOT_REVIEWABLE_MESSAGE)).toBeNull();
  });

  it('disables every control while disabled', () => {
    render(<Harness rows={[NDA, MSA]} selectedIds={['d2']} disabled />);
    expect(box('Contoso NDA.docx')).toBeDisabled();
    expect(screen.getByLabelText(/Why is this a/)).toBeDisabled();
  });
});

describe('applySuggestedSelection / needsAssertion', () => {
  it('adds a suggested, settled row when there is room', () => {
    expect(applySuggestedSelection([], NDA)).toEqual(['d1']);
  });

  it('never adds an unsuggested, pending or failed row', () => {
    expect(applySuggestedSelection([], MSA)).toEqual([]);
    expect(applySuggestedSelection([], row({ documentId: 'p', status: 'pending' }))).toEqual([]);
    expect(applySuggestedSelection([], row({ documentId: 'f', status: 'failed' }))).toEqual([]);
  });

  it('never pre-ticks a row the review cannot read, even one marked suggested', () => {
    expect(applySuggestedSelection([], row({ documentId: 'x', reviewable: false }))).toEqual([]);
  });

  it('does not exceed the limit, repeat a tick or drop one', () => {
    const full = ['a', 'b', 'c'];
    expect(applySuggestedSelection(full, NDA)).toBe(full);
    expect(applySuggestedSelection(['d1'], NDA)).toEqual(['d1']);
    expect(applySuggestedSelection(['x'], NDA, 1)).toEqual(['x']);
  });

  it('needs an assertion only for a settled classifier row that did not match', () => {
    expect(needsAssertion(MSA)).toBe(true);
    expect(needsAssertion(NDA)).toBe(false);
    expect(needsAssertion(row({ documentId: 'g', matchesRequestType: false, source: 'profile' }))).toBe(false);
    expect(needsAssertion(row({ documentId: 'p', matchesRequestType: false, status: 'pending' }))).toBe(false);
  });
});
