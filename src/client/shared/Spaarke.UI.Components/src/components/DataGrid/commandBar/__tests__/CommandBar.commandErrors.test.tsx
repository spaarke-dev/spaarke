/**
 * CommandBar.commandErrors.test — a failed command is shown to the user, not only logged (D-16, #2823).
 *
 * Contract under test:
 *  - a configured/built-in handler that throws -> an error MessageBar under the toolbar, and a console.error;
 *  - a bulk delete that fails (the REAL default delete handler against a rejecting Xrm.WebApi) -> the message is shown,
 *    the confirm dialog is closed and its "Deleting" state is reset, and the toolbar still works;
 *  - success (control) -> no message;
 *  - the message is dismissible and a later command clears it.
 */
import * as React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { CommandBar, type CommandBarProps } from '../CommandBar';
import type { CommandBarConfig } from '../../../../types/DataGridConfiguration';
import { clearCommandHandlers, registerCommandHandler } from '../registry';

const CONFIG: CommandBarConfig = {
  primary: [{ id: 'cfg-go', label: 'Run report', icon: '', action: 'custom', customHandlerId: 'run-report' }],
};

function renderBar(props: Partial<CommandBarProps> = {}) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <CommandBar
        entityName="sprk_thing"
        selectedIds={[]}
        records={[]}
        columns={[]}
        currentView="All things"
        refresh={jest.fn()}
        config={CONFIG}
        inlineLimit={5}
        {...props}
      />
    </FluentProvider>
  );
}

const errorBar = () => screen.queryByTestId('commandbar-error');

describe('CommandBar — command failures are shown to the user', () => {
  let consoleError: jest.SpyInstance;
  beforeEach(() => {
    consoleError = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
  });
  afterEach(() => {
    clearCommandHandlers();
    delete (window as unknown as { Xrm?: unknown }).Xrm;
    jest.restoreAllMocks();
  });

  describe('a command handler that throws', () => {
    it('shows an error message naming the command, and still logs', async () => {
      registerCommandHandler('run-report', async () => {
        throw new Error('server said no');
      });
      renderBar();

      fireEvent.click(screen.getByRole('button', { name: 'Run report' }));

      const bar = await screen.findByTestId('commandbar-error');
      expect(bar).toHaveTextContent('"Run report" could not be completed');
      // The raw error detail stays in the console (same rule as the grid's other banners).
      expect(bar).not.toHaveTextContent('server said no');
      expect(consoleError).toHaveBeenCalled();
      expect(String(consoleError.mock.calls[0][0])).toContain('Handler for "cfg-go" threw');
    });

    it('a built-in that throws (Refresh) is shown too', async () => {
      const refresh = jest.fn(() => {
        throw new Error('refresh blew up');
      });
      renderBar({ config: {}, refresh });

      fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));

      expect(await screen.findByTestId('commandbar-error')).toHaveTextContent('"Refresh" could not be completed');
    });

    it('Dismiss removes the message; the next successful command leaves none', async () => {
      let fail = true;
      registerCommandHandler('run-report', async () => {
        if (fail) throw new Error('nope');
      });
      renderBar();

      fireEvent.click(screen.getByRole('button', { name: 'Run report' }));
      await screen.findByTestId('commandbar-error');

      fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));
      expect(errorBar()).not.toBeInTheDocument();

      // A failure then a success: the success clears the old message.
      fireEvent.click(screen.getByRole('button', { name: 'Run report' }));
      await screen.findByTestId('commandbar-error');
      fail = false;
      fireEvent.click(screen.getByRole('button', { name: 'Run report' }));
      await waitFor(() => expect(errorBar()).not.toBeInTheDocument());
    });
  });

  // jsdom has no layout, so these assert the style properties and the role, not how the header actually lays out.
  describe('layout and announcement (#2823 review)', () => {
    it("the error is announced as an alert, like the grid's other banners", async () => {
      registerCommandHandler('run-report', async () => {
        throw new Error('nope');
      });
      renderBar();
      expect(screen.queryByRole('alert')).not.toBeInTheDocument(); // control: nothing before a failure

      fireEvent.click(screen.getByRole('button', { name: 'Run report' }));

      expect(await screen.findByRole('alert')).toBe(await screen.findByTestId('commandbar-error'));
    });

    it('the wrapper does not shrink with the header and keeps the toolbar at its own width', async () => {
      registerCommandHandler('run-report', async () => {
        throw new Error('nope');
      });
      renderBar();
      fireEvent.click(screen.getByRole('button', { name: 'Run report' }));
      await screen.findByTestId('commandbar-error');

      const wrapper = screen.getByRole('toolbar').parentElement as HTMLElement;
      const style = window.getComputedStyle(wrapper);
      expect(style.flexShrink).toBe('0');
      expect(style.alignItems).toBe('flex-end'); // not 'stretch': an error bar wider than the toolbar must not stretch it
      expect(style.minWidth).not.toBe('0px'); // the old rule that let the wrapper shrink below its content
    });
  });

  describe('success (control)', () => {
    it('a handler that succeeds shows no message', async () => {
      const handler = jest.fn(async () => undefined);
      registerCommandHandler('run-report', handler);
      renderBar();

      fireEvent.click(screen.getByRole('button', { name: 'Run report' }));

      await waitFor(() => expect(handler).toHaveBeenCalledTimes(1));
      expect(errorBar()).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Dismiss' })).not.toBeInTheDocument();
    });
  });

  describe('bulk delete', () => {
    const deleteRecord = jest.fn();
    function withXrm() {
      (window as unknown as { Xrm?: unknown }).Xrm = { WebApi: { deleteRecord } };
    }
    beforeEach(() => deleteRecord.mockReset());

    it('a refused delete shows the message, closes the dialog and resets its state', async () => {
      withXrm();
      deleteRecord.mockRejectedValue(new Error('403 forbidden'));
      const refresh = jest.fn();
      renderBar({ config: {}, selectedIds: ['id-1', 'id-2'], refresh });

      fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
      await screen.findByText(/Delete 2 records\?/);
      // The dialog's own confirm button is the second "Delete".
      const confirmButtons = screen.getAllByRole('button', { name: 'Delete' });
      fireEvent.click(confirmButtons[confirmButtons.length - 1]);

      const bar = await screen.findByTestId('commandbar-error');
      expect(bar).toHaveTextContent('could not be deleted');
      // Dialog closed, and not stuck in its "Deleting" state.
      await waitFor(() => expect(screen.queryByText(/Delete 2 records\?/)).not.toBeInTheDocument());
      expect(screen.queryByText(/Deleting 2 record/)).not.toBeInTheDocument();
      // The failed delete did not refresh the list as if it had worked; the console has the detail.
      expect(refresh).not.toHaveBeenCalled();
      expect(consoleError).toHaveBeenCalled();
      // The toolbar is usable again: Delete re-opens the dialog.
      fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
      expect(await screen.findByText(/Delete 2 records\?/)).toBeInTheDocument();
    });

    it('with no Xrm to delete through, the user is told rather than the dialog just closing', async () => {
      renderBar({ config: {}, selectedIds: ['id-1'] });

      fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
      await screen.findByText(/Delete 1 record\?/);
      const confirmButtons = screen.getAllByRole('button', { name: 'Delete' });
      fireEvent.click(confirmButtons[confirmButtons.length - 1]);

      expect(await screen.findByTestId('commandbar-error')).toHaveTextContent('could not be deleted');
    });

    it('a successful delete shows no message and refreshes', async () => {
      withXrm();
      deleteRecord.mockResolvedValue({});
      const refresh = jest.fn();
      renderBar({ config: {}, selectedIds: ['id-1'], refresh });

      fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
      await screen.findByText(/Delete 1 record\?/);
      const confirmButtons = screen.getAllByRole('button', { name: 'Delete' });
      fireEvent.click(confirmButtons[confirmButtons.length - 1]);

      await waitFor(() => expect(refresh).toHaveBeenCalledTimes(1));
      expect(deleteRecord).toHaveBeenCalledTimes(1);
      expect(errorBar()).not.toBeInTheDocument();
      await waitFor(() => expect(screen.queryByText(/Delete 1 record\?/)).not.toBeInTheDocument());
    });
  });
});
