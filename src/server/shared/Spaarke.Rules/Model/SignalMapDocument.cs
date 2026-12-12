namespace Spaarke.Rules.Model;

/// <summary>What kind of source signal an entry matches (signal-map schema <c>entry.signalKind</c>; design 9.0).</summary>
public enum SignalMapKind
{
    /// <summary>A USPTO file-wrapper document code.</summary>
    [ContentSchemaName("ifwDocumentCode")]
    IfwDocumentCode = 0,

    /// <summary>A transaction or event code.</summary>
    [ContentSchemaName("transactionCode")]
    TransactionCode = 1,

    /// <summary>A form number.</summary>
    [ContentSchemaName("formNumber")]
    FormNumber = 2,

    /// <summary>A notification type.</summary>
    [ContentSchemaName("notificationType")]
    NotificationType = 3,

    /// <summary>A status code.</summary>
    [ContentSchemaName("statusCode")]
    StatusCode = 4,

    /// <summary>A legal-event code (INPADOC, ST.27).</summary>
    [ContentSchemaName("legalEventCode")]
    LegalEventCode = 5,

    /// <summary>A standard title phrase.</summary>
    [ContentSchemaName("titlePhrase")]
    TitlePhrase = 6,

    /// <summary>A letter-template fingerprint.</summary>
    [ContentSchemaName("templateFingerprint")]
    TemplateFingerprint = 7,
}

/// <summary>
/// Recognition precedence tier (design 9.0). The numeric order is the precedence: a lower value wins. The AI signal interpreter is
/// below all three and has no entries, so it is not a member (a signal-map entry naming it fails to load).
/// </summary>
public enum SignalMapPrecedence
{
    /// <summary>A structured code from a feed (first).</summary>
    [ContentSchemaName("structuredCode")]
    StructuredCode = 0,

    /// <summary>A form number or document code found in a document (second).</summary>
    [ContentSchemaName("documentCode")]
    DocumentCode = 1,

    /// <summary>A standard title phrase or template fingerprint (third).</summary>
    [ContentSchemaName("titlePhrase")]
    TitlePhrase = 2,
}

/// <summary>How an entry's value is compared with the signal (no regular expressions, by design).</summary>
public enum SignalMapMatchMode
{
    /// <summary>The whole value.</summary>
    [ContentSchemaName("exact")]
    Exact = 0,

    /// <summary>The value is a code prefix (legacy Contains patterns).</summary>
    [ContentSchemaName("prefix")]
    Prefix = 1,

    /// <summary>A normalised title phrase (case and whitespace folded).</summary>
    [ContentSchemaName("phrase")]
    Phrase = 2,
}

/// <summary>Which date anchors the deadlines of the Action an entry records. Authored per entry: the legacy data has no source for it.</summary>
/// <remarks>
/// Gap (notes/notice-corpus.md, task 012): there is no value for a registration date or a filing-receipt date yet. The corpus uses
/// <see cref="DocumentDate"/> for a trademark registration and <see cref="MailDate"/> for a filing receipt. Adding a value is an
/// additive schema change; this enum then gains a member.
/// </remarks>
public enum SignalMapBaseDate
{
    /// <summary>The mail date.</summary>
    [ContentSchemaName("mailDate")]
    MailDate = 0,

    /// <summary>The notification date.</summary>
    [ContentSchemaName("notificationDate")]
    NotificationDate = 1,

    /// <summary>The document date.</summary>
    [ContentSchemaName("documentDate")]
    DocumentDate = 2,

    /// <summary>The transaction date.</summary>
    [ContentSchemaName("transactionDate")]
    TransactionDate = 3,

    /// <summary>The notification date moved by a notification fiction (the entry names the fiction).</summary>
    [ContentSchemaName("notificationFiction")]
    NotificationFiction = 4,
}

/// <summary>The highest gate colour a signal can earn (design 9.0). Higher value, more trust. R1 runtime never produces green except by manual entry (FR-28).</summary>
public enum SignalMapTrust
{
    /// <summary>Red.</summary>
    [ContentSchemaName("red")]
    Red = 0,

    /// <summary>Yellow.</summary>
    [ContentSchemaName("yellow")]
    Yellow = 1,

    /// <summary>Green.</summary>
    [ContentSchemaName("green")]
    Green = 2,
}

/// <summary>A fact an entry extracts from the source, and where it reads it.</summary>
/// <param name="Name">Fact name. Must be a fact the target Action type declares (<see cref="SignalMapCatalogCheck"/>).</param>
/// <param name="From">Where in this source the fact is read (<c>documentDate</c>, <c>mailDate</c>, <c>notificationDate</c>, <c>transactionDate</c>, <c>documentBody</c>, or <c>feedField:{name}</c>).</param>
public sealed record SignalMapExtractedFact(string Name, string From);

/// <summary>
/// One signal-map entry: one source signal mapped to one Action type code, with scope, effective dates, base-date rule, facts to
/// extract and the highest trust it can earn (design 9.0, FR-29). Rules never name source codes; they trigger on
/// <see cref="ActionTypeCode"/>.
/// </summary>
/// <param name="Id">Stable entry id (US-PAT-0001).</param>
/// <param name="Source">Office or data source code (USPTO_PATENTS, EPO, WIPO_PCT).</param>
/// <param name="SignalKind">Kind of signal.</param>
/// <param name="Precedence">Recognition precedence tier.</param>
/// <param name="MatchMode">How <paramref name="Value"/> is compared.</param>
/// <param name="Value">The code, form number or phrase.</param>
/// <param name="Scope">Where the signal applies; also the closed candidate set for the AI interpreter (design 9.0a).</param>
/// <param name="Effective">When the entry is in force. A retired code stays mapped for history with an end date.</param>
/// <param name="ActionTypeCode">The target Action type code.</param>
/// <param name="BaseDate">Which date anchors the deadlines.</param>
/// <param name="Fiction">The notification fiction code, only with <see cref="SignalMapBaseDate.NotificationFiction"/>; otherwise null.</param>
/// <param name="Facts">Facts to extract, in file order (empty when none).</param>
/// <param name="MaxTrust">Highest gate colour the signal can earn.</param>
/// <param name="Fixtures">Fixture ids that prove the entry (empty when none; at least one per entry is a CI check, FR-29).</param>
/// <param name="Citation">The office's code-list publication the entry relies on, or null.</param>
/// <param name="MigratedFrom">Legacy rule ids (empty when none).</param>
public sealed record SignalMapEntry(
    string Id,
    string Source,
    SignalMapKind SignalKind,
    SignalMapPrecedence Precedence,
    SignalMapMatchMode MatchMode,
    string Value,
    ContentScope Scope,
    ContentEffective Effective,
    string ActionTypeCode,
    SignalMapBaseDate BaseDate,
    string? Fiction,
    IReadOnlyList<SignalMapExtractedFact> Facts,
    SignalMapTrust MaxTrust,
    IReadOnlyList<string> Fixtures,
    ContentSourceCitation? Citation,
    IReadOnlyList<int> MigratedFrom);

/// <summary>One signal-map file (<c>signal-map/{JUR}-{AREA}.json</c>).</summary>
/// <param name="SignalMapId">Id ({JUR}-{AREA}, for example US-PAT).</param>
/// <param name="Description">Display text, or null.</param>
/// <param name="Assurance">Assurance level.</param>
/// <param name="Gaps">Open gap ids (empty when none).</param>
/// <param name="Entries">Entries, in file order.</param>
public sealed record SignalMapDocument(
    string SignalMapId,
    string? Description,
    ContentAssurance Assurance,
    IReadOnlyList<string> Gaps,
    IReadOnlyList<SignalMapEntry> Entries);
