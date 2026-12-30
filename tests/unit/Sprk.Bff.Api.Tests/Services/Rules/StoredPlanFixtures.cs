using System.Text;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Plans;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules;

/// <summary>The stored plans of <c>tests/fixtures/rules-plans</c>: what a build wrote on a run, read by this one (the README there).</summary>
public static class StoredPlanFixtures
{
    private static readonly Lazy<string> Folder = new(FindFolder);

    public static TheoryData<string> All() => new(Names());

    /// <summary>The fixtures that evaluate the Action and the two rules the README names: all but the plan of the maintenance rule alone.</summary>
    public static TheoryData<string> OfTheSharedAction() => new(Names().Where(n => n != "405f-pay-auto-lower-level"));

    /// <summary>The fixtures whose new content is a diagnostic: neither a do-not-renew plan nor one with a standing decision.</summary>
    public static TheoryData<string> DiagnosticsOnly() => new(WithoutDoNotRenew().Where(n => !n.StartsWith("405f-", StringComparison.Ordinal)));

    /// <summary>The fixtures whose new content is <see cref="RaiseRenewalIntent.StandingDecision"/> alone: without the do-not-renew plan.</summary>
    public static TheoryData<string> StandingDecision() => new(WithoutDoNotRenew().Where(n => n.StartsWith("405f-", StringComparison.Ordinal)));

    /// <summary>(fixture, known text, unknown text): an unknown kind, an unknown closed-set value and an unknown member.</summary>
    public static TheoryData<string, string, string> Unknown() => new()
    {
        { "405c-scope-off", "\"kind\":\"ScopeOff\"", "\"kind\":\"ScopeUnknown\"" },
        { "405c-do-not-renew", "\"alternative\":\"OpenTasks\"", "\"alternative\":\"Unknown\"" },
        { "405c-do-not-renew", "\"alternative\":\"OpenTasks\"", "\"unknownMember\":\"OpenTasks\"" },
        { "405f-none", "\"standingDecision\":\"NONE\"", "\"standingDecision\":\"ASK\"" },
    };

    internal static string Json(string name) => File.ReadAllText(Path.Combine(Folder.Value, name + ".json"));

    /// <summary>The hash the writing build computed.</summary>
    internal static string Hash(string name) => File.ReadAllText(Path.Combine(Folder.Value, name + ".hash")).Trim();

    /// <summary>The fixture with one text replaced, and the hash of those bytes: only the reader can refuse it, never the hash check.</summary>
    internal static (string Json, string Hash) WithUnknown(string name, string known, string unknown)
    {
        var json = Json(name);
        Assert.Contains(known, json, StringComparison.Ordinal);
        var bytes = CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(json.Replace(known, unknown, StringComparison.Ordinal)));
        return (Encoding.UTF8.GetString(bytes), ContentHash.OfCanonicalBytes(bytes));
    }

    private static IEnumerable<string> Names() =>
        Directory.GetFiles(Folder.Value, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal);

    private static IEnumerable<string> WithoutDoNotRenew() => Names().Where(n => !n.EndsWith("do-not-renew", StringComparison.Ordinal));

    private static string FindFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "tests", "fixtures", "rules-plans");
            if (Directory.Exists(candidate))
                return candidate;
        }

        throw new DirectoryNotFoundException("tests/fixtures/rules-plans was not found above " + AppContext.BaseDirectory);
    }
}
