using NodaTime;
using NodaTime.TimeZones;

namespace Spaarke.Rules;

/// <summary>
/// The one place the engine gets time zones from, and the TZDB version it is pinned to.
/// </summary>
/// <remarks>
/// <para>NodaTime embeds its own IANA tz data, so zone rules never depend on the host OS. The NodaTime
/// package version is the pin: 3.3.7 embeds TZDB <see cref="PinnedTzdbVersion"/>. A package bump that moves
/// TZDB fails <c>PinnedTimeZoneDataTests</c> until this constant, the bundle manifest and the golden corpus
/// are updated in the same pull request (notes/nodatime-net10.md section 2).</para>
/// <para>Never use <c>DateTimeZoneProviders.Bcl</c> or <c>TimeZoneInfo</c>: they read the host OS tz data,
/// which differs between a Windows dev machine, CI and Linux App Service. The purity guard bans them.</para>
/// </remarks>
public static class PinnedTimeZoneData
{
    /// <summary>The TZDB release embedded by the pinned NodaTime package version.</summary>
    public const string PinnedTzdbVersion = "2026f";

    /// <summary>The zone provider every office-zone lookup uses: NodaTime's embedded TZDB, cached.</summary>
    public static DateTimeZoneCache Zones { get; } = new(TzdbDateTimeZoneSource.Default);
}
