/**
 * RecordCommandBar type contract.
 *
 * FR-04 (spaarke-SPA-external-access-platform-r4): a record-level action
 * descriptor carries `id`, `label`, `icon`, `onClick`, `visible`, `tooltip`
 * and optional `overflow`, `disabled` and `testId`.
 *
 * Hide, don't disable (owner decision 2026-11-08): an action the caller may
 * not use for ACCESS reasons is left out (`visible: false`), never shown
 * disabled. `disabled` exists only for passing states, such as a save in
 * flight or a missing prerequisite (owner decision EB-D-269, 2026-11-30;
 * ebilling-r1 DEF-074).
 *
 * The component is data-free (ADR-012): the host decides visibility from its
 * own access data and passes plain descriptors in.
 */

import type * as React from 'react';

/**
 * One record-level action rendered by {@link RecordCommandBar}.
 */
export interface RecordCommandBarAction {
  /**
   * Stable identifier, unique within one bar. Used as the React key.
   * For icon lookup, use a key of `RECORD_ACTION_ICONS` (e.g. `refresh`).
   */
  id: string;

  /**
   * Visible text of the action: the button text in the `labelled` variant and
   * the item text in the "More actions" overflow menu. Inline actions of the
   * default `icon` variant are icon-only, so the label is not shown for them;
   * their accessible name comes from `tooltip`.
   */
  label: string;

  /**
   * Fluent v9 icon element, normally `<RECORD_ACTION_ICONS.refresh />` etc.
   * Typed as `React.ReactElement` so it drops into the Fluent `Button` /
   * `MenuItem` icon slot without a cast.
   */
  icon: React.ReactElement;

  /**
   * Invoked when the action is activated (click, Enter or Space).
   * Sync or async; a returned promise is not awaited and its errors are the
   * caller's to handle (same contract as `IHeaderToolbarSlot.onClick`).
   */
  onClick: () => void | Promise<void>;

  /**
   * Whether the caller may use this action. Only `true` renders it; any other
   * value means the action is not rendered at all (not in the DOM, no tab
   * stop). Hide, don't disable: this is how an access decision is expressed.
   */
  visible: boolean;

  /**
   * REQUIRED accessible label. Shown as the Fluent `Tooltip` and used as the
   * element's `aria-label`, for inline buttons and overflow menu items alike.
   * Keep the `label` text inside it (WCAG 2.5.3 "label in name"), e.g.
   * label "Download", tooltip "Download file".
   */
  tooltip: string;

  /**
   * When `true`, the action renders inside the "More actions" overflow menu
   * instead of as an inline button. Default `false`.
   */
  overflow?: boolean;

  /**
   * Passing-state disable. When `true` the action is rendered but disabled and
   * its `onClick` does not fire. Use it ONLY for a state that will pass, such
   * as a save in flight or a missing prerequisite. An action the user may not
   * take for access reasons is NOT disabled: leave it out with `visible: false`.
   * Default `false`.
   */
  disabled?: boolean;

  /**
   * Optional `data-testid`. Rendered on the inline button of the `labelled`
   * variant and on the action's overflow menu item (which otherwise gets
   * `record-command-bar-item-{id}`). The `icon` variant's inline buttons keep
   * their `HeaderToolbar` test ids.
   */
  testId?: string;
}

/**
 * Layout of the bar. `icon` (default): right-aligned icon-only buttons.
 * `labelled`: left-aligned buttons with icon and text, like the model-driven
 * form command bar.
 */
export type RecordCommandBarVariant = 'icon' | 'labelled';

/**
 * Props for {@link RecordCommandBar}.
 */
export interface RecordCommandBarProps {
  /**
   * The record's actions, in display order. Actions with `visible !== true`
   * are dropped. An empty (or all-hidden) list renders an empty bar.
   */
  actions: RecordCommandBarAction[];

  /**
   * Accessible name of the bar (`role="toolbar"`), e.g. "Record actions".
   */
  ariaLabel: string;

  /**
   * Optional class name merged LAST onto the bar root so callers can adjust
   * layout (margins, width). Use Fluent tokens in the caller's styles.
   */
  className?: string;

  /**
   * Bar layout. Default `'icon'`, which is unchanged for existing consumers.
   */
  variant?: RecordCommandBarVariant;

  /**
   * Content placed at the end of the bar, for example a "Saving…" spinner.
   * Rendered only in the `labelled` variant.
   */
  trailing?: React.ReactNode;
}
