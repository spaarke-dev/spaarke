using NodaTime;

namespace Spaarke.Rules.Cli.Bundle;

/// <summary>What a release build is told about the release, as opposed to what it reads from the content folder.</summary>
/// <param name="ReleaseId">The release id (<c>docketing/us/2027.Q1.1</c>).</param>
/// <param name="VersionLabel">The release label (<c>2027.Q1-draft</c>).</param>
/// <param name="EffectiveDate">The date the release takes effect, ISO, or null when none was given.</param>
/// <param name="EngineVersion">The engine version the release is built against, from <see cref="BundleEnvironment"/> unless overridden.</param>
/// <param name="BuiltAt">
/// The build time to record in the manifest, or null to record none (the default). It is written outside the hashed bundle
/// and never changes the bundle hash.
/// </param>
internal sealed record BundleOptions(string ReleaseId, string VersionLabel, string? EffectiveDate, string EngineVersion, Instant? BuiltAt = null);
