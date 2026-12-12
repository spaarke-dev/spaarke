namespace Sprk.Bff.Api.Models.Ai.PublicContracts;

/// <summary>
/// What a record's persisted Insights topic holds right now, read as the caller
/// (<see cref="Services.Ai.PublicContracts.IInsightsAi.ReadRecordTopicAsCallerAsync"/>; spaarkeai-mcp-bff-api-r2 task 032a, spec FR-10).
/// </summary>
/// <remarks>
/// <para><b>Zone B-importable DTO</b>: primitives, arrays and one enum; no AI internals.</para>
/// <para><b>States.</b> <see cref="RecordTopicReadState.Fresh"/>: a value whose <c>generatedAt</c> is within the registry TTL.
/// <see cref="RecordTopicReadState.Stale"/>: a value older than the TTL, or one with no date (plain text or malformed JSON): its text is
/// still returned. <see cref="RecordTopicReadState.Missing"/>: the record is readable and the column is empty.
/// <see cref="RecordTopicReadState.NotFound"/>: the record does not exist or the caller may not read it; the two are one answer (ADR-028 A10,
/// no existence oracle), and every other member is empty.</para>
/// <para><b>CanGenerate</b> is the caller's Write right on the record, asked only when the state is Stale or Missing (a Fresh value starts
/// nothing, so the rights question is skipped to keep the cached path fast); it is false for Fresh and NotFound.</para>
/// </remarks>
/// <param name="State">What the column holds.</param>
/// <param name="Tldr">The envelope's TL;DR points (at most 3, each at most 500 characters); empty for plain text.</param>
/// <param name="Summary">The summary text, at most <see cref="RecordTopicReadResult.SummaryMaxChars"/> characters; null when there is none.</param>
/// <param name="GeneratedAt">The envelope's <c>generatedAt</c>; null for plain text, malformed JSON or an envelope with no valid date.</param>
/// <param name="CanGenerate">Whether the caller holds Write on the record (asked for Stale and Missing only).</param>
public sealed record RecordTopicReadResult(
    RecordTopicReadState State,
    string[] Tldr,
    string? Summary,
    DateTimeOffset? GeneratedAt,
    bool CanGenerate)
{
    /// <summary>The longest summary a result carries (the sum-chat-v1 schema's own bound; ADR-015).</summary>
    public const int SummaryMaxChars = 2000;

    /// <summary>The answer for a record that does not exist or that the caller may not read: nothing else is set.</summary>
    public static RecordTopicReadResult NotFound { get; } = new(RecordTopicReadState.NotFound, [], null, null, false);
}

/// <summary>The state of a record's persisted topic value (see <see cref="RecordTopicReadResult"/>).</summary>
public enum RecordTopicReadState
{
    /// <summary>A value within the registry TTL.</summary>
    Fresh = 0,

    /// <summary>A value older than the TTL, or an undated one (plain text, malformed JSON).</summary>
    Stale = 1,

    /// <summary>The record is readable and holds no value.</summary>
    Missing = 2,

    /// <summary>The record does not exist or the caller may not read it.</summary>
    NotFound = 3,
}
