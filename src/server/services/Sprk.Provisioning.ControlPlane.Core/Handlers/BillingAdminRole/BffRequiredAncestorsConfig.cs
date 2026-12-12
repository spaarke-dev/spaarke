// -----------------------------------------------------------------------------
// BffRequiredAncestorsConfig.cs
//
// P3 (H11c, uac-r2 ruling 5) — L2's reader of config/bff-required-ancestors.json, the named commits a published BFF build
// must contain. publish-bff-artifact.yml reads the same file and writes the manifest's requiredAncestors map; H9 saves that
// map (InterStepState.BffRequiredAncestors). H11c compares the map's entry with THIS file's sha, so a map computed against
// a different commit than the one L2 expects never passes. Linked into this assembly as an embedded resource (never
// copied); BillingAdminRoleEmbeddedFilesTests.TheEmbeddedRequiredAncestors_AreTheRepositoryFile_ByteForByte pins it.
// -----------------------------------------------------------------------------

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sprk.Provisioning.ControlPlane.Handlers.BillingAdminRole;

/// <summary>The required-ancestors file, parsed and validated.</summary>
public sealed class BffRequiredAncestorsConfig
{
    /// <summary>Manifest resource name of the embedded JSON (set by <c>LogicalName</c> in the csproj).</summary>
    public const string EmbeddedResourceName = "Sprk.Provisioning.ControlPlane.Handlers.BillingAdminRole.BffRequiredAncestors.json";

    /// <summary>The entry H11c requires: PR #3786 (191e), the flagged-user placement job.</summary>
    public const string PlacementJobName = "placement-job-3786";

    private static readonly Regex FullSha = new("^[0-9a-f]{40}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Lazy<BffRequiredAncestorsConfig> EmbeddedConfig = new(LoadEmbedded);

    private BffRequiredAncestorsConfig(IReadOnlyDictionary<string, string> ancestors) => Ancestors = ancestors;

    /// <summary>Name → full 40-character commit id.</summary>
    public IReadOnlyDictionary<string, string> Ancestors { get; }

    /// <summary>The embedded file (parsed once). Throws <see cref="InvalidOperationException"/> when missing or invalid.</summary>
    public static BffRequiredAncestorsConfig Embedded => EmbeddedConfig.Value;

    /// <summary>
    /// Parses and validates the file with the workflow's rules: schemaVersion 1, a non-empty ancestors list, each name
    /// non-empty and unique, each sha a full lowercase 40-character commit id. Throws <see cref="InvalidOperationException"/>.
    /// </summary>
    public static BffRequiredAncestorsConfig Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var v) || v != 1)
            {
                throw Invalid("schemaVersion must be 1.");
            }
            if (!root.TryGetProperty("ancestors", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
            {
                throw Invalid("ancestors must be a non-empty list.");
            }
            var ancestors = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in list.EnumerateArray())
            {
                var name = entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                    ? n.GetString()
                    : null;
                var sha = entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("sha", out var s) && s.ValueKind == JsonValueKind.String
                    ? s.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(name) || ancestors.ContainsKey(name))
                {
                    throw Invalid($"entry name '{name}' is empty or repeated.");
                }
                if (sha is null || !FullSha.IsMatch(sha))
                {
                    throw Invalid($"{name}: sha '{sha}' is not a full 40-character lowercase commit id.");
                }
                ancestors[name] = sha;
            }
            return new BffRequiredAncestorsConfig(ancestors);
        }
        catch (JsonException ex)
        {
            throw Invalid($"it is not JSON ({ex.Message}).");
        }
    }

    private static InvalidOperationException Invalid(string detail)
        => new($"config/bff-required-ancestors.json (embedded): {detail} Nothing was read or written.");

    private static BffRequiredAncestorsConfig LoadEmbedded()
    {
        var assembly = typeof(BffRequiredAncestorsConfig).Assembly;
        using var stream = assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException(
                $"The embedded resource '{EmbeddedResourceName}' is missing from {assembly.GetName().Name}. It is linked from " +
                "config/bff-required-ancestors.json in Sprk.Provisioning.ControlPlane.Core.csproj. Nothing was read or written.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }
}
