using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NodaTime;
using Sprk.Bff.Api.Services.Rules.Facts;

namespace Sprk.Bff.Api.Tests.Shared.RulesFacts;

/// <summary>
/// Shared arrange helpers for the fact resolver tests (spaarke-rules-engine-r1 task 400): the golden fixture folder, requests, options, and
/// a hand-written IP facts source that records what it was asked and answers by right id and caller kind.
/// </summary>
internal static class RulesFactTestSupport
{
    /// <summary>The as-of of every request here. An input; no test reads a clock.</summary>
    public static readonly Instant AsOf = Instant.FromUtc(2026, 12, 8, 9, 0);

    /// <summary><c>content/docketing/golden/facts</c>, found by walking up from the test binaries.</summary>
    public static string FixtureDirectory { get; } = FindFixtureDirectory();

    /// <summary>The fixture file names (without extension), ordinal order.</summary>
    public static IReadOnlyList<string> FixtureNames() =>
        Directory.EnumerateFiles(FixtureDirectory, "*.json").Select(path => Path.GetFileNameWithoutExtension(path)!).Order(StringComparer.Ordinal).ToList();

    /// <summary>A fixture file's document, detached from its parser.</summary>
    public static JsonElement Document(string fixtureName)
    {
        using var parsed = JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureDirectory, fixtureName + ".json")));
        return parsed.RootElement.Clone();
    }

    /// <summary>The top-level <c>rightId</c> of a fixture file.</summary>
    public static Guid RightIdOf(string fixtureName) => Guid.Parse(Document(fixtureName).GetProperty("rightId").GetString()!);

    /// <summary>Options with the flag and the fixture folder set.</summary>
    public static IOptions<FactResolverOptions> Options(bool ipAdapterEnabled = false, string? fixtureDirectory = null) =>
        Microsoft.Extensions.Options.Options.Create(new FactResolverOptions
        {
            IpAdapterEnabled = ipAdapterEnabled,
            FixtureDirectory = fixtureDirectory ?? FixtureDirectory,
        });

    /// <summary>A host environment named <paramref name="name"/> (the fixture reader serves only Development and Testing).</summary>
    public static IHostEnvironment Environment(string name = FixtureFactResolver.TestingEnvironment) => new NamedEnvironment(name);

    /// <summary>The fixture reader over <paramref name="fixtureDirectory"/> (default: the golden facts) in <paramref name="environment"/>.</summary>
    public static FixtureFactResolver FixtureReader(string? fixtureDirectory = null, string environment = FixtureFactResolver.TestingEnvironment) =>
        new(Options(fixtureDirectory: fixtureDirectory), Environment(environment));

    /// <summary>A signed-in user caller.</summary>
    public static FactCaller User(string name = "user-a") =>
        FactCaller.ForUser(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, name)], "test")));

    /// <summary>A request for <paramref name="rightId"/>.</summary>
    public static FactRequest Request(Guid rightId, FactCaller? caller = null, Guid? familyId = null) => new()
    {
        RightId = rightId,
        AsOf = AsOf,
        Caller = caller ?? User(),
        FamilyId = familyId,
        ActionId = "action-1",
    };

    private static string FindFixtureDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "content", "docketing", "golden", "facts");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("content/docketing/golden/facts was not found above " + AppContext.BaseDirectory);
    }
}

/// <summary>A host environment with a name and nothing else the fact resolver reads.</summary>
internal sealed class NamedEnvironment(string name) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = name;

    public string ApplicationName { get; set; } = "Sprk.Bff.Api.Tests";

    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
}

/// <summary>
/// A stand-in for the IP module's facts service. It serves documents by right id, treats the ids in <see cref="Walled"/> as rights a
/// <see cref="FactCallerKind.User"/> may not read (a background run may), and records every call it receives.
/// </summary>
internal sealed class FakeIpFactSource : IIpFactSource
{
    private readonly Dictionary<Guid, JsonElement> _documents = new();

    /// <summary>Rights a user caller may not read.</summary>
    public HashSet<Guid> Walled { get; } = new();

    /// <summary>Every call: the right, the as-of and the exact caller object received.</summary>
    public List<(Guid RightId, Instant AsOf, FactCaller Caller)> Calls { get; } = new();

    /// <summary>Serves <paramref name="document"/> for <paramref name="rightId"/> (it need not be the document's own right id: a misbehaving source).</summary>
    public FakeIpFactSource Serve(Guid rightId, JsonElement document)
    {
        _documents[rightId] = document;
        return this;
    }

    public Task<IpFactReadResult> ReadAsync(Guid rightId, Instant asOf, FactCaller caller, CancellationToken cancellationToken = default)
    {
        Calls.Add((rightId, asOf, caller));
        if (!_documents.TryGetValue(rightId, out var document))
        {
            return Task.FromResult(IpFactReadResult.NotFound);
        }

        if (caller.Kind == FactCallerKind.User && Walled.Contains(rightId))
        {
            return Task.FromResult(IpFactReadResult.Forbidden);
        }

        return Task.FromResult(IpFactReadResult.Found(document));
    }
}
