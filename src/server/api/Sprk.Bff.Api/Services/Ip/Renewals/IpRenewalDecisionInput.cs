namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>Which W5 entry point an <see cref="IpRenewalDecisionInput"/> was built for. Each entry accepts only its own.</summary>
internal enum IpRenewalDecisionEntry
{
    /// <summary>A user's decision, from the engine's decision route (rules task 410), after its keyed Decision Record exists.</summary>
    Closure,

    /// <summary>The due-date Task's Completed outcome, from the engine's close path (409/405), verified through the confirmation seam.</summary>
    Outcome,

    /// <summary>A standing instruction (PAY_AUTO, DO_NOT_RENEW), from W3's post-commit hand-off only: IP derives the decision from the right's
    /// stored data and writes its own keyed Decision Record first (uac-r2 ruling on the 064a stop point: option (b)).</summary>
    Standing,

    /// <summary>A person's close of an open period as paid by another channel or not payable, after its Decision Record exists.</summary>
    PersonClose,

    /// <summary>The true outcome of a period stated as closed by mistake, after its Decision Record exists.</summary>
    Correction,

    /// <summary>The same, recorded by an IP administrator, when the statement's own Decision Record is not trusted.</summary>
    UntrustedCorrection,

    /// <summary>A person's change of the decision on a period. W5 writes its Decision Record itself, under the lease, before the row.</summary>
    DecisionChange,
}

/// <summary>
/// spaarke-ip-module-r1 task 064a (contract §3.6, W5 <c>RecordIpRenewalDecision</c>; uac-r2 U1): ONE call of the renewal decision writer.
/// Named <c>Input</c> because <see cref="IpRenewalDecision"/> is W3's decide result.
/// </summary>
/// <remarks>
/// <para><b>One factory per entry point.</b> The constructor is private; <see cref="ForClosure"/>, <see cref="ForOutcome"/>,
/// <see cref="ForStanding"/>, <see cref="ForPersonClose"/>, <see cref="ForCorrection"/>, <see cref="ForUntrustedStatement"/> and <see cref="ForDecisionChange"/> are the only construction sites (IL-pinned,
/// <c>IpRenewalDecisionWriterCallerGuardTests</c>), and each factory's
/// callers are pinned to its entry's one caller: closure and outcome land EMPTY until rules task 410 and the engine's close path add themselves
/// under uac-r2 review; standing is W3's post-commit hand-off; a person's close is the route that closes a period, the two that record a true outcome, and the one that changes a decision. A sealed
/// class, not a record, so no copy constructor or <c>with</c> clone exists.</para>
/// <para><b>No person</b>, but for a change of the decision. The payload names no actor (uac-r2 U2, rules-engine R1): W5 reads the decider from the Decision Record's
/// <c>sprk_confirmedby</c>. The caller's own check (Write on the renewal as the caller, and the record's confirmed-by equal to that caller) is
/// made ONCE, on the engine's route, not in W5 (rules-engine reply 2026-12-19). For a period closed by hand the caller's check is Read and Write on the
/// right, made once by IP's route. A change of the decision has no Decision Record yet, so it names the person (<see cref="Person"/>); W5 records them, and asks
/// again under the lease whether they may change the period.</para>
/// <para><b>The reason</b> is stored on the row, never logged (ADR-015).</para>
/// </remarks>
internal sealed class IpRenewalDecisionInput
{
    /// <summary>The longest reason the row takes (<c>sprk_decisionreason</c>, Set-IpRenewalSchema.ps1).</summary>
    internal const int ReasonMaxLength = 2000;

    private IpRenewalDecisionInput()
    {
    }

    /// <summary>The entry point this input was built for.</summary>
    public IpRenewalDecisionEntry Entry { get; private init; }

    /// <summary>The renewal row (its W3 id).</summary>
    public Guid RenewalId { get; private init; }

    /// <summary>Closure and change of the decision: PAY, ABANDON or HOLD (<see cref="IpRenewalDecisionKey.UserDecisions"/>). Null for every other entry.</summary>
    public string? Decision { get; private init; }

    /// <summary>Closure: the engine's keyed Decision Record of this decision. W5 requires it to equal the id it recomputes. Person close and correction: the
    /// Decision Record of the close or of the true outcome; W5 reads it and requires its facts to be this call's.</summary>
    public Guid? DecisionRecordId { get; private init; }

    /// <summary>Closure: why (required for ABANDON). Correction: why, as the record's own reason. Change of the decision: why, or null; required to and from
    /// ABANDON. Stored, never logged.</summary>
    public string? Reason { get; private init; }

    /// <summary>Change of the decision: who makes it, as the route identified them (a <c>systemuserid</c>). Null for every other entry.</summary>
    public Guid? Person { get; private init; }

    /// <summary>When the decision was made, or the Task closed; stored as the decided-on time (closure).</summary>
    public DateTimeOffset OccurredAt { get; private init; }

    /// <summary>Outcome: the completion date of the due-date Task (the paid-on date).</summary>
    public DateOnly? PaidOn { get; private init; }

    /// <summary>Outcome: the closed due or grace Task, verified through the engine confirmation seam.</summary>
    public Guid? TaskEventId { get; private init; }

    /// <summary>Person close: one of <see cref="IpRenewalDecisionKey.PersonCloseOutcomes"/>. Correction: one of
    /// <see cref="IpRenewalDecisionKey.TrueOutcomes"/>.</summary>
    public string? Outcome { get; private init; }

    /// <summary>Correction: the Decision Record of the statement "closed by mistake" that this answers.</summary>
    public Guid? StatementId { get; private init; }

    /// <summary>Person close, correction and change of the decision: the row's version as the person saw it. A row of another version takes nothing.</summary>
    public string? SeenVersion { get; private init; }

    /// <summary>
    /// THE closure factory (rules task 410's engine decision route only; pinned, empty until it adds itself): a user's
    /// <paramref name="decision"/> on <paramref name="renewalId"/>, recorded by the engine in <paramref name="decisionRecordId"/>.
    /// </summary>
    internal static IpRenewalDecisionInput ForClosure(
        Guid renewalId, string decision, Guid decisionRecordId, string? reason, DateTimeOffset occurredAt)
    {
        if (renewalId == Guid.Empty)
            throw new ArgumentException("The renewal is required.", nameof(renewalId));
        if (decisionRecordId == Guid.Empty)
            throw new ArgumentException("The Decision Record is required.", nameof(decisionRecordId));
        if (decision is null || !IpRenewalDecisionKey.UserDecisions.Contains(decision, StringComparer.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(decision), decision, "Not a user decision.");

        return new IpRenewalDecisionInput
        {
            Entry = IpRenewalDecisionEntry.Closure,
            RenewalId = renewalId,
            Decision = decision,
            DecisionRecordId = decisionRecordId,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason,
            OccurredAt = occurredAt,
        };
    }

    /// <summary>
    /// THE standing factory (W3's post-commit hand-off only; pinned): the renewal row and NOTHING else (uac-r2 condition 3: the standing path
    /// decides from the right's stored data, read as the application; its caller passes only a renewal id). W5 stamps the time from its own clock.
    /// </summary>
    internal static IpRenewalDecisionInput ForStanding(Guid renewalId)
    {
        if (renewalId == Guid.Empty)
            throw new ArgumentException("The renewal is required.", nameof(renewalId));

        return new IpRenewalDecisionInput { Entry = IpRenewalDecisionEntry.Standing, RenewalId = renewalId };
    }

    /// <summary>
    /// THE outcome factory (the engine's close path only; pinned, empty until it adds itself): the due-date Task
    /// <paramref name="taskEventId"/> of <paramref name="renewalId"/> was closed Completed on <paramref name="paidOn"/>.
    /// </summary>
    internal static IpRenewalDecisionInput ForOutcome(Guid renewalId, DateOnly paidOn, Guid taskEventId, DateTimeOffset occurredAt)
    {
        if (renewalId == Guid.Empty)
            throw new ArgumentException("The renewal is required.", nameof(renewalId));
        if (taskEventId == Guid.Empty)
            throw new ArgumentException("The Task is required.", nameof(taskEventId));

        return new IpRenewalDecisionInput
        {
            Entry = IpRenewalDecisionEntry.Outcome,
            RenewalId = renewalId,
            PaidOn = paidOn,
            TaskEventId = taskEventId,
            OccurredAt = occurredAt,
        };
    }

    /// <summary>
    /// THE factory of a person's close (the route that closes a period, and nothing else; pinned): <paramref name="renewalId"/>, seen at <paramref name="seenVersion"/>, is
    /// closed with <paramref name="outcome"/>, as <paramref name="decisionRecordId"/> records it.
    /// </summary>
    internal static IpRenewalDecisionInput ForPersonClose(Guid renewalId, string outcome, Guid decisionRecordId, string seenVersion) =>
        ByHand(IpRenewalDecisionEntry.PersonClose, renewalId, outcome, IpRenewalDecisionKey.PersonCloseOutcomes, decisionRecordId, seenVersion, null, null);

    /// <summary>
    /// THE factory of a true outcome (the route that records one, and nothing else; pinned): the answer to the statement <paramref name="statementId"/> about
    /// <paramref name="renewalId"/>, seen at <paramref name="seenVersion"/>, as <paramref name="decisionRecordId"/> records it. The date a fee was paid is read
    /// from that record.
    /// </summary>
    internal static IpRenewalDecisionInput ForCorrection(
        Guid renewalId, string outcome, Guid statementId, Guid decisionRecordId, string? reason, string seenVersion)
    {
        if (statementId == Guid.Empty)
            throw new ArgumentException("The statement is required.", nameof(statementId));
        return ByHand(
            IpRenewalDecisionEntry.Correction, renewalId, outcome, IpRenewalDecisionKey.TrueOutcomes, decisionRecordId, seenVersion, statementId, reason);
    }

    /// <summary>
    /// THE factory of a true outcome whose statement is not trusted (the administrator's route only; pinned). As <see cref="ForCorrection"/>, for an entry of its
    /// own: the ordinary entry never takes such a statement, and this one takes no other.
    /// </summary>
    internal static IpRenewalDecisionInput ForUntrustedStatement(
        Guid renewalId, string outcome, Guid statementId, Guid decisionRecordId, string? reason, string seenVersion)
    {
        if (statementId == Guid.Empty)
            throw new ArgumentException("The statement is required.", nameof(statementId));
        return ByHand(
            IpRenewalDecisionEntry.UntrustedCorrection, renewalId, outcome, IpRenewalDecisionKey.TrueOutcomes, decisionRecordId, seenVersion, statementId, reason);
    }

    /// <summary>
    /// THE factory of a change of the decision (the route that changes one, and nothing else; pinned): <paramref name="person"/> decides
    /// <paramref name="decision"/> on <paramref name="renewalId"/>, seen at <paramref name="seenVersion"/>. W5 writes the Decision Record.
    /// </summary>
    internal static IpRenewalDecisionInput ForDecisionChange(Guid renewalId, string decision, Guid person, string? reason, string seenVersion)
    {
        if (renewalId == Guid.Empty)
            throw new ArgumentException("The renewal is required.", nameof(renewalId));
        if (decision is null || !IpRenewalDecisionKey.UserDecisions.Contains(decision, StringComparer.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(decision), decision, "Not a user decision.");
        if (person == Guid.Empty)
            throw new ArgumentException("The person is required.", nameof(person));
        ArgumentException.ThrowIfNullOrWhiteSpace(seenVersion);

        return new IpRenewalDecisionInput
        {
            Entry = IpRenewalDecisionEntry.DecisionChange,
            RenewalId = renewalId,
            Decision = decision,
            Person = person,
            // Without the space around it, as the record keeps it.
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            SeenVersion = seenVersion,
        };
    }

    private static IpRenewalDecisionInput ByHand(
        IpRenewalDecisionEntry entry, Guid renewalId, string outcome, IReadOnlyList<string> outcomes, Guid decisionRecordId, string seenVersion, Guid? statementId,
        string? reason)
    {
        if (renewalId == Guid.Empty)
            throw new ArgumentException("The renewal is required.", nameof(renewalId));
        if (outcome is null || !outcomes.Contains(outcome, StringComparer.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Not an outcome this entry takes.");
        if (decisionRecordId == Guid.Empty)
            throw new ArgumentException("The Decision Record is required.", nameof(decisionRecordId));
        ArgumentException.ThrowIfNullOrWhiteSpace(seenVersion);

        return new IpRenewalDecisionInput
        {
            Entry = entry,
            RenewalId = renewalId,
            Outcome = outcome,
            DecisionRecordId = decisionRecordId,
            StatementId = statementId,
            // Without the space around it, as the record keeps it.
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            SeenVersion = seenVersion,
        };
    }
}
