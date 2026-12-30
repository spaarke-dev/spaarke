using System.Text.Json;
using Microsoft.Extensions.Options;
using Spaarke.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Facts;

/// <summary>
/// Reads facts from the golden fixtures of <c>content/docketing/golden/facts/</c> (task 011; IP fact contract 1.x shape), for tests and
/// local development. It is the default source (ADR-018 flag off), and it serves only the Development and Testing environments.
/// </summary>
/// <remarks>
/// <para>
/// The fixtures are public, synthetic test data (ADR-015), so the caller's identity is not consulted: there is no record security to apply.
/// Never point <see cref="FactResolverOptions.FixtureDirectory"/> at anything that is not synthetic.
/// </para>
/// <para>
/// <b>Environment (review wave 4a, R4a-6).</b> In any other environment (Staging, Production, an unnamed one) a fixture folder would make
/// every real right "not found", silently left out of every run. So the reader refuses: <see cref="EnsureServesThisEnvironment"/> throws, on
/// every read and when <see cref="FactResolverSelector"/> is built with the IP adapter flag off. It never answers not found instead.
/// </para>
/// <para>
/// A fixture is found by its top-level <c>rightId</c>. The files are read once, on the first read, through the engine's one document reader
/// (<see cref="IpFactDocument"/>); a missing folder, a file that is not JSON or does not read, or two files with one right id fail that
/// first read with an error that names the file, never the content.
/// </para>
/// <para>
/// <b>The synthetic portfolio.</b> The same reader, over a different set of files, serves the development-only synthetic IP portfolio
/// embedded in the BFF (<see cref="SyntheticPortfolio"/> builds it with <see cref="ForSyntheticPortfolio"/>): its snapshots say
/// <see cref="FactSource.Synthetic"/>, every file must be marked <c>_fixture.synthetic: true</c>, and it serves only while that portfolio's
/// gate (switch and Dataverse environment allowlist) holds, whatever the host environment's name.
/// </para>
/// </remarks>
public sealed class FixtureFactResolver : IFactResolver
{
    /// <summary>The environment name the repository's test hosts use (as in the BFF's options validators).</summary>
    public const string TestingEnvironment = "Testing";

    private readonly IHostEnvironment? _environment;
    private readonly Func<bool>? _gate;
    private readonly FactSource _source;
    private readonly Lazy<IReadOnlyDictionary<Guid, IpFactDocument>> _fixtures;

    /// <summary>Creates the resolver over <see cref="FactResolverOptions.FixtureDirectory"/>.</summary>
    public FixtureFactResolver(IOptions<FactResolverOptions> options, IHostEnvironment environment)
    {
        _environment = environment;
        _source = FactSource.Fixture;
        var directory = options.Value.FixtureDirectory;
        _fixtures = new Lazy<IReadOnlyDictionary<Guid, IpFactDocument>>(() => Load(ReadDirectory(directory), requireSynthetic: false));
    }

    private FixtureFactResolver(Func<IEnumerable<(string Name, string Json)>> files, Func<bool> gate)
    {
        _gate = gate;
        _source = FactSource.Synthetic;
        _fixtures = new Lazy<IReadOnlyDictionary<Guid, IpFactDocument>>(() => Load(files(), requireSynthetic: true));
    }

    /// <summary>
    /// The reader of the synthetic portfolio: <paramref name="files"/> (name and JSON text of each document) read through the same loader,
    /// served only while <paramref name="gate"/> answers true, its snapshots marked <see cref="FactSource.Synthetic"/>.
    /// </summary>
    internal static FixtureFactResolver ForSyntheticPortfolio(Func<IEnumerable<(string Name, string Json)>> files, Func<bool> gate)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(gate);
        return new FixtureFactResolver(files, gate);
    }

    /// <summary>
    /// True when this reader may answer: for the golden fixtures, the Development or Testing environment; for the synthetic portfolio, its
    /// gate (the switch and this BFF's Dataverse environment on the allowlist).
    /// </summary>
    public bool ServesThisEnvironment => _gate is { } gate
        ? gate()
        : _environment is { } environment
          && (environment.IsDevelopment() || string.Equals(environment.EnvironmentName, TestingEnvironment, StringComparison.OrdinalIgnoreCase));

    /// <summary>The number of rights this reader holds (reads the files if they have not been read yet).</summary>
    public int RightCount => _fixtures.Value.Count;

    /// <summary>Throws when this reader may not answer here (see <see cref="ServesThisEnvironment"/>).</summary>
    /// <exception cref="InvalidOperationException">The reader may not answer in this environment.</exception>
    public void EnsureServesThisEnvironment()
    {
        if (ServesThisEnvironment)
        {
            return;
        }

        if (_gate is not null)
        {
            throw new InvalidOperationException(
                "rules.facts.syntheticRefused: the synthetic IP portfolio is served only where " + SyntheticPortfolioOptions.SectionName
                + ":Enabled is true and this BFF's Dataverse environment is on its AllowedEnvironmentUrls.");
        }

        throw new InvalidOperationException(
            "rules.facts.fixtureOutsideTest: the fixture fact reader serves only the Development and Testing environments, not '"
            + _environment!.EnvironmentName + "'. Set " + FactResolverOptions.SectionName
            + ":IpAdapterEnabled to read the IP module's facts, or do not run the rules engine here.");
    }

    /// <inheritdoc />
    public Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureServesThisEnvironment();

        var resolution = _fixtures.Value.TryGetValue(request.RightId, out var document)
            ? IpFactMapper.Resolve(document, request, _source)
            : FactResolution.NotFound;
        return Task.FromResult(resolution);
    }

    private static IEnumerable<(string Name, string Json)> ReadDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            throw new InvalidOperationException(
                FactResolverOptions.SectionName + ":FixtureDirectory is not set to an existing folder; the fixture fact reader cannot answer.");
        }

        return Directory.EnumerateFiles(directory, "*.json")
            .Order(StringComparer.Ordinal)
            .Select(path => (Path.GetFileName(path), File.ReadAllText(path)))
            .ToList();
    }

    private static IReadOnlyDictionary<Guid, IpFactDocument> Load(IEnumerable<(string Name, string Json)> files, bool requireSynthetic)
    {
        var fixtures = new Dictionary<Guid, IpFactDocument>();
        var owners = new Dictionary<Guid, string>();
        foreach (var (file, json) in files)
        {
            IpFactDocument read;
            try
            {
                using var document = JsonDocument.Parse(json);
                if (requireSynthetic && !IsMarkedSynthetic(document.RootElement))
                {
                    throw new InvalidOperationException("the document is not marked _fixture.synthetic: true");
                }

                read = IpFactDocument.Read(document.RootElement);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                // The file, and why (a JSON position or a fact path), never a value.
                throw new InvalidOperationException("The fixture file '" + file + "' does not read: " + ex.Message, ex);
            }

            if (!fixtures.TryAdd(read.RightId, read))
            {
                throw new InvalidOperationException("The fixture files '" + owners[read.RightId] + "' and '" + file + "' have the same rightId.");
            }

            owners[read.RightId] = file;
        }

        if (requireSynthetic && fixtures.Count == 0)
        {
            throw new InvalidOperationException("The synthetic IP portfolio holds no documents; the build did not embed it.");
        }

        return fixtures;
    }

    private static bool IsMarkedSynthetic(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty("_fixture", out var marker)
        && marker.ValueKind == JsonValueKind.Object
        && marker.TryGetProperty("synthetic", out var synthetic)
        && synthetic.ValueKind == JsonValueKind.True;
}
