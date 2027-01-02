using Sprk.Bff.Api.Services.Ip.Renewals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>A statement "closed by mistake" that is in force: the period counts as not settled. Ids, dates and codes only.</summary>
/// <param name="RightId">The right the statement is about.</param>
/// <param name="StatementId">Its Decision Record.</param>
/// <param name="StatedOn">When that record was created.</param>
internal sealed record IpClosedByMistake(Guid RightId, Guid StatementId, DateTime? StatedOn)
{
    /// <summary>The renewal row the statement names; null, as the design item and the period, when what it states cannot be read.</summary>
    internal Guid? RenewalId { get; init; }

    /// <summary>The period's design item; null as well for a right that renews as a whole.</summary>
    internal Guid? DesignItemId { get; init; }

    internal int? PeriodNumber { get; init; }

    /// <summary>When the row the statement is about was created, as its trusted record states it; null when the record is not trusted.</summary>
    internal DateTime? RowCreatedOn { get; init; }

    /// <summary>The outcome the statement names as the mistake, as its trusted record states it; null when the record is not trusted.</summary>
    internal string? MistakenOutcome { get; init; }

    /// <summary>The decided-on the statement names as the mistake; null when the row had none, or the record is not trusted.</summary>
    internal DateTime? MistakenDecidedOn { get; init; }

    /// <summary>The row's due date as it is now; null when there is no such row. A date that has passed changes nothing here.</summary>
    internal DateOnly? DueDate { get; init; }

    /// <summary>The last day the fee can be paid: the row's grace end, else its due date.</summary>
    internal DateOnly? LastPayableDate { get; init; }

    /// <summary>Whether a trusted reinstatement of the right leaves the period behind as closed history (<see cref="IpRenewalHistory.IsSkipped"/>); null when
    /// there is no row to judge.</summary>
    internal bool? SkippedByReinstatement { get; init; }

    /// <summary>Why the statement's record is not trusted (a code of <see cref="IpPeriodCloseRecords"/>); null when it is.</summary>
    internal string? NotTrustedCode { get; init; }

    /// <summary>Whether the record is the application's own and unchanged. One that is not is still a statement: it is shown as such, never left out.</summary>
    internal bool Trusted => NotTrustedCode is null;
}

/// <summary>Two or more trusted answers to one statement state the decided-on that the row holds, and do not agree. The statement is ended, because the row was
/// written; which answer the row should hold is for a person to settle.</summary>
/// <param name="RightId">The right.</param>
/// <param name="RenewalId">The renewal row.</param>
/// <param name="StatementId">The statement they answer.</param>
/// <param name="AnswerIds">The Decision Records of the answers.</param>
internal sealed record IpMistakeAnswerClash(Guid RightId, Guid RenewalId, Guid StatementId, IReadOnlyList<Guid> AnswerIds);

/// <summary>A statement "closed by mistake" that has ended because a true outcome was recorded and the row was written with it. Ids and codes only.</summary>
/// <param name="RightId">The right the statement is about.</param>
/// <param name="StatementId">Its Decision Record.</param>
/// <param name="RenewalId">The renewal row.</param>
/// <param name="DesignItemId">The period's design item; null for a right that renews as a whole.</param>
/// <param name="PeriodNumber">The period.</param>
internal sealed record IpSettledMistake(Guid RightId, Guid StatementId, Guid RenewalId, Guid? DesignItemId, int PeriodNumber)
{
    /// <summary>The outcome the statement names as the mistake; null when its record is not trusted.</summary>
    internal string? MistakenOutcome { get; init; }

    /// <summary>The true outcome that the row was written with; null, as <see cref="AnswerId"/>, when its record is not trusted, and when the row was written
    /// again since and its answers do not agree, so that nothing says which of them it held (<see cref="IpClosedByMistakeRules.SettledWith"/>). It is not what the
    /// row holds now: a later decision can have changed that.</summary>
    internal string? TrueOutcome { get; init; }

    /// <summary>The Decision Record of the true outcome.</summary>
    internal Guid? AnswerId { get; init; }

    /// <summary>The decided-on that the settling answer wrote on the row, to the second: each true outcome of a row writes a later one, so it orders the
    /// settlements of a row. Of answers that do not agree it is the last one's. Null only when no trusted answer says it: <see cref="NotTrustedCode"/> is set
    /// then.</summary>
    internal DateTime? SettledOn { get; init; }

    /// <summary>Why a record of this is not trusted (a code of <see cref="IpPeriodCloseRecords"/> or <see cref="IpClosedByMistakeReader"/>); null when both are.</summary>
    internal string? NotTrustedCode { get; init; }

    /// <summary>The record <see cref="NotTrustedCode"/> is about: the statement's own, or that of its true outcome.</summary>
    internal Guid? NotTrustedId { get; init; }
}

/// <summary>What <see cref="IpClosedByMistakeReader"/> says of a set of rights.</summary>
/// <param name="InForce">The statements in force, oldest first.</param>
/// <param name="Clashes">The statements that ended with answers that do not agree.</param>
internal sealed record IpMistakeStatements(IReadOnlyList<IpClosedByMistake> InForce, IReadOnlyList<IpMistakeAnswerClash> Clashes)
{
    /// <summary>The statements about a row that was deleted and created again since: none is in force, and no answer to one belongs on the row that is there now.
    /// One that is not trusted is among them while its facts still give its record's own id; else it stays in <see cref="InForce"/>.</summary>
    internal IReadOnlyList<Guid> OfEarlierRows { get; init; } = [];

    /// <summary>The trusted statements that ended with a trusted true outcome, each about the row that is there now. In the order of
    /// <see cref="IpSettledMistake.SettledOn"/>, oldest first, then by the id of the statement: a row that was corrected more than once has one for each time, and
    /// its last one here is its last settlement, unless <see cref="SettledNotTrusted"/> or <see cref="Clashes"/> has one of that row.</summary>
    internal IReadOnlyList<IpSettledMistake> Settled { get; init; } = [];

    /// <summary>The statements that ended, but not with two trusted records, so they are never among <see cref="Settled"/>. Either the statement's own record is not
    /// trusted and the row was written with a trusted true outcome: what an administrator's true outcome leaves behind, because the damaged record stays as it is
    /// and nothing it says is used. Or the row was written again and the only true outcome recorded is not trusted, so that whether the row held it is not known.
    /// Or the right has a true outcome whose facts cannot be read (<see cref="IpClosedByMistakeReader.AnswerNotReadCode"/>),
    /// or the row no longer holds the mistake and has no answer (<see cref="IpClosedByMistakeReader.EndedWithoutAnswerCode"/>). Or a trusted true outcome names a
    /// statement whose record is not there (<see cref="IpClosedByMistakeReader.StatementNotFoundCode"/>), with that outcome when the row was written with it. In the order
    /// of <see cref="Settled"/>; those without a <see cref="IpSettledMistake.SettledOn"/> come last, which says nothing of when they ended.</summary>
    internal IReadOnlyList<IpSettledMistake> SettledNotTrusted { get; init; } = [];

    /// <summary>For each statement above, by its Decision Record, the rights besides its own that what is said of it comes from; a statement without any is not in
    /// it.</summary>
    internal IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> OtherRights { get; init; } = new Dictionary<Guid, IReadOnlyList<Guid>>();

    /// <summary>The rights besides its own that the records of statement <paramref name="statementId"/>, those of its true outcomes or their renewal rows name, by the
    /// record's lookup, by its facts or by the row's lookup. A caller who shows the statement to a person asks whether they can read these too.</summary>
    internal IReadOnlyList<Guid> OtherRightsOf(Guid statementId) => OtherRights.GetValueOrDefault(statementId) ?? [];
}

/// <summary>What a renewal period says about the lapse of its right (<see cref="IpClosedByMistakeRules.LapseAnswer"/>).</summary>
internal enum IpLapseAnswer
{
    /// <summary>Nothing says that the right lapsed for this period: it is paid, not payable, cancelled, or still open and not abandoned.</summary>
    DoNotLapse,

    /// <summary>The period is abandoned or not paid, or already recorded as lapsed.</summary>
    Lapse,

    /// <summary>The period is stated as closed by mistake, so nobody has said yet how it ended; or its outcome is one that this code does not know. It is told to a
    /// person, and the right does not lapse for it.</summary>
    NotKnownYet,
}

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S2): when a statement "closed by mistake" is in force. Pure. It is while the row that
/// the statement is about still holds what it names as the mistake: that outcome and that decided-on. A true outcome always writes a later decided-on, so it
/// ends the statement; an answer whose row write did not follow ends nothing; and a row created again under the same id is another row, open or closed, which
/// starts without a statement (<see cref="IpRenewalDecisionRules.IsOfThisRow"/>). The time an answer was recorded is never used: it says nothing about the row.
/// </summary>
/// <remarks><para><b>Not trusted.</b> What such a statement names is not used, so a changed record cannot take the statement away: it stays, shown as not trusted,
/// until the row was written with a trusted answer to it (<see cref="AnswersWritten"/>). One use remains: facts that still give the record's own id tell that it is
/// about an earlier row (<see cref="IpMistakeStatements.OfEarlierRows"/>).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpRenewalHistory"/>, which judges a right's rows. Extension: it knows no
/// Decision Record, and its judgement of open and closed rows stays as it is. Cost of doing nothing: the rule would be written once in the reader and once in
/// the writer that has to refuse an answer to a statement that has ended.</para></remarks>
internal static class IpClosedByMistakeRules
{
    /// <summary>Whether a statement is in force.</summary>
    /// <param name="trusted">What its trusted record states; null when the record is not trusted.</param>
    /// <param name="row">The renewal row it names as it is now; null when there is none.</param>
    /// <param name="written">Its answers that the row was written with (<see cref="AnswersWritten"/>).</param>
    internal static bool IsInForce(
        IpMistakeStatementFacts? trusted, IpRenewalDecisionRow? row, IReadOnlyList<(Guid RecordId, IpTrueOutcomeFacts Facts)> written)
    {
        ArgumentNullException.ThrowIfNull(written);
        return trusted is null ? written.Count == 0 : HoldsMistake(row, trusted.RowCreatedOn, trusted.MistakenOutcome, trusted.MistakenDecidedOn);
    }

    /// <summary>Whether <paramref name="row"/> is the one a statement is about, and still holds the outcome and the decided-on that it names as the mistake.</summary>
    internal static bool HoldsMistake(IpRenewalDecisionRow? row, DateTime? rowCreatedOn, string? mistakenOutcome, DateTime? mistakenDecidedOn)
    {
        static DateTime? Stored(DateTime? on) => on is { } value ? IpRenewalDecisionKey.ToStoredSecond(value) : null;

        return row is not null && IpRenewalDecisionRules.IsOfThisRow(rowCreatedOn, row) && mistakenOutcome == IpRenewalDecisionKey.OutcomeText(row.Outcome)
               && Stored(mistakenDecidedOn) == Stored(row.DecidedOn);
    }

    /// <summary>Whether <paramref name="stated"/> is about <paramref name="row"/>: it names it. What a record that cannot be read names is not known; it is about
    /// the row whose own data give its id (<see cref="IpRenewalDecisionRules.StatementIdOf"/>), so the row must be read with its <c>createdon</c>.</summary>
    internal static bool IsAbout(IpClosedByMistake stated, IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(stated);
        ArgumentNullException.ThrowIfNull(row);
        return stated.RenewalId is { } renewal
            ? renewal == row.Id
            : row is { RightId: { } right, PeriodNumber: { } period } && IpRenewalDecisionRules.StatementIdOf(row, right, period) == stated.StatementId;
    }

    /// <summary>
    /// THE answer to whether a right lapses for a period, for the reinstatement (<see cref="IpReinstatementRules.LapsedPeriod"/>) and for the lapse job of task
    /// 064f. A statement in force comes before everything the row holds, and one that is not trusted counts as one that is. An outcome that
    /// <see cref="IpFactCodes.IsKnownOutcome"/> does not know comes next: nothing else of the row is used then. It answers from the row and the statements alone: whether the period's last payable date has passed is for the caller to ask as well, before the answer counts.
    /// </summary>
    /// <param name="row">The period's row, read with its <c>createdon</c>.</param>
    /// <param name="inForce">The right's statements in force, from <see cref="IpClosedByMistakeReader"/>. When it throws, there is no answer.</param>
    internal static IpLapseAnswer LapseAnswer(IpRenewalDecisionRow row, IReadOnlyList<IpClosedByMistake> inForce)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(inForce);
        return inForce.Any(s => IsAbout(s, row)) || !IpFactCodes.IsKnownOutcome(row.Outcome) ? IpLapseAnswer.NotKnownYet
            : row.Pipeline == IpRenewalDecisionRules.PipelineLapsed || row.Outcome == IpFactCodes.OutcomeNotPaid || IpReinstatementRules.IsAbandoned(row) ? IpLapseAnswer.Lapse
            : IpLapseAnswer.DoNotLapse;
    }

    /// <summary>The answers that the row was written with, or that a later write of the row follows.</summary>
    /// <param name="statementId">The statement's Decision Record.</param>
    /// <param name="statedRenewal">The renewal the statement names; null when it cannot be read. An answer about another renewal is none to it.</param>
    /// <param name="answers">The TRUSTED answers of the right, each with its Decision Record.</param>
    /// <param name="decidedOnOf">The decided-on a renewal row holds now; null when it has none, or there is no such row.</param>
    internal static IReadOnlyList<(Guid RecordId, IpTrueOutcomeFacts Facts)> AnswersWritten(
        Guid statementId, Guid? statedRenewal, IEnumerable<(Guid RecordId, IpTrueOutcomeFacts Facts)> answers, Func<Guid, DateTime?> decidedOnOf)
    {
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(decidedOnOf);
        return answers.Where(a => a.Facts.StatementId == statementId && (statedRenewal is not { } renewal || a.Facts.RenewalId == renewal)
                                  && RowHolds(a.Facts, decidedOnOf(a.Facts.RenewalId))).ToList();

        // Null when the row holds none: a comparison with a value that is not there is false.
        static bool RowHolds(IpTrueOutcomeFacts answer, DateTime? rowDecidedOn) =>
            rowDecidedOn is { } row && IpRenewalDecisionKey.ToStoredSecond(row) >= answer.DecidedOnToWrite;
    }

    /// <summary>Which of <paramref name="written"/> (<see cref="AnswersWritten"/>) settled the statement: the one whose decided-on the row holds. After a later write
    /// of the row it is the last of them, while they agree on the outcome and the date it was paid; null when they do not, because nothing says which the row
    /// held.</summary>
    internal static (Guid RecordId, IpTrueOutcomeFacts Facts)? SettledWith(
        IReadOnlyList<(Guid RecordId, IpTrueOutcomeFacts Facts)> written, Func<Guid, DateTime?> decidedOnOf)
    {
        ArgumentNullException.ThrowIfNull(written);
        ArgumentNullException.ThrowIfNull(decidedOnOf);
        var held = Held(written, decidedOnOf);
        var from = held.Count > 0 ? held : written;
        return from.Count == 0 || !Agree(from) ? null : from.OrderByDescending(a => a.Facts.DecidedOnToWrite).ThenBy(a => a.RecordId).First();
    }

    /// <summary>Of <paramref name="written"/> (<see cref="AnswersWritten"/>), those that state exactly the decided-on the row holds and do not agree on the
    /// outcome or the date it was paid; empty when there is no such pair.</summary>
    internal static IReadOnlyList<Guid> Clash(
        IReadOnlyList<(Guid RecordId, IpTrueOutcomeFacts Facts)> written, Func<Guid, DateTime?> decidedOnOf)
    {
        ArgumentNullException.ThrowIfNull(written);
        ArgumentNullException.ThrowIfNull(decidedOnOf);
        var held = Held(written, decidedOnOf);
        return Agree(held) ? [] : held.Select(a => a.RecordId).Order().ToList();
    }

    /// <summary>The answers that state exactly the decided-on the row holds.</summary>
    private static List<(Guid RecordId, IpTrueOutcomeFacts Facts)> Held(
        IReadOnlyList<(Guid RecordId, IpTrueOutcomeFacts Facts)> written, Func<Guid, DateTime?> decidedOnOf) =>
        written.Where(a => decidedOnOf(a.Facts.RenewalId) is { } row && IpRenewalDecisionKey.ToStoredSecond(row) == a.Facts.DecidedOnToWrite).ToList();

    private static bool Agree(IReadOnlyList<(Guid RecordId, IpTrueOutcomeFacts Facts)> answers) =>
        answers.Select(a => (a.Facts.TrueOutcome, a.Facts.PaidOn)).Distinct().Count() <= 1;
}
