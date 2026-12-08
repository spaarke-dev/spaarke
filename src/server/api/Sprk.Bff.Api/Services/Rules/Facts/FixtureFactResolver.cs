using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Sprk.Bff.Api.Services.Rules.Facts;

/// <summary>
/// Reads facts from the golden fixtures of <c>content/docketing/golden/facts/</c> (task 011; IP fact contract 1.2.0 shape), for tests and
/// for environments without the IP module. It is the default source (ADR-018 flag off).
/// </summary>
/// <remarks>
/// <para>
/// The fixtures are public, synthetic test data (ADR-015), so the caller's identity is not consulted: there is no record security to apply.
/// Never point <see cref="FactResolverOptions.FixtureDirectory"/> at anything that is not synthetic.
/// </para>
/// <para>
/// A fixture is found by its top-level <c>rightId</c>. The files are read once, on the first read; a missing folder, an unreadable file, a
/// file with no valid right id or two files with one right id fail that first read with an error that names the file, never the content.
/// </para>
/// </remarks>
public sealed class FixtureFactResolver : IFactResolver
{
    private readonly Lazy<IReadOnlyDictionary<Guid, JsonElement>> _fixtures;

    /// <summary>Creates the resolver over <see cref="FactResolverOptions.FixtureDirectory"/>.</summary>
    public FixtureFactResolver(IOptions<FactResolverOptions> options)
    {
        var directory = options.Value.FixtureDirectory;
        _fixtures = new Lazy<IReadOnlyDictionary<Guid, JsonElement>>(() => Load(directory));
    }

    /// <inheritdoc />
    public Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var resolution = _fixtures.Value.TryGetValue(request.RightId, out var document)
            ? IpFactMapper.Resolve(document, request, FactSource.Fixture)
            : FactResolution.NotFound;
        return Task.FromResult(resolution);
    }

    private static IReadOnlyDictionary<Guid, JsonElement> Load(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            throw new InvalidOperationException(
                FactResolverOptions.SectionName + ":FixtureDirectory is not set to an existing folder; the fixture fact reader cannot answer.");
        }

        var fixtures = new Dictionary<Guid, JsonElement>();
        var owners = new Dictionary<Guid, string>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            var file = Path.GetFileName(path);
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("rightId", out var id)
                || id.ValueKind != JsonValueKind.String
                || !Guid.TryParse(id.GetString(), out var rightId))
            {
                throw new InvalidOperationException("The fixture file '" + file + "' has no valid top-level rightId.");
            }

            if (!fixtures.TryAdd(rightId, document.RootElement.Clone()))
            {
                throw new InvalidOperationException("The fixture files '" + owners[rightId] + "' and '" + file + "' have the same rightId.");
            }

            owners[rightId] = file;
        }

        return fixtures;
    }
}
