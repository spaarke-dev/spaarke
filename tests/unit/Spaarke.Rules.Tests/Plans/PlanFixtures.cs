using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Evaluation.Fixtures;

namespace Spaarke.Rules.Tests.Plans;

/// <summary>The stored plans of <c>tests/fixtures/rules-plans</c> (its README says which build wrote each).</summary>
internal static class PlanFixtures
{
    internal static string Folder => EvaluationFixtures.RepoPath("tests", "fixtures", "rules-plans");

    internal static IReadOnlyList<string> Names() =>
        Directory.GetFiles(Folder, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal).ToList();

    internal static string Json(string name) => File.ReadAllText(Path.Combine(Folder, name + ".json"));

    /// <summary>The hash the writing build computed.</summary>
    internal static string Hash(string name) => File.ReadAllText(Path.Combine(Folder, name + ".hash")).Trim();

    internal static OutcomePlan Plan(string name) => PlanJson.Parse(Json(name));
}
