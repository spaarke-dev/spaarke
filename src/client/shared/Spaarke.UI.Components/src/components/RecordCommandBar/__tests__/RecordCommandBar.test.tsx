/**
 * RecordCommandBar tests — FR-04 / FR-05 (spaarke-SPA-external-access-platform-r4, task 001).
 *
 * Scope (task 001 acceptance criteria): visibility (hide, don't disable),
 * tooltip = accessible name for inline and overflow actions, overflow menu
 * presence, keyboard (Tab / Enter / Space / Esc + focus return), empty and
 * all-hidden lists, light / dark / high-contrast themes, the icon map, and
 * importability from the package barrel.
 */

import * as React from 'react';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import {
  FluentProvider,
  teamsHighContrastTheme,
  webDarkTheme,
  webLightTheme,
  type Theme,
} from '@fluentui/react-components';

import { RecordCommandBar } from '../RecordCommandBar';
import { RECORD_ACTION_ICONS } from '../recordActionIcons';
import type { RecordCommandBarAction } from '../types';

const IconStub: React.FC<{ id: string }> = ({ id }) => <span data-testid={`icon-${id}`} aria-hidden="true" />;

const makeAction = (
  overrides: Partial<RecordCommandBarAction> & Pick<RecordCommandBarAction, 'id' | 'tooltip'>
): RecordCommandBarAction => ({
  label: overrides.tooltip,
  icon: <IconStub id={overrides.id} />,
  onClick: jest.fn(),
  visible: true,
  ...overrides,
});

const renderBar = (actions: RecordCommandBarAction[], theme: Theme = webLightTheme) =>
  render(
    <FluentProvider theme={theme}>
      <RecordCommandBar actions={actions} ariaLabel="Record actions" />
    </FluentProvider>
  );

describe('RecordCommandBar', () => {
  describe('visibility (hide, do not disable)', () => {
    it('render_HiddenAction_IsNotInDomAndGetsNoTabStop', async () => {
      const user = userEvent.setup();
      renderBar([
        makeAction({ id: 'refresh', tooltip: 'Refresh' }),
        makeAction({ id: 'upload', tooltip: 'Upload', visible: false }),
        makeAction({ id: 'copyLink', tooltip: 'Copy link' }),
      ]);

      expect(screen.queryByRole('button', { name: 'Upload' })).not.toBeInTheDocument();
      expect(screen.queryByTestId('icon-upload')).not.toBeInTheDocument();
      expect(screen.getAllByRole('button')).toHaveLength(2);

      await user.tab();
      expect(screen.getByRole('button', { name: 'Refresh' })).toHaveFocus();
      await user.tab();
      expect(screen.getByRole('button', { name: 'Copy link' })).toHaveFocus();
      await user.tab();
      expect(document.body).toHaveFocus();
    });

    it('render_EmptyActionList_RendersBarWithNoButtons', () => {
      renderBar([]);

      expect(screen.getByRole('toolbar', { name: 'Record actions' })).toBeInTheDocument();
      expect(screen.queryAllByRole('button')).toHaveLength(0);
    });

    it('render_AllActionsHidden_RendersBarWithNoButtons', () => {
      renderBar([
        makeAction({ id: 'upload', tooltip: 'Upload', visible: false }),
        makeAction({ id: 'delete', tooltip: 'Delete', visible: false, overflow: true }),
      ]);

      expect(screen.getByRole('toolbar', { name: 'Record actions' })).toBeInTheDocument();
      expect(screen.queryAllByRole('button')).toHaveLength(0);
    });
  });

  describe('tooltip is the accessible name', () => {
    it('render_InlineAction_TooltipIsAriaLabelAndShownOnHover', async () => {
      const user = userEvent.setup();
      renderBar([makeAction({ id: 'refresh', label: 'Refresh', tooltip: 'Refresh record' })]);

      const button = screen.getByRole('button', { name: 'Refresh record' });
      expect(button).toHaveAttribute('aria-label', 'Refresh record');

      await user.hover(button);
      expect(await screen.findByRole('tooltip')).toHaveTextContent('Refresh record');
    });

    it('openMenu_OverflowAction_TooltipIsAriaLabelAndShownOnHover', async () => {
      const user = userEvent.setup();
      renderBar([makeAction({ id: 'history', label: 'History', tooltip: 'View history', overflow: true })]);

      await user.click(screen.getByRole('button', { name: 'More actions' }));
      const item = await screen.findByRole('menuitem', { name: 'View history' });
      expect(item).toHaveAttribute('aria-label', 'View history');
      expect(item).toHaveTextContent('History');

      await user.hover(item);
      expect(await screen.findByRole('tooltip')).toHaveTextContent('View history');
    });
  });

  describe('overflow menu', () => {
    it('render_NoVisibleOverflowAction_HasNoMoreActionsControl', () => {
      renderBar([
        makeAction({ id: 'refresh', tooltip: 'Refresh' }),
        makeAction({ id: 'delete', tooltip: 'Delete', overflow: true, visible: false }),
      ]);

      expect(screen.queryByRole('button', { name: 'More actions' })).not.toBeInTheDocument();
      expect(screen.getAllByRole('button')).toHaveLength(1);
    });

    it('render_OverflowActions_RenderOnlyInsideMoreActionsMenu', async () => {
      const user = userEvent.setup();
      renderBar([
        makeAction({ id: 'refresh', tooltip: 'Refresh' }),
        makeAction({ id: 'download', tooltip: 'Download', overflow: true }),
        makeAction({ id: 'delete', tooltip: 'Delete', overflow: true }),
        makeAction({ id: 'history', tooltip: 'History', overflow: true, visible: false }),
      ]);

      // Inline strip: Refresh + the overflow trigger, no overflow action.
      expect(screen.getAllByRole('button')).toHaveLength(2);
      expect(screen.queryByRole('button', { name: 'Download' })).not.toBeInTheDocument();
      expect(screen.queryByRole('menuitem')).not.toBeInTheDocument();

      const more = screen.getByRole('button', { name: 'More actions' });
      expect(more).toHaveAttribute('aria-haspopup', 'menu');
      expect(more).toHaveAttribute('aria-expanded', 'false');

      await user.click(more);
      const items = await screen.findAllByRole('menuitem');
      expect(items.map(item => item.getAttribute('aria-label'))).toEqual(['Download', 'Delete']);
      expect(more).toHaveAttribute('aria-expanded', 'true');
    });

    it('clickTrigger_WhenMenuOpen_ClosesMenu', async () => {
      const user = userEvent.setup();
      renderBar([makeAction({ id: 'download', tooltip: 'Download', overflow: true })]);

      const more = screen.getByRole('button', { name: 'More actions' });
      await user.click(more);
      expect(await screen.findByRole('menu')).toBeInTheDocument();

      await user.click(more);
      await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());
    });
  });

  describe('keyboard', () => {
    it('keyboard_EnterAndSpaceOnInlineAction_ActivateIt', async () => {
      const user = userEvent.setup();
      const onRefresh = jest.fn();
      const onCopy = jest.fn();
      renderBar([
        makeAction({ id: 'refresh', tooltip: 'Refresh', onClick: onRefresh }),
        makeAction({ id: 'copyLink', tooltip: 'Copy link', onClick: onCopy }),
      ]);

      await user.tab();
      await user.keyboard('{Enter}');
      expect(onRefresh).toHaveBeenCalledTimes(1);

      await user.tab();
      await user.keyboard(' ');
      expect(onCopy).toHaveBeenCalledTimes(1);
    });

    it('keyboard_OverflowMenu_EnterOpensArrowSelectsEscClosesAndFocusReturns', async () => {
      const user = userEvent.setup();
      const onDownload = jest.fn();
      const onDelete = jest.fn();
      renderBar([
        makeAction({ id: 'refresh', tooltip: 'Refresh' }),
        makeAction({ id: 'download', tooltip: 'Download', overflow: true, onClick: onDownload }),
        makeAction({ id: 'delete', tooltip: 'Delete', overflow: true, onClick: onDelete }),
      ]);
      const more = screen.getByRole('button', { name: 'More actions' });

      // Tab reaches the inline action, then the overflow trigger.
      await user.tab();
      expect(screen.getByRole('button', { name: 'Refresh' })).toHaveFocus();
      await user.tab();
      expect(more).toHaveFocus();

      // Enter opens and focus moves to the first item; Enter on the second item
      // runs it. Moving between items with the arrow keys is Fluent MenuList's
      // own (tabster) behaviour, which does not run under jsdom (it treats
      // layout-less elements as hidden), so focus is placed directly here.
      await user.keyboard('{Enter}');
      await waitFor(() => expect(screen.getByRole('menuitem', { name: 'Download' })).toHaveFocus());
      screen.getByRole('menuitem', { name: 'Delete' }).focus();
      await user.keyboard('{Enter}');

      expect(onDelete).toHaveBeenCalledTimes(1);
      expect(onDownload).not.toHaveBeenCalled();
      await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());
      await waitFor(() => expect(more).toHaveFocus());

      // Reopen with Space; Esc closes and returns focus to the trigger.
      await user.keyboard(' ');
      await waitFor(() => expect(screen.getByRole('menuitem', { name: 'Download' })).toHaveFocus());
      await user.keyboard('{Escape}');

      await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());
      await waitFor(() => expect(more).toHaveFocus());
      expect(onDownload).not.toHaveBeenCalled();
      expect(onDelete).toHaveBeenCalledTimes(1);
    });
  });

  describe('themes (ADR-021)', () => {
    it.each([
      ['light', webLightTheme],
      ['dark', webDarkTheme],
      ['high contrast', teamsHighContrastTheme],
    ])('render_%sTheme_RendersActionsWithoutConsoleErrors', async (_name, theme) => {
      const user = userEvent.setup();
      const consoleError = jest.spyOn(console, 'error').mockImplementation(() => undefined);
      try {
        renderBar(
          [
            makeAction({ id: 'refresh', tooltip: 'Refresh' }),
            makeAction({ id: 'delete', tooltip: 'Delete', overflow: true }),
          ],
          theme
        );

        expect(screen.getByRole('button', { name: 'Refresh' })).toBeInTheDocument();
        await user.click(screen.getByRole('button', { name: 'More actions' }));
        expect(await screen.findByRole('menuitem', { name: 'Delete' })).toBeInTheDocument();
        expect(consoleError).not.toHaveBeenCalled();
      } finally {
        consoleError.mockRestore();
      }
    });
  });

  // ebilling-r1 DEF-074 (#3367, tasks 1-2): labelled variant, passing-state disable, test ids, trailing content.
  describe('labelled variant', () => {
    const renderLabelled = (
      actions: RecordCommandBarAction[],
      extra: Partial<React.ComponentProps<typeof RecordCommandBar>> = {},
      theme: Theme = webLightTheme
    ) =>
      render(
        <FluentProvider theme={theme}>
          <RecordCommandBar actions={actions} ariaLabel="Invoice actions" variant="labelled" {...extra} />
        </FluentProvider>
      );

    it('render_Labelled_ShowsTextLabelsOnTheButtons', () => {
      renderLabelled([
        makeAction({ id: 'decide', label: 'Decide invoice…', tooltip: 'Decide invoice…' }),
        makeAction({ id: 'accept', label: 'Accept all clean lines (3)', tooltip: 'Accept all clean lines (3)' }),
      ]);

      expect(screen.getByRole('toolbar', { name: 'Invoice actions' })).toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Decide invoice…' })).toHaveTextContent('Decide invoice…');
      expect(screen.getByRole('button', { name: 'Accept all clean lines (3)' })).toHaveTextContent(
        'Accept all clean lines (3)'
      );
      expect(screen.getByTestId('icon-decide')).toBeInTheDocument();
    });

    it('render_IconVariant_HasNoVisibleTextLabelOnInlineButtons', () => {
      renderBar([makeAction({ id: 'refresh', label: 'Refresh now', tooltip: 'Refresh record' })]);

      expect(screen.getByRole('button', { name: 'Refresh record' })).not.toHaveTextContent('Refresh now');
    });

    it('render_DefaultVariant_EqualsExplicitIcon', () => {
      const actions = [
        makeAction({ id: 'refresh', tooltip: 'Refresh' }),
        makeAction({ id: 'd', tooltip: 'D', overflow: true }),
      ];
      const implicit = render(
        <FluentProvider theme={webLightTheme}>
          <RecordCommandBar actions={actions} ariaLabel="Record actions" />
        </FluentProvider>
      );
      const implicitHtml = (implicit.container.firstElementChild as HTMLElement).innerHTML;
      implicit.unmount();
      const explicit = render(
        <FluentProvider theme={webLightTheme}>
          <RecordCommandBar actions={actions} ariaLabel="Record actions" variant="icon" />
        </FluentProvider>
      );

      expect((explicit.container.firstElementChild as HTMLElement).innerHTML).toBe(implicitHtml);
      expect(explicit.container.querySelector('[data-variant="labelled"]')).toBeNull();
    });

    it('click_EnabledLabelledAction_FiresOnClick', async () => {
      const user = userEvent.setup();
      const onClick = jest.fn();
      renderLabelled([makeAction({ id: 'decide', tooltip: 'Decide invoice…', onClick })]);

      await user.click(screen.getByRole('button', { name: 'Decide invoice…' }));

      expect(onClick).toHaveBeenCalledTimes(1);
    });

    it('click_DisabledAction_IsDisabledAndDoesNotFire', async () => {
      const user = userEvent.setup();
      const onClick = jest.fn();
      renderLabelled([makeAction({ id: 'decide', tooltip: 'Decide invoice…', onClick, disabled: true })]);

      const button = screen.getByRole('button', { name: 'Decide invoice…' });
      expect(button).toHaveAttribute('aria-disabled', 'true');
      await user.click(button);

      expect(onClick).not.toHaveBeenCalled();
    });

    it('focus_ActionDisabledWhileFocused_KeepsFocus', () => {
      // A keyboard user presses a command that greys out while its work runs: focus must stay on it, not fall to the page body.
      const actions = [makeAction({ id: 'decide', tooltip: 'Decide invoice…' })];
      const view = renderLabelled(actions);
      const button = screen.getByRole('button', { name: 'Decide invoice…' });
      button.focus();
      expect(button).toHaveFocus();

      view.rerender(
        <FluentProvider theme={webLightTheme}>
          <RecordCommandBar
            actions={[{ ...actions[0], disabled: true }]}
            ariaLabel="Invoice actions"
            variant="labelled"
          />
        </FluentProvider>
      );

      const after = screen.getByRole('button', { name: 'Decide invoice…' });
      expect(after).not.toBeDisabled();
      expect(after).toHaveAttribute('aria-disabled', 'true');
      expect(after).toHaveFocus();
    });

    it('render_LabelDiffersFromTooltip_NameIsTheVisibleLabel', () => {
      renderLabelled([makeAction({ id: 'decide', label: 'Decide', tooltip: 'Decide this invoice now' })]);

      // Label in name (WCAG 2.5.3): the tooltip is a description, not the name.
      expect(screen.getByRole('button', { name: 'Decide' })).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Decide this invoice now' })).not.toBeInTheDocument();
    });

    it('render_DisabledFalseOrOmitted_IsEnabled', () => {
      renderLabelled([makeAction({ id: 'a', tooltip: 'A', disabled: false }), makeAction({ id: 'b', tooltip: 'B' })]);

      expect(screen.getByRole('button', { name: 'A' })).not.toHaveAttribute('aria-disabled', 'true');
      expect(screen.getByRole('button', { name: 'B' })).not.toHaveAttribute('aria-disabled', 'true');
      expect(screen.getByRole('button', { name: 'A' })).toBeEnabled();
    });

    it('render_HiddenAndDisabled_HiddenStillWinsAndIsNotInDom', () => {
      renderLabelled([makeAction({ id: 'a', tooltip: 'A', visible: false, disabled: true })]);

      expect(screen.queryByRole('button', { name: 'A' })).not.toBeInTheDocument();
    });

    it('click_DisabledIconVariantAction_DoesNotFire', async () => {
      const user = userEvent.setup();
      const onClick = jest.fn();
      renderBar([makeAction({ id: 'refresh', tooltip: 'Refresh', onClick, disabled: true })]);

      const button = screen.getByRole('button', { name: 'Refresh' });
      expect(button).toBeDisabled();
      await user.click(button);

      expect(onClick).not.toHaveBeenCalled();
    });

    it('render_TestId_LandsOnTheLabelledButton', () => {
      renderLabelled([
        makeAction({ id: 'decide', tooltip: 'Decide invoice…', testId: 'decide-invoice' }),
        makeAction({ id: 'plain', tooltip: 'Plain' }),
      ]);

      expect(screen.getByTestId('decide-invoice')).toBe(screen.getByRole('button', { name: 'Decide invoice…' }));
      expect(screen.getByRole('button', { name: 'Plain' })).not.toHaveAttribute('data-testid');
    });

    it('openMenu_OverflowActionWithTestId_UsesTestIdOnTheMenuItem', async () => {
      const user = userEvent.setup();
      renderLabelled([
        makeAction({ id: 'history', tooltip: 'History', overflow: true, testId: 'bulk-accept' }),
        makeAction({ id: 'delete', tooltip: 'Delete', overflow: true }),
      ]);

      await user.click(screen.getByRole('button', { name: 'More actions' }));

      expect(await screen.findByRole('menuitem', { name: 'History' })).toHaveAttribute('data-testid', 'bulk-accept');
      expect(screen.getByRole('menuitem', { name: 'Delete' })).toHaveAttribute(
        'data-testid',
        'record-command-bar-item-delete'
      );
    });

    it('openMenu_DisabledOverflowAction_DoesNotFire', async () => {
      const user = userEvent.setup();
      const onClick = jest.fn();
      renderLabelled([makeAction({ id: 'history', tooltip: 'History', overflow: true, disabled: true, onClick })]);

      await user.click(screen.getByRole('button', { name: 'More actions' }));
      const item = await screen.findByRole('menuitem', { name: 'History' });
      await user.click(item);

      expect(item).toHaveAttribute('aria-disabled', 'true');
      expect(onClick).not.toHaveBeenCalled();
    });

    it('openMenu_LabelledOverflow_ShowsOnlyOverflowActionsInMenu', async () => {
      const user = userEvent.setup();
      const onDownload = jest.fn();
      renderLabelled([
        makeAction({ id: 'refresh', tooltip: 'Refresh' }),
        makeAction({ id: 'download', tooltip: 'Download', overflow: true, onClick: onDownload }),
      ]);

      expect(screen.queryByRole('menuitem')).not.toBeInTheDocument();
      const more = screen.getByRole('button', { name: 'More actions' });
      expect(more).toHaveAttribute('aria-haspopup', 'menu');
      await user.click(more);
      await user.click(await screen.findByRole('menuitem', { name: 'Download' }));

      expect(onDownload).toHaveBeenCalledTimes(1);
    });

    it('render_NoVisibleOverflowAction_LabelledHasNoMoreActionsControl', () => {
      renderLabelled([makeAction({ id: 'refresh', tooltip: 'Refresh' })]);

      expect(screen.queryByRole('button', { name: 'More actions' })).not.toBeInTheDocument();
    });

    it('render_TrailingContent_RendersInLabelledVariant', () => {
      renderLabelled([makeAction({ id: 'refresh', tooltip: 'Refresh' })], {
        trailing: <span data-testid="saving">Saving…</span>,
      });

      expect(
        within(screen.getByRole('toolbar', { name: 'Invoice actions' })).getByTestId('saving')
      ).toBeInTheDocument();
    });

    it('render_TrailingContent_IsIgnoredByTheIconVariant', () => {
      render(
        <FluentProvider theme={webLightTheme}>
          <RecordCommandBar
            actions={[makeAction({ id: 'refresh', tooltip: 'Refresh' })]}
            ariaLabel="Record actions"
            trailing={<span data-testid="saving">Saving…</span>}
          />
        </FluentProvider>
      );

      expect(screen.queryByTestId('saving')).not.toBeInTheDocument();
    });

    it('render_LabelledDarkTheme_RendersWithoutConsoleErrors', () => {
      const consoleError = jest.spyOn(console, 'error').mockImplementation(() => undefined);
      try {
        renderLabelled([makeAction({ id: 'refresh', tooltip: 'Refresh' })], {}, webDarkTheme);

        expect(screen.getByRole('button', { name: 'Refresh' })).toBeInTheDocument();
        expect(consoleError).not.toHaveBeenCalled();
      } finally {
        consoleError.mockRestore();
      }
    });
  });

  describe('RECORD_ACTION_ICONS (FR-05)', () => {
    it('iconMap_HoldsExactlyTheFr05EntriesPlusTheDef074FiveAndInvite', () => {
      const Icons = require('@fluentui/react-icons');
      expect(RECORD_ACTION_ICONS).toEqual({
        refresh: Icons.ArrowClockwise20Regular,
        upload: Icons.ArrowUpload20Regular,
        newMessage: Icons.ChatAdd20Regular,
        addTask: Icons.TaskListAdd20Regular,
        addEvent: Icons.CalendarAdd20Regular,
        submitInvoice: Icons.ReceiptAdd20Regular,
        copyLink: Icons.Link20Regular,
        expandSection: Icons.Open20Regular,
        download: Icons.ArrowDownload20Regular,
        delete: Icons.Delete20Regular,
        history: Icons.History20Regular,
        send: Icons.Send20Regular,
        edit: Icons.Edit20Regular,
        changeStatus: Icons.ArrowSwap20Regular,
        reset: Icons.ArrowReset20Regular,
        // ebilling-r1 DEF-074 (#3367)
        decide: Icons.Gavel20Regular,
        accept: Icons.CheckmarkCircle20Regular,
        disallow: Icons.DismissCircle20Regular,
        add: Icons.Add20Regular,
        clearSelection: Icons.Dismiss20Regular,
        // SPA-r4 D-53 (#3469): a project record's Invite user
        invite: Icons.PersonAdd20Regular,
      });
      Object.values(RECORD_ACTION_ICONS).forEach(icon => expect(icon).toBeDefined());
      expect(Object.isFrozen(RECORD_ACTION_ICONS)).toBe(true);
    });
  });
});
