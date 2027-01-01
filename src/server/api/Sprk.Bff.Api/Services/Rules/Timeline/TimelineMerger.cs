using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Rules.Timeline;
using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Timeline;

/// <summary>
/// Turns the recorded events and the projection of one right into one list of <see cref="TimelineEntry"/> in date order (spaarke-rules-engine-r1
/// task 420; FR-20, FR-37). Pure: no I/O, no clock, so the same inputs give the same list.
/// </summary>
/// <remarks>
/// <para><b>A real Task wins.</b> A projected item is left out when a recorded engine Task has the same rule key and member key (the task 114
/// hand-off: "a real Task for a member the projection also lists must win"). The number left out is reported, so nothing vanishes silently.
/// Known limit (K): the key is the rule and the member, not the occurrence, so a recorded Task of an earlier occurrence of the same member
/// hides a projected later one; cycle members carry the period in their key, so they are not affected.</para>
/// <para><b>Two alternatives (task 405c).</b> A period the client does not renew projects the closed record and the open Tasks
/// (<see cref="ProjectedItem.Alternative"/>). Once a Task of one side is recorded, the other side is left out too: one side is created at a time.</para>
/// <para><b>Order.</b> By date (an entry with no date last), then recorded before projected, then rule key, member key, type code, event id, all
/// ordinal. The same order is used for a family (<see cref="FamilyTimelineMerger"/>), with the right id after the type code.</para>
/// </remarks>
public static class TimelineMerger
{
    /// <summary>
    /// The entry list of one right: <paramref name="actual"/> as recorded, and <paramref name="projection"/>'s items as projected entries
    /// (<paramref name="projectedItems"/> are the same items as <see cref="TimelineJson"/> serialized them, in the projection's item order).
    /// </summary>
    /// <param name="rightId">The right.</param>
    /// <param name="actual">The recorded events of the right.</param>
    /// <param name="projection">The projection, or null when projected items were not asked for.</param>
    /// <param name="projectedItems">The canonical JSON of each projected item, in the order of <see cref="TimelineProjection.Items"/>; empty with no projection.</param>
    /// <param name="suppressedProjected">How many projected items were left out because a recorded engine Task has their rule and member.</param>
    /// <param name="corrections">What to show on a recorded Action's <see cref="TimelineEntry.Correction"/>, by its id; null for none.</param>
    public static IReadOnlyList<TimelineEntry> Merge(
        Guid rightId,
        IReadOnlyList<ActualEvent> actual,
        TimelineProjection? projection,
        IReadOnlyList<System.Text.Json.JsonElement> projectedItems,
        out int suppressedProjected,
        IReadOnlyDictionary<Guid, TimelineDiagnostic>? corrections = null)
    {
        ArgumentNullException.ThrowIfNull(actual);
        ArgumentNullException.ThrowIfNull(projectedItems);
        suppressedProjected = 0;

        var entries = new List<TimelineEntry>(actual.Count + (projection?.Items.Count ?? 0));
        foreach (var e in actual)
        {
            entries.Add(ActualEntry(e) with { Correction = corrections?.GetValueOrDefault(e.EventId) });
        }

        if (projection is not null)
        {
            if (projectedItems.Count != projection.Items.Count)
            {
                throw new ArgumentException("There is not one serialized item for each projected item.", nameof(projectedItems));
            }

            var real = RealTasks(actual);
            for (var i = 0; i < projection.Items.Count; i++)
            {
                var item = projection.Items[i];
                if (real.Contains((item.Rule.RuleKey, item.MemberKey)) || OtherSideIsReal(item, projection.Items, real))
                {
                    suppressedProjected++;
                    continue;
                }

                entries.Add(ProjectedEntry(rightId, item, projectedItems[i]));
            }
        }

        return entries.OrderBy(e => e, Comparer<TimelineEntry>.Create(Compare)).ToList();
    }

    /// <summary>
    /// The Tasks of <paramref name="projection"/> that a person left out (task 408b-2), without those a recorded engine Task has the rule and member of: a real Task is shown as it
    /// is. Null when there are none.
    /// </summary>
    /// <param name="actual">The recorded events of the right.</param>
    /// <param name="projection">The projection, made with the choices the reader may see.</param>
    /// <param name="choices">Those choices.</param>
    internal static IReadOnlyList<TimelineLeftOutTask>? LeftOut(IReadOnlyList<ActualEvent> actual, TimelineProjection projection, IReadOnlyList<StoredTaskChoice> choices)
    {
        if (projection.LeftOut.Count == 0)
        {
            return null;
        }

        var real = RealTasks(actual);
        var shown = new List<TimelineLeftOutTask>();
        foreach (var left in projection.LeftOut.Where(l => !real.Contains((l.Item.Rule.RuleKey, l.Item.MemberKey))))
        {
            var action = Guid.ParseExact(left.ActionId, "D");
            var choice = choices.First(c => c.ActionId == action).Choice;
            shown.Add(new TimelineLeftOutTask(action, left.Item.Rule.RuleKey, left.Item.Rule.Version, left.Item.MemberKey, left.Item.TypeCode,
                LocalDatePattern.Iso.Format(left.Item.Date), LocalDatePattern.Iso.Format(left.Entry.SeenDueDate), choice.ChosenBy, choice.ChosenAt, choices.First(c => c.ActionId == action).TaskOf(left.Entry).HasReason));
        }

        return shown.Count == 0 ? null : shown;
    }

    /// <summary>The rule and member of the recorded engine Tasks: a manual Task or an Action has none of its own to collide with.</summary>
    private static HashSet<(string RuleKey, string MemberKey)> RealTasks(IReadOnlyList<ActualEvent> actual)
    {
        var real = new HashSet<(string RuleKey, string MemberKey)>();
        foreach (var e in actual)
        {
            if (e is { EngineStamped: true, Kind: ActualEventKind.Task, RuleKey: { } key, MemberKey: { } member })
            {
                real.Add((key, member));
            }
        }

        return real;
    }

    /// <summary>Whether a Task of the other alternative of <paramref name="item"/>'s renewal period is already recorded (task 405c).</summary>
    private static bool OtherSideIsReal(ProjectedItem item, IReadOnlyList<ProjectedItem> items, HashSet<(string RuleKey, string MemberKey)> real) =>
        item.Alternative is { } side
        && items.Any(other => other.Alternative is { } otherSide && otherSide != side
                              && other.PeriodNumber == item.PeriodNumber
                              && string.Equals(other.Rule.RuleKey, item.Rule.RuleKey, StringComparison.Ordinal)
                              && real.Contains((other.Rule.RuleKey, other.MemberKey)));

    internal static int Compare(TimelineEntry a, TimelineEntry b)
    {
        // A date is yyyy-MM-dd, so ordinal order is date order; no date sorts after every date.
        var byDate = (a.Date, b.Date) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            _ => string.CompareOrdinal(a.Date, b.Date),
        };
        if (byDate != 0)
        {
            return byDate;
        }

        var bySource = string.CompareOrdinal(a.Source, b.Source); // "Actual" < "Projected"
        if (bySource != 0)
        {
            return bySource;
        }

        var byRule = string.CompareOrdinal(a.RuleKey, b.RuleKey);
        if (byRule != 0)
        {
            return byRule;
        }

        var byMember = string.CompareOrdinal(a.MemberKey, b.MemberKey);
        if (byMember != 0)
        {
            return byMember;
        }

        var byType = string.CompareOrdinal(a.TypeCode, b.TypeCode);
        if (byType != 0)
        {
            return byType;
        }

        var byRight = a.RightId.CompareTo(b.RightId);
        if (byRight != 0)
        {
            return byRight;
        }

        return Nullable.Compare(a.EventId, b.EventId);
    }

    private static TimelineEntry ActualEntry(ActualEvent e)
    {
        // A Task sits at its due date; an Action (and any other row) at its base date. Either falls back to the other so a row is never undated by choice.
        var date = e.Kind == ActualEventKind.Task ? e.DueDate ?? e.BaseDate : e.BaseDate ?? e.DueDate;
        return new TimelineEntry
        {
            Source = TimelineSources.Actual,
            Kind = e.Kind.ToString(),
            Status = StatusLabel(e.StatusCode),
            RightId = e.RightId,
            Date = Format(date),
            EventId = e.EventId,
            TypeCode = e.TypeCode,
            Name = e.Name,
            RuleKey = e.EngineStamped ? e.RuleKey : null,
            RuleVersion = e.EngineStamped ? e.RuleVersion : null,
            MemberKey = e.EngineStamped ? e.MemberKey : null,
            BaseDate = Format(e.BaseDate),
            DueDate = Format(e.DueDate),
            FinalDueDate = Format(e.FinalDueDate),
            CompletedDate = Format(e.CompletedDate),
        };
    }

    private static TimelineEntry ProjectedEntry(Guid rightId, ProjectedItem item, System.Text.Json.JsonElement json) => new()
    {
        Source = TimelineSources.Projected,
        Kind = item.Kind.ToString(),
        Status = item.Status.ToString(),
        RightId = rightId,
        Date = Format(item.Date),
        TypeCode = item.TypeCode,
        RuleKey = item.Rule.RuleKey,
        RuleVersion = item.Rule.Version,
        MemberKey = item.MemberKey,
        FinalDueDate = Format(item.FinalDueDate),
        DateBasis = item.DateBasis.ToString(),
        Projected = json,
    };

    /// <summary>The status reason as a name; a value outside the option set is <c>Unknown</c>, never a guess.</summary>
    internal static string StatusLabel(int? statusCode) => statusCode switch
    {
        EventStatusCode.Draft => "Draft",
        EventStatusCode.NoFurtherAction => "NoFurtherAction",
        EventStatusCode.Open => "Open",
        EventStatusCode.Completed => "Completed",
        EventStatusCode.Closed => "Closed",
        EventStatusCode.Cancelled => "Cancelled",
        EventStatusCode.Transferred => "Transferred",
        EventStatusCode.OnHold => "OnHold",
        EventStatusCode.Reassigned => "Reassigned",
        _ => "Unknown",
    };

    private static string? Format(LocalDate? date) => date is { } d ? LocalDatePattern.Iso.Format(d) : null;
}

/// <summary>
/// Merges the timelines of a family's members into one list in date order (task 420; FR-37). Pure. Every entry already names its right, so the
/// merge is a stable sort on the shared order of <see cref="TimelineMerger"/>; no entry is dropped or changed.
/// </summary>
public static class FamilyTimelineMerger
{
    /// <summary>Every member's entries in one list in date order.</summary>
    public static IReadOnlyList<TimelineEntry> Merge(IEnumerable<IReadOnlyList<TimelineEntry>> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        return members.SelectMany(m => m).OrderBy(e => e, Comparer<TimelineEntry>.Create(TimelineMerger.Compare)).ToList();
    }
}
