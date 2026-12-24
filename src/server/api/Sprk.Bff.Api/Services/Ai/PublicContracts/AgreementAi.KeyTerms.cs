using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

// specialist-legal-agents-contracts-r2 task 022 (FR-19, FR-03; ADR-013, ADR-015, ADR-039). A partial of AgreementAi, as AgreementAi.RedlineSummary.cs is;
// COMPONENT JUSTIFICATION (CLAUDE.md section 11). Existing: AgreementAi's resolve-and-run helpers, AgreementOutputRefusal (the one refusal type the assemblers throw),
// AgreementQuoteCheck (the quote rule, one owner), AgreementRedlineSummaryAssembler.IsCleanLine. Extension: a method of the same facade; a second facade would repeat the
// resolve-and-run helper a third time. Cost of doing nothing: a key-term table has no model call, so no checked, closed cell with a quote that is known to be in the text.

public sealed partial class AgreementAi
{
    /// <inheritdoc />
    public async Task<AgreementKeyTermsResult> ExtractKeyTermsAsync(
        AgreementKeyTermsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        const string consumerType = ConsumerTypes.AgreementKeyTerms;

        // Every refusal is before any Action is resolved: a personal-data column, a malformed column, an over-limit request. Nothing is cut to fit.
        AgreementKeyTermsAssembler.ValidateRequest(request);

        // FR-03: the caller's tier, on this run, every time. The Action row's tier is never used for a key-term extraction.
        var action = await ResolveAsync(consumerType, request.SubjectId, cancellationToken).ConfigureAwait(false);
        action = action with { ModelTier = request.ModelTier };

        var input = ToElement(new
        {
            agreement_text = request.AgreementText,
            columns = request.Columns.Select(c => new
            {
                id = c.Id,
                label = c.Label,
                capture = c.Capture,
                type = c.Type,
                values = c.Values,
                multiple = c.Multiple,
                topic = c.Topic,
                position_text = c.PositionText,
            }),
        });

        var output = await RunAsync(action, consumerType, input, request.TenantId, request.SubjectId, cancellationToken).ConfigureAwait(false);

        AgreementKeyTermsResult result;
        try
        {
            result = AgreementKeyTermsAssembler.Assemble(output, request);
        }
        catch (AgreementOutputRefusal ex)
        {
            throw Fail(ex.ReasonCode, consumerType, request.SubjectId, innerException: null,
                $"The key-term extraction for consumer type '{consumerType}' was refused at '{ex.Path}'.", ex.Path);
        }

        // ADR-015: counts, states and ratings only. Never a value, a quote, a note, a label, a capture text or the agreement text.
        var states = result.Cells.GroupBy(c => c.State).ToDictionary(g => g.Key, g => g.Count());
        var ratings = result.Cells.Where(c => c.Rating is not null).GroupBy(c => c.Rating!).ToDictionary(g => g.Key, g => g.Count());
        _logger.LogInformation(
            "Agreement key terms extracted: subjectId={SubjectId} modelTier={ModelTier} columns={ColumnCount} found={Found} notStated={NotStated} unclear={Unclear} needsReview={NeedsReview} " +
            "quoteNotFound={QuoteNotFound} green={Green} yellow={Yellow} red={Red} notApplicable={NotApplicable}",
            request.SubjectId, request.ModelTier, result.Cells.Count,
            states.GetValueOrDefault(AgreementKeyTermStates.Found), states.GetValueOrDefault(AgreementKeyTermStates.NotStated),
            states.GetValueOrDefault(AgreementKeyTermStates.Unclear), states.GetValueOrDefault(AgreementKeyTermStates.NeedsReview),
            result.Cells.Count(c => c.QuoteCheck == AgreementKeyTermQuoteChecks.NotFound),
            ratings.GetValueOrDefault(AgreementKeyTermRatings.Green), ratings.GetValueOrDefault(AgreementKeyTermRatings.Yellow),
            ratings.GetValueOrDefault(AgreementKeyTermRatings.Red), ratings.GetValueOrDefault(AgreementKeyTermRatings.NotApplicable));
        return result;
    }
}

/// <summary>
/// Checks a key-term request and the <c>agreement-key-terms</c> Action's answer strictly, then verifies each cell against the agreement text (task 022, FR-19).
/// The answer is accepted only whole: every column answered exactly once, no unknown id, every state and rating one of the closed sets, a rating on a topic column
/// and only there, a value exactly when the state asks for one, every member within its bound, and nothing else in the answer. Any violation is an
/// <see cref="AgreementOutputRefusal"/> (<see cref="AgreementAiException.OutputInvalid"/>) naming the JSON path only (ADR-015: never the text).
/// </summary>
/// <remarks>
/// <para>
/// <b>Verification, after the answer is valid.</b> The quote of every cell is checked with <see cref="AgreementQuoteCheck"/> against the agreement text, normalised
/// once. A <c>found</c> or <c>unclear</c> cell whose quote is not <c>verified</c> becomes <c>needs-review</c> with its value cleared and a note saying so (its rating,
/// which rested on that value, becomes <c>N/A</c>): a value the agreement text does not support is never shown as found. A cell is never dropped. The clause is kept only
/// when the quote verified and the clause label occurs in the normalised agreement text.
/// </para>
/// <para>
/// <b>KNOWN LIMIT (clause).</b> The clause is written by the model; with no segmentation of the text there is no closed list of clauses to check it against, so the
/// occurrence test is the only check. A label that occurs elsewhere in the text (a cross-reference, a "Section 5" quoted in another clause) passes; a numbering style the
/// model rewrites ("clause 5" for "5.") fails and is cleared, with a note. Neither is a wrong value: the quote is what the reader checks.
/// </para>
/// </remarks>
internal static partial class AgreementKeyTermsAssembler
{
    private static readonly string[] CellMembers = ["column_id", "state", "value", "quote", "clause", "rating", "note"];

    private const string QuoteNotFoundNote = "Quote not found in the agreement text; value cleared.";

    private const string ValueFitsNoneNote = "Value fits none of the column's values; value cleared.";

    private const string NotYesNoNote = "Value is not yes or no; value cleared.";

    private const string NoPositionNote = "No position to rate against; rating set to N/A.";

    private const string ClauseNotFoundNote = "Clause label not found in the agreement text; cleared.";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Caller bugs and policy refusals: ArgumentException, never the text. Personal-data columns are named by id (a validated kebab id, never the label or the capture).
    /// </summary>
    public static void ValidateRequest(AgreementKeyTermsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request.AgreementText);
        ArgumentNullException.ThrowIfNull(request.Columns);

        if (!Enum.IsDefined(request.ModelTier))
        {
            throw new ArgumentException("The model tier is not a defined tier.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.AgreementText) || !IsWellFormedUtf16(request.AgreementText))
        {
            throw new ArgumentException("The agreement text is empty or not well formed.", nameof(request));
        }

        if (request.AgreementText.Length > AgreementKeyTermsLimits.MaxAgreementTextChars)
        {
            throw new ArgumentException($"The agreement text is over {AgreementKeyTermsLimits.MaxAgreementTextChars} characters; it is refused, never cut.", nameof(request));
        }

        if (request.Columns.Count == 0)
        {
            throw new ArgumentException("A key-term extraction needs at least one column.", nameof(request));
        }

        var perRun = AgreementKeyTermsLimits.MaxColumnsPerRunFor(request.AgreementText);
        if (request.Columns.Count > perRun)
        {
            throw new ArgumentException($"A key-term extraction takes at most {perRun} columns per run for this text; the caller batches.", nameof(request));
        }

        if (request.Columns.Any(c => c is null))
        {
            throw new ArgumentException("A column is missing.", nameof(request));
        }

        // The category is the caller's statement and nothing else: the refusal never reads a label or a capture. A column that names a personal-data category is
        // refused first, with its id (when the id is well formed), so the caller learns which column to leave out.
        var personal = request.Columns
            .Where(c => AgreementKeyTermCategories.IsPersonalData(c.Category))
            .Select(c => c.Id is not null && c.Id.Length <= AgreementKeyTermsLimits.MaxLabelChars && IdPattern().IsMatch(c.Id) ? c.Id : "(column with a malformed id)")
            .ToList();
        if (personal.Count > 0)
        {
            throw new ArgumentException(
                "Columns in a personal-data category are refused and no model is called (identity numbers, bank details, home addresses, dates of birth, pay and health are never extracted): "
                + string.Join(", ", personal) + ".",
                nameof(request));
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var topics = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in request.Columns)
        {
            ValidateColumn(column);
            if (!ids.Add(column.Id))
            {
                throw new ArgumentException("Two columns share an id.", nameof(request));
            }

            if (!labels.Add(column.Label.Trim()))
            {
                throw new ArgumentException("Two columns share a label.", nameof(request));
            }

            if (column.Topic is not null && !topics.Add(column.Topic))
            {
                throw new ArgumentException("Two columns share a topic.", nameof(request));
            }
        }

        // The combined bound: the text and every column field the model reads. Counted after the columns are known to be well formed, so no field is null.
        var total = (long)request.AgreementText.Length
            + request.Columns.Sum(c => (long)c.Label.Length + c.Capture.Length + (c.Values?.Sum(v => v.Length) ?? 0) + (c.PositionText?.Length ?? 0));
        if (total > AgreementKeyTermsLimits.MaxTotalInputChars)
        {
            throw new ArgumentException($"The agreement text and the columns together are over {AgreementKeyTermsLimits.MaxTotalInputChars} characters; the request is refused, never cut.", nameof(request));
        }
    }

    private static void ValidateColumn(AgreementKeyTermColumn column)
    {
        const string param = "request";
        if (!AgreementKeyTermCategories.IsKnown(column.Category))
        {
            throw new ArgumentException("A column has no known category.", param);
        }

        if (column.Id is null || column.Id.Length > AgreementKeyTermsLimits.MaxLabelChars || !IdPattern().IsMatch(column.Id))
        {
            throw new ArgumentException("A column has no kebab-case id within its bound.", param);
        }

        if (!IsLine(column.Label?.Trim(), AgreementKeyTermsLimits.MaxLabelChars))
        {
            throw new ArgumentException("A column has no label within its bound.", param);
        }

        if (!IsLine(column.Capture?.Trim(), AgreementKeyTermsLimits.MaxCaptureChars))
        {
            throw new ArgumentException("A column has no capture text within its bound.", param);
        }

        if (!AgreementKeyTermTypes.IsKnown(column.Type))
        {
            throw new ArgumentException("A column has an unknown type.", param);
        }

        var isChoice = string.Equals(column.Type, AgreementKeyTermTypes.Choice, StringComparison.Ordinal);
        if (isChoice)
        {
            if (column.Values is null || column.Values.Count < 2 || column.Values.Count > AgreementKeyTermsLimits.MaxChoiceValues
                || column.Values.Any(v => !IsLine(v, AgreementKeyTermsLimits.MaxLabelChars))
                || column.Values.Distinct(StringComparer.Ordinal).Count() != column.Values.Count
                || column.Values.Any(v => v.Contains("; ", StringComparison.Ordinal) || v.Contains(" + ", StringComparison.Ordinal)))
            {
                throw new ArgumentException("A choice column needs two or more unique values within their bounds, none containing \"; \" or \" + \" (the separators of a cell value).", param);
            }
        }
        else if (column.Values is not null || column.Multiple)
        {
            throw new ArgumentException("Only a choice column has values or is multiple.", param);
        }

        if (column.Topic is not null && (column.Topic.Length > AgreementKeyTermsLimits.MaxLabelChars || !TopicPattern().IsMatch(column.Topic)))
        {
            throw new ArgumentException("A column has a topic that is not a topic id.", param);
        }

        if (column.PositionText is not null)
        {
            if (column.Topic is null)
            {
                throw new ArgumentException("A position text needs a topic.", param);
            }

            if (string.IsNullOrWhiteSpace(column.PositionText) || column.PositionText.Length > AgreementKeyTermsLimits.MaxPositionTextChars || !IsWellFormedUtf16(column.PositionText))
            {
                throw new ArgumentException("A position text is empty, not well formed or over its bound.", param);
            }
        }
    }

    public static AgreementKeyTermsResult Assemble(JsonElement output, AgreementKeyTermsRequest request)
    {
        if (output.ValueKind != JsonValueKind.Object)
        {
            throw Refuse("$");
        }

        foreach (var member in output.EnumerateObject())
        {
            if (!string.Equals(member.Name, "cells", StringComparison.Ordinal))
            {
                throw Refuse($"$.{SafeName(member.Name)}");
            }
        }

        if (!output.TryGetProperty("cells", out var cells) || cells.ValueKind != JsonValueKind.Array)
        {
            throw Refuse("$.cells");
        }

        var byId = request.Columns.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var answered = new Dictionary<string, AgreementKeyTermCell>(StringComparer.Ordinal);
        var index = 0;
        foreach (var item in cells.EnumerateArray())
        {
            var path = $"$.cells[{index++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw Refuse(path);
            }

            // The closed member set: every member present exactly once, none besides.
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in item.EnumerateObject())
            {
                if (!CellMembers.Contains(member.Name, StringComparer.Ordinal) || !present.Add(member.Name))
                {
                    throw Refuse($"{path}.{SafeName(member.Name)}");
                }
            }

            if (present.Count != CellMembers.Length)
            {
                throw Refuse(path);
            }

            var id = ReadRequiredString(item, "column_id", path);
            if (!byId.TryGetValue(id, out var column) || answered.ContainsKey(id))
            {
                // An id the Input did not carry (invented), or a column answered twice.
                throw Refuse($"{path}.column_id");
            }

            var state = ReadRequiredString(item, "state", path);
            if (!AgreementKeyTermStates.IsKnown(state))
            {
                throw Refuse($"{path}.state");
            }

            var value = ReadRequiredString(item, "value", path).Trim();
            var quote = ReadRequiredString(item, "quote", path).Trim();
            var clause = ReadRequiredString(item, "clause", path).Trim();
            var note = ReadRequiredString(item, "note", path).Trim();

            if (value.Length > AgreementKeyTermsLimits.MaxValueChars || (value.Length > 0 && !AgreementRedlineSummaryAssembler.IsCleanLine(value, AgreementKeyTermsLimits.MaxValueChars)))
            {
                throw Refuse($"{path}.value");
            }

            // A found cell has a value; a cell the facade cannot show a value for (not stated, needs review) has none. An unclear cell may carry the readings it saw.
            var wantsValue = string.Equals(state, AgreementKeyTermStates.Found, StringComparison.Ordinal);
            var forbidsValue = state is AgreementKeyTermStates.NotStated or AgreementKeyTermStates.NeedsReview;
            if ((wantsValue && value.Length == 0) || (forbidsValue && value.Length > 0))
            {
                throw Refuse($"{path}.value");
            }

            // The quote may span lines (a provision does); it is bounded and well formed. A not-stated cell has no quote.
            if (quote.Length > AgreementKeyTermsLimits.MaxQuoteChars || !IsWellFormedUtf16(quote)
                || (string.Equals(state, AgreementKeyTermStates.NotStated, StringComparison.Ordinal) && quote.Length > 0))
            {
                throw Refuse($"{path}.quote");
            }

            if (clause.Length > AgreementKeyTermsLimits.MaxClauseChars || (clause.Length > 0 && !AgreementRedlineSummaryAssembler.IsCleanLine(clause, AgreementKeyTermsLimits.MaxClauseChars)))
            {
                throw Refuse($"{path}.clause");
            }

            if (note.Length > AgreementKeyTermsLimits.MaxNoteChars || (note.Length > 0 && !AgreementRedlineSummaryAssembler.IsCleanLine(note, AgreementKeyTermsLimits.MaxNoteChars)))
            {
                throw Refuse($"{path}.note");
            }

            // A rating on a topic column (always, even for a cell that is not stated: a missing topic is rated), on no other.
            string? rating = null;
            var ratingElement = item.GetProperty("rating");
            if (ratingElement.ValueKind == JsonValueKind.String)
            {
                rating = ReadString(ratingElement, $"{path}.rating");
            }
            else if (ratingElement.ValueKind != JsonValueKind.Null)
            {
                throw Refuse($"{path}.rating");
            }

            if (column.Topic is null ? rating is not null : !AgreementKeyTermRatings.IsKnown(rating))
            {
                throw Refuse($"{path}.rating");
            }

            answered[id] = new AgreementKeyTermCell(id, state, value, quote, clause, rating, note, AgreementKeyTermQuoteChecks.Unchecked);
        }

        // Exactly one answer per column: none left out (a count short of the request), none invented or doubled (refused above).
        if (answered.Count != request.Columns.Count)
        {
            throw Refuse("$.cells");
        }

        var normalizedText = AgreementQuoteCheck.Normalize(request.AgreementText);
        return new AgreementKeyTermsResult
        {
            Cells = request.Columns.Select(c => Verify(answered[c.Id], c, normalizedText)).ToList(),
            ActionVersion = AgreementKeyTermsAction.Version,
        };
    }

    /// <summary>
    /// The post-validation of one cell against the normalised agreement text. Never drops the cell. The facade's own sentences are collected and joined to the model's note once,
    /// at the end (<see cref="ComposeNote"/>), so the model's note is what gives way when the bound is tight, never a facade sentence.
    /// </summary>
    private static AgreementKeyTermCell Verify(AgreementKeyTermCell cell, AgreementKeyTermColumn column, string normalizedText)
    {
        var quoteCheck = AgreementQuoteCheck.Check(cell.Quote, normalizedText);
        var verified = string.Equals(quoteCheck, AgreementKeyTermQuoteChecks.Verified, StringComparison.Ordinal);
        var state = cell.State;
        var value = cell.Value;
        var rating = cell.Rating;
        var additions = new List<string>();

        // The first reason a found or unclear cell cannot be shown as it is sends it to review: its quote is not in the text, or its value is not one the column allows.
        // A value the text or the column does not support is never shown as found, and the rating that rested on it is not carried over either.
        if (state is AgreementKeyTermStates.Found or AgreementKeyTermStates.Unclear)
        {
            var problem = !verified ? QuoteNotFoundNote : value.Length > 0 ? ValueProblem(value, column) : null;
            if (problem is not null)
            {
                state = AgreementKeyTermStates.NeedsReview;
                value = string.Empty;
                additions.Add(problem);
                if (column.Topic is not null)
                {
                    rating = AgreementKeyTermRatings.NotApplicable;
                }
            }
        }

        var clause = cell.Clause;
        if (clause.Length > 0)
        {
            var normalizedClause = AgreementQuoteCheck.Normalize(clause);
            var keep = verified && normalizedClause.Length > 0 && normalizedText.Contains(normalizedClause, StringComparison.Ordinal);
            if (!keep)
            {
                clause = string.Empty;
                if (verified)
                {
                    // The quote is sound; it is the clause label that has no support. A cell already sent to review for its quote needs no second note.
                    additions.Add(ClauseNotFoundNote);
                }
            }
        }

        // A topic column with no position has nothing to be rated against: whatever the model returned, the rating is N/A.
        if (column.Topic is not null && column.PositionText is null && !string.Equals(rating, AgreementKeyTermRatings.NotApplicable, StringComparison.Ordinal))
        {
            rating = AgreementKeyTermRatings.NotApplicable;
            additions.Add(NoPositionNote);
        }

        return new AgreementKeyTermCell(cell.ColumnId, state, value, cell.Quote, clause, rating, ComposeNote(cell.Note, additions), quoteCheck);
    }

    /// <summary>
    /// The note a found or unclear cell's value earns, or null when the value is acceptable. A <c>choice</c> column: the head of the value (the text before the first <c>"; "</c>
    /// qualifier) is one of the column's values, or, for a <c>multiple</c> column, parts joined by <c>" + "</c> that are each one of them with none repeated. A <c>yes-no</c> column: the
    /// head is exactly <c>yes</c> or <c>no</c>. Compared exactly (ordinal) after trimming: <c>key-term-columns.md</c> ignores case only when matching a user's column heading, not
    /// for values. Any other type has no closed set and is accepted.
    /// </summary>
    internal static string? ValueProblem(string value, AgreementKeyTermColumn column)
    {
        var qualifier = value.IndexOf("; ", StringComparison.Ordinal);
        var head = qualifier >= 0 ? value[..qualifier] : value;
        switch (column.Type)
        {
            case AgreementKeyTermTypes.YesNo:
                return head.Trim() is "yes" or "no" ? null : NotYesNoNote;
            case AgreementKeyTermTypes.Choice when column.Values is not null:
                var parts = column.Multiple ? head.Split(" + ").Select(p => p.Trim()).ToList() : [head.Trim()];
                return parts.Count == parts.Distinct(StringComparer.Ordinal).Count() && parts.All(p => column.Values.Contains(p, StringComparer.Ordinal)) ? null : ValueFitsNoneNote;
            default:
                return null;
        }
    }

    /// <summary>
    /// The model's note followed by the facade's sentences, within <see cref="AgreementKeyTermsLimits.MaxNoteChars"/>. The facade's sentences are never cut (they are short and at most
    /// two or three are ever added to one cell, so they fit the bound with room to spare); when the whole does not fit, the model's own note is cut first, ending in an ellipsis.
    /// </summary>
    internal static string ComposeNote(string modelNote, IReadOnlyList<string> additions)
    {
        var facade = string.Join(' ', additions);
        if (facade.Length == 0)
        {
            return modelNote;
        }

        if (modelNote.Length == 0)
        {
            return facade;
        }

        var room = AgreementKeyTermsLimits.MaxNoteChars - facade.Length - 1;
        if (modelNote.Length <= room)
        {
            return modelNote + " " + facade;
        }

        var end = Math.Max(0, room - 1);
        while (end > 0 && char.IsHighSurrogate(modelNote[end - 1]))
        {
            end--;
        }

        return end == 0 ? facade : modelNote[..end] + "… " + facade;
    }

    /// <summary>A kebab-case column id: lowercase letters and digits in hyphen-separated groups (<c>key-term-columns.schema.json</c>); <c>\z</c> so a trailing newline fails.</summary>
    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    internal static partial Regex IdPattern();

    /// <summary>A catalogue topic id (<c>msa.liability-cap</c>), as <c>key-term-columns.schema.json</c> has it.</summary>
    [GeneratedRegex(@"^[a-z]+\.[a-z0-9]+(-[a-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    internal static partial Regex TopicPattern();

    private static bool IsLine(string? value, int max) => value is not null && AgreementRedlineSummaryAssembler.IsCleanLine(value, max);

    internal static bool IsWellFormedUtf16(string value)
    {
        try
        {
            StrictUtf8.GetByteCount(value);
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    internal static string ReadRequiredString(JsonElement item, string name, string path)
    {
        var element = item.GetProperty(name);
        return element.ValueKind == JsonValueKind.String ? ReadString(element, $"{path}.{name}") : throw Refuse($"{path}.{name}");
    }

    /// <summary>A JSON string's value; an escaped lone surrogate (valid JSON that <see cref="JsonElement.GetString"/> cannot decode) is <c>output_invalid</c> at this path.</summary>
    private static string ReadString(JsonElement value, string path)
    {
        try
        {
            return value.GetString() ?? string.Empty;
        }
        catch (InvalidOperationException)
        {
            throw Refuse(path);
        }
    }

    /// <summary>A member name for a path: only a short plain token is echoed, anything else is hidden (a path is logged; the model's text must not be).</summary>
    internal static string SafeName(string name) =>
        name.Length is > 0 and <= 30 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? name : "member";

    private static AgreementOutputRefusal Refuse(string path) => new(AgreementAiException.OutputInvalid, path);
}
