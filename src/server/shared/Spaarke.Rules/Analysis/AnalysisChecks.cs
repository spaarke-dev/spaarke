using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

/// <summary>One entry of the check registry: a stable id, its name, its default severity and what it enforces.</summary>
/// <param name="Id">The stable check id (<c>SA101</c>...). Never reused, never renumbered, never removed: retire a check by saying so in <paramref name="Summary"/>.</param>
/// <param name="Name">The C# name of the constant that holds the id.</param>
/// <param name="DefaultSeverity">The severity the check has unless <see cref="AnalysisSettings"/> overrides it.</param>
/// <param name="Summary">One sentence: the rule the finding enforces.</param>
/// <param name="ValidatorCode">
/// The validator code (<c>RVnnn</c>, task 105) that reports the same defect for one document, or null. The analysis reports it again
/// because the CI <c>analyze</c> gate must be self-contained; a tool that prints both reports can fold the pair on this value.
/// </param>
public sealed record AnalysisCheckInfo(string Id, string Name, ContentSeverity DefaultSeverity, string Summary, string? ValidatorCode = null);

/// <summary>
/// The registry of every static-analysis check (spec FR-08). Each family of checks keeps its own list next to its ids
/// (<see cref="StructuralChecks.Info"/>: <c>SA1xx</c>; <see cref="DeepChecks.Info"/>: <c>SA2xx</c>); this class joins them, so a settings file, the CLI and the tests see one
/// namespace of ids. A test fails when an id is in a family but not here, is listed twice, or lacks a must-fire or must-not-fire fixture.
/// </summary>
public static class AnalysisChecks
{
    /// <summary>Every check, in id order.</summary>
    public static IReadOnlyList<AnalysisCheckInfo> All { get; } = StructuralChecks.Info.Concat(DeepChecks.Info).OrderBy(c => c.Id, StringComparer.Ordinal).ToList();

    /// <summary>The registry entry of <paramref name="id"/> (ordinal, case-sensitive), or null.</summary>
    public static AnalysisCheckInfo? Find(string? id) => id is null ? null : All.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.Ordinal));
}
