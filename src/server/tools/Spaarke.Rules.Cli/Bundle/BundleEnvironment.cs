using System.Reflection;
using NodaTime;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Cli.Bundle;

/// <summary>
/// The versions a release is built with that are not in the content folder: the engine (<c>Spaarke.Rules</c>), the date library
/// (NodaTime) and the schema. Each is read from the assembly, never from the host, so two builds of the same commit give the same text.
/// </summary>
internal static class BundleEnvironment
{
    /// <summary>The rule schema version the content is written in.</summary>
    public static string SchemaVersion => RuleDocument.SupportedSchemaVersion;

    /// <summary>
    /// The version of the <c>Spaarke.Rules</c> assembly (its informational version without any <c>+build</c> metadata).
    /// The engine has no version constant of its own yet (owner question OQ-201-1); <c>--engine-version</c> overrides this.
    /// </summary>
    public static string EngineVersion => VersionOf(typeof(RuleDocument).Assembly);

    /// <summary>The date library and its version, <c>NodaTime 3.3.7</c>.</summary>
    public static string DateLibraryVersion => "NodaTime " + VersionOf(typeof(LocalDate).Assembly);

    /// <summary>The time-zone database the date library is pinned to.</summary>
    public static string TzdbVersion => PinnedTimeZoneData.PinnedTzdbVersion;

    private static string VersionOf(Assembly assembly)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = informational ?? assembly.GetName().Version?.ToString() ?? "0.0.0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? version : version[..plus];
    }
}
