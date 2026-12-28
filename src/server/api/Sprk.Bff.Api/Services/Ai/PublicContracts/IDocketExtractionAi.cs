namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// Public facade (ADR-013) for docketing field extraction (spaarke-rules-engine-r1 task 506, FR-32; D-DK-17 = JPS structured outputs
/// over Azure OpenAI, notes/extraction-probe.md). Given the text of an office notice or document and the Action type it records (decided
/// by the signal map, or by the AI signal interpreter for the residue), returns the base date, the office number of the right and the
/// facts that Action type declares, each with a <see cref="DocketSourceSpan"/> into the source text.
/// </summary>
/// <remarks>
/// <para><b>Grounding (design 9.0a step 4).</b> Every returned value carries a span that the facade found verbatim in the source, and
/// a date, period, integer or office number must restate what its quote prints; a value the model returned without a quote, with a
/// quote that is not in the source, or that its quote does not state, is dropped and listed in
/// <see cref="DocketExtractionResult.Rejected"/> with its reason (never its text). Boolean and code values are checked against the
/// fact's type and vocabulary only (see <c>DocketSpanVerifier</c> for the exact checks and their known limits).</para>
/// <para><b>Never computes.</b> Values are restatements of what the item prints; the engine computes every date and chooses every rule
/// (spec MUST NOT, FR-33).</para>
/// <para><b>Kill switch (ADR-018, ADR-032).</b> With <c>Rules:Extraction:Enabled=false</c> the registration resolves
/// <see cref="NullDocketExtractionAi"/>, which returns <see cref="DocketExtractionOutcome.Disabled"/> and never throws: items go to the
/// red manual queue and nothing else changes (NFR-09).</para>
/// <para><b>Best effort.</b> Every runtime failure (Action not routed, AI off, completion failed, malformed output) is a result with
/// <see cref="DocketExtractionOutcome.Unavailable"/> and a stable <see cref="DocketExtractionResult.FailureCode"/>, never an exception.
/// Only a null request (a programming error) throws.</para>
/// </remarks>
public interface IDocketExtractionAi
{
    /// <summary>Extract the grounded fields of one item for one known Action type.</summary>
    Task<DocketExtractionResult> ExtractAsync(DocketExtractionRequest request, CancellationToken cancellationToken = default);
}

/// <summary>What kind of source the parts come from (the Action's <c>channel</c> input).</summary>
public enum DocketSourceKind
{
    /// <summary>An email: subject and body parts, plus attachment text parts.</summary>
    Email = 0,

    /// <summary>One attachment of an email, analysed on its own (FR-32: attachments are split and analysed one by one).</summary>
    Attachment = 1,

    /// <summary>An uploaded document as text (Document Intelligence output).</summary>
    Document = 2,
}

/// <summary>The type of a declared fact (the catalog's <c>CatalogFactType</c>, as the Action's input contract names it).</summary>
public enum DocketFactType
{
    /// <summary>A calendar date, normalised yyyy-MM-dd.</summary>
    Date = 0,

    /// <summary>An ISO 8601 period with one unit (P3M, P30D).</summary>
    Period = 1,

    /// <summary>Exactly one value from the fact's vocabulary.</summary>
    Code = 2,

    /// <summary>One or more values from the fact's vocabulary.</summary>
    CodeList = 3,

    /// <summary>A whole number, digits only.</summary>
    Integer = 4,

    /// <summary>true or false.</summary>
    Boolean = 5,
}

/// <summary>One quotable part of the source (an email subject, an email body, the text of one attachment or document).</summary>
/// <param name="Name">Stable part name (<c>email.subject</c>, <c>email.body</c>, <c>attachment.0</c>, <c>document</c>). Never content.</param>
/// <param name="Text">The part's text. Sent to the model; never logged (ADR-015).</param>
public sealed record DocketSourcePart(string Name, string Text)
{
    /// <summary>The name of an email's subject.</summary>
    public const string EmailSubject = "email.subject";

    /// <summary>What the name of every attachment starts with; its number follows.</summary>
    public const string AttachmentPrefix = "attachment.";
}

/// <summary>A fact the Action type declares (design 9.0 "facts to extract").</summary>
/// <param name="Name">Fact name (catalog, ordinal).</param>
/// <param name="Type">Fact type.</param>
/// <param name="Required">An Action of this type is incomplete without it (design 8.7); a missing or rejected required fact makes the
/// result <see cref="DocketExtractionOutcome.Incomplete"/> (low confidence), never a default (task 013).</param>
/// <param name="Vocabulary">The allowed values of a <see cref="DocketFactType.Code"/> or <see cref="DocketFactType.CodeList"/> fact, or
/// null. A code fact without a vocabulary is never extracted (the Action omits it, and the facade drops it).</param>
public sealed record DocketFactDeclaration(string Name, DocketFactType Type, bool Required, IReadOnlyList<string>? Vocabulary = null);

/// <summary>The known Action type the item records, with the facts to extract.</summary>
/// <param name="Code">Action type code (US.PAT.OA.NONFINAL.MAILED).</param>
/// <param name="Label">Display label (a hint for the model; never read by the engine).</param>
/// <param name="Kind">The catalog kind (<c>office</c>, <c>filing</c>, ...), as the catalog schema names it.</param>
/// <param name="Facts">Declared facts, in catalog order.</param>
public sealed record DocketActionTypeDescriptor(string Code, string Label, string Kind, IReadOnlyList<DocketFactDeclaration> Facts);

/// <summary>One extraction call.</summary>
public sealed record DocketExtractionRequest
{
    /// <summary>The id of the item the text belongs to (communication, attachment or document row). Logged; never content.</summary>
    public required Guid SourceId { get; init; }

    /// <summary>What kind of source the parts come from.</summary>
    public required DocketSourceKind SourceKind { get; init; }

    /// <summary>The quotable parts, in reading order. Only these are quotable and searched for spans.</summary>
    public required IReadOnlyList<DocketSourcePart> Parts { get; init; }

    /// <summary>The Action type the item records, decided before this call (signal map or interpreter).</summary>
    public required DocketActionTypeDescriptor ActionType { get; init; }

    /// <summary>Office number kinds the model may name (<c>applicationNumber</c>, <c>serialNumber</c>), or null for any; when given, a number of another kind is rejected.</summary>
    public IReadOnlyList<string>? NumberKinds { get; init; }

    /// <summary>When an email was sent: context only, so the model does not take it for the office's date. Null for documents.</summary>
    public DateTimeOffset? SentAt { get; init; }

    /// <summary>Tenant id for deployment resolution and telemetry, or null for a system run.</summary>
    public string? TenantId { get; init; }

    /// <summary>Correlation id for log stitching, or null.</summary>
    public string? CorrelationId { get; init; }
}

/// <summary>The overall outcome of an extraction call.</summary>
public enum DocketExtractionOutcome
{
    /// <summary>The kill switch is off (<see cref="NullDocketExtractionAi"/>): no extraction ran.</summary>
    Disabled = 0,

    /// <summary>The source has no text to read; no model call was made.</summary>
    NoSourceText = 1,

    /// <summary>The extraction could not run or its output was unusable (<see cref="DocketExtractionResult.FailureCode"/> says why).</summary>
    Unavailable = 2,

    /// <summary>The base date, the number and every required declared fact were extracted and verified.</summary>
    Complete = 3,

    /// <summary>Some verified fields, but the base date, the number or a required fact is missing or was rejected (low confidence).</summary>
    Incomplete = 4,
}

/// <summary>Where a verified value was quoted from: a half-open character range of one part's text.</summary>
/// <param name="PartIndex">Index into <see cref="DocketExtractionRequest.Parts"/>.</param>
/// <param name="PartName">That part's name.</param>
/// <param name="Start">Offset of the quote's first character in the part's text.</param>
/// <param name="End">Offset one past the quote's last character (<c>Text[Start..End]</c> is the quote).</param>
public sealed record DocketSourceSpan(int PartIndex, string PartName, int Start, int End)
{
    /// <summary>Length of the quoted range.</summary>
    public int Length => End - Start;
}

/// <summary>One extracted, span-verified field.</summary>
/// <param name="Name"><see cref="DocketExtractionFields.BaseDate"/>, <see cref="DocketExtractionFields.AssetNumber"/> or a declared fact name.</param>
/// <param name="Values">Normalised values (one entry for a single value; several only for a code list).</param>
/// <param name="Qualifier">The base-date kind (<c>mailDate</c>, ...) or the number kind (<c>applicationNumber</c>, ...); null for facts.</param>
/// <param name="Span">Where the value's quote is in the source.</param>
/// <param name="Confidence">Calibrated score, or null. Always null until task 509 supplies a calibrated (logprob-based) score: the model's
/// self-reported confidence carries no information (task 013, finding 3.3) and is never used.</param>
public sealed record DocketExtractedField(string Name, IReadOnlyList<string> Values, string? Qualifier, DocketSourceSpan Span, double? Confidence = null);

/// <summary>Why a value the model returned was dropped.</summary>
public enum DocketRejectionReason
{
    /// <summary>The value came with no quote.</summary>
    MissingQuote = 0,

    /// <summary>The quote is not verbatim in any part (includes a quote the model "corrected", such as OCR noise; task 013 3.2).</summary>
    QuoteNotInSource = 1,

    /// <summary>The fact is not declared by the Action type.</summary>
    UndeclaredField = 2,

    /// <summary>The fact was returned more than once; the first verified entry is kept.</summary>
    DuplicateField = 3,

    /// <summary>The value does not have its type's format, is outside the fact's vocabulary, or does not appear in its quote.</summary>
    InvalidValue = 4,
}

/// <summary>A dropped value: name and reason only, never text (ADR-015). An undeclared fact whose returned name is not a well-formed fact name carries <c>(undeclared)</c>.</summary>
public sealed record DocketFieldRejection(string Name, DocketRejectionReason Reason);

/// <summary>Well-known field names besides the declared facts.</summary>
public static class DocketExtractionFields
{
    /// <summary>The office's own date for the communication.</summary>
    public const string BaseDate = "baseDate";

    /// <summary>The office number of the right the item concerns.</summary>
    public const string AssetNumber = "assetNumber";
}

/// <summary>The result of one extraction call. Only verified fields are in <see cref="Fields"/>.</summary>
public sealed record DocketExtractionResult
{
    /// <summary>The overall outcome.</summary>
    public required DocketExtractionOutcome Outcome { get; init; }

    /// <summary>Verified fields, in the order base date, number, declared facts. Empty unless Complete or Incomplete.</summary>
    public IReadOnlyList<DocketExtractedField> Fields { get; init; } = [];

    /// <summary>Values the model returned that were dropped, with the reason.</summary>
    public IReadOnlyList<DocketFieldRejection> Rejected { get; init; } = [];

    /// <summary>Required fields (base date, number, required facts) that have no verified value.</summary>
    public IReadOnlyList<string> Missing { get; init; } = [];

    /// <summary>Stable code when <see cref="Outcome"/> is Unavailable or Disabled (<c>rules.extraction.*</c>); otherwise null.</summary>
    public string? FailureCode { get; init; }

    /// <summary>True unless every required field was verified: a missing required value is low confidence, never a default (task 013).</summary>
    public bool IsLowConfidence => Outcome != DocketExtractionOutcome.Complete;

    /// <summary>The verified field called <paramref name="name"/>, or null.</summary>
    public DocketExtractedField? Find(string name) => Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));

    /// <summary>A result with no extraction (no fields), for the outcomes that never call the model or could not use its output.</summary>
    public static DocketExtractionResult NoExtraction(DocketExtractionOutcome outcome, string? failureCode = null) =>
        new() { Outcome = outcome, FailureCode = failureCode };
}
