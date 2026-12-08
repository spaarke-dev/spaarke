/**
 * eventsCalendar.toIsoDateString.test.ts - regression guard for the local-date fix in
 * `@spaarke/events-components` (`utils/dateMath.ts`, R3 task 120 / R4 task 055).
 *
 * `toIsoDateString` must return the LOCAL calendar date. The code it replaced used
 * `date.toISOString().split('T')[0]`, which converts to UTC first and is off by one day in any
 * non-UTC timezone at some hours of the day. The Console's Calendar widget (`CalendarSection`) and
 * `CalendarFilterPane` key their day cells (eventDateMap) on this string. Until #3927 each had its own
 * copy; they now share this one.
 *
 * RUNNER - `@spaarke/events-components` has no Jest config of its own. The Console bundles its source
 * (vite.config.ts `extraSourceDirs`), so the test lives here and imports across (GitHub #3927; the same
 * move as the LegalWorkspace tests in #3868). The file was previously
 * `Spaarke.Events.Components/src/components/CalendarFilterPane/CalendarFilterPane.test.ts`, where no
 * runner ever picked it up.
 *
 * TIMEZONE - CI runs in UTC, where the UTC bug cannot show. So the discriminating cases do not depend on
 * the runner's zone: each Date is built from LOCAL components, and its UTC view (`toISOString` and
 * `getUTCFullYear` / `getUTCMonth` / `getUTCDate`) is stubbed to what a UTC+13 / UTC-8 machine would produce
 * for that instant (the UTC date differs from the local date). So the bug fails here in either spelling.
 * The unstubbed cases additionally exercise the real zone, so running with `TZ=Pacific/Auckland` (or
 * `TZ=America/Los_Angeles`) also fails against the old implementation without the stubs.
 *
 * Dropped from the original file: assertions that only restated the type system (`dateFields` required on
 * the filter output types - the compiler checks that) and an `assert(true)` placeholder (ADR-038 B11/B16).
 */

import { toIsoDateString } from '../../../../../../client/shared/Spaarke.Events.Components/src/utils/dateMath';

/** A Date at the given LOCAL time whose UTC view (toISOString and getUTC*) is replaced by `utcIso` (a non-UTC machine). */
function localDateWithUtcSerialisation(
  y: number,
  monthIndex: number,
  day: number,
  hour: number,
  minute: number,
  utcIso: string
): Date {
  const d = new Date(y, monthIndex, day, hour, minute, 0, 0);
  const utc = new Date(utcIso);
  // Both spellings of "the UTC date": `toISOString()` and the getUTC* components.
  jest.spyOn(d, 'toISOString').mockReturnValue(utcIso);
  jest.spyOn(d, 'getUTCFullYear').mockReturnValue(utc.getUTCFullYear());
  jest.spyOn(d, 'getUTCMonth').mockReturnValue(utc.getUTCMonth());
  jest.spyOn(d, 'getUTCDate').mockReturnValue(utc.getUTCDate());
  return d;
}

describe('events-components toIsoDateString - local date, not UTC date', () => {
  afterEach(() => {
    jest.restoreAllMocks();
  });

  it('returns the local day when the UTC day is earlier (UTC+13 machine, local midnight)', () => {
    // Local Feb 3 00:30 in UTC+13 is Feb 2 11:30Z: `toISOString().split("T")[0]` would say 2026-02-02.
    const d = localDateWithUtcSerialisation(2026, 1, 3, 0, 30, '2026-02-02T11:30:00.000Z');
    expect(toIsoDateString(d)).toBe('2026-02-03');
  });

  it('returns the local day when the UTC day is later (UTC-8 machine, local evening)', () => {
    // Local Feb 3 22:00 in UTC-8 is Feb 4 06:00Z: the old code would say 2026-02-04.
    const d = localDateWithUtcSerialisation(2026, 1, 3, 22, 0, '2026-02-04T06:00:00.000Z');
    expect(toIsoDateString(d)).toBe('2026-02-03');
  });

  it('keeps the local year at a year boundary when UTC is already in the next year', () => {
    const d = localDateWithUtcSerialisation(2025, 11, 31, 23, 59, '2026-01-01T07:59:00.000Z');
    expect(toIsoDateString(d)).toBe('2025-12-31');
  });

  it('keeps the local year at a year boundary when UTC is still in the previous year', () => {
    const d = localDateWithUtcSerialisation(2026, 0, 1, 0, 0, '2025-12-31T11:00:00.000Z');
    expect(toIsoDateString(d)).toBe('2026-01-01');
  });

  it('is correct in the runner timezone for dates built from local components', () => {
    expect(toIsoDateString(new Date(2026, 1, 3, 0, 0, 0, 0))).toBe('2026-02-03');
    expect(toIsoDateString(new Date(2026, 1, 3, 23, 30, 0, 0))).toBe('2026-02-03');
    expect(toIsoDateString(new Date(2025, 11, 31, 23, 59, 0, 0))).toBe('2025-12-31');
    expect(toIsoDateString(new Date(2026, 0, 1, 0, 0, 0, 0))).toBe('2026-01-01');
  });

  it('zero-pads month and day', () => {
    expect(toIsoDateString(new Date(2026, 0, 5))).toBe('2026-01-05');
  });
});
