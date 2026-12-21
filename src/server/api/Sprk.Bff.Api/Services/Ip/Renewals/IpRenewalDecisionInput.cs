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
}

/// <summary>
/// spaarke-ip-module-r1 task 064a (contract §3.6, W5 <c>RecordIpRenewalDecision</c>; uac-r2 U1): ONE call of the renewal decision writer.
/// Named <c>Input</c> because <see cref="IpRenewalDecision"/> is W3's decide result.
/// </summary>
/// <remarks>
/// <para><b>One factory per entry point.</b> The constructor is private; <see cref="ForClosure"/>, <see cref="ForOutcome"/> and
/// <see cref="ForStanding"/> are the only construction sites (IL-pinned, <c>IpRenewalDecisionWriterCallerGuardTests</c>), and each factory's
/// callers are pinned to its entry's one caller: closure and outcome land EMPTY until rules task 410 and the engine's close path add themselves
/// under uac-r2 review; standing is W3's post-commit hand-off. A sealed class, not a record, so no copy constructor or <c>with</c> clone exists.</para>
/// <para><b>No person.</b> The payload names no actor (uac-r2 U2, rules-engine R1): W5 reads the decider from the Decision Record's
/// <c>sprk_confirmedby</c>. The caller's own check (Write on the renewal as the caller, and the record's confirmed-by equal to that caller) is
/// made ONCE, on the engine's route, not in W5 (rules-engine reply 2026-12-19).</para>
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

    /// <summary>Closure: PAY, ABANDON or HOLD (<see cref="IpRenewalDecisionKey.UserDecisions"/>). Null for the outcome entry.</summary>
    public string? Decision { get; private init; }

    /// <summary>Closure: the engine's keyed Decision Record of this decision. W5 requires it to equal the id it recomputes.</summary>
    public Guid? DecisionRecordId { get; private init; }

    /// <summary>Closure: why (required for ABANDON). Stored, never logged.</summary>
    public string? Reason { get; private init; }

    /// <summary>When the decision was made, or the Task closed; stored as the decided-on time (closure).</summary>
    public DateTimeOffset OccurredAt { get; private init; }

    /// <summary>Outcome: the completion date of the due-date Task (the paid-on date).</summary>
    public DateOnly? PaidOn { get; private init; }

    /// <summary>Outcome: the closed due or grace Task, verified through the engine confirmation seam.</summary>
    public Guid? TaskEventId { get; private init; }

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
}
