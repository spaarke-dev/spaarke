/**
 * RECORD_ACTION_ICONS — the one icon map for record-level actions.
 *
 * FR-05 (spaarke-SPA-external-access-platform-r4): every record action uses
 * the 20Regular icon below, from `@fluentui/react-icons`. Keys are action ids,
 * not entity names. The map is frozen; add an entry only through a reviewed
 * change (the closing phase proposes this map as a repo standard, FR-34).
 *
 * Usage:
 *   const RefreshIcon = RECORD_ACTION_ICONS.refresh;
 *   { id: 'refresh', icon: <RefreshIcon />, ... }
 *
 * Fluent icons render with `currentColor`, so they follow the theme
 * (light, dark, high contrast) without any colour styling (ADR-021).
 */

import {
  Add20Regular,
  ArrowClockwise20Regular,
  ArrowDownload20Regular,
  ArrowReset20Regular,
  ArrowSwap20Regular,
  ArrowUpload20Regular,
  CalendarAdd20Regular,
  ChatAdd20Regular,
  CheckmarkCircle20Regular,
  Delete20Regular,
  Dismiss20Regular,
  DismissCircle20Regular,
  Edit20Regular,
  Gavel20Regular,
  History20Regular,
  Link20Regular,
  Open20Regular,
  PersonAdd20Regular,
  ReceiptAdd20Regular,
  Send20Regular,
  TaskListAdd20Regular,
} from '@fluentui/react-icons';

export const RECORD_ACTION_ICONS = Object.freeze({
  refresh: ArrowClockwise20Regular,
  upload: ArrowUpload20Regular,
  newMessage: ChatAdd20Regular,
  // R4 task 011 (owner 2026-11-12): external users work with events of type Task, not to-dos. `addTodo` became `addTask`
  // (same icon); the external SPA was its only consumer.
  addTask: TaskListAdd20Regular,
  addEvent: CalendarAdd20Regular,
  submitInvoice: ReceiptAdd20Regular,
  copyLink: Link20Regular,
  expandSection: Open20Regular,
  download: ArrowDownload20Regular,
  delete: Delete20Regular,
  history: History20Regular,
  send: Send20Regular,
  // R4 task 015 (FR-36): an event record's Edit and Change status.
  edit: Edit20Regular,
  changeStatus: ArrowSwap20Regular,
  // R4 task 032 (owner 2026-11-23): the grid's "Clear all" (widths, sort and column filters).
  reset: ArrowReset20Regular,
  // ebilling-r1 DEF-074 (#3367): the Invoice Review command bar.
  decide: Gavel20Regular,
  accept: CheckmarkCircle20Regular,
  disallow: DismissCircle20Regular,
  add: Add20Regular,
  clearSelection: Dismiss20Regular,
  // spaarke-SPA-external-access-platform-r4 D-53 (#3469): a project record's "Invite user" (Contacts section header).
  invite: PersonAdd20Regular,
} as const);

/** An action id that has an icon in {@link RECORD_ACTION_ICONS}. */
export type RecordActionIconId = keyof typeof RECORD_ACTION_ICONS;
