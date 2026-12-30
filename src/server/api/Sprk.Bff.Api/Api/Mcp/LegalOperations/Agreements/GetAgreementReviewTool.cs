using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Agreements;

// =====================================================================================================================
// specialist-legal-agents-contracts-r2 task 020 (spec FR-02, FR-06, FR-07, FR-13, FR-16, NFR-01; ADR-013, ADR-015, ADR-039).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10): a thin MCP adapter over IContractReviewAi.ReadAsCallerAsync on the /mcp/legal-operations
// host; no package, no DI registration, no background work, no Services/Ai type outside PublicContracts.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: spaarke_get_playbook_run (the status tool of a playbook run) and McpLongRunning.Status (the shared status shape).
//   Extension: a playbook run's view has no per-position outcomes and no review id or route code; the review's read is the run store's own
//     owner-checked review read (PlaybookRunRecordStore.GetOwnedReviewRunDetailAsync), behind the same seam as the start.
//   Cost of doing nothing: the review's outcomes could not be read back (FR-07 fails), and the start's runId would lead nowhere.
// =====================================================================================================================

/// <summary>
/// <c>spaarke_get_agreement_review</c> (FR-02, FR-07, FR-18): the state of a review the signed-in caller started with <c>spaarke_review_agreement</c>
/// or of a redline summary started with <c>spaarke_summarize_redline</c> (one status tool for both functions): pending or running (call again), failed
/// (a closed code), cancelled, or completed with the outcome of EVERY position in force (a review) or one line per substantive change and the format-only
/// changes apart (a redline summary). Read-only. Profile-governed (FR-16).
/// </summary>
/// <remarks>
/// <para><b>Only the starter reads it.</b> The owner check is the run store's query, reached through <see cref="IContractReviewAi.ReadAsCallerAsync"/>
/// with exactly <c>IHttpContextAccessor.HttpContext</c>: another caller's review, an unknown id and a run that is not a general contract review are
/// the one uniform not-found (no existence oracle).</para>
/// <para><b>Result.</b> <c>structuredContent</c> is <c>{ runId, status, progress?, result }</c> with <c>result</c> =
/// <c>{ reviewId, routeCode, routeCodeDisplay, contractType, side, outcome, failureCode?, positionCount, positions: [{ topicId, outcome }] }</c>
/// (ADR-015: ids and closed codes, never position or document text). <c>positions</c> is empty until the review is completed; a completed review has
/// exactly one entry per position in force.</para>
/// <para><b>The redline section (task 021, additive).</b> For a redline summary run the same members are present with <c>positionCount</c> 0 and an empty
/// <c>positions</c> (they describe a positions review), plus <c>function: "redline-summary"</c> and, ONLY once the run is Completed and ONLY to the caller who
/// started it, <c>redline: { changeCount, formatOnlyCount, changes: [{ changeId, clause?, topic?, rating, summary }], formatOnly: [{ changeId, clause? }], warnings: [code] }</c>.
/// <c>warnings</c> are the markup reader's closed warning codes (<see cref="AgreementRedlineWarnings"/>; empty when it raised none): a part of the markup was not read as a change.
/// A redline refused for more than <see cref="AgreementRedlineLimits.MaxSubstantiveChanges"/> substantive changes fails with its own code and a sentence that says so (it does not
/// say to start it again).
/// A positions review's result carries neither <c>function</c> nor <c>redline</c>, so its body is byte-identical to before. <c>rating</c> is one of
/// <c>meets</c>, <c>deviates</c>, <c>no_position</c>. ADR-015: the lines are model-written and bounded (<see cref="AgreementRedlineLimits"/>); never clause, position or document text.</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
[McpProfileGoverned]
internal sealed class GetAgreementReviewTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_get_agreement_review";

    internal const string RunIdArgument = "runId";

    /// <summary>A status read that faulted: this host's own code.</summary>
    internal const string GetFailedReasonCode = "contract.review-read-failed";

    internal static McpToolError GetFailed { get; } =
        new(GetFailedReasonCode, "The agreement review could not be read right now. Try again shortly.", StatusCodes.Status503ServiceUnavailable);

    /// <summary>The longest failure code passed through, in characters (an existing run failure code is short).</summary>
    private const int FailureCodeMaxChars = 64;

    internal const string Description =
        "Use for: the status and outcome of an agreement review the signed-in user started with spaarke_review_agreement. Needs the runId that "
        + "spaarke_review_agreement returned. A review that is still running says so: call this again shortly. A completed review gives the review "
        + "id, the route code to show the user, and the outcome of every one of the user's positions for that practice and side "
        + "(meets, meets_clause_absent, deviates_edited, deviates_refused, deviates_unplaceable). It also reads a redline summary started with "
        + "spaarke_summarize_redline: when completed, a redline section lists each change (clause, matching position topic, rating meets, "
        + "deviates or no_position, one-line summary), the formatting-only changes apart and any reader warning codes. A failed run gives a closed "
        + "code and can be started again, except a redline over 80 substantive changes. Not for: starting a review or a summary (use spaarke_review_agreement or spaarke_summarize_redline); reading the "
        + "document or a position's wording.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [RunIdArgument] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "The runId (a GUID) that spaarke_review_agreement or spaarke_summarize_redline returned.",
            },
        },
        ["required"] = new JsonArray(RunIdArgument),
        ["additionalProperties"] = false,
    });

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            GetAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Get an agreement review",
                Description = Description,
                ReadOnly = true,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
            });

        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (NFR-05; rows = 1 when a review was returned).</summary>
    internal static Task<CallToolResult> GetAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        IContractReviewAi reviews,
        TimeProvider time,
        ILogger<GetAgreementReviewTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, reviews, logger, cancellationToken),
            result => result.IsError == true ? 0 : 1);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        IContractReviewAi reviews,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no read.
        if (!PlanAndLookupToolSupport.HasCaller(http) || string.IsNullOrEmpty(CallerResolution.ResolveObjectId(http!.User)))
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!DocumentToolSupport.TryReadStringArguments(arguments, ToolName, [RunIdArgument], http, out var values, out var argumentError))
        {
            return argumentError!;
        }

        if (!Guid.TryParse(values[0], out var runId) || runId == Guid.Empty)
        {
            return DocumentToolSupport.Failure(
                new McpToolError(DocumentToolSupport.InvalidIdReasonCode, $"'{RunIdArgument}' must be the run's id (a GUID).", StatusCodes.Status400BadRequest), http);
        }

        ContractReviewView? review;
        try
        {
            review = await reviews.ReadAsCallerAsync(http!, runId, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // ADR-015: the exception type only. A fault is "could not answer", never the not-found.
            logger.LogWarning("MCP tool {ToolName}: the read faulted ({ExceptionType}).", ToolName, ex.GetType().Name);
            return DocumentToolSupport.Failure(GetFailed, http);
        }

        // Another caller's review, an unknown id and a run that is not a contract review: the one uniform not-found (no existence oracle).
        return review is null ? DocumentToolSupport.Failure(DocumentToolSupport.NotFound, http) : StatusResult(review);
    }

    /// <summary>The status result for a review (pure): <see cref="McpLongRunning.Status"/> with the slim result and one text line.</summary>
    internal static CallToolResult StatusResult(ContractReviewView review)
    {
        var (state, outcome) = review.State switch
        {
            ContractReviewState.Pending => (McpRunState.Queued, "pending"),
            ContractReviewState.Running => (McpRunState.Running, "running"),
            ContractReviewState.Completed => (McpRunState.Completed, "completed"),
            ContractReviewState.Cancelled => (McpRunState.Failed, "cancelled"),
            _ => (McpRunState.Failed, "failed"),
        };

        var failureCode = outcome == "failed" ? Short(review.FailureCode) : null;
        var isRedline = review.Function == ContractReviewFunction.RedlineSummary;
        var positions = review.State == ContractReviewState.Completed
            ? review.Outcomes.Select(o => new PositionResult(o.TopicId, o.Outcome)).ToList()
            : [];

        // The redline section is built only for a Completed redline run: every other state, and every positions review, leaves it (and the function marker) out.
        var redline = isRedline && review.State == ContractReviewState.Completed && review.Redline is { } stored ? RedlineOf(stored) : null;
        // The key-term table (task 022 part B) is built the same way: only for a Completed key-term run, and the store hands it only to the starter.
        var isKeyTerms = review.Function == ContractReviewFunction.KeyTerms;
        var keyTerms = isKeyTerms && review.State == ContractReviewState.Completed && review.KeyTerms is { } table ? KeyTermsOf(table) : null;
        var identity = $"{review.ReviewId} {review.RouteCodeDisplay}";
        var noun = isRedline ? "redline summary" : isKeyTerms ? "key-term table" : "agreement review";
        var sentence = outcome switch
        {
            "pending" => $"The {noun} {identity} is queued.",
            "running" => $"The {noun} {identity} is still running.",
            "completed" when isRedline => redline is null
                ? $"The {noun} {identity} completed, but no summary is available; start it again."
                : $"The {noun} {identity} completed: {RedlineCountsSentence(redline)}",
            "completed" when isKeyTerms => keyTerms is null
                ? $"The {noun} {identity} completed, but no table is available; start it again."
                : $"The {noun} {identity} completed: {KeyTermsSentence(keyTerms)}",
            "completed" => $"The {noun} {identity} completed: {CountsSentence(positions)}",
            "cancelled" => $"The {noun} {identity} was stopped before it finished; start it again if it is still needed.",
            // K1: a refusal that starting again cannot change says what it is, never "start it again".
            "failed" when isRedline && string.Equals(failureCode, AgreementRedlineLimits.TooManyChangesFailureCode, StringComparison.Ordinal) =>
                $"The {noun} {identity} was not made: the redline has more than {AgreementRedlineLimits.MaxSubstantiveChanges} substantive changes and the tool summarises at most {AgreementRedlineLimits.MaxSubstantiveChanges}, so it cannot be summarised as it is.",
            _ => $"The {noun} {identity} failed" + (failureCode is null ? "." : $" ({failureCode}); start it again if it is still needed."),
        };

        var body = new ReviewResult(
            review.ReviewId, review.RouteCode, review.RouteCodeDisplay, review.ContractType, review.Side, outcome, failureCode, positions.Count, positions,
            isRedline ? RedlineFunction : isKeyTerms ? KeyTermsFunction : null, redline, keyTerms);
        var line = McpText.SingleLine(sentence + (state is McpRunState.Queued or McpRunState.Running ? $" Call {ToolName} again shortly." : string.Empty));
        return McpLongRunning.Status(review.RunId.ToString("D"), state, progress: null, body, line);
    }

    /// <summary>The value of <c>function</c> on a redline summary's result (a positions review's result has no such member).</summary>
    internal const string RedlineFunction = "redline-summary";

    /// <summary>The value of <c>function</c> on a key-term table's result (task 022 part B).</summary>
    internal const string KeyTermsFunction = "key-terms";

    /// <summary>What a cell with nothing to show is shown as: a not-stated cell is a finding, never a blank.</summary>
    internal const string NotStatedText = "not stated";

    internal const string NoValueText = "no value";

    /// <summary>
    /// The most bytes (as the wire writes them: member names, punctuation and text) the cells and the omitted list of one status carry together. Cells past it are counted in
    /// <c>omittedCells</c> and listed by id in <c>omitted</c>, never cut mid-cell. Keeps the result well under the MCP bound.
    /// </summary>
    internal const int KeyTermsWireBudget = 40_000;

    /// <summary>The most omitted (agreement, column) pairs listed by id; the rest are only counted. Its bytes (<see cref="OmittedListReserve"/>) are held back from the cells' share of the budget.</summary>
    internal const int MaxOmittedListed = 50;

    /// <summary>The bytes held back for the omitted list: a pair is a document id (36), a column id (80 at the most) and punctuation, well under 200.</summary>
    private const int OmittedListReserve = MaxOmittedListed * 200;

    /// <summary>
    /// The model-visible key-term section of a stored table (pure): per agreement one structured entry per column, in the table's order (<c>columnId, label, value, state, rating?,
    /// quoteCheck</c> and, when there is one, <c>quote, quoteUntrusted?, clause, note</c> as separate members; nothing is joined into text, so a value can never pass for a state). A
    /// not-stated cell's value is <see cref="NotStatedText"/>. A quote that was not verified (<c>quoteCheck</c> other than <c>verified</c>) has <c>quoteUntrusted: true</c>: it is model text the
    /// facade could not find in the agreement. The counts (cells needing review, unverified quotes) are taken from ALL stored cells before the budget applies, so omitted cells are counted.
    /// Closed codes pass through, every other value is bounded again here. ADR-015: the text is the cells' own, bounded; nothing here is logged.
    /// </summary>
    internal static KeyTermsResult KeyTermsOf(ContractKeyTermsView stored)
    {
        var labels = stored.Columns.ToDictionary(c => c.ColumnId, c => Short(c.Label, AgreementKeyTermsLimits.MaxLabelChars) ?? c.ColumnId, StringComparer.Ordinal);
        var needsReview = stored.Cells.Count(c => string.Equals(c.Cell.State, AgreementKeyTermStates.NeedsReview, StringComparison.Ordinal));
        var unverified = stored.Cells.Count(c => !string.IsNullOrWhiteSpace(c.Cell.Quote)
            && !string.Equals(c.Cell.QuoteCheck, AgreementKeyTermQuoteChecks.Verified, StringComparison.Ordinal));

        var budget = KeyTermsWireBudget - OmittedListReserve;
        var omitted = new List<KeyTermOmittedResult>();
        var omittedCount = 0;
        var agreements = new List<(Guid Id, List<KeyTermCellResult> Cells)>();
        foreach (var group in stored.Cells.GroupBy(c => c.DocumentId))
        {
            var cells = new List<KeyTermCellResult>();
            foreach (var entry in group)
            {
                var cell = entry.Cell;
                var state = AgreementKeyTermStates.IsKnown(cell.State) ? cell.State : "other";
                var rating = cell.Rating is null ? null : AgreementKeyTermRatings.IsKnown(cell.Rating) ? cell.Rating : "other";
                var check = cell.QuoteCheck is AgreementKeyTermQuoteChecks.Verified or AgreementKeyTermQuoteChecks.NotFound or AgreementKeyTermQuoteChecks.Unchecked ? cell.QuoteCheck : "other";
                var quote = KeyTermText(cell.Quote, AgreementKeyTermsLimits.MaxQuoteChars, 480);
                var untrusted = quote is not null && !string.Equals(check, AgreementKeyTermQuoteChecks.Verified, StringComparison.Ordinal);
                var value = KeyTermText(cell.Value, AgreementKeyTermsLimits.MaxValueChars, 400)
                    ?? (string.Equals(state, AgreementKeyTermStates.NotStated, StringComparison.Ordinal) ? NotStatedText : NoValueText);
                var columnId = Short(cell.ColumnId, AgreementKeyTermsLimits.MaxLabelChars) ?? string.Empty;
                var label = labels.TryGetValue(cell.ColumnId, out var known) ? known : columnId;
                var result = new KeyTermCellResult(
                    columnId, label, value, state, rating, check, quote, untrusted ? true : null,
                    KeyTermText(cell.Clause, AgreementKeyTermsLimits.MaxClauseChars, 80), KeyTermText(cell.Note, AgreementKeyTermsLimits.MaxNoteChars, 320));

                // The cost is what the wire writes for the entry (member names, quotes, commas and the text), plus its separator.
                var cost = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions)) + 1;
                if (cost > budget)
                {
                    omittedCount++;
                    if (omitted.Count < MaxOmittedListed)
                    {
                        omitted.Add(new KeyTermOmittedResult(entry.DocumentId.ToString("D"), columnId));
                    }

                    continue;
                }

                budget -= cost;
                cells.Add(result);
            }

            agreements.Add((group.Key, cells));
        }

        return new KeyTermsResult(
            agreements.Count, stored.Columns.Count, stored.Cells.Count, needsReview, unverified, omittedCount, omitted,
            Short(stored.ActionVersion, AgreementKeyTermsLimits.MaxLabelChars),
            agreements.Select(a => new KeyTermAgreementResult(a.Id.ToString("D"), a.Cells)).ToList());
    }

    /// <summary>One line of counts of a key-term table (taken from the whole table, omitted cells included): the agreements and columns, the cells that need a look and the quotes that were not verified.</summary>
    internal static string KeyTermsSentence(KeyTermsResult table)
    {
        var line = $"{table.AgreementCount} agreements x {table.ColumnCount} columns ({table.CellCount} cells).";
        if (table.NeedsReviewCount > 0)
        {
            line += $" {table.NeedsReviewCount} cells need review.";
        }

        if (table.UnverifiedQuoteCount > 0)
        {
            line += $" {table.UnverifiedQuoteCount} quotes were not verified against the agreement and are untrusted text.";
        }

        return table.OmittedCells > 0 ? $"{line} {table.OmittedCells} cells are left out to keep the answer within its size bound." : line;
    }

    private static string? KeyTermText(string? value, int maxChars, int maxBytes) =>
        string.IsNullOrWhiteSpace(value) ? null : AgreementRedlineLimits.CutToJsonBytes(McpText.SingleLine(value).Trim(), maxChars, maxBytes);

    /// <summary>The model-visible redline section of a stored summary (pure): the closed rating codes pass through, every other value is bounded again here.</summary>
    internal static RedlineResult RedlineOf(ContractRedlineView stored) =>
        new(
            stored.Items.Count,
            stored.FormatOnlyCount,
            stored.Items
                .Select(i => new RedlineChangeResult(
                    Short(i.ChangeId, AgreementRedlineLimits.MaxChangeIdChars) ?? string.Empty,
                    Short(i.Clause, AgreementRedlineLimits.MaxClauseChars),
                    Short(i.Topic, AgreementRedlineLimits.MaxTopicChars),
                    AgreementRedlineRatings.All.Contains(i.Rating, StringComparer.Ordinal) ? i.Rating : "other",
                    ShortSummary(i.Summary)))
                .ToList(),
            stored.FormatOnly
                .Take(AgreementRedlineLimits.MaxFormatOnlyListed)
                .Select(f => new RedlineFormatOnlyResult(Short(f.ChangeId, AgreementRedlineLimits.MaxChangeIdChars) ?? string.Empty, Short(f.Clause, AgreementRedlineLimits.MaxClauseChars)))
                .ToList(),
            // Closed codes only: a code outside the set is shown as "other", never as the stored text.
            AgreementRedlineWarnings.Distinct(stored.Warnings));

    /// <summary>One line of counts of a redline summary by rating, in the closed order, and the format-only changes apart.</summary>
    internal static string RedlineCountsSentence(RedlineResult redline)
    {
        var parts = AgreementRedlineRatings.All
            .Select(rating => (Rating: rating, Count: redline.Changes.Count(c => string.Equals(c.Rating, rating, StringComparison.Ordinal))))
            .Where(x => x.Count > 0)
            .Select(x => $"{x.Count} {x.Rating}")
            .ToList();
        var other = redline.Changes.Count(c => !AgreementRedlineRatings.All.Contains(c.Rating, StringComparer.Ordinal));
        if (other > 0)
        {
            parts.Add($"{other} other");
        }

        var changes = redline.Changes.Count == 0
            ? "no substantive changes"
            : $"{redline.Changes.Count} changes ({string.Join(", ", parts)})";
        var line = redline.FormatOnlyCount > 0 ? $"{changes}; {redline.FormatOnlyCount} formatting-only changes are listed apart." : $"{changes}.";
        return redline.Warnings.Count > 0 ? $"{line} The reader warned of: {string.Join(", ", redline.Warnings)}; part of the markup may not be in the changes." : line;
    }

    /// <summary>One line of counts by outcome code, in the closed order; a code outside the set is counted as <c>other</c> (a result never carries free text).</summary>
    internal static string CountsSentence(IReadOnlyList<PositionResult> positions)
    {
        if (positions.Count == 0)
        {
            return "no positions.";
        }

        string[] order =
        [
            AgreementPositionOutcomeCodes.Meets,
            AgreementPositionOutcomeCodes.MeetsClauseAbsent,
            AgreementPositionOutcomeCodes.DeviatesEdited,
            AgreementPositionOutcomeCodes.DeviatesRefused,
            AgreementPositionOutcomeCodes.DeviatesUnplaceable,
        ];
        var parts = order
            .Select(code => (Code: code, Count: positions.Count(p => string.Equals(p.Outcome, code, StringComparison.Ordinal))))
            .Where(x => x.Count > 0)
            .Select(x => $"{x.Count} {x.Code}")
            .ToList();
        var other = positions.Count(p => !order.Contains(p.Outcome, StringComparer.Ordinal));
        if (other > 0)
        {
            parts.Add($"{other} other");
        }

        return $"{positions.Count} positions ({string.Join(", ", parts)}).";
    }

    /// <summary>A stored summary line bounded again for the wire: within <see cref="AgreementRedlineLimits.MaxSummaryChars"/> characters and <see cref="AgreementRedlineLimits.MaxSummaryJsonBytes"/> bytes as written.</summary>
    private static string ShortSummary(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : AgreementRedlineLimits.CutToJsonBytes(McpText.SingleLine(value).Trim(), AgreementRedlineLimits.MaxSummaryChars, AgreementRedlineLimits.MaxSummaryJsonBytes);

    private static string? Short(string? value, int max = FailureCodeMaxChars)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var line = McpText.SingleLine(value).Trim();
        return line.Length > max ? line[..max] : line;
    }

    /// <summary>One position's outcome: its topic id and a closed outcome code.</summary>
    internal sealed record PositionResult(string TopicId, string Outcome);

    /// <summary>The <c>result</c> of a status: what the model may see (ADR-015: ids, codes and counts).</summary>
    internal sealed record ReviewResult(
        string ReviewId,
        string RouteCode,
        string RouteCodeDisplay,
        string ContractType,
        string Side,
        string Outcome,
        string? FailureCode,
        int PositionCount,
        IReadOnlyList<PositionResult> Positions,
        string? Function = null,
        RedlineResult? Redline = null,
        KeyTermsResult? KeyTerms = null);

    /// <summary>
    /// The key-term section of a Completed key-term run: the counts of the WHOLE table (cells needing review, quotes not verified, cells left out), the omitted (agreement, column) pairs
    /// by id (the first <see cref="MaxOmittedListed"/>) and, per agreement, its cells.
    /// </summary>
    internal sealed record KeyTermsResult(
        int AgreementCount, int ColumnCount, int CellCount, int NeedsReviewCount, int UnverifiedQuoteCount, int OmittedCells,
        IReadOnlyList<KeyTermOmittedResult> Omitted, string? ActionVersion, IReadOnlyList<KeyTermAgreementResult> Agreements);

    /// <summary>One agreement of a key-term table: its document id and its cells, one entry per column.</summary>
    internal sealed record KeyTermAgreementResult(string DocumentId, IReadOnlyList<KeyTermCellResult> Cells);

    /// <summary>A cell left out to keep the answer within its size bound: its agreement and column ids.</summary>
    internal sealed record KeyTermOmittedResult(string DocumentId, string ColumnId);

    /// <summary>
    /// One cell, every member apart: the column, its label, the value (<c>not stated</c> for a not-stated cell), the state, the rating (omitted when the column has no topic) and the
    /// quote check; then the quote, clause and note when there is one. <c>QuoteUntrusted</c> is true (and otherwise omitted) when the quote was not verified.
    /// </summary>
    internal sealed record KeyTermCellResult(
        string ColumnId, string Label, string Value, string State, string? Rating, string QuoteCheck, string? Quote, bool? QuoteUntrusted, string? Clause, string? Note);

    /// <summary>The redline section of a Completed redline summary: the counts, one entry per substantive change, the format-only changes apart and the reader's warning codes.</summary>
    internal sealed record RedlineResult(
        int ChangeCount, int FormatOnlyCount, IReadOnlyList<RedlineChangeResult> Changes, IReadOnlyList<RedlineFormatOnlyResult> FormatOnly, IReadOnlyList<string> Warnings);

    /// <summary>One summarised change: its id, clause and position topic (both omitted when there is none), a closed rating and one short line.</summary>
    internal sealed record RedlineChangeResult(string ChangeId, string? Clause, string? Topic, string Rating, string Summary);

    /// <summary>A format-only change: its id and clause. Never a text.</summary>
    internal sealed record RedlineFormatOnlyResult(string ChangeId, string? Clause);
}
