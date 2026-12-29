using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// Public facade (ADR-013) of the AI signal interpreter (spaarke-rules-engine-r1 task 508; FR-33, design 9.0a, D-DK-30). For an item the
/// deterministic signal map did not decide, once the right is known, it says which ONE Action type of a closed candidate list the item
/// records, or that none fits, with the quoted base date, office number and declared facts. It never invents a code, never computes a date and
/// never chooses a rule.
/// </summary>
/// <remarks>
/// <para><b>Never green.</b> <see cref="DocketInterpretationResult.Band"/> is a <see cref="ConfidenceBand"/>, which has no Green member: a
/// person confirms every result. Any failed deterministic check (<c>PostChecks</c>) is red; a result that passes them all is yellow only when a
/// calibrated score reaches the Action type's high threshold.</para>
/// <para><b>Kill switch (ADR-018, ADR-032, NFR-09).</b> With <c>Rules:Interpreter:Enabled=false</c> the registration resolves
/// <see cref="NullDocketSignalInterpreter"/>, which answers <see cref="DocketInterpretationOutcome.Unresolved"/>: items stay in the red manual
/// queue and nothing else changes.</para>
/// <para><b>Best effort.</b> Every runtime failure is an Unresolved result with a stable <see cref="DocketInterpretationResult.FailureCode"/>;
/// only a null request and the caller's own cancellation throw.</para>
/// <para><b>Internal on purpose.</b> The band and the gate are internal to the BFF, and every caller (the docketing intake) lives in it.</para>
/// </remarks>
internal interface IDocketSignalInterpreter
{
    /// <summary>Interpret one item against the closed candidate list of its right.</summary>
    Task<DocketInterpretationResult> InterpretAsync(DocketInterpretationRequest request, CancellationToken cancellationToken = default);
}

/// <summary>One office number the right holds.</summary>
/// <param name="Kind">Number kind (<c>applicationNumber</c>, <c>serialNumber</c>, <c>patentNumber</c>).</param>
/// <param name="Number">The number, as stored or printed; compared by its letters and digits only.</param>
internal sealed record DocketRightNumber(string Kind, string Number);

/// <summary>What is known about the matched right (built by <c>InterpretationContext</c> on the rules side).</summary>
internal sealed record DocketRightContext
{
    /// <summary>ST.3 office code.</summary>
    public required string Office { get; init; }

    /// <summary>IP type, as the content schema names it (<c>PATENT</c>).</summary>
    public required string IpType { get; init; }

    /// <summary>The office numbers of the right. Sent to the model only when the item itself prints them.</summary>
    public required IReadOnlyList<DocketRightNumber> Numbers { get; init; }

    /// <summary>The Action type codes the projected timeline (task 114) expects next on this right.</summary>
    public required IReadOnlyList<string> ExpectedNextCodes { get; init; }

    /// <summary>Whether the projected timeline holds any item or next step. False (or no projection) keeps every result red.</summary>
    public required bool HasProjectedPlan { get; init; }
}

/// <summary>One interpretation call.</summary>
internal sealed record DocketInterpretationRequest
{
    /// <summary>The id of the item (communication, attachment or document row). Logged; never content.</summary>
    public required Guid SourceId { get; init; }

    /// <summary>What kind of source the parts come from.</summary>
    public required DocketSourceKind SourceKind { get; init; }

    /// <summary>The quotable parts, in reading order.</summary>
    public required IReadOnlyList<DocketSourcePart> Parts { get; init; }

    /// <summary>The closed candidate list: catalog Action types the signal map scopes to the right. Never the whole catalog.</summary>
    public required IReadOnlyList<DocketActionTypeDescriptor> Candidates { get; init; }

    /// <summary>The matched right. The interpreter runs only after the right is known (design 9.0a step 1).</summary>
    public required DocketRightContext Right { get; init; }

    /// <summary>The date the item was received, as a calendar date where the office is. A base date after it is not plausible.</summary>
    public required DateOnly ReceivedOn { get; init; }

    /// <summary>When an email was sent (context only), or null.</summary>
    public DateTimeOffset? SentAt { get; init; }

    /// <summary>Tenant id, or null for a system run.</summary>
    public string? TenantId { get; init; }

    /// <summary>Correlation id, or null.</summary>
    public string? CorrelationId { get; init; }
}

/// <summary>What the interpreter made of the item.</summary>
internal enum DocketInterpretationOutcome
{
    /// <summary>No Action type: the switch is off, the call could not run, or the answer was not usable (<see cref="DocketInterpretationResult.FailureCode"/>).</summary>
    Unresolved = 0,

    /// <summary>The model answered that no candidate fits.</summary>
    Abstained = 1,

    /// <summary>One candidate was chosen. It may still be red.</summary>
    Interpreted = 2,
}

/// <summary>The result of one interpretation call.</summary>
internal sealed record DocketInterpretationResult
{
    /// <summary>The outcome.</summary>
    public required DocketInterpretationOutcome Outcome { get; init; }

    /// <summary>The chosen Action type code, always one of the request's candidates; null unless Interpreted. A code the model invented is never returned.</summary>
    public string? ActionTypeCode { get; init; }

    /// <summary>Where the passage that shows the event is, when its quote was verified.</summary>
    public DocketSourceSpan? ActionTypeSpan { get; init; }

    /// <summary>The verified base date, number and facts, each with its span.</summary>
    public IReadOnlyList<DocketExtractedField> Fields { get; init; } = [];

    /// <summary>The deterministic checks that failed (<c>PostCheckCodes</c>): what the channel passes to the gate as <see cref="CandidateSignal.FailedChecks"/>.</summary>
    public IReadOnlyList<string> FailedChecks { get; init; } = [];

    /// <summary>The calibrated score of the chosen code in [0, 1], or null when there is none. Never the model's self-reported confidence.</summary>
    public double? Score { get; init; }

    /// <summary>The high threshold of the chosen Action type, or null when it has none or it was measured with another model or Action version (red-only).</summary>
    public double? HighThreshold { get; init; }

    /// <summary>The model and version that answered, as the service names it; null when none did or it gave no name.</summary>
    public string? AnsweringModel { get; init; }

    /// <summary>The version of the Action that ran (<c>DocketActionVersion</c>); null when none did or it uses reference knowledge or live choices.</summary>
    public string? ActionVersion { get; init; }

    /// <summary>Stable code when Unresolved (<c>rules.interpreter.*</c>); otherwise null.</summary>
    public string? FailureCode { get; init; }

    /// <summary>
    /// Yellow only for a chosen candidate that failed no check and whose score reaches its threshold; red for everything else. Derived, so no
    /// caller or implementation can set a better one.
    /// </summary>
    public ConfidenceBand Band =>
        Outcome == DocketInterpretationOutcome.Interpreted
        && ActionTypeCode is not null
        && FailedChecks.Count == 0
        && CandidateGate.AiScoreReason(Score, HighThreshold) is null
            ? ConfidenceBand.Yellow
            : ConfidenceBand.Red;

    /// <summary>No interpretation, and why.</summary>
    public static DocketInterpretationResult Unresolved(string failureCode, IReadOnlyList<string>? failedChecks = null) =>
        new() { Outcome = DocketInterpretationOutcome.Unresolved, FailureCode = failureCode, FailedChecks = failedChecks ?? [] };
}
