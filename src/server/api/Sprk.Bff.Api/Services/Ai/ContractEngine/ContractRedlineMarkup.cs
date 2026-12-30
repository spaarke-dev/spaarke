using System.Text.Json;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.ContractEngine;

/// <summary>How <see cref="ContractRedlineMarkup.Read"/> ended.</summary>
internal enum ContractRedlineMarkupStatus
{
    /// <summary>The document is a markup-changes document this code accepts; <see cref="ContractRedlineMarkupRead.Substantive"/> and <see cref="ContractRedlineMarkupRead.FormatOnly"/> are set.</summary>
    Ok,

    /// <summary>Not a markup-changes document this code accepts (not JSON, another schema version, a malformed or inconsistent change, over the size bound).</summary>
    Invalid,

    /// <summary>A well-formed document with more substantive changes than <see cref="AgreementRedlineLimits.MaxSubstantiveChanges"/>: refused whole, never summarised in part.</summary>
    TooManyChanges,
}

/// <summary>A format-only change as the continuation keeps it: its id and clause. Never sent to the model.</summary>
internal sealed record ContractRedlineFormatOnly(string ChangeId, string? Clause);

/// <summary>The result of <see cref="ContractRedlineMarkup.Read"/>.</summary>
internal sealed record ContractRedlineMarkupRead(
    ContractRedlineMarkupStatus Status,
    IReadOnlyList<AgreementRedlineChange> Substantive,
    IReadOnlyList<ContractRedlineFormatOnly> FormatOnly,
    int FormatOnlyCount)
{
    /// <summary>
    /// The reader's warning CODES (<see cref="AgreementRedlineWarnings"/>: the closed set, distinct, in its order); empty when the reader raised none. Never a message or a
    /// paragraph number. Set only when <see cref="Status"/> is <see cref="ContractRedlineMarkupStatus.Ok"/>.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public static ContractRedlineMarkupRead Of(ContractRedlineMarkupStatus status) => new(status, [], [], 0);
}

/// <summary>
/// Reads the <c>markup.json</c> the contract engine's <c>markup</c> operation stages (the <c>markup-changes</c> document of
/// <c>src/accelerators/core/schemas/markup-changes.schema.json</c>, written by <c>markup_reader.py</c>) and separates its changes DETERMINISTICALLY, with no model
/// (specialist-legal-agents-contracts-r2 task 021, FR-18): a change whose <c>format_only</c> is true is only counted and listed (<see cref="ContractRedlineFormatOnly"/>),
/// every other change becomes an <see cref="AgreementRedlineChange"/> for the summary. The document is the engine container's output and so UNTRUSTED: it is read with a
/// bounded depth, every member the code relies on is checked, a change that contradicts itself (<c>format_only</c> against <c>kind</c>) or a repeated id refuses the whole
/// document, and the text sent on is cut at <see cref="AgreementRedlineLimits"/>. Nothing here reads a document, a position or a run record; it returns data only.
/// </summary>
/// <remarks>
/// <para><b>The reader's own topic map is not used.</b> <c>markup_reader.py</c> can tag each change with catalogue topics when it is given a clause-to-topic map; the
/// engine job takes that map only as an optional staged input and the BFF stages none, so every change's <c>topics</c> is empty. No source of such a map exists in this
/// system (the review rows hold position outcomes by topic, not a clause number per topic), so the model assigns the topic, and the facade checks it against the
/// caller's positions.</para>
/// <para><b>The reader's warnings are carried, as codes.</b> <c>markup.json</c>'s <c>warnings</c> say a part of the markup was not read as a change (<c>revisions-outside-body</c>,
/// <c>hidden-text</c>, <c>inserted-then-deleted</c>, <c>unpaired-move</c>, ...); a summary that dropped them would look complete when it is not. Each distinct CODE becomes one
/// entry of <see cref="ContractRedlineMarkupRead.Warnings"/> (a code the closed set does not list, or a warning with no code, is <c>other</c>); the message and the
/// paragraph are never read. An absent <c>warnings</c> is none; one that is not an array refuses the document.</para>
/// <para>ADR-015: the result carries the document's own text to the facade only; nothing here logs or stores it.</para>
/// </remarks>
internal static class ContractRedlineMarkup
{
    /// <summary>The largest <c>markup.json</c> read, in bytes: the whole document's paragraphs travel in it, so it is far larger than the changes.</summary>
    internal const int MaxMarkupBytes = 5 * 1024 * 1024;

    /// <summary>The most changes a document may carry at all (substantive and format-only); a longer list is not a contract's markup.</summary>
    internal const int MaxChangesInDocument = 5_000;

    private const string SchemaVersionPrefix = "0.1.";

    private const string FormatKind = "format";

    private const string Ellipsis = "…";

    private static readonly JsonDocumentOptions ParseOptions = new() { MaxDepth = 32, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow };

    public static ContractRedlineMarkupRead Read(BinaryData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.IsEmpty || data.Length > MaxMarkupBytes)
        {
            return ContractRedlineMarkupRead.Of(ContractRedlineMarkupStatus.Invalid);
        }

        try
        {
            using var document = JsonDocument.Parse(data.ToMemory(), ParseOptions);
            return Read(document.RootElement);
        }
        catch (JsonException)
        {
            return ContractRedlineMarkupRead.Of(ContractRedlineMarkupStatus.Invalid);
        }
        catch (InvalidOperationException)
        {
            // A string with an escaped lone surrogate: valid JSON that cannot be decoded.
            return ContractRedlineMarkupRead.Of(ContractRedlineMarkupStatus.Invalid);
        }
    }

    private static ContractRedlineMarkupRead Read(JsonElement root)
    {
        var invalid = ContractRedlineMarkupRead.Of(ContractRedlineMarkupStatus.Invalid);
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("schema_version", out var version) || version.ValueKind != JsonValueKind.String
            || version.GetString() is not { } versionText || !versionText.StartsWith(SchemaVersionPrefix, StringComparison.Ordinal)
            || !root.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array
            || changes.GetArrayLength() > MaxChangesInDocument)
        {
            return invalid;
        }

        if (!TryReadWarnings(root, out var warnings))
        {
            return invalid;
        }

        var paragraphs = ReadParagraphs(root);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var substantive = new List<AgreementRedlineChange>();
        var formatOnly = new List<ContractRedlineFormatOnly>();
        var formatOnlyCount = 0;
        var overCap = false;
        foreach (var change in changes.EnumerateArray())
        {
            if (change.ValueKind != JsonValueKind.Object
                || ReadString(change, "id") is not { } id || !AgreementRedlineSummaryAssembler.IsChangeId(id) || !ids.Add(id)
                || ReadString(change, "kind") is not { } kind
                || !change.TryGetProperty("format_only", out var formatOnlyElement) || formatOnlyElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || !change.TryGetProperty("anchor", out var anchor) || anchor.ValueKind != JsonValueKind.Object)
            {
                return invalid;
            }

            var isFormat = formatOnlyElement.GetBoolean();
            if (isFormat != string.Equals(kind, FormatKind, StringComparison.Ordinal))
            {
                // format_only is "true only for kind format": a change that says otherwise is not read, never half-trusted.
                return invalid;
            }

            var clause = CleanClause(ReadNullableString(anchor, "clause", out var anchorOk));
            if (!anchorOk)
            {
                return invalid;
            }

            if (isFormat)
            {
                formatOnlyCount++;
                if (formatOnly.Count < AgreementRedlineLimits.MaxFormatOnlyListed)
                {
                    formatOnly.Add(new ContractRedlineFormatOnly(id, clause));
                }

                continue;
            }

            if (!AgreementRedlineKinds.IsKnown(kind))
            {
                return invalid;
            }

            var oldText = ReadNullableString(change, "old_text", out var oldOk);
            var newText = ReadNullableString(change, "new_text", out var newOk);
            if (!oldOk || !newOk || (oldText is null && newText is null))
            {
                return invalid;
            }

            string? toClause = null;
            if (change.TryGetProperty("to", out var to) && to.ValueKind == JsonValueKind.Object)
            {
                toClause = CleanClause(ReadNullableString(to, "clause", out var toOk));
                if (!toOk)
                {
                    return invalid;
                }
            }

            if (substantive.Count >= AgreementRedlineLimits.MaxSubstantiveChanges)
            {
                // Keep reading: a document that breaks the format elsewhere is invalid, not "too many". Only the count is kept past the cap.
                overCap = true;
                continue;
            }

            substantive.Add(new AgreementRedlineChange
            {
                ChangeId = id,
                Kind = kind,
                Clause = clause,
                ToClause = string.Equals(kind, AgreementRedlineKinds.Move, StringComparison.Ordinal) ? toClause : null,
                OldText = Cut(oldText, AgreementRedlineLimits.MaxChangeTextChars),
                NewText = Cut(newText, AgreementRedlineLimits.MaxChangeTextChars),
                Context = ContextOf(anchor, paragraphs),
            });
        }

        return overCap
            ? ContractRedlineMarkupRead.Of(ContractRedlineMarkupStatus.TooManyChanges)
            : new ContractRedlineMarkupRead(ContractRedlineMarkupStatus.Ok, substantive, formatOnly, formatOnlyCount) { Warnings = warnings };
    }

    /// <summary>
    /// The distinct warning codes of the document, closed (<see cref="AgreementRedlineWarnings.Distinct"/>). Absent is none and true; present but not an array is false (the
    /// document does not meet its schema). An entry that is not an object, or has no string <c>code</c>, still counts: as <c>other</c>, so a warning is never dropped.
    /// </summary>
    private static bool TryReadWarnings(JsonElement root, out IReadOnlyList<string> warnings)
    {
        warnings = [];
        if (!root.TryGetProperty("warnings", out var element))
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var codes = new List<string?>();
        foreach (var warning in element.EnumerateArray())
        {
            codes.Add(warning.ValueKind == JsonValueKind.Object ? ReadString(warning, "code") : null);
        }

        warnings = AgreementRedlineWarnings.Distinct(codes);
        return true;
    }

    /// <summary>The text of each paragraph by its index (the original text, else the accepted one), as far as the document states it; empty when it does not.</summary>
    private static Dictionary<int, string> ReadParagraphs(JsonElement root)
    {
        var result = new Dictionary<int, string>();
        if (!root.TryGetProperty("paragraphs", out var paragraphs) || paragraphs.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var paragraph in paragraphs.EnumerateArray())
        {
            if (paragraph.ValueKind == JsonValueKind.Object
                && paragraph.TryGetProperty("index", out var index) && index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var number)
                && (ReadString(paragraph, "original") ?? ReadString(paragraph, "accepted")) is { } text)
            {
                result[number] = text;
            }
        }

        return result;
    }

    private static string? ContextOf(JsonElement anchor, Dictionary<int, string> paragraphs)
    {
        if (!anchor.TryGetProperty("paragraph", out var index) || index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out var number)
            || !paragraphs.TryGetValue(number, out var text))
        {
            return null;
        }

        var line = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return line.Length == 0 ? null : Cut(line, AgreementRedlineLimits.MaxContextChars);
    }

    /// <summary>A clause label the summary keeps: one clean line within <see cref="AgreementRedlineLimits.MaxClauseChars"/>, else none (it is display only).</summary>
    private static string? CleanClause(string? clause)
    {
        var trimmed = clause?.Trim();
        return !string.IsNullOrEmpty(trimmed) && AgreementRedlineSummaryAssembler.IsCleanLine(trimmed, AgreementRedlineLimits.MaxClauseChars) ? trimmed : null;
    }

    /// <summary>The text cut to <paramref name="max"/> characters (the last one a <c>…</c> that says it was cut), never inside a surrogate pair.</summary>
    internal static string? Cut(string? text, int max)
    {
        if (text is null || text.Length <= max)
        {
            return text;
        }

        var end = max - Ellipsis.Length;
        if (end > 0 && char.IsHighSurrogate(text[end - 1]))
        {
            end--;
        }

        return text[..end] + Ellipsis;
    }

    private static string? ReadString(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>A member that is a string or null; <paramref name="ok"/> is false when it is neither (or absent), which makes the document invalid.</summary>
    private static string? ReadNullableString(JsonElement parent, string name, out bool ok)
    {
        ok = parent.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Null;
        return ok && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
