using System.Text.Json;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

// specialist-legal-agents-contracts-r2 task 021 (FR-18, FR-03; ADR-013, ADR-015, ADR-039). A partial of AgreementAi so the position plan's own file is not touched;
// COMPONENT JUSTIFICATION (CLAUDE.md section 11). Existing: AgreementAi's resolve-and-run helpers and ValidatePositionReview (the caller-bug and incompleteness rules of a
// positions review), AgreementOutputRefusal (the one refusal type the assemblers throw). Extension: a method of the same facade, as BuildPositionPlanAsync is; a second
// facade would repeat the resolve-and-run helper a third time. Cost of doing nothing: a redline summary has no model call, so no per-change rating and no checked, closed answer.

public sealed partial class AgreementAi
{
    /// <inheritdoc />
    public async Task<AgreementRedlineSummary> SummarizeRedlineAsync(
        AgreementRedlineSummaryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Changes);
        const string consumerType = ConsumerTypes.AgreementRedlineSummary;

        // The same caller-bug and incompleteness rules as a positions review: no positions, or a position held for another side, is refused before any Action is resolved.
        var side = ValidatePositionReview(
            request.ContractType, request.PartySide, request.ProfileVersion, request.Positions, request.ModelTier, consumerType, request.SubjectId);
        AgreementRedlineSummaryAssembler.ValidateRequest(request);

        if (request.Changes.Count == 0)
        {
            // Nothing to ask the model: an empty summary, never a call with an empty change list.
            _logger.LogInformation("Agreement redline summarised: subjectId={SubjectId} changes=0 modelCalled=false", request.SubjectId);
            return new AgreementRedlineSummary { Items = [] };
        }

        // FR-03: the profile's tier, on this run, every time. The Action row's tier is never used for a redline summary.
        var action = await ResolveAsync(consumerType, request.SubjectId, cancellationToken).ConfigureAwait(false);
        action = action with { ModelTier = request.ModelTier };

        var input = ToElement(new
        {
            contract_type = request.ContractType.Trim(),
            side,
            positions = request.Positions.Select(p => new { topic = p.TopicId, position = p.Text }),
            changes = request.Changes.Select(c => new
            {
                change_id = c.ChangeId,
                kind = c.Kind,
                clause = c.Clause,
                to_clause = c.ToClause,
                old_text = c.OldText,
                new_text = c.NewText,
                context = c.Context,
            }),
        });

        var output = await RunAsync(action, consumerType, input, request.TenantId, request.SubjectId, cancellationToken).ConfigureAwait(false);

        AgreementRedlineSummary result;
        try
        {
            result = AgreementRedlineSummaryAssembler.Assemble(output, request);
        }
        catch (AgreementOutputRefusal ex)
        {
            throw Fail(ex.ReasonCode, consumerType, request.SubjectId, innerException: null,
                $"The redline summary for consumer type '{consumerType}' was refused at '{ex.Path}'.", ex.Path);
        }

        var ratings = result.Items.GroupBy(i => i.Rating).ToDictionary(g => g.Key, g => g.Count());
        _logger.LogInformation(
            "Agreement redline summarised: subjectId={SubjectId} contractType={ContractType} side={Side} modelTier={ModelTier} positions={PositionCount} changes={ChangeCount} " +
            "meets={Meets} deviates={Deviates} noPosition={NoPosition}",
            request.SubjectId, request.ContractType.Trim(), side, request.ModelTier, request.Positions.Count, result.Items.Count,
            ratings.GetValueOrDefault(AgreementRedlineRatings.Meets), ratings.GetValueOrDefault(AgreementRedlineRatings.Deviates),
            ratings.GetValueOrDefault(AgreementRedlineRatings.NoPosition));
        return result;
    }
}

/// <summary>
/// Checks a redline summary's request and the <c>agreement-redline-summary</c> Action's answer strictly (task 021, FR-18). The answer is accepted only whole: every change
/// answered exactly once, every topic one of the request's positions or null, every rating one of <see cref="AgreementRedlineRatings"/>, a topic present exactly when the rating
/// names a position, every summary one clean line within <see cref="AgreementRedlineLimits.MaxSummaryChars"/>, and nothing else in the answer. Any violation is an
/// <see cref="AgreementOutputRefusal"/> (<see cref="AgreementAiException.OutputInvalid"/>) naming the JSON path only (ADR-015: never the text). The clause of each item is the
/// request change's own, copied here: the model is not asked for it and cannot change it.
/// </summary>
internal static class AgreementRedlineSummaryAssembler
{
    private static readonly string[] ItemMembers = ["change_id", "topic", "rating", "summary"];

    /// <summary>Caller bugs: a change the facade cannot send. ArgumentException, never the text.</summary>
    public static void ValidateRequest(AgreementRedlineSummaryRequest request)
    {
        if (request.Changes.Count > AgreementRedlineLimits.SummaryBatchSize)
        {
            // One call of the Action answers at most one batch: a longer list could be cut at the output ceiling, and the caller batches (task 021 review F4).
            throw new ArgumentException("A redline summary request takes at most one batch of changes.", nameof(request));
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in request.Changes)
        {
            if (change is null || !IsChangeId(change.ChangeId) || !ids.Add(change.ChangeId))
            {
                throw new ArgumentException("A change has no well-formed id, or two changes share an id.", nameof(request));
            }

            if (!AgreementRedlineKinds.IsKnown(change.Kind) || (change.OldText is null && change.NewText is null))
            {
                throw new ArgumentException("A change has an unknown kind, or neither removed nor added text.", nameof(request));
            }

            if (!IsLabel(change.Clause, AgreementRedlineLimits.MaxClauseChars) || !IsLabel(change.ToClause, AgreementRedlineLimits.MaxClauseChars)
                || !IsBoundedText(change.OldText, AgreementRedlineLimits.MaxChangeTextChars)
                || !IsBoundedText(change.NewText, AgreementRedlineLimits.MaxChangeTextChars)
                || !IsBoundedText(change.Context, AgreementRedlineLimits.MaxContextChars))
            {
                throw new ArgumentException("A change carries a clause or a text over its bound.", nameof(request));
            }
        }
    }

    public static AgreementRedlineSummary Assemble(JsonElement output, AgreementRedlineSummaryRequest request)
    {
        if (output.ValueKind != JsonValueKind.Object)
        {
            throw Refuse("$");
        }

        foreach (var member in output.EnumerateObject())
        {
            if (!string.Equals(member.Name, "changes", StringComparison.Ordinal))
            {
                throw Refuse($"$.{SafeName(member.Name)}");
            }
        }

        if (!output.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array)
        {
            throw Refuse("$.changes");
        }

        var byId = request.Changes.ToDictionary(c => c.ChangeId, StringComparer.Ordinal);
        var topics = request.Positions.Select(p => p.TopicId).ToHashSet(StringComparer.Ordinal);
        var answered = new Dictionary<string, AgreementRedlineItem>(StringComparer.Ordinal);
        var index = 0;
        foreach (var item in changes.EnumerateArray())
        {
            var path = $"$.changes[{index++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw Refuse(path);
            }

            // The closed member set: every member present exactly once, none besides (a repeated member name is not an answer).
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in item.EnumerateObject())
            {
                if (!ItemMembers.Contains(member.Name, StringComparer.Ordinal) || !present.Add(member.Name))
                {
                    throw Refuse($"{path}.{SafeName(member.Name)}");
                }
            }

            if (present.Count != ItemMembers.Length)
            {
                throw Refuse(path);
            }

            var id = ReadRequiredString(item, "change_id", path);
            if (!byId.TryGetValue(id, out var change) || answered.ContainsKey(id))
            {
                // An id the Input did not carry (invented), or a change answered twice.
                throw Refuse($"{path}.change_id");
            }

            string? topic = null;
            var topicElement = item.GetProperty("topic");
            if (topicElement.ValueKind == JsonValueKind.String)
            {
                topic = ReadString(topicElement, $"{path}.topic");
                if (topic.Length == 0 || topic.Length > AgreementRedlineLimits.MaxTopicChars || !topics.Contains(topic))
                {
                    // A topic that is not one of the supplied positions (the model's own, or another caller's).
                    throw Refuse($"{path}.topic");
                }
            }
            else if (topicElement.ValueKind != JsonValueKind.Null)
            {
                throw Refuse($"{path}.topic");
            }

            var rating = ReadRequiredString(item, "rating", path);
            if (!AgreementRedlineRatings.IsKnown(rating))
            {
                throw Refuse($"{path}.rating");
            }

            // A change under a position names it; a change no position covers names none. Anything else is a muddled answer, refused whole.
            if ((topic is null) != string.Equals(rating, AgreementRedlineRatings.NoPosition, StringComparison.Ordinal))
            {
                throw Refuse($"{path}.rating");
            }

            var summary = ReadRequiredString(item, "summary", path).Trim();
            if (!IsCleanLine(summary, AgreementRedlineLimits.MaxSummaryChars) || AgreementRedlineLimits.JsonBytesOf(summary) > AgreementRedlineLimits.MaxSummaryJsonBytes)
            {
                throw Refuse($"{path}.summary");
            }

            answered[id] = new AgreementRedlineItem(id, change.Clause, topic, rating, summary);
        }

        // Exactly one answer per change: no change left out (a count short of the request), none invented or doubled (refused above).
        if (answered.Count != request.Changes.Count)
        {
            throw Refuse("$.changes");
        }

        return new AgreementRedlineSummary { Items = request.Changes.Select(c => answered[c.ChangeId]).ToList() };
    }

    /// <summary>The reader's id shape (<c>c1</c>, <c>c20</c>), bounded: <c>c</c> then a non-zero digit then up to <c>MaxChangeIdChars - 2</c> more digits.</summary>
    internal static bool IsChangeId(string? id)
    {
        if (id is null || id.Length < 2 || id.Length > AgreementRedlineLimits.MaxChangeIdChars || id[0] != 'c' || id[1] is < '1' or > '9')
        {
            return false;
        }

        for (var i = 2; i < id.Length; i++)
        {
            if (id[i] is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A clause label: absent, or one short line with no control character.</summary>
    private static bool IsLabel(string? value, int max) => value is null || (value.Length is > 0 && value.Length <= max && IsCleanLine(value, max));

    /// <summary>A text sent to the model: absent, or within its bound and with no lone surrogate.</summary>
    private static bool IsBoundedText(string? value, int max) => value is null || (value.Length <= max && IsWellFormedUtf16(value));

    /// <summary>One plain line: not empty, within the bound, no control character, no line or paragraph separator, no lone surrogate.</summary>
    internal static bool IsCleanLine(string value, int max)
    {
        if (value.Length == 0 || value.Length > max || !IsWellFormedUtf16(value))
        {
            return false;
        }

        foreach (var c in value)
        {
            if (char.IsControl(c) || c is '\u2028' or '\u2029')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsWellFormedUtf16(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string ReadRequiredString(JsonElement item, string name, string path)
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
    private static string SafeName(string name) =>
        name.Length is > 0 and <= 30 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? name : "member";

    private static AgreementOutputRefusal Refuse(string path) => new(AgreementAiException.OutputInvalid, path);
}
