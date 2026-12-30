/**
 * eventGridRows — what the record Events list needs around the shared grid
 * (spaarke-SPA-external-access-platform-r4 D-25, #2960).
 *
 * The rows are the events route's DTOs (`ODataEvent`). This file holds the three small things that are about the ROW and
 * not about mounting the grid (so the grid-mounting guard's restrictions stay on `EventsCalendar` alone):
 *   - `eventGridRowOf` / `eventOfRow`: a DTO as a grid row and back. The row carries one stamped member, `canDelete`: the
 *     list's `canDelete` (the delete route's list-level answer) AND the row's own `canDelete` (#3433, `rowDeleteAllowed`).
 *     It is the SAME combined answer the list stamps on the event it opens (`toEventDetailRecord`).
 *   - `eventRowDeleteVisible`: the ONE place the Delete row action's gate lives. Delete is shown only on an explicit
 *     `canDelete === true` on the row AND an event the caller created (`isCreatedByCaller`); absent, `false` and an event
 *     someone else created hide it (hide, don't disable). The server re-checks every delete.
 *   - `EVENT_COLUMN_RENDERERS`: the cells the SPA draws itself (the badges, the date-only due date), from the existing
 *     status / priority label maps (`eventFields.ts`).
 */
import { Badge } from '@fluentui/react-components';
import { parseDueDate } from '@spaarke/ui-components/utils/dateLocal';
import { isCreatedByCaller, rowDeleteAllowed, type CallerIdentity } from '../../api/delete-own';
import type { ODataEvent } from '../../api/web-api-client';
import { TruncatedCellText } from '@spaarke/ui-components/components/DataGrid/TruncatedCellText';
import { getEventPriorityLabel, getEventStatusColor, getEventStatusLabel } from './eventFields';

/**
 * An event as a grid row: the route's own members, with `canDelete` stamped as the list's and the row's answers combined, and
 * the display labels of the two option sets in `@formattedValues` (the shape the grid reads), so a click on Status or Priority
 * sorts by the label the cell shows, not by the option code (Open 659490001 would otherwise sort after Cancelled 659490003 ...).
 */
export function eventGridRowOf(event: ODataEvent, listCanDelete: boolean | null): Record<string, unknown> {
  const formatted: Record<string, string> = { sprk_status: getEventStatusLabel(event.sprk_status) };
  const priority = getEventPriorityLabel(event.sprk_priority);
  if (priority) formatted.sprk_priority = priority;
  return {
    ...event,
    canDelete: listCanDelete === true && rowDeleteAllowed(event),
    '@formattedValues': formatted,
  };
}

/** The event a grid row stands for (the row is `eventGridRowOf`'s). */
export function eventOfRow(row: Record<string, unknown>): ODataEvent {
  return row as unknown as ODataEvent;
}

/**
 * Whether the Delete row action shows on a row: the row's own `canDelete` is an explicit `true` (the list's answer and the
 * row's, combined at load) AND the caller created the event. This is the only gate; the action list itself carries no list-level flag.
 */
export function eventRowDeleteVisible(
  row: Record<string, unknown>,
  caller: CallerIdentity | null | undefined
): boolean {
  const event = eventOfRow(row);
  return event.canDelete === true && isCreatedByCaller(event, caller);
}

/** A due date as the old list showed it: "Mar 5, 2026" (a calendar date, never shifted by the time zone), or "No date". */
export function dueDateText(due: string | null | undefined): string {
  const d = parseDueDate(due);
  if (!d) return 'No date';
  return d.toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' });
}

/** The day an event was added, as the old list showed it: "February 1, 2026" (the local day of the instant), or '' when unknown. */
export function addedDateText(createdOn: string | null | undefined): string {
  const d = parseDueDate(createdOn);
  if (!d) return '';
  return d.toLocaleDateString('en-US', { month: 'long', day: 'numeric', year: 'numeric' });
}

/** The badge's own style: it may not be wider than its column, so its text is cut with an ellipsis (full text in `title`). */
const BADGE_FITS_COLUMN = { maxWidth: '100%', minWidth: 0 } as const;

/**
 * Host renderers for the Events grid (a module constant: the grid does not re-resolve its configuration per render). A
 * host-drawn cell bypasses the grid's own ellipsis and tooltip, so every one wraps its text in the grid's own
 * `TruncatedCellText`: cut at the column width, the full text in a themed tooltip on hover or cell focus, shown only when cut.
 */
export const EVENT_COLUMN_RENDERERS: Record<string, (value: unknown, row: Record<string, unknown>) => unknown> = {
  // Every event has a type (an untyped older event has none: no badge).
  eventTypeName: (_value, row) => {
    const name = eventOfRow(row).eventTypeName;
    return name ? (
      <Badge appearance="tint" color="important" size="small" style={BADGE_FITS_COLUMN} data-testid="event-type-badge">
        <TruncatedCellText text={name} />
      </Badge>
    ) : null;
  },
  sprk_status: (_value, row) => {
    const status = eventOfRow(row).sprk_status;
    const label = getEventStatusLabel(status);
    return (
      <Badge
        appearance="tint"
        color={getEventStatusColor(status)}
        size="small"
        style={BADGE_FITS_COLUMN}
        data-testid="event-status"
      >
        <TruncatedCellText text={label} />
      </Badge>
    );
  },
  sprk_priority: (_value, row) => {
    const label = getEventPriorityLabel(eventOfRow(row).sprk_priority);
    return label ? (
      <Badge appearance="outline" size="small" style={BADGE_FITS_COLUMN} data-testid="event-priority">
        <TruncatedCellText text={label} />
      </Badge>
    ) : null;
  },
  sprk_duedate: (_value, row) => (
    <div data-testid="event-due">
      <TruncatedCellText text={dueDateText(eventOfRow(row).sprk_duedate)} />
    </div>
  ),
  // `createdon` is an instant; the column shows its local DAY only (the grid's own date column would add the time).
  createdon: (_value, row) => {
    const text = addedDateText(eventOfRow(row).createdon);
    return text ? (
      <div data-testid="event-added">
        <TruncatedCellText text={text} />
      </div>
    ) : (
      ''
    );
  },
};
