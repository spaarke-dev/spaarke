using System.Text.Encodings.Web;
using System.Text.Json;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

// Request / result DTOs and the closed vocabulary of IAgreementAi.SummarizeRedlineAsync (specialist-legal-agents-contracts-r2 task 021, FR-18).
// SDAP-domain types only: nothing here names an OpenAI, Microsoft.Extensions.AI or other AI-internal type (ADR-013 facade boundary).

/// <summary>
/// The closed set of ratings a redline summary gives a counterparty change against the caller's positions in force. The vocabulary is the position plan's
/// (<c>agreement-position-plan</c>: <c>meets</c> and <c>deviates</c>, the two outcomes a position can have for a clause that exists), plus one term for a
/// change that no position covers. Strings, so a tool schema can list them as an enum of strings.
/// </summary>
public static class AgreementRedlineRatings
{
    /// <summary>The change leaves the clause meeting the position it falls under, or moves it toward the position.</summary>
    public const string Meets = "meets";

    /// <summary>The change moves the clause away from the position it falls under: the position is no longer met, or is met less well.</summary>
    public const string Deviates = "deviates";

    /// <summary>No position of the caller covers the change (the topic is then null, and only then).</summary>
    public const string NoPosition = "no_position";

    /// <summary>Every rating, in the order a reply lists them.</summary>
    public static readonly IReadOnlyList<string> All = [Meets, Deviates, NoPosition];

    public static bool IsKnown(string? rating) => rating is not null && All.Contains(rating, StringComparer.Ordinal);
}

/// <summary>The kinds of change a redline summary takes: the substantive ones of <c>markup-changes</c> (a <c>format</c> change never reaches the model).</summary>
public static class AgreementRedlineKinds
{
    public const string Insert = "insert";

    public const string Delete = "delete";

    public const string Replace = "replace";

    public const string Move = "move";

    public static readonly IReadOnlyList<string> All = [Insert, Delete, Replace, Move];

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind, StringComparer.Ordinal);
}

/// <summary>
/// The closed set of reader warning codes a redline summary carries (adversarial review F2). <c>markup_reader.py</c> writes a <c>warnings</c> list into <c>markup.json</c>
/// (<c>revisions-outside-body</c>, <c>hidden-text</c>, <c>inserted-then-deleted</c>, <c>unpaired-move</c> and the rest of the schema's enum): each one says a part of the
/// document's markup was not read as a change, so a summary built without it can look complete when it is not. Only the CODE is kept (ADR-015: the reader's message and
/// paragraph number never leave the engine's output); a code outside this set is kept as <see cref="Other"/>, so a new reader code is shown as a warning, never dropped.
/// </summary>
public static class AgreementRedlineWarnings
{
    public const string RevisionsOutsideBody = "revisions-outside-body";

    public const string UnpairedMove = "unpaired-move";

    public const string InsertedThenDeleted = "inserted-then-deleted";

    public const string CommentNotAnchored = "comment-not-anchored";

    public const string CommentStateNotRead = "comment-state-not-read";

    public const string ClauseTopicsUnmatched = "clause-topics-unmatched";

    public const string HiddenText = "hidden-text";

    public const string UnmatchedMarkup = "unmatched-markup";

    /// <summary>Any code the reader writes that this set does not list (a reader newer than this code).</summary>
    public const string Other = "other";

    /// <summary>Every code, in the order a summary lists them (the schema's order, then <see cref="Other"/>).</summary>
    public static readonly IReadOnlyList<string> All =
        [RevisionsOutsideBody, UnpairedMove, InsertedThenDeleted, CommentNotAnchored, CommentStateNotRead, ClauseTopicsUnmatched, HiddenText, UnmatchedMarkup, Other];

    public static bool IsKnown(string? code) => code is not null && All.Contains(code, StringComparer.Ordinal);

    /// <summary>The code as the set has it: a listed code as it is, anything else (or none) <see cref="Other"/>.</summary>
    public static string Normalize(string? code) => IsKnown(code) ? code! : Other;

    /// <summary>The distinct codes of <paramref name="codes"/>, each normalised, in the order of <see cref="All"/>. A summary stores and shows this list.</summary>
    public static IReadOnlyList<string> Distinct(IEnumerable<string?> codes)
    {
        var present = codes.Select(Normalize).ToHashSet(StringComparer.Ordinal);
        return All.Where(present.Contains).ToList();
    }
}

/// <summary>The identity of the Action behind a redline summary, recorded on the summary's closing row so a stored summary says which prompt wrote it (adversarial review K5).</summary>
public static class AgreementRedlineSummaryAction
{
    /// <summary>
    /// The Action's name and version as its description and JPS <c>$version</c> carry them (<c>infra/dataverse/actions/agreement-redline-summary.action.json</c>). Move it
    /// with the Action: a contract test pins the two together. The repo's other Actions record theirs the same way (<c>FirmNoticeComposer.ActionVersion</c>).
    /// </summary>
    public const string Version = "AGREEMENT-REDLINE-SUMMARY@v1";
}

/// <summary>
/// The bounds of a redline summary: what one review may hold, and the longest value of each member. They exist so the stored summary and the status tool's
/// result fit the MCP result bound (NFR-02, 64 KiB) at their worst case; a test measures the worst case against these constants, so the numbers move together.
/// </summary>
public static class AgreementRedlineLimits
{
    /// <summary>The most substantive changes one redline summary takes. More are refused, never summarised in part (<see cref="TooManyChangesFailureCode"/>).</summary>
    public const int MaxSubstantiveChanges = 80;

    /// <summary>
    /// The failure code of a redline run refused for carrying more than <see cref="MaxSubstantiveChanges"/> substantive changes. It is the run's own code (a status read shows it
    /// as the failure code), so the status tool can say what to do instead of "start it again", which would fail the same way (adversarial review K1).
    /// </summary>
    public const string TooManyChangesFailureCode = "contract.redline_too_many_changes";

    /// <summary>
    /// The most changes ONE call of the summary Action takes (and so the most one <see cref="IAgreementAi.SummarizeRedlineAsync"/> request carries; a request with more is
    /// refused). The continuation sends a document's changes in batches of this size (a few at a time), checks each batch strictly, and stores the combined answer once; a
    /// document of <see cref="MaxSubstantiveChanges"/> changes is <c>ceil(80 / this)</c> calls (adversarial review F4).
    /// </summary>
    /// <remarks>
    /// <b>Why this number.</b> The Action runs with an output ceiling of 4000 tokens on a non-reasoning tier (<c>ActionRunner.MaxOutputTokensCeiling</c>); an answer cut
    /// at the ceiling is not valid JSON and the whole call is refused (closed: nothing is stored). No tokenizer is in the repository, so the bound is one token per CHARACTER of
    /// the model's raw JSON output, which holds for ordinary text in any script (a token never covers less than a character of such text). It counts characters as the model
    /// WRITES them (not the larger escaped form the MCP wire uses). The worst entry the Action's output schema allows, and the facade accepts, is
    /// <c>{"change_id":"c999999","topic":"(100 characters)","rating":"no_position","summary":"(140 characters)"},</c> (the longest rating is used, so the bound only
    /// errs high): 311 characters with its separator (the clause is the request's, not the model's, so it is not in the entry). The batch is the most such entries that keep the
    /// answer within 60 % of the ceiling (2400 tokens) with the <c>{"changes":[]}</c> wrapper (14 characters): 7 entries are 2191, 8 would be 2502. The other 40 % (1600 tokens)
    /// absorbs whitespace the model adds, an escaped quote, and a character that costs more than one token: even 7 entries whose summaries are as long as the wire bound
    /// allows (240 characters) are 2891 against the 4000. A real entry is 40 to 75 tokens, so a real batch is a few hundred.
    /// <c>AgreementRedlineSummaryActionContractTests.TheBatchSize_IsTheLargestWhoseWorstAnswerStaysWithinSixtyPercentOfTheOutputCeiling</c> computes the worst entry from the
    /// output schema and these limits and fails when this number is not the largest that fits, or when the ceiling moves.
    /// </remarks>
    public const int SummaryBatchSize = 7;

    /// <summary>The longest change id (<c>c1</c>, <c>c20</c>, ...): the reader numbers every change of the document, format ones included.</summary>
    public const int MaxChangeIdChars = 7;

    /// <summary>The longest clause number kept; a longer or unclean one is kept as no clause (the model never sees the difference: it is display only).</summary>
    public const int MaxClauseChars = 24;

    /// <summary>The longest topic id a summary names (a position's topic id; real catalogue ids are far shorter).</summary>
    public const int MaxTopicChars = 100;

    /// <summary>The longest summary of one change (the prompt asks for far less; this is the hard limit a longer answer is refused at).</summary>
    public const int MaxSummaryChars = 140;

    /// <summary>
    /// The longest summary of one change as the MCP wire WRITES it (<see cref="JsonBytesOf"/>): the default JSON encoder writes a non-ASCII character, a quote, an
    /// apostrophe and a few more as six bytes, so a line within <see cref="MaxSummaryChars"/> can still be far larger on the wire. A line over this is refused like one over
    /// the character bound; the status tool bounds it again. It is what keeps <see cref="MaxSubstantiveChanges"/> summaries under the 64 KiB result bound whatever the text is.
    /// </summary>
    public const int MaxSummaryJsonBytes = 240;

    /// <summary>The size in bytes of <paramref name="value"/> as a JSON string value (no quotes) under the default, escape-everything encoder the MCP wire uses.</summary>
    public static int JsonBytesOf(string value)
    {
        try
        {
            return JsonEncodedText.Encode(value, JavaScriptEncoder.Default).EncodedUtf8Bytes.Length;
        }
        catch (ArgumentException)
        {
            // Ill-formed UTF-16 (a lone surrogate) cannot be encoded: count the worst a character costs, six bytes, so it is never under-counted.
            return value.Length * 6;
        }
    }

    /// <summary>
    /// <paramref name="value"/> cut to at most <paramref name="maxChars"/> characters AND <paramref name="maxJsonBytes"/> (<see cref="JsonBytesOf"/>); a cut value ends in
    /// <c>…</c>. Never cuts inside a surrogate pair. The value is returned as it is when it fits.
    /// </summary>
    public static string CutToJsonBytes(string value, int maxChars, int maxJsonBytes)
    {
        if (value.Length <= maxChars && JsonBytesOf(value) <= maxJsonBytes)
        {
            return value;
        }

        const string ellipsis = "\u2026";
        var end = Math.Min(value.Length, maxChars - 1);
        while (end > 0 && ((end < value.Length && char.IsHighSurrogate(value[end - 1])) || JsonBytesOf(value[..end]) + JsonBytesOf(ellipsis) > maxJsonBytes))
        {
            end--;
        }

        return value[..end] + ellipsis;
    }

    /// <summary>The most characters of one change's removed or added text sent to the model (a longer one is cut; the cut text is data, not a verdict).</summary>
    public const int MaxChangeTextChars = 1500;

    /// <summary>The most characters of the clause's own text sent to the model with a change, so it can tell what the change is about.</summary>
    public const int MaxContextChars = 300;

    /// <summary>The most format-only changes listed (the rest are counted): they are reported apart and never reach the model.</summary>
    public const int MaxFormatOnlyListed = 50;
}

/// <summary>One substantive change of a counterparty markup, as the model is asked about it. Built by the continuation from <c>markup.json</c>; never a format-only change.</summary>
public sealed record AgreementRedlineChange
{
    /// <summary>The reader's id (<c>c1</c>, ...): the key the model answers by and the one place a summary item and a change meet.</summary>
    public required string ChangeId { get; init; }

    /// <summary>One of <see cref="AgreementRedlineKinds"/>.</summary>
    public required string Kind { get; init; }

    /// <summary>The clause number in the ORIGINAL document where the change is (for a move, where the text came from); null when the paragraph has none.</summary>
    public string? Clause { get; init; }

    /// <summary>A move's destination clause (in the accepted document); null otherwise.</summary>
    public string? ToClause { get; init; }

    /// <summary>The removed text (delete, replace, move), cut at <see cref="AgreementRedlineLimits.MaxChangeTextChars"/>; null for an insertion.</summary>
    public string? OldText { get; init; }

    /// <summary>The added text (insert, replace, move), cut at <see cref="AgreementRedlineLimits.MaxChangeTextChars"/>; null for a deletion.</summary>
    public string? NewText { get; init; }

    /// <summary>The start of the clause the change is in, cut at <see cref="AgreementRedlineLimits.MaxContextChars"/>; null when there is none.</summary>
    public string? Context { get; init; }
}

/// <summary>Input of <see cref="IAgreementAi.SummarizeRedlineAsync"/>: the substantive changes of a counterparty's markup, and the positions they are measured against.</summary>
public sealed record AgreementRedlineSummaryRequest
{
    /// <summary>The agreement type key (<c>msa</c>, <c>dpa</c>, ...).</summary>
    public required string ContractType { get; init; }

    /// <summary>The side the review is for: every position is held for it.</summary>
    public required string PartySide { get; init; }

    /// <summary>The caller's compiled positions in force for that type and side. At least one.</summary>
    public required IReadOnlyList<AgentPosition> Positions { get; init; }

    /// <summary>The substantive changes, in document order, at most <see cref="AgreementRedlineLimits.SummaryBatchSize"/> (one call of the Action; the caller sends a longer document in batches). Empty is allowed: no Action runs and the summary is empty.</summary>
    public required IReadOnlyList<AgreementRedlineChange> Changes { get; init; }

    /// <summary>The model tier of the caller's compiled profile, passed on every run (FR-03).</summary>
    public required AiModelTier ModelTier { get; init; }

    /// <summary>The compiled profile's version hash (<c>sha256:</c> and 64 hex digits).</summary>
    public required string ProfileVersion { get; init; }

    public string? TenantId { get; init; }

    /// <summary>An identifier for log correlation (the run id). Never content.</summary>
    public Guid? SubjectId { get; init; }
}

/// <summary>
/// One change's summary. <paramref name="Clause"/> is the change's own clause (set by the facade from the request, never by the model);
/// <paramref name="Topic"/> is one of the request's position topics, or null exactly when <paramref name="Rating"/> is
/// <see cref="AgreementRedlineRatings.NoPosition"/>; <paramref name="Summary"/> is one plain line of at most
/// <see cref="AgreementRedlineLimits.MaxSummaryChars"/> characters.
/// </summary>
public sealed record AgreementRedlineItem(string ChangeId, string? Clause, string? Topic, string Rating, string Summary);

/// <summary>The summary of a counterparty markup: exactly one item per request change, in the request's order. Never partial: an incomplete or invalid answer is refused.</summary>
public sealed record AgreementRedlineSummary
{
    public required IReadOnlyList<AgreementRedlineItem> Items { get; init; }
}
