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
/// </remarks>
public sealed class FixtureFactResolver : IFactResolver
{
    /// <summary>The environment name the repository's test hosts use (as in the BFF's options validators).</summary>
    public const string TestingEnvironment = "Testing";

    private readonly IHostEnvironment _environment;
    private readonly Lazy<IReadOnlyDictionary<Guid, IpFactDocument>> _fixtures;

    /// <summary>Creates the resolver over <see cref="FactResolverOptions.FixtureDirectory"/>.</summary>
    public FixtureFactResolver(IOptions<FactResolverOptions> options, IHostEnvironment environment)
    {
        _environment = environment;
        var directory = options.Value.FixtureDirectory;
        _fixtures = new Lazy<IReadOnlyDictionary<Guid, IpFactDocument>>(() => Load(directory));
    }

    /// <summary>True when this environment may read the fixtures: Development or Testing.</summary>
    public bool ServesThisEnvironment =>
        _environment.IsDevelopment() || string.Equals(_environment.EnvironmentName, TestingEnvironment, StringComparison.OrdinalIgnoreCase);

    /// <summary>Throws when this environment may not read the fixtures (anything but Development and Testing).</summary>
    /// <exception cref="InvalidOperationException">The environment is not Development or Testing.</exception>
    public void EnsureServesThisEnvironment()
    {
        if (!ServesThisEnvironment)
        {
            throw new InvalidOperationException(
                "rules.facts.fixtureOutsideTest: the fixture fact reader serves only the Development and Testing environments, not '"
                + _environment.EnvironmentName + "'. Set " + FactResolverOptions.SectionName
                + ":IpAdapterEnabled to read the IP module's facts, or do not run the rules engine here.");
        }
    }

    /// <inheritdoc />
    public Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureServesThisEnvironment();

        var resolution = _fixtures.Value.TryGetValue(request.RightId, out var document)
            ? IpFactMapper.Resolve(document, request, FactSource.Fixture)
            : FactResolution.NotFound;
        return Task.FromResult(resolution);
    }

    private static IReadOnlyDictionary<Guid, IpFactDocument> Load(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            throw new InvalidOperationException(
                FactResolverOptions.SectionName + ":FixtureDirectory is not set to an existing folder; the fixture fact reader cannot answer.");
        }

        var fixtures = new Dictionary<Guid, IpFactDocument>();
        var owners = new Dictionary<Guid, string>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            var file = Path.GetFileName(path);
            IpFactDocument read;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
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

        return fixtures;
    }
}
