namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1 (owner, 2026-12-26; fact contract 1.11.0): the filing date of a right that came through the PCT is the filing date of its PCT
/// application, the international filing date. Which rights those are, in one place.
/// </summary>
/// <remarks>ADR-010: a static class; no DI registration.</remarks>
public static class IpInternationalFilingDate
{
    /// <summary>The filing type of a PCT application.</summary>
    public const string PctApplicationCode = "WO-PAT-PCT";

    /// <summary>The route of a national phase of a PCT application (<c>sprk_ipfilingtype_ref.sprk_route</c>).</summary>
    public const long NationalPhaseRoute = 659490002;

    /// <summary>The route of a regional phase of a PCT application (<c>sprk_ipfilingtype_ref.sprk_route</c>).</summary>
    public const long RegionalPhaseRoute = 659490004;

    /// <summary>Whether a filing type's route is one of the two a right enters from a PCT application.</summary>
    public static bool IsPhaseRoute(long? route) => route is NationalPhaseRoute or RegionalPhaseRoute;
}
