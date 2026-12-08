namespace Sprk.Bff.Api.Services.Rules.Facts;

/// <summary>
/// Options of the fact resolver (ADR-018). One flag, because there is one capability: where the engine's facts come from. It selects the
/// source; it never bypasses authorization (the IP source applies the caller's record security itself).
/// </summary>
/// <remarks>
/// Section <c>Rules:Facts</c>. Defaults: <see cref="IpAdapterEnabled"/> false in every environment, so the fixture reader answers and the IP
/// adapter is never called. Switching it on is a deliberate step once IP task 061 ships its facts service and IP OQ-1 (transport) is settled.
/// The fixture reader serves only Development and Testing (<see cref="FixtureFactResolver.EnsureServesThisEnvironment"/>): elsewhere, with the
/// flag off, the selector refuses to be built rather than answer "not found" for every real right.
/// </remarks>
public sealed class FactResolverOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Rules:Facts";

    /// <summary>
    /// Read facts from the IP module's facts service instead of the fixtures. Default false (fixture reader). With it off,
    /// <see cref="IpFactResolver"/> is never called.
    /// </summary>
    public bool IpAdapterEnabled { get; set; }

    /// <summary>
    /// The folder of the fixture files (<c>content/docketing/golden/facts</c>). Only the fixture reader reads it; a missing or unknown
    /// folder fails that reader's first read with a clear error rather than answering "not found" for everything.
    /// </summary>
    public string? FixtureDirectory { get; set; }
}
