using System.Globalization;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Extraction;

namespace Sprk.Bff.Api.Services.Rules.Intake.Interpreter;

/// <summary>What the model answered, parsed and not yet trusted.</summary>
/// <param name="ActionTypeCode">The returned code. It may be invented: compare it with the candidates before any other use.</param>
/// <param name="ActionTypeQuote">The passage that shows the event, as returned.</param>
/// <param name="Fields">The base date, number and facts.</param>
internal sealed record DocketInterpretationProposal(string ActionTypeCode, string? ActionTypeQuote, DocketExtractionProposal Fields);

/// <summary>The codes of the checks (ADR-015: codes, never text).</summary>
internal static class PostCheckCodes
{
    /// <summary>The code is not one of the catalog Action types offered.</summary>
    internal const string CodeNotInCatalog = "rules.interpreter.check.code_not_in_catalog";

    /// <summary>A returned value, or the Action type itself, has no quote.</summary>
    internal const string QuoteMissing = "rules.interpreter.check.quote_missing";

    /// <summary>A quote is not verbatim in the source.</summary>
    internal const string QuoteNotInSource = "rules.interpreter.check.quote_not_in_source";

    /// <summary>A quote is in more than one part, so it does not say where the evidence is. Exempt: the asset number (a repeat states the same value), and
    /// an Action type passage repeated only in the subject of the email whose attachment also holds the base date.</summary>
    internal const string QuoteInSeveralParts = "rules.interpreter.check.quote_several_parts";

    /// <summary>The base date, the number or a required fact is missing.</summary>
    internal const string RequiredMissing = "rules.interpreter.check.required_missing";

    /// <summary>A value does not have its type's format, does not restate its quote, is not declared, or was returned twice.</summary>
    internal const string ValueInvalid = "rules.interpreter.check.value_invalid";

    /// <summary>A date is outside its plausible range (a base date after receipt or too old, a date fact decades away).</summary>
    internal const string DateImplausible = "rules.interpreter.check.date_implausible";

    /// <summary>The number is not one of the matched right's numbers of that kind.</summary>
    internal const string NumberNotOfRight = "rules.interpreter.check.number_not_of_right";

    /// <summary>The right's projected plan (task 114) is empty: nothing can say what is expected of it.</summary>
    internal const string ProjectedPlanEmpty = "rules.interpreter.check.projected_plan_empty";

    /// <summary>The projected plan does not expect this Action on the right (FR-33: unexpected for the right's stage).</summary>
    internal const string UnexpectedForRight = "rules.interpreter.check.unexpected_for_right";
}

/// <summary>What the checks kept and what failed.</summary>
/// <param name="ActionTypeSpan">Where the Action type's passage is, when verified.</param>
/// <param name="Fields">The verified fields (<see cref="DocketSpanVerifier"/>).</param>
/// <param name="Failed">The failed checks, each once, in a fixed order.</param>
internal sealed record PostCheckReport(DocketSourceSpan? ActionTypeSpan, IReadOnlyList<DocketExtractedField> Fields, IReadOnlyList<string> Failed);

/// <summary>
/// The deterministic checks after the AI signal interpreter (spaarke-rules-engine-r1 task 508; FR-33, design 9.0a step 5). Pure: no I/O, no clock,
/// no logging. Any failed check makes the item red.
/// </summary>
/// <remarks>
/// <para>Quotes, formats and "the value restates its quote" are <see cref="DocketSpanVerifier"/> (task 506), not repeated here; this adds what needs
/// the right, the receipt date and the projected plan.</para>
/// <para><b>Not here</b> (FR-33 names them, other components own them): the stated response period against the computed one is
/// <c>DualPathVerifier</c> (task 510), and "already recorded from a feed" is the candidate store's claim key (task 500).</para>
/// </remarks>
internal static class PostChecks
{
    /// <summary>A date fact further than this from receipt is a misread year, not a docket date (a patent term and its priority both fit).</summary>
    internal const int FactDateRangeYears = 50;

    /// <summary>Runs every check on an answer that chose <paramref name="chosen"/>, one of the request's candidates.</summary>
    internal static PostCheckReport Run(
        DocketInterpretationRequest request, DocketActionTypeDescriptor chosen, DocketInterpretationProposal proposal, int maxBaseDateAgeDays)
    {
        var verified = DocketSpanVerifier.Verify(request.Parts, chosen, proposal.Fields, NumberKinds(request.Right));
        var (span, repeated) = ActionTypeEvidence(request.Parts, proposal.ActionTypeQuote, verified);

        var failed = new List<string>();
        failed.AddRange(QuoteFailures(request.Parts, proposal, verified, span, repeated));
        failed.AddRange(verified.Rejected.Select(r => CodeOf(r.Reason)));
        if (verified.Missing.Count > 0)
        {
            failed.Add(PostCheckCodes.RequiredMissing);
        }

        if (!DatesArePlausible(chosen, verified, request.ReceivedOn, maxBaseDateAgeDays))
        {
            failed.Add(PostCheckCodes.DateImplausible);
        }

        if (!NumberIsOfRight(verified, request.Right))
        {
            failed.Add(PostCheckCodes.NumberNotOfRight);
        }

        if (PlanFailure(chosen.Code, request.Right) is { } plan)
        {
            failed.Add(plan);
        }

        return new PostCheckReport(span, verified.Fields, failed.Distinct(StringComparer.Ordinal).ToList());
    }

    /// <summary>The kinds of the right's numbers, or null when it has none (the verifier then allows any kind, and the number check fails).</summary>
    internal static IReadOnlyList<string>? NumberKinds(DocketRightContext right) =>
        right.Numbers.Count == 0 ? null : right.Numbers.Select(n => n.Kind).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>A shorter number is found in any text by chance (inside a date, an amount or another number), so it never counts as printed.</summary>
    internal const int MinimumPrintedDigits = 5;

    /// <summary>
    /// Whether a part prints the number as a whole, comparing letters and digits only. A match that goes on in more digits, directly or after one
    /// of <c>, . / -</c>, is a piece of a longer number.
    /// </summary>
    internal static bool IsPrinted(IReadOnlyList<DocketSourcePart> parts, string number)
    {
        var wanted = Normalise(number);
        if (wanted.Count(char.IsAsciiDigit) < MinimumPrintedDigits)
        {
            return false;
        }

        // Letters and digits only, so nothing needs escaping.
        var whole = $"(?<![0-9][,./-]?){string.Join("[^A-Za-z0-9]*", wanted.AsEnumerable())}(?![,./-]?[0-9])";
        return parts.Any(p => Regex.IsMatch(p.Text ?? string.Empty, whole, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
    }

    private static IEnumerable<string> QuoteFailures(
        IReadOnlyList<DocketSourcePart> parts, DocketInterpretationProposal proposal, DocketExtractionResult verified,
        DocketSourceSpan? actionSpan, bool actionRepeated)
    {
        if (string.IsNullOrWhiteSpace(proposal.ActionTypeQuote))
        {
            yield return PostCheckCodes.QuoteMissing;
        }
        else if (actionSpan is null)
        {
            yield return PostCheckCodes.QuoteNotInSource;
        }

        // The verifier takes the first part that holds a quote. Evidence must be in exactly one (task 507): a repeated passage or date can come from
        // an older quoted message about another event. A repeated asset number states the same value, so its first place stands (task 509).
        var spans = verified.Fields.Where(f => f.Name != DocketExtractionFields.AssetNumber).Select(f => f.Span);
        if (actionRepeated || spans.Any(s => InSeveralParts(parts, parts[s.PartIndex].Text[s.Start..s.End])))
        {
            yield return PostCheckCodes.QuoteInSeveralParts;
        }
    }

    /// <summary>
    /// Where the Action type's passage is, and whether a repeat leaves that open. An email's subject often repeats the title of the notice it
    /// carries. That repeat is no doubt when the passage is otherwise in one attachment only and the base date is quoted from that same attachment:
    /// the date ties the passage to one event, and the attachment is its place. In the body too it stays open, because a body can quote an older message.
    /// </summary>
    private static (DocketSourceSpan? Span, bool Repeated) ActionTypeEvidence(
        IReadOnlyList<DocketSourcePart> parts, string? quote, DocketExtractionResult verified)
    {
        var first = DocketSpanVerifier.FindSpan(parts, quote);
        if (first is null || !InSeveralParts(parts, quote!))
        {
            return (first, false);
        }

        var beyondSubject = Enumerable.Range(0, parts.Count)
            .Where(i => parts[i].Name != DocketSourcePart.EmailSubject && parts[i].Text?.Contains(quote!, StringComparison.Ordinal) == true).ToList();
        return beyondSubject is [var only]
            && parts[only].Name.StartsWith(DocketSourcePart.AttachmentPrefix, StringComparison.Ordinal)
            && verified.Find(DocketExtractionFields.BaseDate)?.Span.PartIndex == only
            ? (DocketSpanVerifier.FindSpan([parts[only]], quote)! with { PartIndex = only }, false)
            : (first, true);
    }

    private static bool InSeveralParts(IReadOnlyList<DocketSourcePart> parts, string quote) =>
        parts.Count(p => p.Text?.Contains(quote, StringComparison.Ordinal) == true) > 1;

    private static string CodeOf(DocketRejectionReason reason) => reason switch
    {
        DocketRejectionReason.MissingQuote => PostCheckCodes.QuoteMissing,
        DocketRejectionReason.QuoteNotInSource => PostCheckCodes.QuoteNotInSource,
        _ => PostCheckCodes.ValueInvalid,
    };

    /// <summary>The base date is on or before receipt and not too old, and every date fact is in range. A missing date is another check's failure.</summary>
    private static bool DatesArePlausible(DocketActionTypeDescriptor chosen, DocketExtractionResult verified, DateOnly receivedOn, int maxBaseDateAgeDays)
    {
        if (verified.Find(DocketExtractionFields.BaseDate) is { } baseDate)
        {
            var age = receivedOn.DayNumber - Date(baseDate).DayNumber;
            if (age < 0 || age > maxBaseDateAgeDays)
            {
                return false;
            }
        }

        var dateFacts = chosen.Facts.Where(f => f.Type == DocketFactType.Date).Select(f => verified.Find(f.Name)).OfType<DocketExtractedField>();
        return dateFacts.All(f => Math.Abs(Date(f).Year - receivedOn.Year) <= FactDateRangeYears);

        // The verifier only keeps a date it parsed in this form.
        static DateOnly Date(DocketExtractedField field) => DateOnly.ParseExact(field.Values[0], "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static bool NumberIsOfRight(DocketExtractionResult verified, DocketRightContext right)
    {
        // A missing number fails too: nothing then ties the item to the right.
        if (verified.Find(DocketExtractionFields.AssetNumber) is not { } number)
        {
            return false;
        }

        var value = Normalise(number.Values[0]);
        return right.Numbers.Any(n => string.Equals(n.Kind, number.Qualifier, StringComparison.Ordinal) && Normalise(n.Number) == value);
    }

    private static string? PlanFailure(string code, DocketRightContext right)
    {
        if (!right.HasProjectedPlan)
        {
            return PostCheckCodes.ProjectedPlanEmpty;
        }

        return right.ExpectedNextCodes.Contains(code, StringComparer.Ordinal) ? null : PostCheckCodes.UnexpectedForRight;
    }

    private static string Normalise(string? text) => new((text ?? string.Empty).Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
}
