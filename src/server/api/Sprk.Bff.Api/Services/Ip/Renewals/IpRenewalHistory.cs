using Spaarke.Dataverse.Ip;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>The stored values of a <c>sprk_iprenewal</c> row that decide whether it counts as renewal history, and what it says.</summary>
internal interface IIpRenewalHistoryRow
{
    /// <summary>The row id (<c>sprk_iprenewalid</c>).</summary>
    Guid Id { get; }

    /// <summary><c>createdby</c>, set by Dataverse.</summary>
    Guid? CreatedBy { get; }

    /// <summary><c>createdonbehalfby</c>, set by Dataverse.</summary>
    Guid? CreatedOnBehalfBy { get; }

    /// <summary>The stored <c>sprk_rightid</c>.</summary>
    Guid? RightId { get; }

    /// <summary>The stored <c>sprk_designitemid</c>; null for a right that renews as a whole.</summary>
    Guid? DesignItemId { get; }

    /// <summary>The stored <c>sprk_periodnumber</c>.</summary>
    int? PeriodNumber { get; }

    /// <summary>The stored <c>sprk_periodscovered</c> (null reads as 1).</summary>
    int? PeriodsCovered { get; }

    /// <summary>The stored <c>sprk_outcome</c> option value.</summary>
    long? Outcome { get; }
}

/// <summary>What a <c>systemuser</c> is.</summary>
internal enum IpRenewalCreatorKind
{
    /// <summary>A person (<c>applicationid</c> empty).</summary>
    Person,

    /// <summary>An application user.</summary>
    Application,

    /// <summary>There is no such user (the read completed), or, for an on-behalf-of user only, its read failed. A creator whose read failed has no
    /// kind: the read of the history fails (<see cref="IpRenewalHistorySource.CreatorKindsAsync{T}"/>).</summary>
    NotKnown,
}

/// <summary>What one stored renewal row is to a right's history. Every kind but <see cref="Counts"/> and the two a person created makes the
/// history unreadable (<see cref="IpRenewalHistory.IsUnreadable"/>).</summary>
internal enum IpRenewalRowKind
{
    /// <summary>This application created it, on no one's behalf, its id is the computed one, and its outcome is empty or a known value: it counts.</summary>
    Counts,

    /// <summary>A person created it: ignored, wherever its id sits.</summary>
    Person,

    /// <summary>A person's, with an application, or a user that is not known, in <c>createdonbehalfby</c>: ignored too, and carried in the answer
    /// (<see cref="IpRenewalJudgedHistory{T}.PersonRowsWithApplication"/>).</summary>
    PersonWithApplication,

    /// <summary>An application created it on someone's behalf: unreadable.</summary>
    ApplicationOnBehalfOf,

    /// <summary>Another application created it: unreadable.</summary>
    OtherApplication,

    /// <summary>This application's, but its id is not the computed one of its stored right, design item and period: unreadable.</summary>
    IdMismatch,

    /// <summary>This application's, at its computed id, but its stored outcome is not a known value: unreadable, because it cannot be told whether
    /// the period is paid, recorded or open.</summary>
    UnknownOutcome,

    /// <summary>Its creator is not found, so whose row it is cannot be told: unreadable.</summary>
    CreatorNotFound,
}

/// <summary>A row that makes a history unreadable, and why (a kind for which <see cref="IpRenewalHistory.IsUnreadable"/> holds).</summary>
internal readonly record struct IpRenewalUnreadableRow(Guid RowId, IpRenewalRowKind Reason);

/// <summary>An ignored row of kind <see cref="IpRenewalRowKind.PersonWithApplication"/>, and what its on-behalf-of user is
/// (<see cref="IpRenewalCreatorKind.Application"/> or <see cref="IpRenewalCreatorKind.NotKnown"/>).</summary>
internal readonly record struct IpRenewalPersonRow(Guid RowId, IpRenewalCreatorKind DelegateKind);

/// <summary>
/// The answer about one right's renewal history: <see cref="Readable"/> (these rows) or <see cref="Unreadable"/> (because of these rows). Made
/// only by <see cref="IpRenewalHistory"/> (<see cref="IpRenewalHistory.Judge{T}"/>, <see cref="IpRenewalHistory.Withheld{T}"/>). The history questions take <see cref="Readable"/> alone, so a caller has to say what it does
/// with the other answer.
/// </summary>
internal abstract class IpRenewalJudgedHistory<T>
    where T : IIpRenewalHistoryRow
{
    private IpRenewalJudgedHistory(IReadOnlyList<IpRenewalPersonRow> personRowsWithApplication) => PersonRowsWithApplication = personRowsWithApplication;

    /// <summary>The ignored rows of kind <see cref="IpRenewalRowKind.PersonWithApplication"/>.</summary>
    internal IReadOnlyList<IpRenewalPersonRow> PersonRowsWithApplication { get; }

    /// <summary>Every row that counts, of every design item. No row at all is a readable history too.</summary>
    internal sealed class Readable : IpRenewalJudgedHistory<T>
    {
        private readonly IReadOnlyList<(int Period, T Row)> _rows;

        internal Readable(IReadOnlyList<(int Period, T Row)> rows, IReadOnlyList<IpRenewalPersonRow> personRowsWithApplication, int? skippedThroughPeriod)
            : base(personRowsWithApplication) => (_rows, SkippedThroughPeriod) = (rows, skippedThroughPeriod);

        /// <summary>The skip limit of the right's reinstatements; null when there is none
        /// (<see cref="IpRenewalHistory.Judge{T}"/>).</summary>
        internal int? SkippedThroughPeriod { get; }

        /// <summary>The rows of one series, each at its period: <paramref name="designItemId"/>'s, or (null) the right's as a whole.</summary>
        internal IReadOnlyList<(int Period, T Row)> Series(Guid? designItemId) => _rows.Where(r => r.Row.DesignItemId == designItemId).ToList();

        /// <summary>The design items that have a series (none for a right that renews as a whole).</summary>
        internal IReadOnlyList<Guid> DesignItemIds => _rows.Select(r => r.Row.DesignItemId).OfType<Guid>().Distinct().ToList();
    }

    /// <summary>The history cannot be read, because of <see cref="Rows"/> (at least one; none for <see cref="IpRenewalHistory.Withheld{T}"/>). It is never
    /// "no history".</summary>
    internal sealed class Unreadable : IpRenewalJudgedHistory<T>
    {
        internal Unreadable(IReadOnlyList<IpRenewalUnreadableRow> rows, IReadOnlyList<IpRenewalPersonRow> personRowsWithApplication)
            : base(personRowsWithApplication) => Rows = rows;

        internal IReadOnlyList<IpRenewalUnreadableRow> Rows { get; }
    }
}

/// <summary>
/// spaarke-ip-module-r1: THE one judgement of a right's renewal history, shared by the fact document (<see cref="IpFactReadModel"/>), W3
/// (<see cref="IpRenewalPeriodRules.Decide"/>) and, for its one row, W5 (<see cref="IpRenewalDecisionRules"/>), so the engine plans from exactly
/// the history W3 enforces. Pure: the rows and the creators' kinds are read by <see cref="IpRenewalHistorySource"/>.
/// </summary>
/// <remarks>
/// <para><b>Which rows count.</b> The table in <c>notes/renewal-history.md</c> and the fact contract §1.12 (<see cref="KindOf"/>). The creator
/// columns are set by Dataverse. A row a person created is ignored, so no person can stop a right's renewals by creating one. Every other row
/// that does not count makes the history unreadable: it is reported, never skipped.</para>
/// <para><b>The whole right.</b> All design items are judged together: a row whose design item changed belongs to no series that can be named,
/// so one unreadable row makes every series of the right unreadable. The readable rows are then split (<c>Readable.Series</c>).</para>
/// <para><b>Its period</b> is the stored number, which the computed id proves.</para>
/// <para><b>Stored values that still feed the facts (accepted known limit, #4395).</b> On a row that counts: <c>sprk_outcome</c> (empty or a
/// known value), <c>sprk_paidon</c> and <c>sprk_periodscovered</c> (a recorded row's span: no other evidence of a block payment exists).</para>
/// <para><b>After a reinstatement.</b> A right that lapsed and was reinstated can keep a row of a period that lapsed. A row without a design item
/// whose last covered period is at or below <c>Judge</c>'s <c>skippedThroughPeriod</c> (from <see cref="IpReinstatementReader"/>) is closed history
/// (<see cref="IsSkipped"/>, the one place that says so): it is not open (<see cref="OpenPeriod{T}"/>), and W3 neither updates it nor refuses a later
/// period because it is abandoned (<see cref="IpRenewalPeriodRules.Decide"/>). The row stays in the history, and the last recorded and the last paid
/// period are what they were.</para>
/// <para><b>Failed reads.</b> An unknown application identity, a creator whose kind is not given, and a row with no creator throw: the caller
/// retries. None of them is an answer about the history. A creator that a completed read did not find is an answer: its row is unreadable. So is an
/// on-behalf-of user of a person's row that is not found or cannot be read: the row is ignored whoever that user is.</para>
/// </remarks>
internal static class IpRenewalHistory
{
    /// <summary>
    /// The history of right <paramref name="rightId"/>. Judged are the rows of <paramref name="rows"/> whose stored right it is, and those at a
    /// computed right-level id of it (a row that was moved off it). Other rights' rows are left out, so one read of several rights can be judged
    /// right by right.
    /// </summary>
    /// <param name="me">The application's own <c>systemuserid</c>.</param>
    /// <param name="creators">The kind of every creator that is not <paramref name="me"/> (<see cref="IpRenewalHistorySource.CreatorKindsAsync{T}"/>).</param>
    /// <param name="skippedThroughPeriod">The skip limit of the right's reinstatements (<see cref="IpLastingReinstatement.SkippedThroughPeriod"/>); null when
    /// there is none. Every caller states it. Only the reinstatement route passes a plain null (<c>IpRenewalHistoryJudgeCallerGuardTests</c>).</param>
    internal static IpRenewalJudgedHistory<T> Judge<T>(
        IEnumerable<T> rows, Guid rightId, Guid me, IReadOnlyDictionary<Guid, IpRenewalCreatorKind> creators, int? skippedThroughPeriod)
        where T : IIpRenewalHistoryRow
    {
        var counted = new List<(int Period, T Row)>();
        var unreadable = new List<IpRenewalUnreadableRow>();
        var withApplication = new List<IpRenewalPersonRow>();
        foreach (var row in RowsOf(rows, rightId))
        {
            switch (KindOf(row, me, creators))
            {
                case IpRenewalRowKind.Counts:
                    counted.Add((row.PeriodNumber!.Value, row));
                    break;
                case IpRenewalRowKind.Person:
                    break;
                case IpRenewalRowKind.PersonWithApplication:
                    withApplication.Add(new IpRenewalPersonRow(row.Id, KindOfUser(row.CreatedOnBehalfBy!.Value, me, creators)));
                    break;
                case var reason:
                    unreadable.Add(new IpRenewalUnreadableRow(row.Id, reason));
                    break;
            }
        }

        return unreadable.Count > 0
            ? new IpRenewalJudgedHistory<T>.Unreadable(unreadable, withApplication)
            : new IpRenewalJudgedHistory<T>.Readable(counted, withApplication, skippedThroughPeriod);
    }

    /// <summary>The rows of <paramref name="rows"/> that the history of right <paramref name="rightId"/> is judged from (<see cref="Judge{T}"/>), those it
    /// ignores included.</summary>
    internal static IEnumerable<T> RowsOf<T>(IEnumerable<T> rows, Guid rightId)
        where T : IIpRenewalHistoryRow
    {
        ArgumentNullException.ThrowIfNull(rows);
        var ids = IpRenewalPeriodRules.PeriodsById(rightId, designItemId: null);
        return rows.Where(r => r.RightId == rightId || ids.ContainsKey(r.Id));
    }

    /// <summary>The answer for a person who may not read everything the history is judged from: a history that cannot be read, which names no row.</summary>
    internal static IpRenewalJudgedHistory<T> Withheld<T>()
        where T : IIpRenewalHistoryRow =>
        new IpRenewalJudgedHistory<T>.Unreadable([], []);

    /// <summary>The kind of one row, whatever right it is asked about.</summary>
    internal static IpRenewalRowKind KindOf(IIpRenewalHistoryRow row, Guid me, IReadOnlyDictionary<Guid, IpRenewalCreatorKind> creators)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(creators);
        if (me == Guid.Empty)
            throw new InvalidOperationException("The application's own identity is unknown; the renewal history cannot be judged.");
        if (row.CreatedBy is not { } creator)
            throw new InvalidOperationException("A renewal row was read without its creator; the renewal history cannot be judged.");

        switch (KindOfUser(creator, me, creators))
        {
            case IpRenewalCreatorKind.NotKnown:
                return IpRenewalRowKind.CreatorNotFound;
            case IpRenewalCreatorKind.Application:
                return row.CreatedOnBehalfBy is not null ? IpRenewalRowKind.ApplicationOnBehalfOf
                    : creator != me ? IpRenewalRowKind.OtherApplication
                    : PeriodAtItsId(row, me) is null ? IpRenewalRowKind.IdMismatch
                    : !IpFactCodes.IsKnownOutcome(row.Outcome) ? IpRenewalRowKind.UnknownOutcome
                    : IpRenewalRowKind.Counts;
            default:
                return row.CreatedOnBehalfBy is { } actual && KindOfUser(actual, me, creators) != IpRenewalCreatorKind.Person
                    ? IpRenewalRowKind.PersonWithApplication
                    : IpRenewalRowKind.Person;
        }
    }

    /// <summary>
    /// The period of a row that counts: created by <paramref name="me"/> on no one's behalf, at the computed id
    /// (<see cref="IpRenewalRowId.RowIdOf"/>) of its own stored right, design item and period, with an outcome that is empty or a known value.
    /// Null for every other row, whatever it is, so no caller takes a period from a row <see cref="KindOf"/> calls unreadable.
    /// </summary>
    internal static int? CountedPeriod(IIpRenewalHistoryRow row, Guid me)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IpFactCodes.IsKnownOutcome(row.Outcome) ? PeriodAtItsId(row, me) : null;
    }

    /// <summary>The period <paramref name="me"/>'s own row stands at by its id, whatever its outcome; null when the id does not prove it.</summary>
    private static int? PeriodAtItsId(IIpRenewalHistoryRow row, Guid me) =>
        me != Guid.Empty && row.CreatedBy == me && row.CreatedOnBehalfBy is null
        && row.RightId is { } right && row.PeriodNumber is >= 1 and <= IpRenewalRowId.MaxPeriod and { } period
        && row.Id == IpRenewalRowId.RowIdOf(right, row.DesignItemId, period)
            ? period
            : null;

    /// <summary>Whether a row of <paramref name="kind"/> makes the history unreadable: every kind that neither counts nor is a person's.</summary>
    internal static bool IsUnreadable(IpRenewalRowKind kind) =>
        kind is not (IpRenewalRowKind.Counts or IpRenewalRowKind.Person or IpRenewalRowKind.PersonWithApplication);

    private static IpRenewalCreatorKind KindOfUser(Guid user, Guid me, IReadOnlyDictionary<Guid, IpRenewalCreatorKind> creators) =>
        user == me ? IpRenewalCreatorKind.Application
            : creators.TryGetValue(user, out var kind) ? kind
            : throw new InvalidOperationException("The kind of a renewal row's creator is unknown; the renewal history cannot be judged.");

    /// <summary>The last recorded period of a series: the highest last period a recorded row covers (period + covered − 1), or null.</summary>
    internal static int? LastRecordedPeriod<T>(IpRenewalJudgedHistory<T>.Readable history, Guid? designItemId)
        where T : IIpRenewalHistoryRow
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Series(designItemId).Where(t => IpFactCodes.IsRecordedOutcome(t.Row.Outcome))
            .Select(t => (int?)IpFactCodes.LastPeriodCovered(t.Period, t.Row.PeriodsCovered))
            .Max();
    }

    /// <summary>The last period of a series that is not payable (contract 1.10.0): the highest last period a row with that outcome covers, or null. Rows that a
    /// reinstatement left behind count too: the outcome was decided, whatever the right did since.</summary>
    internal static int? LastNotPayablePeriod<T>(IpRenewalJudgedHistory<T>.Readable history, Guid? designItemId)
        where T : IIpRenewalHistoryRow
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Series(designItemId).Where(t => t.Row.Outcome == IpFactCodes.OutcomeNotPayable)
            .Select(t => (int?)IpFactCodes.LastPeriodCovered(t.Period, t.Row.PeriodsCovered))
            .Max();
    }

    /// <summary>
    /// The paid row of a series that pays furthest, and the last period it covers (uac-r2 pass 1 F1: a paid block is paid through its last
    /// period, the same count as <see cref="LastRecordedPeriod{T}"/>); ties go to the later paid date (<paramref name="paidOn"/>). Null when
    /// nothing is paid.
    /// </summary>
    internal static (int Period, T Row)? LastPaid<T>(IpRenewalJudgedHistory<T>.Readable history, Guid? designItemId, Func<T, DateOnly?> paidOn)
        where T : IIpRenewalHistoryRow
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(paidOn);
        return history.Series(designItemId).Where(t => IpFactCodes.IsPaidOutcome(t.Row.Outcome))
            .Select(t => (Period: IpFactCodes.LastPeriodCovered(t.Period, t.Row.PeriodsCovered), t.Row))
            .OrderByDescending(t => t.Period).ThenByDescending(t => paidOn(t.Row) ?? DateOnly.MinValue)
            .Select(t => ((int Period, T Row)?)t)
            .FirstOrDefault();
    }

    /// <summary>Whether a right's reinstatements leave <paramref name="row"/> behind as closed history: a row of the right as a whole (no design item)
    /// whose last covered period is at or below the skip limit. False without a limit.</summary>
    internal static bool IsSkipped(IIpRenewalHistoryRow row, int? skippedThroughPeriod)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.DesignItemId is null && row.PeriodNumber is { } period
               && IpFactCodes.LastPeriodCovered(period, row.PeriodsCovered) <= skippedThroughPeriod;
    }

    /// <summary>The lowest open period of a series (no outcome, or on hold), or null. A skipped row (<see cref="IsSkipped"/>) is not open.</summary>
    internal static int? OpenPeriod<T>(IpRenewalJudgedHistory<T>.Readable history, Guid? designItemId)
        where T : IIpRenewalHistoryRow
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Series(designItemId)
            .Where(t => IpFactCodes.IsOpenOutcome(t.Row.Outcome) && !IsSkipped(t.Row, history.SkippedThroughPeriod))
            .Select(t => (int?)t.Period).Min();
    }
}
