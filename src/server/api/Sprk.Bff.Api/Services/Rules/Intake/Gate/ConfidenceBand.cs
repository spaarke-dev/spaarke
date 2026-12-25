namespace Sprk.Bff.Api.Services.Rules.Intake.Gate;

/// <summary>
/// The gate colour of a docket candidate in R1 (spaarke-rules-engine-r1 task 500; FR-28, FR-33; design 9). <b>There is no Green member, on
/// purpose</b>: no channel, signal or AI result can auto-create an Action in R1, and this type is how that is enforced (a value that is not
/// declared cannot be assigned by any code path that compiles). A test reflects over the enum and fails if a Green member (or the stored
/// Green option value) is ever added; the engine's own <c>EngineConfidenceBand.Green</c> belongs to the Auto gate of rule intents, which
/// is a different thing (a person's rule decided that, not a feed or an AI).
/// </summary>
/// <remarks>The numbers are the stored <c>sprk_confidenceband</c> option values (task 300: Green 100000000, Yellow 100000001, Red 100000002),
/// so the row maps by number and the Green value stays unused.</remarks>
internal enum ConfidenceBand
{
    /// <summary>One click of a person confirms it on the review card (source, facts with grounding, the dates the engine would create).</summary>
    Yellow = 100000001,

    /// <summary>A person works it from the manual queue: weak match, conflicting facts, a failed post-check, or an unsure interpretation.</summary>
    Red = 100000002,
}

/// <summary>The channel a candidate arrived through. The numbers are the stored <c>sprk_intakechannel</c> option values (task 300).</summary>
/// <remarks>"Manual" (a person typing an Action) is not a candidate and is not a member: it never passes the gate.</remarks>
internal enum CandidateChannel
{
    /// <summary>The Communication engine's office-notice detector (task 505).</summary>
    Email = 100000000,

    /// <summary>The request-intake harness (<c>ip-instruction</c>, <c>ip-report</c>; task 511).</summary>
    Request = 100000001,

    /// <summary>A structured office feed (USPTO ODP and TSDR pollers, tasks 502 and 503).</summary>
    OfficeFeed = 100000002,

    /// <summary>Third-party data.</summary>
    ThirdPartyData = 100000003,
}

/// <summary>How the Action code was resolved (design 9.0 precedence). <see cref="Ai"/> is the AI signal interpreter (9.0a) and nothing else.</summary>
internal enum ResolutionMethod
{
    /// <summary>A structured code from a feed or a document code.</summary>
    Code,

    /// <summary>A form number found in the document.</summary>
    Form,

    /// <summary>A standard title phrase or template fingerprint.</summary>
    Title,

    /// <summary>The AI signal interpreter chose the Action type from a closed candidate set (it never maps a new code and never picks rules).</summary>
    Ai,
}

/// <summary>Where a candidate stands. The numbers are the stored <c>sprk_confirmationstate</c> option values (task 300); Auto-created (100000003) is never used in R1.</summary>
internal enum CandidateState
{
    /// <summary>Awaiting a person.</summary>
    Pending = 100000000,

    /// <summary>A person confirmed it; the Action was recorded and its evaluation enqueued.</summary>
    Confirmed = 100000001,

    /// <summary>A person changed it and confirmed it (the original is kept beside the correction).</summary>
    Corrected = 100000002,

    /// <summary>A person dismissed it; nothing was created.</summary>
    Dismissed = 100000004,
}

/// <summary>How well the candidate's right was matched.</summary>
internal enum RightMatch
{
    /// <summary>An exact identifier (a normalised office number) matched one right.</summary>
    Exact,

    /// <summary>Anything weaker (thread, participant or AI suggestion): the gate holds the candidate red.</summary>
    Weak,
}
