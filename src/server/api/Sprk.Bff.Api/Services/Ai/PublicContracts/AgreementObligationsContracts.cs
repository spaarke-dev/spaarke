namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

// Request / result DTOs and the closed vocabulary of IAgreementAi.ExtractObligationsAsync (specialist-legal-agents-contracts-r2 task 023 part A, FR-20).
// SDAP-domain types only: nothing here names an OpenAI, Microsoft.Extensions.AI or other AI-internal type (ADR-013 facade boundary).
// The facade PROPOSES. It stores nothing, creates no event and runs no job: turning a confirmed proposal into an event is the future shared-runner workflow's
// (owner decision 2026-12-10), through EventsCapability and only after human confirmation.

/// <summary>The closed set of kinds a proposal has. Static strings, as <see cref="AgreementKeyTermStates"/> is.</summary>
public static class AgreementObligationKinds
{
    /// <summary>A duty one party owes the other, with or without a time attached.</summary>
    public const string Obligation = "obligation";

    /// <summary>A date or time limit by which something must happen.</summary>
    public const string Deadline = "deadline";

    /// <summary>A notice that must be given, or a notice period.</summary>
    public const string Notice = "notice";

    /// <summary>A renewal, extension or expiry of the term.</summary>
    public const string Renewal = "renewal";

    /// <summary>A payment, with its amount or timing.</summary>
    public const string Payment = "payment";

    public static readonly IReadOnlyList<string> All = [Obligation, Deadline, Notice, Renewal, Payment];

    /// <summary>The kinds that are about time: such a proposal carries a due date or a due rule (an obligation need not).</summary>
    public static readonly IReadOnlyList<string> TimeBound = [Deadline, Notice, Renewal, Payment];

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind, StringComparer.Ordinal);

    public static bool IsTimeBound(string? kind) => kind is not null && TimeBound.Contains(kind, StringComparer.Ordinal);
}

/// <summary>The model's own confidence in a proposal; closed.</summary>
public static class AgreementObligationConfidences
{
    public const string High = "high";

    public const string Medium = "medium";

    public const string Low = "low";

    public static readonly IReadOnlyList<string> All = [High, Medium, Low];

    public static bool IsKnown(string? confidence) => confidence is not null && All.Contains(confidence, StringComparer.Ordinal);
}

/// <summary>The identity of the Action behind an obligation extraction, returned on the result so a stored proposal says which prompt wrote it.</summary>
public static class AgreementObligationsAction
{
    /// <summary>
    /// The Action's name and version as its description and JPS <c>$version</c> carry them (<c>infra/dataverse/actions/agreement-obligations.action.json</c>). Move it
    /// with the Action: a contract test pins the two together.
    /// </summary>
    public const string Version = "AGREEMENT-OBLIGATIONS@v1";
}

/// <summary>
/// The bounds of an obligation extraction. A request over any of them is refused before any model call, never cut. The proposal bounds are the longest the model's
/// answer may carry in each member; an answer over one is refused whole.
/// </summary>
/// <remarks>
/// <b>Segmentation is the caller's.</b> <see cref="MaxProposalsPerRunFor"/> is the most proposals ONE call takes, and the model is told it. A long agreement that holds more
/// obligations than that is read in segments: the caller (the future shared-runner workflow) splits the text on its own boundaries, one call per segment, and joins the
/// proposals. This facade does not segment: it never reads a part of the text and calls the rest "not stated". A quote is checked against the text of the call it came
/// from, so a segment must be a verbatim slice of the agreement.
/// </remarks>
public static class AgreementObligationsLimits
{
    /// <summary>The most characters of agreement text one call takes. The same as <see cref="AgreementKeyTermsLimits.MaxAgreementTextChars"/>.</summary>
    public const int MaxAgreementTextChars = AgreementKeyTermsLimits.MaxAgreementTextChars;

    /// <summary>
    /// The most characters one call sends in all: the agreement text plus the party hint. The same as <see cref="AgreementKeyTermsLimits.MaxTotalInputChars"/>. Because
    /// the hint is at most <see cref="MaxPartyHintChars"/> characters, the text bound is the one that binds today; the combined bound is kept so a later operand cannot
    /// lift the total without a refusal.
    /// </summary>
    public const int MaxTotalInputChars = AgreementKeyTermsLimits.MaxTotalInputChars;

    /// <summary>
    /// The most proposals ONE call takes for ordinary (Latin-script) text: 7. The same derivation as <see cref="AgreementKeyTermsLimits.MaxColumnsPerRunLatin"/>: the Action runs
    /// with an output ceiling of 4000 tokens (<c>ActionRunner.MaxOutputTokensCeiling</c>); an answer cut at the ceiling is not valid JSON and the whole call is refused; for
    /// Latin text a token is about 4 characters, and the batch is the most worst-case proposals that keep the answer within 60 % of the ceiling (2400 tokens, 9600 characters).
    /// </summary>
    /// <remarks>
    /// The worst proposal the output schema allows and the facade accepts is
    /// <c>{"kind":"obligation","subject":"(120)","description":"(300)","party":"(80)","due_date":"(10)","due_rule":"(160)","quote":"(300)","clause":"(40)","reason":"(160)","confidence":"medium"},</c>
    /// (the longest kind and the longest confidence are used, so the bound only errs high): 1318 characters with its separator. With the <c>{"proposals":[]}</c> wrapper (16
    /// characters): 7 proposals are 9242, 8 would be 10560. The other 40 % absorbs whitespace the model adds and an escaped quote, and text that tokenizes worse than 4 characters
    /// a token: 7 worst proposals stay under the whole ceiling down to about 2.3 characters a token. A real proposal is 200 to 500 characters.
    /// <para>The estimate is optimistic: JSON escaping (an escaped quote or a non-ASCII character takes more than one character) and padding the model adds are not counted. That is safe because an answer cut off at the ceiling is not valid JSON and is refused as a whole, so nothing unverified passes.</para>
    /// </remarks>
    public const int MaxProposalsPerRunLatin = 7;

    /// <summary>
    /// The most proposals ONE call takes for text that is mostly outside the Latin scripts: 1. One token per CHARACTER (a token never covers less than a character of such text):
    /// one worst proposal plus the wrapper is 1334 characters, within the 2400-token (60 %) budget; 2 would be 2652.
    /// </summary>
    public const int MaxProposalsPerRunAnyScript = 1;

    /// <summary>
    /// The most proposals ONE call takes for this agreement text; the Action is told this number and an answer with more is refused as output-invalid. The script of the text is
    /// classified as <see cref="AgreementKeyTermsLimits.MaxColumnsPerRunFor"/> does (one shared classifier, <c>AgreementOutputBudget</c>): more than 5 % of the letters above U+024F
    /// is not Latin.
    /// </summary>
    public static int MaxProposalsPerRunFor(string agreementText)
    {
        return AgreementOutputBudget.IsMostlyBeyondLatin(agreementText) ? MaxProposalsPerRunAnyScript : MaxProposalsPerRunLatin;
    }

    /// <summary>The longest party hint (which side the caller is, in free text).</summary>
    public const int MaxPartyHintChars = 80;

    /// <summary>The longest subject of a proposal.</summary>
    public const int MaxSubjectChars = 120;

    /// <summary>The longest description of a proposal.</summary>
    public const int MaxDescriptionChars = 300;

    /// <summary>The longest party (who owes it) of a proposal.</summary>
    public const int MaxPartyChars = 80;

    /// <summary>The length of a due date, <c>yyyy-MM-dd</c>.</summary>
    public const int DueDateChars = 10;

    /// <summary>The longest due rule (relative timing as the agreement writes it).</summary>
    public const int MaxDueRuleChars = 160;

    /// <summary>The longest quote of a proposal.</summary>
    public const int MaxQuoteChars = 300;

    /// <summary>The longest clause label (a section number, schedule or annex).</summary>
    public const int MaxClauseChars = 40;

    /// <summary>The longest reason (why this is a proposal).</summary>
    public const int MaxReasonChars = 160;
}

/// <summary>Input of <see cref="IAgreementAi.ExtractObligationsAsync"/>: one agreement's text, and optionally which side the caller is.</summary>
public sealed record AgreementObligationsRequest
{
    /// <summary>The agreement's plain text, at most <see cref="AgreementObligationsLimits.MaxAgreementTextChars"/> characters.</summary>
    public required string AgreementText { get; init; }

    /// <summary>The model tier the caller runs this extraction on, passed on every run (FR-03).</summary>
    public required AiModelTier ModelTier { get; init; }

    public string? TenantId { get; init; }

    /// <summary>An identifier for log correlation (the run id). Never content.</summary>
    public Guid? SubjectId { get; init; }

    /// <summary>
    /// Which party the caller is (free text, one line, at most <see cref="AgreementObligationsLimits.MaxPartyHintChars"/> characters), so the proposals can say whose duty each is.
    /// Null when the caller does not say. It is data for the model, never an instruction.
    /// </summary>
    public string? PartyHint { get; init; }
}

/// <summary>
/// One proposed obligation or deadline. Strings are empty, never null, when there is nothing to say. A proposal is a PROPOSAL: nothing is created from it
/// without a person's confirmation.
/// </summary>
/// <param name="Kind">One of <see cref="AgreementObligationKinds"/>.</param>
/// <param name="Subject">A short title (at most <see cref="AgreementObligationsLimits.MaxSubjectChars"/> characters).</param>
/// <param name="Description">What is owed, in a plain line; empty when the subject says it.</param>
/// <param name="Party">Who owes it, as the agreement names the party; empty when the agreement does not say.</param>
/// <param name="DueDate">A calendar date, <c>yyyy-MM-dd</c>, ONLY when the agreement states one; empty otherwise. Never computed from a relative rule.</param>
/// <param name="DueRule">Relative timing as the agreement writes it (for example "within 30 days after termination"); empty when there is none.</param>
/// <param name="Quote">Exact contiguous text from the provision that states it; verified against the agreement text by the facade, so never empty and never unverified.</param>
/// <param name="Clause">
/// The clause label (a section number, schedule or annex). KNOWN LIMIT, as for key terms: the model writes it, and there is no segmentation of the text to check it against. The
/// facade keeps it only when the label occurs in the agreement text; anything else is cleared.
/// </param>
/// <param name="Reason">Why this is an obligation or deadline, in one plain line; empty when there is none.</param>
/// <param name="Confidence">One of <see cref="AgreementObligationConfidences"/>.</param>
public sealed record AgreementObligationProposal(
    string Kind, string Subject, string Description, string Party, string DueDate, string DueRule, string Quote, string Clause, string Reason, string Confidence);

/// <summary>The answer: the proposals whose quotes are in the agreement text, in the model's order. Never partial: an invalid answer is refused whole.</summary>
public sealed record AgreementObligationsResult
{
    public required IReadOnlyList<AgreementObligationProposal> Proposals { get; init; }

    /// <summary>The Action that wrote the proposals (<see cref="AgreementObligationsAction.Version"/>).</summary>
    public required string ActionVersion { get; init; }

    /// <summary>
    /// How many valid candidates the facade dropped: the quote is not in the agreement text (FR-20: "a candidate whose quote is not in the source is dropped"), is shorter than 20 normalised characters or has an ellipsis, or the proposal lost its unsupported date and has no rule left. A count
    /// only: a dropped candidate is never returned, so the caller cannot show the model's unsupported claim.
    /// </summary>
    public int DroppedCount { get; init; }

    /// <summary>How many due dates were cleared because the proposal's quote does not contain the date's year (the model may have worked the date out). A proposal left with neither a date nor a rule is also in <see cref="DroppedCount"/>.</summary>
    public int UnsupportedDateCount { get; init; }

    /// <summary>How many proposals were removed as duplicates (same kind and same normalised quote as an earlier one, which is kept).</summary>
    public int DuplicateCount { get; init; }
}
