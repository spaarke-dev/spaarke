using System.Reflection;
using System.Text.Json.Serialization;

namespace Spaarke.Rules.Model;

/// <summary>
/// The schema spelling of a <see cref="RuleStage"/> (<c>FILING</c>, <c>PROSECUTION</c>, ...), read from the same
/// <see cref="JsonStringEnumMemberNameAttribute"/> the loader uses, so the two cannot drift. Task 606b.
/// </summary>
public static class RuleStageNames
{
    private static readonly IReadOnlyDictionary<RuleStage, string> ByStage = Enum.GetValues<RuleStage>()
        .ToDictionary(
            stage => stage,
            stage => typeof(RuleStage).GetField(stage.ToString())!.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()!.Name);

    /// <summary>Every stage spelling, in the schema's declared order.</summary>
    public static IReadOnlyList<string> All { get; } = Enum.GetValues<RuleStage>().Select(stage => ByStage[stage]).ToList();

    /// <summary>The schema spelling of <paramref name="stage"/>.</summary>
    public static string ToSchemaName(RuleStage stage) => ByStage[stage];

    /// <summary>Parses a stage spelling, case ignored (a filter value); false for any other text.</summary>
    public static bool TryParse(string? text, out RuleStage stage)
    {
        foreach (var (candidate, name) in ByStage)
        {
            if (string.Equals(name, text, StringComparison.OrdinalIgnoreCase))
            {
                stage = candidate;
                return true;
            }
        }

        stage = default;
        return false;
    }
}
