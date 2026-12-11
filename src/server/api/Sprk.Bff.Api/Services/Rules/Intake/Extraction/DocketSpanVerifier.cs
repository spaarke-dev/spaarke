using System.Globalization;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Rules.Intake.Extraction;

/// <summary>One value the model proposed, before verification: what the Action returned for one field.</summary>
/// <param name="Name"><see cref="DocketExtractionFields.BaseDate"/>, <see cref="DocketExtractionFields.AssetNumber"/> or a fact name.</param>
/// <param name="Values">The returned values (trimmed; empty entries removed).</param>
/// <param name="Qualifier">The returned base-date kind or number kind; null for facts.</param>
/// <param name="Quote">The returned quote, as returned (a quote is never trimmed or normalised: it must be verbatim).</param>
public sealed record DocketProposedValue(string Name, IReadOnlyList<string> Values, string? Qualifier, string? Quote);

/// <summary>The model's whole proposal for one item, parsed from the DOCKET-EXTRACT output.</summary>
public sealed record DocketExtractionProposal(DocketProposedValue? BaseDate, DocketProposedValue? AssetNumber, IReadOnlyList<DocketProposedValue> Facts);

/// <summary>
/// The deterministic grounding check of design 9.0a step 4 (task 506, FR-32): every proposed value must carry a quote that occurs
/// verbatim (ordinal) in one part of the source, the value must have its type's format, and the value must restate what its quote
/// prints. A value that fails is dropped and reported by name and reason; only verified values are returned, each with the span of its
/// quote (the first occurrence, in part order).
/// </summary>
/// <remarks>
/// <para>Pure: no I/O, no clock, no logging. It never sees more than the parts it is given, and it reports reasons, never text.</para>
/// <para><b>Strict verbatim match.</b> The task 013 probe found the model sometimes "corrects" OCR noise in a quote (<c>tl1e</c> to
/// <c>the</c>), so the check rejects a correct value. The chosen answer is the prompt rule "copy OCR errors as they are" plus a strict
/// check that fails closed with <see cref="DocketRejectionReason.QuoteNotInSource"/> (recorded per value); no fuzzy match.</para>
/// <para><b>The value restates its quote</b> (fails closed with <see cref="DocketRejectionReason.InvalidValue"/>): a date (the base
/// date and Date facts) must be a date the quote prints in English month-name or numeric form; a Period's count (digits or English
/// words) and unit word must both appear in the quote; an Integer must appear as a digit run or in words; the office number must equal
/// a whole run of the quote once separators between digits are removed (17/755,427 → 17755427), or consecutive whole runs (PCT/US2023/
/// 012345 → PCTUS2023012345), so a truncated number fails; its kind must be one of the request's number kinds when they are given.</para>
/// <para><b>Known limits.</b> A numeric date whose day and month are both 12 or less is accepted in either order (the office's
/// convention is not known here; the prompt asks for an empty value when it cannot be told apart). Non-English month names and dates
/// whose quote carries OCR damage fail closed. Boolean, Code and CodeList values are not compared with the quote (the vocabulary check
/// only). Plausible date ranges and whether the number belongs to the right stay with the post-checks of the caller (task 508/511).</para>
/// </remarks>
public static class DocketSpanVerifier
{
    /// <summary>The base-date kinds the Action may return (signal-map <c>baseDate</c> values an office states on the item).</summary>
    public static readonly IReadOnlySet<string> BaseDateKinds =
        new HashSet<string>(StringComparer.Ordinal) { "mailDate", "notificationDate", "documentDate", "transactionDate" };

    private const string NoneKind = "NONE";

    /// <summary>The token a rejection carries for an undeclared fact whose name is not a well-formed fact name (never model text).</summary>
    public const string UndeclaredFieldToken = "(undeclared)";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private const RegexOptions Rx = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    private static readonly Regex PeriodPattern = new(@"^P(?<n>[1-9][0-9]{0,3})(?<u>[DWMY])$", RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex IntegerPattern = new(@"^[0-9]{1,9}$", RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex FactNamePattern = new(@"^[a-z][A-Za-z0-9]{0,63}\z", RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex DigitSeparator = new(@"(?<=[0-9])[/,.\-\s](?=[0-9])", RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex NonAlphanumeric = new(@"[^A-Za-z0-9]+", RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly Regex MonthFirstDate = new(
        @"(?<![A-Za-z])(?<mon>[A-Za-z]{3,9})\.?\s?(?<d>[0-9]{1,2})(?:st|nd|rd|th)?,?\s?(?<y>[0-9]{4})(?![0-9])", Rx, RegexTimeout);
    private static readonly Regex DayFirstDate = new(
        @"(?<![0-9])(?<d>[0-9]{1,2})(?:st|nd|rd|th)?\.?\s?(?:of\s)?(?<mon>[A-Za-z]{3,9})\.?,?\s?(?<y>[0-9]{4})(?![0-9])", Rx, RegexTimeout);
    private static readonly Regex NumericDate = new(
        @"(?<![0-9])(?<a>[0-9]{1,4})[/.\-](?<b>[0-9]{1,2})[/.\-](?<c>[0-9]{1,4})(?![0-9])", RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly string[] MonthNames =
        ["january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december"];

    private static readonly string[] SmallNumberWords =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen",
        "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
    ];

    private static readonly string[] TensWords = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    /// <summary>Verify a proposal against the source parts and the Action type's declared facts.</summary>
    /// <param name="parts">The source parts the quotes must come from.</param>
    /// <param name="actionType">The Action type and the facts it declares.</param>
    /// <param name="proposal">What the model returned.</param>
    /// <param name="numberKinds">The number kinds the caller allows; when given, a number of another kind is rejected.</param>
    public static DocketExtractionResult Verify(
        IReadOnlyList<DocketSourcePart> parts,
        DocketActionTypeDescriptor actionType,
        DocketExtractionProposal proposal,
        IReadOnlyList<string>? numberKinds = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(actionType);
        ArgumentNullException.ThrowIfNull(proposal);

        var fields = new List<DocketExtractedField>();
        var rejected = new List<DocketFieldRejection>();

        if (HasValue(proposal.BaseDate))
        {
            Check(proposal.BaseDate!, parts, rejected, fields, BaseDateIsValid);
        }

        if (HasValue(proposal.AssetNumber))
        {
            Check(proposal.AssetNumber!, parts, rejected, fields, (value, quote) => AssetNumberIsValid(value, quote, numberKinds));
        }

        var verifiedFacts = new HashSet<string>(StringComparer.Ordinal);
        var conflictedFacts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fact in proposal.Facts)
        {
            if (!HasValue(fact))
            {
                continue; // an empty fact is an omitted fact, not a rejection
            }

            var declaration = actionType.Facts.FirstOrDefault(f => string.Equals(f.Name, fact.Name, StringComparison.Ordinal));
            if (declaration is null)
            {
                // The name is model output: keep it only when it has the shape of a fact name, so a rejection never carries text.
                var name = FactNamePattern.IsMatch(fact.Name) ? fact.Name : UndeclaredFieldToken;
                rejected.Add(new DocketFieldRejection(name, DocketRejectionReason.UndeclaredField));
                continue;
            }

            if (conflictedFacts.Contains(fact.Name))
            {
                rejected.Add(new DocketFieldRejection(fact.Name, DocketRejectionReason.DuplicateField));
                continue;
            }

            if (verifiedFacts.Contains(fact.Name))
            {
                rejected.Add(new DocketFieldRejection(fact.Name, DocketRejectionReason.DuplicateField));
                var kept = fields.First(f => f.Name == fact.Name);
                if (!kept.Values.SequenceEqual(fact.Values, StringComparer.Ordinal))
                {
                    // Two different values for one fact: neither is trusted, so the fact counts as not extracted.
                    fields.Remove(kept);
                    verifiedFacts.Remove(fact.Name);
                    conflictedFacts.Add(fact.Name);
                }

                continue;
            }

            if (Check(fact, parts, rejected, fields, (value, quote) => FactIsValid(declaration, value, quote)))
            {
                verifiedFacts.Add(fact.Name);
            }
        }

        var missing = new List<string>();
        if (fields.All(f => f.Name != DocketExtractionFields.BaseDate))
        {
            missing.Add(DocketExtractionFields.BaseDate);
        }

        if (fields.All(f => f.Name != DocketExtractionFields.AssetNumber))
        {
            missing.Add(DocketExtractionFields.AssetNumber);
        }

        missing.AddRange(actionType.Facts.Where(f => f.Required && !verifiedFacts.Contains(f.Name)).Select(f => f.Name));

        return new DocketExtractionResult
        {
            Outcome = missing.Count == 0 ? DocketExtractionOutcome.Complete : DocketExtractionOutcome.Incomplete,
            Fields = fields,
            Rejected = rejected,
            Missing = missing,
        };
    }

    /// <summary>The first verbatim (ordinal) occurrence of <paramref name="quote"/>, in part order, or null. An empty quote finds nothing.</summary>
    public static DocketSourceSpan? FindSpan(IReadOnlyList<DocketSourcePart> parts, string? quote)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (string.IsNullOrWhiteSpace(quote))
        {
            return null;
        }

        for (var i = 0; i < parts.Count; i++)
        {
            var text = parts[i]?.Text;
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            var start = text.IndexOf(quote, StringComparison.Ordinal);
            if (start >= 0)
            {
                return new DocketSourceSpan(i, parts[i].Name, start, start + quote.Length);
            }
        }

        return null;
    }

    private static bool Check(
        DocketProposedValue value,
        IReadOnlyList<DocketSourcePart> parts,
        List<DocketFieldRejection> rejected,
        List<DocketExtractedField> fields,
        Func<DocketProposedValue, string, bool> isValid)
    {
        if (string.IsNullOrWhiteSpace(value.Quote))
        {
            rejected.Add(new DocketFieldRejection(value.Name, DocketRejectionReason.MissingQuote));
            return false;
        }

        var span = FindSpan(parts, value.Quote);
        if (span is null)
        {
            rejected.Add(new DocketFieldRejection(value.Name, DocketRejectionReason.QuoteNotInSource));
            return false;
        }

        if (!isValid(value, value.Quote))
        {
            rejected.Add(new DocketFieldRejection(value.Name, DocketRejectionReason.InvalidValue));
            return false;
        }

        fields.Add(new DocketExtractedField(value.Name, value.Values, value.Qualifier, span));
        return true;
    }

    private static bool HasValue(DocketProposedValue? value) => value is { Values.Count: > 0 };

    private static bool BaseDateIsValid(DocketProposedValue value, string quote) =>
        value.Values.Count == 1
        && value.Qualifier is not null
        && BaseDateKinds.Contains(value.Qualifier)
        && QuoteStatesDate(value.Values[0], quote);

    /// <summary>
    /// A number is one value of letters and digits that contains a digit, and it equals one whole run of the quote, or consecutive whole
    /// runs, once the separators between two digits are removed (17/755,427 → 17755427). A part of a run (1775542, 755427) fails.
    /// </summary>
    private static bool AssetNumberIsValid(DocketProposedValue value, string quote, IReadOnlyList<string>? numberKinds)
    {
        if (value.Values.Count != 1 || string.IsNullOrWhiteSpace(value.Qualifier) || value.Qualifier == NoneKind)
        {
            return false;
        }

        if (numberKinds is { Count: > 0 } && !numberKinds.Contains(value.Qualifier, StringComparer.Ordinal))
        {
            return false;
        }

        var number = value.Values[0];
        if (number.Length == 0 || !number.All(char.IsAsciiLetterOrDigit) || !number.Any(char.IsAsciiDigit))
        {
            return false;
        }

        var runs = NonAlphanumeric.Split(DigitSeparator.Replace(quote, string.Empty)).Where(r => r.Length > 0).ToArray();
        for (var start = 0; start < runs.Length; start++)
        {
            var joined = runs[start];
            if (string.Equals(joined, number, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Runs are joined only behind an office prefix (PCT/US2023/012345, EP 4 123 456), never behind a word such as "No".
            if (!IsOfficePrefix(joined) && !joined.Any(char.IsAsciiDigit))
            {
                continue;
            }

            for (var end = start + 1; end < runs.Length && joined.Length < number.Length && runs[end].Any(char.IsAsciiDigit); end++)
            {
                joined += runs[end];
                if (string.Equals(joined, number, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>A letters-only run that can lead an office number: two to four upper-case letters (PCT, US, EP, WO), not a word for "number".</summary>
    private static bool IsOfficePrefix(string run) =>
        run.Length is >= 2 and <= 4
        && run.All(char.IsAsciiLetterUpper)
        && run is not ("NO" or "NOS" or "NR" or "NUM");

    private static bool FactIsValid(DocketFactDeclaration declaration, DocketProposedValue value, string quote)
    {
        var values = value.Values;
        if (declaration.Type != DocketFactType.CodeList && values.Count != 1)
        {
            return false;
        }

        return declaration.Type switch
        {
            DocketFactType.Date => QuoteStatesDate(values[0], quote),
            DocketFactType.Period => QuoteStatesPeriod(values[0], quote),
            DocketFactType.Integer => IntegerPattern.IsMatch(values[0]) && QuoteStatesCount(int.Parse(values[0], CultureInfo.InvariantCulture), quote),
            DocketFactType.Boolean => values[0] is "true" or "false",
            DocketFactType.Code or DocketFactType.CodeList =>
                declaration.Vocabulary is { Count: > 0 } vocabulary
                && values.All(v => vocabulary.Contains(v, StringComparer.Ordinal)),
            _ => false,
        };
    }

    /// <summary>The value is an ISO date and the quote prints that date (month name either side of the day, or numeric).</summary>
    private static bool QuoteStatesDate(string value, string quote)
    {
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return false;
        }

        var text = Whitespace.Replace(quote, " ");
        foreach (var regex in new[] { MonthFirstDate, DayFirstDate })
        {
            foreach (Match m in regex.Matches(text))
            {
                if (Number(m.Groups["y"].Value) == date.Year
                    && Number(m.Groups["d"].Value) == date.Day
                    && MonthOf(m.Groups["mon"].Value) == date.Month)
                {
                    return true;
                }
            }
        }

        foreach (Match m in NumericDate.Matches(text))
        {
            int a = Number(m.Groups["a"].Value), b = Number(m.Groups["b"].Value), c = Number(m.Groups["c"].Value);
            if (m.Groups["a"].Value.Length == 4)
            {
                if (a == date.Year && b == date.Month && c == date.Day)
                {
                    return true;
                }
            }
            else if (m.Groups["c"].Value.Length == 4 && c == date.Year
                && ((a == date.Month && b == date.Day) || (a == date.Day && b == date.Month)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The value is an ISO 8601 one-unit period and the quote states its count (digits or words) and its unit word.</summary>
    private static bool QuoteStatesPeriod(string value, string quote)
    {
        var match = PeriodPattern.Match(value);
        if (!match.Success)
        {
            return false;
        }

        var unit = match.Groups["u"].Value switch
        {
            "D" => "days?",
            "W" => "weeks?",
            "M" => "months?",
            _ => "years?",
        };
        var count = Number(match.Groups["n"].Value);
        var text = Whitespace.Replace(quote, " ");

        if (!Regex.IsMatch(text, $@"(?<![A-Za-z]){unit}(?![A-Za-z])", Rx, RegexTimeout))
        {
            return false;
        }

        return QuoteStatesCount(count, text)
            || (count == 1 && Regex.IsMatch(text, $@"(?<![A-Za-z])an? {unit}(?![A-Za-z])", Rx, RegexTimeout));
    }

    /// <summary>The quote states <paramref name="count"/> as a whole digit run or in English words (to ninety-nine).</summary>
    private static bool QuoteStatesCount(int count, string quote)
    {
        var text = Whitespace.Replace(quote, " ");
        if (Regex.IsMatch(text, $@"(?<![0-9]){count.ToString(CultureInfo.InvariantCulture)}(?![0-9])", RegexOptions.CultureInvariant, RegexTimeout))
        {
            return true;
        }

        var words = NumberWords(count);
        return words is not null && Regex.IsMatch(text, $@"(?<![A-Za-z-]){words}(?![A-Za-z-])", Rx, RegexTimeout);
    }

    /// <summary>A regex for <paramref name="count"/> in English words (forty-five, forty five), or null above ninety-nine.</summary>
    private static string? NumberWords(int count)
    {
        if (count < 20)
        {
            return SmallNumberWords[count];
        }

        if (count >= 100)
        {
            return null;
        }

        var tens = TensWords[count / 10];
        return count % 10 == 0 ? tens : $"{tens}[- ]{SmallNumberWords[count % 10]}";
    }

    /// <summary>The month (1-12) a full English month name or its abbreviation of three letters or more names; 0 when none.</summary>
    private static int MonthOf(string name)
    {
        var lower = name.ToLowerInvariant();
        for (var i = 0; i < MonthNames.Length; i++)
        {
            if (MonthNames[i].StartsWith(lower, StringComparison.Ordinal))
            {
                return i + 1;
            }
        }

        return 0;
    }

    private static int Number(string digits) =>
        int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
}
