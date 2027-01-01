using NodaTime;
using Spaarke.Rules.Evaluation.Cycles;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings;

/// <summary>One line of a right's finding Task: a period and which of its Tasks; both null for the line about the right as a whole.</summary>
/// <param name="Period">The period.</param>
/// <param name="Member"><see cref="RenewalMembers.Due"/>, <see cref="RenewalMembers.Grace"/> or <see cref="RenewalMembers.Instruction"/>.</param>
/// <param name="ShownDate">The date the line shows; null when none is known.</param>
internal sealed record RenewalFindingLine(int? Period, string? Member, LocalDate? ShownDate)
{
    /// <summary>What the Task itself says about its seal: a code of <see cref="RenewalCheckCodes"/>, or null.</summary>
    public string? SealCode { get; init; }

    /// <summary>Which line it is. The date and the seal are not part of it.</summary>
    internal (int?, string?) Key => (Period, Member);
}

/// <summary>
/// spaarke-rules-engine-r1 task 405m: the lines a right's findings give. Pure. A line says which Task to look at and never why: the code, the reason and the dates of a finding
/// are not in it, so two kinds of finding about one Task are one line.
/// </summary>
/// <remarks>
/// <para><b>The date</b> depends on the right, the period and the member only: the date of the verified Task there; else the one the rule gives that very period
/// (<see cref="ExpectedRenewal.OfPeriod"/>), whatever is recorded about it; else the one a trusted run planned for it; else the one the line has shown so far. A date of the renewal
/// row, or of the finding, is never used, also not to say that something is due soon. Only the finding that the right's family is not known, which names no period, is ready by its own
/// date, the due date of the first period that waits; its line shows none.</para>
/// <para><b>A line that is on the Task</b> stays there as long as any finding about its period and member is stored, ready to be shown or not: one kind of finding may follow
/// another.</para>
/// <para><b>A Task whose seal is not verified</b> gives its period and member only as a trusted run planned it, and never its date. One that was changed gives the same line whether
/// its row is still of this right, of another, of none, or gone.</para>
/// </remarks>
internal static class RenewalFindingLines
{
    private static readonly string[] MembersInOrder = [RenewalMembers.Due, RenewalMembers.Grace, RenewalMembers.Instruction];

    /// <summary>The codes about the seal of one Task, the one that is said when there are several first.</summary>
    private static readonly string[] SealCodes = [RenewalCheckCodes.TaskChangedOutside, RenewalCheckCodes.TaskHasNoSeal, RenewalCheckCodes.TaskMadeBeforeSeal];

    /// <summary>The lines, by period, then payment, grace and instruction; the line about the right as a whole last.</summary>
    /// <param name="right">What was read of the right.</param>
    /// <param name="runs">Its runs, when they were read.</param>
    /// <param name="tasks">Its Tasks, placed.</param>
    /// <param name="findings">The findings as they are stored now.</param>
    /// <param name="stored">The lines as they are stored, on the Task or quiet.</param>
    /// <param name="today">Today.</param>
    /// <param name="alertOpen">The alert about missing seals stands for those findings.</param>
    /// <param name="notChecked">A part of the right was not checked: a line that is on the Task stays, also with no finding.</param>
    internal static IReadOnlyList<RenewalFindingLine> Of(
        RenewalCheckRight right, RenewalCheckRuns? runs, IReadOnlyList<RenewalCheckTask> tasks, IReadOnlyList<RenewalRecordedFinding> findings,
        IReadOnlyList<RenewalFindingLineRow> stored, LocalDate today, bool alertOpen, bool notChecked)
    {
        ArgumentNullException.ThrowIfNull(right);
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(stored);
        var byId = tasks.Where(t => IsPlaced(t, runs)).ToDictionary(t => t.Row.Id);
        var before = stored.ToDictionary(l => (l.Period, l.Member));
        var byRule = new Dictionary<int, ExpectedRenewalResult?>();
        var found = findings.SelectMany(f => PlacesOf(f, byId).Select(place => (Place: place, f.Row))).GroupBy(f => f.Place, f => f.Row).Select(LineOf).OfType<RenewalFindingLine>().ToList();
        if (notChecked)
            found.AddRange(stored.Where(l => !l.IsQuiet && found.All(f => f.Key != (l.Period, l.Member))).Select(l => new RenewalFindingLine(l.Period, l.Member, l.ShownDate)).ToList());
        return InOrder(found);

        RenewalFindingLine? LineOf(IGrouping<(int? Period, string? Member), RenewalFindingRow> about)
        {
            var date = about.Key is { Period: { } period, Member: { } member } ? DateOf(period, member) : null;
            var ready = about.Where(row => row.IsReadyToShow(today, row.Code == RenewalOwnCodes.RightFamilyUnknown ? row.DueDate : date) && row.IsShownByItself(today, alertOpen, date)).ToList();
            return ready.Count == 0 && !before.ContainsKey(about.Key) ? null : new RenewalFindingLine(about.Key.Period, about.Key.Member, date)
            {
                SealCode = about.Key.Period is null ? null : SealCodes.FirstOrDefault(code => ready.Exists(row => SealOf(row) == code)),
            };
        }

        LocalDate? DateOf(int period, string member) =>
            OfTask(period, member, tasks) ?? OfRule(period, member) ?? (runs?.PlannedDates.TryGetValue((period, member), out var planned) == true ? planned : (LocalDate?)null)
            ?? before.GetValueOrDefault((period, member))?.ShownDate;

        LocalDate? OfRule(int period, string member)
        {
            if (!byRule.TryGetValue(period, out var plan))
                byRule[period] = plan = right.AskedWith is { } context ? ExpectedRenewal.OfPeriod(context, period) : null;
            return member switch
            {
                RenewalMembers.Grace => plan?.GraceEnd,
                RenewalMembers.Instruction => plan?.InstructionDeadline,
                _ => plan?.DueDate,
            };
        }
    }

    /// <summary>The lines in the order the Task shows them.</summary>
    internal static IReadOnlyList<RenewalFindingLine> InOrder(IEnumerable<RenewalFindingLine> lines) =>
        [.. lines.OrderBy(l => l.Period ?? int.MaxValue).ThenBy(l => Array.IndexOf(MembersInOrder, l.Member))];

    /// <summary>
    /// What is said of the Task itself. A Task that a trusted run made and that is gone has the same words as one that was changed: the entry never tells the two apart. A finding that is
    /// not about a Task says nothing here.
    /// </summary>
    private static string? SealOf(RenewalFindingRow row) =>
        row is { Code: RenewalCheckCodes.Deleted, Member: not null and not RenewalMembers.Row } ? RenewalCheckCodes.TaskChangedOutside : SealCodes.Contains(row.Code) ? row.Code : null;

    /// <summary>Which Tasks a finding is about: those it names; else its period, one line for each when it is about several; else the right as a whole.</summary>
    private static IEnumerable<(int? Period, string? Member)> PlacesOf(RenewalRecordedFinding finding, Dictionary<Guid, RenewalCheckTask> tasks)
    {
        var row = finding.Row;
        var named = finding.RowIds.Append(row.RowId ?? Guid.Empty).Distinct().Where(tasks.ContainsKey)
            .Select(id => ((int?)tasks[id].Row.Period, (string?)MemberOf(tasks[id].Row.Member))).ToList();
        if (SealCodes.Contains(row.Code))
            return named.Count > 0 ? named : [(null, null)]; // Without a trusted run nobody knows its period.
        if (row.Period is not { } first)
            return named.Count > 0 ? named : [(null, null)];

        var last = row.ThroughPeriod is { } through && through > first ? through : first;
        var others = Enumerable.Range(first, last - first + 1).Where(p => named.All(n => n.Item1 != p)).Select(p => ((int?)p, (string?)MemberOf(row.Member)));
        return named.Count > 0 && last == first ? named : named.Concat(others);
    }

    /// <summary>Which of the period's Tasks a member stands for: anything that is not the grace or the instruction Task is the payment.</summary>
    private static string MemberOf(string? member) => member is RenewalMembers.Grace or RenewalMembers.Instruction ? member : RenewalMembers.Due;

    private static bool IsPlaced(RenewalCheckTask task, RenewalCheckRuns? runs) =>
        !task.IsUnverified || runs?.PlannedAs.ContainsKey(task.Row.Id) == true || runs?.Tasks.Any(t => t.Row.Id == task.Row.Id) == true;

    /// <summary>The date of the verified Task there: an open one before a closed one, the earliest date first.</summary>
    private static LocalDate? OfTask(int period, string member, IReadOnlyList<RenewalCheckTask> tasks) => tasks
        .Where(t => t.Row.AppCreated && !t.IsUnverified && t.Row.Period == period && MemberOf(t.Row.Member) == member && t.Row.DueDate is not null)
        .OrderBy(t => t.Row.Member == member ? 0 : 1).ThenBy(t => t.Row.State == RenewalTaskState.Open ? 0 : 1).ThenBy(t => t.Row.DueDate).ThenBy(t => t.Row.Id)
        .FirstOrDefault()?.Row.DueDate;
}
