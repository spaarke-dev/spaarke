/**
 * dateMath.ts — small date helpers used by Calendar widget surfaces.
 *
 * Implemented inline (vs adding `date-fns` to the shared lib's peer-deps)
 * because (a) the helpers are trivial, (b) the events-components package
 * currently has ZERO runtime dependencies beyond React + Fluent v9 (see
 * `package.json` peerDependencies — keeping it that way preserves
 * publish-size attribution + bundle-size baselines), and (c) date-fns is
 * not already in any of the shared lib's existing peers.
 *
 * Task 116 (Round 10, 2026-05-22) — added for the Calendar widget's
 * external ◀ ▶ month-navigation arrows. `CalendarSection` accepts a
 * `viewDate?: Date` controlled prop; the widget owns the state and shifts
 * it by ±1 month per arrow click using `addMonths` here.
 */

/**
 * Return a new Date offset from `date` by `months` calendar months.
 *
 * Preserves the day-of-month where possible; if the target month has fewer
 * days than the source's day-of-month, JS Date naturally rolls into the
 * following month (e.g. Jan 31 + 1 month → Mar 3). That's acceptable for
 * Calendar navigation because the widget anchors its rendered range to
 * `startOfMonth(viewDate)` before computing the month list.
 *
 * Pure / side-effect-free.
 */
export function addMonths(date: Date, months: number): Date {
  const result = new Date(date.getTime());
  result.setMonth(result.getMonth() + months);
  return result;
}

/**
 * Return a new Date representing the first day (00:00 local time) of
 * `date`'s month. Used by the Calendar widget to anchor its rendered
 * month range — passing a mid-month date through `startOfMonth` ensures
 * `CalendarSection`'s month-list computation lines up cleanly.
 *
 * Pure / side-effect-free.
 */
export function startOfMonth(date: Date): Date {
  return new Date(date.getFullYear(), date.getMonth(), 1);
}

/**
 * Convert a Date to its LOCAL calendar date as `YYYY-MM-DD`.
 *
 * Uses local components (getFullYear/Month/Date), never
 * `date.toISOString().split("T")[0]`: that converts to UTC first and is off
 * by one day in any non-UTC timezone at some hours (local Feb 3 00:00 in
 * UTC+5 is `2026-02-02T19:00:00Z`). Every calendar surface keys its day
 * cells (eventDateMap) on this string, so they must all use this one copy.
 *
 * One shared copy since #3927; `CalendarSection` (R3 task 120) and
 * `CalendarFilterPane` (R4 task 055) each had their own before.
 * Tested in `src/solutions/SpaarkeAi/src/components/shell/__tests__/eventsCalendar.toIsoDateString.test.ts`.
 *
 * Pure / side-effect-free.
 */
export function toIsoDateString(date: Date): string {
  const y = date.getFullYear();
  const m = String(date.getMonth() + 1).padStart(2, '0');
  const d = String(date.getDate()).padStart(2, '0');
  return `${y}-${m}-${d}`;
}
