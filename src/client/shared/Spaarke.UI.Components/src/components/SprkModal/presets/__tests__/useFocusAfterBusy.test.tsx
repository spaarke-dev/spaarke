/**
 * ISS-058 (ebilling-r1): keyboard focus after a busy submit in FormModal and ConfirmModal.
 *
 * A real browser drops focus to <body> when the pressed Save / Confirm becomes `disabled` (busy). jsdom does not, so
 * each test puts focus on <body> itself while busy, which is where a browser leaves it (checked in Chromium 2026-11-28).
 * When `busy` clears and the modal stays open, focus goes back to the primary button, or Cancel when the primary is
 * disabled; it is never moved from somewhere the user or the host put it, and never into a modal that closed.
 */
import * as React from 'react';
import { act, screen, waitFor } from '@testing-library/react';
import { renderWithProviders } from '../../../../__mocks__/pcfMocks';
import { FormModal } from '../FormModal';
import { ConfirmModal } from '../ConfirmModal';

const noop = () => {};

/** Where a real browser leaves focus once the focused button is disabled. */
function loseFocus() {
  (document.activeElement as HTMLElement | null)?.blur();
  expect(document.activeElement).toBe(document.body);
}

/** Lets the deferred, bounded focus return run its attempts. */
async function settle() {
  await act(async () => {
    await new Promise(r => setTimeout(r, 120));
  });
}

function Form({
  busy,
  open = true,
  submitDisabled,
  withField,
}: {
  busy: boolean;
  open?: boolean;
  submitDisabled?: boolean;
  withField?: boolean;
}) {
  return (
    <FormModal
      open={open}
      onClose={noop}
      onSubmit={noop}
      title="Override the block"
      submitLabel="Override"
      busy={busy}
      submitDisabled={submitDisabled}
    >
      {withField ? <input aria-label="Reason" /> : <div>fields</div>}
    </FormModal>
  );
}

describe('FormModal: focus after a busy submit (ISS-058)', () => {
  it('busy clears and the form stays open: focus lost to the body goes back to Save', async () => {
    const { rerender } = renderWithProviders(<Form busy={false} />);
    rerender(<Form busy />);
    loseFocus();
    rerender(<Form busy={false} />);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Override' })).toHaveFocus());
  });

  it('Save still disabled after busy (validation): focus goes to Cancel', async () => {
    const { rerender } = renderWithProviders(<Form busy={false} />);
    rerender(<Form busy />);
    loseFocus();
    rerender(<Form busy={false} submitDisabled />);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Cancel' })).toHaveFocus());
  });

  it('(must-not-fire) focus the user put on a field is left there', async () => {
    const { rerender } = renderWithProviders(<Form busy={false} withField />);
    rerender(<Form busy withField />);
    const field = screen.getByLabelText('Reason');
    field.focus();
    rerender(<Form busy={false} withField />);
    await settle();
    expect(field).toHaveFocus();
  });

  it('(must-not-fire) busy clears as the form closes: focus is not pulled into the closing form', async () => {
    const { rerender } = renderWithProviders(<Form busy={false} />);
    rerender(<Form busy />);
    loseFocus();
    rerender(<Form busy={false} open={false} />);
    await settle();
    const save = screen.queryByRole('button', { name: 'Override', hidden: true });
    expect(save === null || document.activeElement !== save).toBe(true);
  });

  it('(must-not-fire) while still busy nothing is moved', async () => {
    const { rerender } = renderWithProviders(<Form busy={false} />);
    rerender(<Form busy />);
    loseFocus();
    rerender(<Form busy />);
    await settle();
    expect(document.activeElement).toBe(document.body);
  });
});

describe('ConfirmModal: focus after a busy confirm (ISS-058)', () => {
  const Confirm = ({ busy }: { busy: boolean }) => (
    <ConfirmModal
      open
      onClose={noop}
      onConfirm={noop}
      title="Discard changes?"
      message="Unsaved changes are lost."
      confirmLabel="Discard"
      busy={busy}
    />
  );

  it('busy clears and the modal stays open: focus lost to the body goes back to Confirm', async () => {
    const { rerender } = renderWithProviders(<Confirm busy={false} />);
    rerender(<Confirm busy />);
    loseFocus();
    rerender(<Confirm busy={false} />);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Discard' })).toHaveFocus());
  });
});
