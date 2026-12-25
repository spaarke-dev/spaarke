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

/// <summary>What <see cref="IpClosedByMistakeReader"/> says of a set of rights.</summary>
/// <param name="InForce">The statements in force, oldest first.</param>
/// <param name="Clashes">The statements that ended with answers that do not agree.</param>
internal sealed record IpMistakeStatements(IReadOnlyList<IpClosedByMistake> InForce, IReadOnlyList<IpMistakeAnswerClash> Clashes);

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S2): when a statement "closed by mistake" stops being in force. Pure. A trusted answer that
/// names the statement must exist, and the row must have been written with it: the row's decided-on is at or after the one the answer states for it. An
/// answer whose row write did not follow therefore ends nothing, and nothing that happens to the row afterwards brings the statement back. The time an answer
/// was recorded is never used: it says nothing about the row.
/// </summary>
/// <remarks><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpRenewalHistory"/>, which judges a right's rows. Extension: it knows no
/// Decision Record, and its judgement of open and closed rows stays as it is. Cost of doing nothing: the rule would be written once in the reader and once in
/// the writer that has to refuse an answer to a statement that has ended.</remarks>
internal static class IpClosedByMistakeRules
{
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

    /// <summary>Of <paramref name="written"/> (<see cref="AnswersWritten"/>), those that state exactly the decided-on the row holds and do not agree on the
    /// outcome or the date it was paid; empty when there is no such pair.</summary>
    internal static IReadOnlyList<Guid> Clash(
        IReadOnlyList<(Guid RecordId, IpTrueOutcomeFacts Facts)> written, Func<Guid, DateTime?> decidedOnOf)
    {
        ArgumentNullException.ThrowIfNull(written);
        ArgumentNullException.ThrowIfNull(decidedOnOf);
        var held = written.Where(a => decidedOnOf(a.Facts.RenewalId) is { } row && IpRenewalDecisionKey.ToStoredSecond(row) == a.Facts.DecidedOnToWrite).ToList();
        return held.Select(a => (a.Facts.TrueOutcome, a.Facts.PaidOn)).Distinct().Count() > 1 ? held.Select(a => a.RecordId).Order().ToList() : [];
    }
}
