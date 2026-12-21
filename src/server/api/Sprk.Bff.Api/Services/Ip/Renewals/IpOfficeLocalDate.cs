namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>
/// spaarke-ip-module-r1 task 064g-1 (rules-engine: GraceEnd and DueDate are office-local calendar dates; uac-r2 ruling on the no-zone case):
/// THE one judgement of whether an office-local calendar date has passed. W5's lapse-date close uses it now; the will-lapse sweep (064f)
/// reuses it.
/// </summary>
/// <remarks>
/// <para><b>Zone known</b> (a valid IANA id, e.g. <c>Asia/Tokyo</c>): the date has passed once that whole day has ended in the office's zone,
/// i.e. when the office-local date of <c>nowUtc</c> is later than it. The day ends at local midnight, whatever its length (a DST transition
/// day is 23 or 25 hours; the conversion applies the zone's rules for that instant). .NET 10 resolves IANA ids on Windows and Linux. A Windows
/// id (<c>Tokyo Standard Time</c>) is not an IANA id and counts as unknown.</para>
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
    /// <summary>The office's zone for a valid IANA <paramref name="zoneId"/>; null for none, a blank, an unknown id or a non-IANA id.</summary>
    internal static TimeZoneInfo? ZoneOf(string? zoneId)
    {
        if (string.IsNullOrWhiteSpace(zoneId) || !TimeZoneInfo.TryConvertIanaIdToWindowsId(zoneId, out _))
            return null;
        return TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone) ? zone : null;
    }

    /// <summary>Whether <paramref name="zoneId"/> names a zone this helper uses (else no date ever counts as passed).</summary>
    internal static bool HasZone(string? zoneId) => ZoneOf(zoneId) is not null;

    /// <summary>
    /// Whether the office-local calendar <paramref name="date"/> has passed at <paramref name="nowUtc"/>: the office-local date of now, in the
    /// zone <paramref name="zoneId"/> names, is later than it. False when there is no usable zone (never passed; the caller counts it).
    /// </summary>
    internal static bool HasPassed(DateOnly date, DateTime nowUtc, string? zoneId)
    {
        if (ZoneOf(zoneId) is not { } zone)
            return false;
        var utc = nowUtc.Kind == DateTimeKind.Local ? nowUtc.ToUniversalTime() : DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone)) > date;
    }
}
