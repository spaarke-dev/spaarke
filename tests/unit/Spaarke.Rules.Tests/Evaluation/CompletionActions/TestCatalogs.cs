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

    /// <summary>The Action by which a renewal is not payable, in <see cref="TmRenewalWithNotPayable"/>.</summary>
    internal const string NotPayable = "US.TM.RENEWAL.NOT_PAYABLE";

    /// <summary><see cref="TmRenewal"/> where TM.RENEWAL has the notPayableAction <see cref="NotPayable"/> (task 405ad, rule 19).</summary>
    internal static CatalogSet TmRenewalWithNotPayable()
    {
        var root = JsonNode.Parse(File.ReadAllText(FixturePath("catalog.us-tm-renewal.json")))!.AsObject();
        var actions = root["actionTypes"]!.AsArray();
        var action = actions.Single(a => a!["code"]!.GetValue<string>() == "US.TM.RENEWAL.FILED")!.DeepClone();
        action["code"] = NotPayable;
        actions.Add(action);
        root["taskTypes"]!.AsArray().Single(t => t!["code"]!.GetValue<string>() == "TM.RENEWAL")!["notPayableAction"] = NotPayable;
        return Load([root.ToJsonString()]);
    }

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
