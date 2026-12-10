using System.Globalization;
using System.Text.Json;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

// specialist-legal-agents-contracts-r2 task 023 part A (FR-20, FR-03; ADR-013, ADR-015, ADR-039). A partial of AgreementAi, as AgreementAi.KeyTerms.cs is;
// COMPONENT JUSTIFICATION (CLAUDE.md section 11). Existing: AgreementAi's resolve-and-run helpers, AgreementOutputRefusal, AgreementQuoteCheck (the quote rule, one owner),
// AgreementOutputBudget (the one script classifier, moved out of the key-term limits), the key-term assembler's strict-reading helpers. Extension: a method of the same facade;
// a second facade would repeat the resolve-and-run helper a fourth time. Cost of doing nothing: an agreement's obligations and deadlines have no model call that returns only
// candidates whose quote is known to be in the text, so the future event workflow would have to re-implement the quote check and the closed vocabulary.
// OUT OF SCOPE here, by owner decision (2026-12-10): any tool, storage, run, job, gate or call to EventsCapability. This method proposes; it creates nothing.

public sealed partial class AgreementAi
{
    /// <inheritdoc />
    public async Task<AgreementObligationsResult> ExtractObligationsAsync(
        AgreementObligationsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        const string consumerType = ConsumerTypes.AgreementObligations;

        // Every refusal is before any Action is resolved: an over-limit or empty text, a bad party hint, an undefined tier. Nothing is cut to fit.
        AgreementObligationsAssembler.ValidateRequest(request);
        var maxProposals = AgreementObligationsLimits.MaxProposalsPerRunFor(request.AgreementText);

        // FR-03: the caller's tier, on this run, every time. The Action row's tier is never used for an obligation extraction.
        var action = await ResolveAsync(consumerType, request.SubjectId, cancellationToken).ConfigureAwait(false);
        action = action with { ModelTier = request.ModelTier };

        var input = ToElement(new
        {
            agreement_text = request.AgreementText,
            party_hint = request.PartyHint?.Trim(),
            max_proposals = maxProposals,
        });

        var output = await RunAsync(action, consumerType, input, request.TenantId, request.SubjectId, cancellationToken).ConfigureAwait(false);

        AgreementObligationsResult result;
        try
        {
            result = AgreementObligationsAssembler.Assemble(output, request.AgreementText, maxProposals);
        }
        catch (AgreementOutputRefusal ex)
        {
            throw Fail(ex.ReasonCode, consumerType, request.SubjectId, innerException: null,
                $"The obligation extraction for consumer type '{consumerType}' was refused at '{ex.Path}'.", ex.Path);
        }

        // ADR-015: counts, kinds and confidences only. Never a subject, a description, a party, a date, a rule, a quote, a clause, a reason, the party hint or the agreement text.
        var kinds = result.Proposals.GroupBy(p => p.Kind).ToDictionary(g => g.Key, g => g.Count());
        var confidences = result.Proposals.GroupBy(p => p.Confidence).ToDictionary(g => g.Key, g => g.Count());
        _logger.LogInformation(
            "Agreement obligations extracted: subjectId={SubjectId} modelTier={ModelTier} proposals={ProposalCount} dropped={DroppedCount} unsupportedDates={UnsupportedDateCount} duplicates={DuplicateCount} obligation={Obligation} deadline={Deadline} " +
            "notice={Notice} renewal={Renewal} payment={Payment} high={High} medium={Medium} low={Low}",
            request.SubjectId, request.ModelTier, result.Proposals.Count, result.DroppedCount, result.UnsupportedDateCount, result.DuplicateCount,
            kinds.GetValueOrDefault(AgreementObligationKinds.Obligation), kinds.GetValueOrDefault(AgreementObligationKinds.Deadline),
            kinds.GetValueOrDefault(AgreementObligationKinds.Notice), kinds.GetValueOrDefault(AgreementObligationKinds.Renewal),
            kinds.GetValueOrDefault(AgreementObligationKinds.Payment),
            confidences.GetValueOrDefault(AgreementObligationConfidences.High), confidences.GetValueOrDefault(AgreementObligationConfidences.Medium),
            confidences.GetValueOrDefault(AgreementObligationConfidences.Low));
        return result;
    }
}

/// <summary>
/// Checks an obligation request and the <c>agreement-obligations</c> Action's answer strictly, then verifies each proposal against the agreement text (task 023 part A, FR-20).
/// The answer is accepted only whole: a closed member set, every kind and confidence one of the closed sets, every member within its bound, a subject and a quote on every
/// proposal, a due date that is a real calendar date, a due date or a due rule on every time-bound kind, and no more proposals than <see cref="AgreementObligationsLimits.MaxProposalsPerRunFor"/>.
/// Any violation is an <see cref="AgreementOutputRefusal"/> (<see cref="AgreementAiException.OutputInvalid"/>) naming the JSON path only (ADR-015: never the text).
/// </summary>
/// <remarks>
/// <para>
/// <b>Verification, after the answer is valid.</b> The quote of every proposal is checked with <see cref="AgreementQuoteCheck"/> against the agreement text, normalised once. A
/// proposal whose quote is not <c>verified</c> is DROPPED and counted (FR-20): unlike a key-term cell, a proposal has no "not stated" form to fall back to, and a deadline the text
/// does not support must never reach a person as one. The clause is kept only when its label occurs in the normalised agreement text (the same known limit as key terms).
/// </para>
/// <para>
/// <b>Dates.</b> A due date is only ever what the agreement states. It must parse as a real calendar date in exactly <c>yyyy-MM-dd</c>; a relative rule goes in the due rule.
/// The facade does not check the date against the quote (a date may be written in many forms); the quote is what the reader checks.
/// </para>
/// </remarks>
internal static class AgreementObligationsAssembler
{
    private static readonly string[] ProposalMembers = ["kind", "subject", "description", "party", "due_date", "due_rule", "quote", "clause", "reason", "confidence"];

    /// <summary>Caller bugs: ArgumentException, never the text.</summary>
    public static void ValidateRequest(AgreementObligationsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request.AgreementText);

        if (!Enum.IsDefined(request.ModelTier))
        {
            throw new ArgumentException("The model tier is not a defined tier.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.AgreementText) || !AgreementKeyTermsAssembler.IsWellFormedUtf16(request.AgreementText))
        {
            throw new ArgumentException("The agreement text is empty or not well formed.", nameof(request));
        }

        if (request.AgreementText.Length > AgreementObligationsLimits.MaxAgreementTextChars)
        {
            throw new ArgumentException($"The agreement text is over {AgreementObligationsLimits.MaxAgreementTextChars} characters; it is refused, never cut.", nameof(request));
        }

        if (request.PartyHint is not null && !IsLine(request.PartyHint.Trim(), AgreementObligationsLimits.MaxPartyHintChars))
        {
            throw new ArgumentException($"The party hint is blank, not one plain line, or over {AgreementObligationsLimits.MaxPartyHintChars} characters.", nameof(request));
        }

        var total = (long)request.AgreementText.Length + (request.PartyHint?.Trim().Length ?? 0);
        if (total > AgreementObligationsLimits.MaxTotalInputChars)
        {
            throw new ArgumentException($"The agreement text and the party hint together are over {AgreementObligationsLimits.MaxTotalInputChars} characters; the request is refused, never cut.", nameof(request));
        }
    }

    public static AgreementObligationsResult Assemble(JsonElement output, string agreementText, int maxProposals)
    {
        if (output.ValueKind != JsonValueKind.Object)
        {
            throw Refuse("$");
        }

        var topLevel = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in output.EnumerateObject())
        {
            // A repeated member would let one of the two answers be read and the other ignored: refused.
            if (!string.Equals(member.Name, "proposals", StringComparison.Ordinal) || !topLevel.Add(member.Name))
            {
                throw Refuse($"$.{AgreementKeyTermsAssembler.SafeName(member.Name)}");
            }
        }

        if (!output.TryGetProperty("proposals", out var proposals) || proposals.ValueKind != JsonValueKind.Array)
        {
            throw Refuse("$.proposals");
        }

        // The ceiling the Action was told: more is refused whole, since an answer that long was written without regard to its ceiling.
        if (proposals.GetArrayLength() > maxProposals)
        {
            throw Refuse("$.proposals");
        }

        var valid = new List<AgreementObligationProposal>();
        var index = 0;
        foreach (var item in proposals.EnumerateArray())
        {
            valid.Add(ReadProposal(item, $"$.proposals[{index++}]"));
        }

        var normalizedText = AgreementQuoteCheck.Normalize(agreementText);
        var kept = new List<AgreementObligationProposal>();
        var seen = new HashSet<(string Kind, string Quote)>();
        var dropped = 0;
        var unsupportedDates = 0;
        var duplicates = 0;
        foreach (var proposal in valid)
        {
            // The quote must be in the text, long enough to mean something and a whole passage (no ellipsis): otherwise the candidate is dropped.
            var check = AgreementQuoteCheck.Check(proposal.Quote, normalizedText);
            var normalizedQuote = AgreementQuoteCheck.Normalize(proposal.Quote);
            if (!string.Equals(check, AgreementQuoteCheck.Verified, StringComparison.Ordinal)
                || normalizedQuote.Length < MinQuoteChars
                || normalizedQuote.Contains("...", StringComparison.Ordinal) || proposal.Quote.Contains('…'))
            {
                dropped++;
                continue;
            }

            // A date the quote does not support (its year is not in the quote) is cleared: the model may have worked it out. A time-bound kind left with no
            // date and no rule says nothing about when and is dropped.
            var dueDate = proposal.DueDate;
            if (dueDate.Length > 0 && !normalizedQuote.Contains(dueDate[..4], StringComparison.Ordinal))
            {
                dueDate = string.Empty;
                unsupportedDates++;
                if (AgreementObligationKinds.IsTimeBound(proposal.Kind) && proposal.DueRule.Length == 0)
                {
                    dropped++;
                    continue;
                }
            }

            // The same obligation quoted twice (kind and quote) is one proposal: the first is kept.
            if (!seen.Add((proposal.Kind, normalizedQuote)))
            {
                duplicates++;
                continue;
            }

            kept.Add(proposal with { DueDate = dueDate, Clause = VerifiedClause(proposal.Clause, normalizedText) });
        }

        return new AgreementObligationsResult
        {
            Proposals = kept,
            ActionVersion = AgreementObligationsAction.Version,
            DroppedCount = dropped,
            UnsupportedDateCount = unsupportedDates,
            DuplicateCount = duplicates,
        };
    }

    /// <summary>The shortest normalised quote a proposal may rest on: a shorter one ("shall pay") matches almost anywhere and proves nothing.</summary>
    internal const int MinQuoteChars = 20;

    private static AgreementObligationProposal ReadProposal(JsonElement item, string path)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            throw Refuse(path);
        }

        // The closed member set: every member present exactly once, none besides.
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in item.EnumerateObject())
        {
            if (!ProposalMembers.Contains(member.Name, StringComparer.Ordinal) || !present.Add(member.Name))
            {
                throw Refuse($"{path}.{AgreementKeyTermsAssembler.SafeName(member.Name)}");
            }
        }

        if (present.Count != ProposalMembers.Length)
        {
            throw Refuse(path);
        }

        var kind = AgreementKeyTermsAssembler.ReadRequiredString(item, "kind", path);
        if (!AgreementObligationKinds.IsKnown(kind))
        {
            throw Refuse($"{path}.kind");
        }

        var subject = ReadLine(item, "subject", path, AgreementObligationsLimits.MaxSubjectChars, required: true);
        var description = ReadLine(item, "description", path, AgreementObligationsLimits.MaxDescriptionChars, required: false);
        var party = ReadLine(item, "party", path, AgreementObligationsLimits.MaxPartyChars, required: false);
        var dueDate = AgreementKeyTermsAssembler.ReadRequiredString(item, "due_date", path).Trim();
        var dueRule = ReadLine(item, "due_rule", path, AgreementObligationsLimits.MaxDueRuleChars, required: false);

        // A date is a real calendar date in exactly yyyy-MM-dd (2026-02-30 is not one) or empty.
        if (dueDate.Length > 0
            && (dueDate.Length != AgreementObligationsLimits.DueDateChars
                || !DateOnly.TryParseExact(dueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
        {
            throw Refuse($"{path}.due_date");
        }

        // A deadline, notice, renewal or payment with no date and no rule says nothing about when: refused, never guessed.
        if (AgreementObligationKinds.IsTimeBound(kind) && dueDate.Length == 0 && dueRule.Length == 0)
        {
            throw Refuse($"{path}.due_date");
        }

        // The quote may span lines (a provision does); it is bounded and well formed, and never empty.
        var quote = AgreementKeyTermsAssembler.ReadRequiredString(item, "quote", path).Trim();
        if (quote.Length == 0 || quote.Length > AgreementObligationsLimits.MaxQuoteChars || !AgreementKeyTermsAssembler.IsWellFormedUtf16(quote))
        {
            throw Refuse($"{path}.quote");
        }

        var clause = ReadLine(item, "clause", path, AgreementObligationsLimits.MaxClauseChars, required: false);
        var reason = ReadLine(item, "reason", path, AgreementObligationsLimits.MaxReasonChars, required: false);

        var confidence = AgreementKeyTermsAssembler.ReadRequiredString(item, "confidence", path);
        if (!AgreementObligationConfidences.IsKnown(confidence))
        {
            throw Refuse($"{path}.confidence");
        }

        return new AgreementObligationProposal(kind, subject, description, party, dueDate, dueRule, quote, clause, reason, confidence);
    }

    /// <summary>The clause label when it occurs in the normalised agreement text, otherwise empty.</summary>
    private static string VerifiedClause(string clause, string normalizedText)
    {
        if (clause.Length == 0)
        {
            return clause;
        }

        var normalizedClause = AgreementQuoteCheck.Normalize(clause);
        return normalizedClause.Length > 0 && normalizedText.Contains(normalizedClause, StringComparison.Ordinal) ? clause : string.Empty;
    }

    /// <summary>One plain line within its bound; empty is allowed unless <paramref name="required"/>.</summary>
    private static string ReadLine(JsonElement item, string name, string path, int max, bool required)
    {
        var value = AgreementKeyTermsAssembler.ReadRequiredString(item, name, path).Trim();
        if (value.Length == 0 ? required : !IsLine(value, max))
        {
            throw Refuse($"{path}.{name}");
        }

        return value;
    }

    private static bool IsLine(string value, int max) => AgreementRedlineSummaryAssembler.IsCleanLine(value, max);

    private static AgreementOutputRefusal Refuse(string path) => new(AgreementAiException.OutputInvalid, path);
}
