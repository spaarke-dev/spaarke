using System.Globalization;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Execution.Core;

/// <summary>
/// What a person reads on a held renewal Task that an evaluation planned again (spaarke-rules-engine-r1 task 405n, slice 2e; uac-r2): at the top of its
/// description, one line for each date that changed, "The dates were updated on 24 December 2026. Due date: 1 June 2026, now 1 September 2026."
/// </summary>
/// <remarks>
/// <para><b>For people only.</b> A held item has no date columns, so its description says them; users can edit it, so no engine step reads a date back from it.
/// The old and the new dates come from the plans of the old and the new run.</para>
/// <para><b>Nothing below them is changed</b> (uac-r2, 2026-12-24). A new block goes above everything that is there, the engine's earlier blocks included: nobody
/// can say that an earlier one is still exactly what the engine wrote. Each line keeps its day, so the newest is on top and the older ones read as history. The
/// text is never cut: when there is no room, the item is not updated.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="PlanExecutor.HeldItemColumns"/> names an item, and the closure routes
/// put its dates in an answer. (2) Extension: neither says that dates changed, or changes a text that is there. (3) Cost of doing nothing: a person confirms new
/// dates without being told that they are new.</para>
/// </remarks>
internal static class HeldItemDates
{
    private const string NoDate = "none";

    /// <summary>The lines for what changed between <paramref name="old"/> and <paramref name="now"/>, on <paramref name="day"/>; none when no date changed.</summary>
    internal static IReadOnlyList<string> LinesOf(TaskEffect old, TaskEffect now, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(old);
        ArgumentNullException.ThrowIfNull(now);
        (string Name, DateOnly? Old, DateOnly? Now)[] dates =
            [("Base date", old.BaseDate, now.BaseDate), ("Due date", old.DueDate, now.DueDate), ("Final due date", old.FinalDueDate, now.FinalDueDate)];
        return dates.Where(d => d.Old != d.Now).Select(d => $"The dates were updated on {Text(day)}. {d.Name}: {Text(d.Old)}, now {Text(d.Now)}.").ToList();
    }

    /// <summary>
    /// <paramref name="lines"/> above <paramref name="description"/>, which stays as it is to the last character. Null: together they are longer than
    /// <paramref name="maxLength"/>, and nothing may be cut.
    /// </summary>
    internal static string? Above(string? description, IReadOnlyList<string> lines, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var text = string.Join(Environment.NewLine, lines) + (string.IsNullOrEmpty(description) ? string.Empty : Environment.NewLine + description);
        return text.Length > maxLength ? null : text;
    }

    /// <summary>A date as a person reads it in these texts.</summary>
    internal static string Text(DateOnly? date) => date?.ToString("d MMMM yyyy", CultureInfo.InvariantCulture) ?? NoDate;
}
