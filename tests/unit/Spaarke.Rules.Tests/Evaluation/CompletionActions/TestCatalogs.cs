using System.Text.Json.Nodes;
using Spaarke.Rules.Model;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation.Completions;

/// <summary>The catalogs and rule fixtures of the completion-Action tests (task 108), read from <c>CompletionActions/Fixtures/</c>.</summary>
internal static class TestCatalogs
{
    /// <summary>A release with no catalog file.</summary>
    internal static CatalogSet Empty { get; } = Load([]);

    /// <summary>The synthetic US trademark catalog: TM.RENEWAL and its completion Actions, a milestone, the loop fixtures' types.</summary>
    internal static CatalogSet TmRenewal() => Load([File.ReadAllText(FixturePath("catalog.us-tm-renewal.json"))]);

    /// <summary>A rule fixture of the folder as JSON.</summary>
    internal static JsonObject Rule(string fileName) => JsonNode.Parse(File.ReadAllText(FixturePath(fileName)))!.AsObject();

    internal static string FixturePath(string fileName) =>
        RepoPath("tests", "unit", "Spaarke.Rules.Tests", "Evaluation", "CompletionActions", "Fixtures", fileName);

    private static CatalogSet Load(IEnumerable<string> json)
    {
        var result = CatalogSet.Load(json.Select((text, i) => new CatalogSource("catalog-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".json", text)));
        return result.Value ?? throw new InvalidOperationException("The test catalog did not load: " + string.Join("; ", result.Errors));
    }
}
