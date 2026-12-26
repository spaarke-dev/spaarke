using NodaTime;
using Spaarke.Rules;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>
/// spaarke-ip-module-r1 task 064g-1 (rules-engine: GraceEnd and DueDate are office-local calendar dates; uac-r2 ruling on the no-zone case):
/// THE one judgement of whether an office-local calendar date has passed. W5's lapse-date close uses it now; the will-lapse sweep (064f)
/// reuses it.
/// </summary>
/// <remarks>
/// <para><b>Zone known</b> (a valid IANA id, e.g. <c>Asia/Tokyo</c>): the date has passed once that whole day has ended in the office's zone,
/// i.e. when the office-local date of <c>nowUtc</c> is later than it. The day ends at local midnight, whatever its length (a DST transition
/// day is 23 or 25 hours; the conversion applies the zone's rules for that instant). The id is checked and resolved as the engine does it
/// (<see cref="EngineEventColumns.ZoneIdProblem"/>, <see cref="PinnedTimeZoneData"/>), so the answer never depends on the operating system. A
/// Windows id (<c>Tokyo Standard Time</c>) is not an IANA id and counts as unknown.</para>
/// <para><b>Office zone not confirmed</b> (engine task 405w; uac-r2 2026-12-22): until a person confirms an office's zone, the engine sends
/// <see cref="UnconfirmedOfficeZoneId"/> for its periods, the last zone on earth to end a day, so a date has passed only once it has passed
/// everywhere. <b>That id answers only "has this date passed?".</b> A reader that says how much time is left, or that a payment is still in time,
/// and the date of a lapse Action, need the other side: they ask <see cref="HasConfirmedZone"/> and treat the id as no zone. People see it as
/// "office time zone not confirmed", never as a place.</para>
/// <para><b>No zone, or an unknown or invalid id</b> (uac-r2 final ruling): the date NEVER counts as passed. That is the fail-safe side for a
/// lapse: a user can still reverse an Abandon and pay. The caller codes and counts it (<see cref="IpRenewalDecisionRules.LapseDateNoZoneCode"/>);
/// the sweep (064f) skips, coded and counted, and never lapses.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>Spaarke.Dataverse.DataverseUserTimeZone</c> (a user's Windows zone from
/// user settings, with a UTC fallback). (2) Extension: its zone source (user settings) and its fallback (UTC) are both wrong for an office's
/// lapse date, where an unknown zone must never count a date as passed; the shared conversion is one framework call. (3) Cost of doing
/// nothing: the close is judged in UTC, a day early for offices east of UTC and a day late west of it.</para>
/// </remarks>
internal static class IpOfficeLocalDate
{
    /// <summary>THE zone of a renewal row whose office's zone nobody has confirmed: UTC-12, where every date ends last. The engine and IP use
    /// this one constant (engine task 405w).</summary>
    internal const string UnconfirmedOfficeZoneId = "Etc/GMT+12";

    /// <summary>The zone for a valid IANA <paramref name="zoneId"/>; null for none, a blank, an unknown id or a non-IANA id.</summary>
    internal static DateTimeZone? ZoneOf(string? zoneId) =>
        EngineEventColumns.ZoneIdProblem(zoneId) is null ? PinnedTimeZoneData.Zones.GetZoneOrNull(zoneId!) : null;

    /// <summary>Whether <paramref name="zoneId"/> names a zone <see cref="HasPassed"/> uses, the not-confirmed one included (else no date ever
    /// counts as passed).</summary>
    internal static bool HasZone(string? zoneId) => ZoneOf(zoneId) is not null;

    /// <summary>Whether <paramref name="zoneId"/> is the office's own zone: a usable one that is not <see cref="UnconfirmedOfficeZoneId"/>.</summary>
    internal static bool HasConfirmedZone(string? zoneId) => HasZone(zoneId) && !string.Equals(zoneId, UnconfirmedOfficeZoneId, StringComparison.Ordinal);

    /// <summary>The latest date that is today somewhere (UTC+14): a date after it is in the future for everybody. THE rule for a date that a person enters about
    /// something that has happened.</summary>
    internal static DateOnly LatestToday(DateTimeOffset now) => DateOnly.FromDateTime(now.UtcDateTime.AddHours(14));

    /// <summary>
    /// Whether the office-local calendar <paramref name="date"/> has passed at <paramref name="nowUtc"/>: the office-local date of now, in the
    /// zone <paramref name="zoneId"/> names, is later than it. False when there is no usable zone (never passed; the caller counts it).
    /// </summary>
    internal static bool HasPassed(DateOnly date, DateTime nowUtc, string? zoneId)
    {
        if (ZoneOf(zoneId) is not { } zone)
            return false;
        var utc = nowUtc.Kind == DateTimeKind.Local ? nowUtc.ToUniversalTime() : DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        return Instant.FromDateTimeUtc(utc).InZone(zone).Date.ToDateOnly() > date;
    }
}
