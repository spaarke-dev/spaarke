// -----------------------------------------------------------------------------
// ContentUnderstandingAnalyzerSet.cs
//
// The invoice analyzer definitions H12a creates on an eBilling stamp's Content Understanding account: the files under
// infrastructure/content-understanding/, linked into this assembly as embedded resources (never copied; the Worker
// publish has no repository checkout). The set is the one Deploy-Analyzers.ps1 deploys by default — sprk_invoice_v2
// (GA 2025-11-01) and sprk_invoice_v2p (2026-06-01-preview, the BFF's primary) — not the legacy v1 file.
//
// The rules are Deploy-Analyzers.ps1's: an analyzerId of letters, digits, '.' and '_' (1-64), never in the prebuilt
// namespace; tags.apiVersion a GA date or a date followed by -preview (absent = 2025-11-01); no two files with one id.
// -----------------------------------------------------------------------------

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain;

/// <summary>One analyzer definition: its id, the api-version it is built for, and the file's JSON.</summary>
/// <param name="AnalyzerId">The file's <c>analyzerId</c>.</param>
/// <param name="ApiVersion">The file's <c>tags.apiVersion</c>; <see cref="ContentUnderstandingAnalyzerSet.DefaultApiVersion"/> when absent.</param>
/// <param name="FileName">The resource's file name, for diagnostics.</param>
/// <param name="Json">The definition exactly as the file holds it.</param>
public sealed record ContentUnderstandingAnalyzerDefinition(string AnalyzerId, string ApiVersion, string FileName, string Json);

/// <summary>Reads and checks the embedded analyzer definitions.</summary>
public static class ContentUnderstandingAnalyzerSet
{
    /// <summary>The api-version for a file that names none (Deploy-Analyzers.ps1's default).</summary>
    public const string DefaultApiVersion = "2025-11-01";

    /// <summary>The embedded resources' name prefix (the csproj <c>LogicalName</c>).</summary>
    public const string ResourcePrefix = "Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain.ContentUnderstanding.";

    private static readonly Regex AnalyzerIdPattern = new("^[A-Za-z0-9._]{1,64}$", RegexOptions.CultureInvariant);
    private static readonly Regex ApiVersionPattern = new(@"^\d{4}-\d{2}-\d{2}(-preview)?$", RegexOptions.CultureInvariant);

    private static readonly Lazy<IReadOnlyList<ContentUnderstandingAnalyzerDefinition>> EmbeddedSet = new(LoadEmbedded);

    /// <summary>The embedded set, ordered by file name. Throws <see cref="InvalidOperationException"/> when a file breaks a rule.</summary>
    public static IReadOnlyList<ContentUnderstandingAnalyzerDefinition> Embedded => EmbeddedSet.Value;

    /// <summary>Parses and checks definitions (file name → JSON). Throws <see cref="InvalidOperationException"/> on a broken rule.</summary>
    public static IReadOnlyList<ContentUnderstandingAnalyzerDefinition> Parse(IEnumerable<KeyValuePair<string, string>> files)
    {
        var result = new List<ContentUnderstandingAnalyzerDefinition>();
        foreach (var (fileName, json) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            JsonElement root;
            try
            {
                using var doc = JsonDocument.Parse(json);
                root = doc.RootElement.Clone();
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException($"Analyzer file '{fileName}' is not valid JSON: {ex.Message}", ex);
            }
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("analyzerId", out var idElement)
                || idElement.ValueKind != JsonValueKind.String)
            {
                throw new InvalidOperationException($"Analyzer file '{fileName}' has no string 'analyzerId'.");
            }
            var id = idElement.GetString()!;
            if (id.StartsWith("prebuilt", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Analyzer file '{fileName}': analyzerId '{id}' is in the prebuilt namespace; prebuilt analyzers are never written.");
            }
            if (!AnalyzerIdPattern.IsMatch(id))
            {
                throw new InvalidOperationException($"Analyzer file '{fileName}': analyzerId '{id}' is invalid (letters, digits, '.' and '_' only, 1-64 chars).");
            }
            var apiVersion = DefaultApiVersion;
            if (root.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object
                && tags.TryGetProperty("apiVersion", out var apiElement))
            {
                apiVersion = apiElement.ValueKind == JsonValueKind.String ? apiElement.GetString()! : string.Empty;
                if (!ApiVersionPattern.IsMatch(apiVersion))
                {
                    throw new InvalidOperationException($"Analyzer file '{fileName}': tags.apiVersion '{apiVersion}' is neither a GA date nor a date followed by -preview.");
                }
            }
            if (result.Any(r => string.Equals(r.AnalyzerId, id, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException($"Two analyzer files declare analyzerId '{id}'.");
            }
            result.Add(new ContentUnderstandingAnalyzerDefinition(id, apiVersion, fileName, json));
        }
        return result;
    }

    private static IReadOnlyList<ContentUnderstandingAnalyzerDefinition> LoadEmbedded()
    {
        var assembly = typeof(ContentUnderstandingAnalyzerSet).Assembly;
        var files = new List<KeyValuePair<string, string>>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"Embedded resource '{name}' could not be opened.");
            using var reader = new StreamReader(stream);
            files.Add(new(name[ResourcePrefix.Length..], reader.ReadToEnd()));
        }
        if (files.Count == 0)
        {
            throw new InvalidOperationException(
                $"No Content Understanding analyzer is embedded (prefix '{ResourcePrefix}'); restore the csproj <EmbeddedResource> items.");
        }
        return Parse(files);
    }
}
