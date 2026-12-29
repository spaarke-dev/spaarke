using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Communication.Models;

namespace Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;

/// <summary>The kind of an office number, mirroring the IP module's <c>IpNumberKind</c> (the matcher seam, <see cref="IOfficeNumberMatcher"/>).</summary>
internal enum OfficeNumberKind
{
    Application,

    Registration,

    International,
}

/// <summary>
/// A number a notice prints for the asset it is about: the office, the number as printed (spaces removed), which number it is and, when the
/// label says it, the IP type (US: an application or patent number is a patent, a serial or registration number a trademark). The IP type
/// is read only to place the notice (a title the maps share between a patent and a trademark notice); it is not sent to the matcher.
/// </summary>
internal sealed record OfficeNumberRef(string Office, string PrintedNumber, OfficeNumberKind Kind, ContentIpType? IpType = null);

/// <summary>
/// spaarke-rules-engine-r1 task 505 (FR-31; design 9.1): the pure reading of an email and its attachment text, shared by the detector.
/// Nothing here logs, stores or returns more than the signals themselves (ADR-015).
/// </summary>
/// <remarks>
/// <para><b>Numbers.</b> Only the numbers a notice LABELS as its own (<c>Application No.</c>, <c>Serial Number</c>, <c>Registration No.</c>,
/// <c>Patent No.</c>), and the application or serial number a subject ends with (<c>Notice of Abandonment - Application 18/402684</c>). A
/// number the notice only mentions (<c>Parent application: 19/712,005</c>, <c>Claims benefit of 16/842,696</c>, <c>Family patent: ...</c>) is a
/// different right and is never read, so it can never be matched (the corpus distractors). The number is passed to the IP matcher as
/// printed with its spaces removed: the matcher owns normalisation (IP task 033), this reader does not.</para>
/// <para><b>Date.</b> The office date is the value of a labelled line at the start of a line (<c>Mail Date:</c>, <c>Issue Date:</c>, ...). Two
/// different labelled dates make the date unknown (a pasted pair of letters), never the first one. A <c>MM/DD/YYYY</c> date is read only
/// for the US office, whose order it is; for any other office a slashed date is read only when one part is above 12.</para>
/// <para><b>Component justification (CLAUDE.md 11).</b> Existing: <c>IpOfficeNumberExtractor</c> (IP task 033, on the IP branch only) reads
/// numbers from free text with an office code. Extension: not possible from here (not on master; this task may not take code from that
/// branch). Cost of doing nothing: the detector has no number to hand the matcher. When that extractor reaches master, replace
/// <see cref="Numbers"/> with it and delete the number part of this file (see the task 505 notes).</para>
/// <para><b>Time-outs.</b> Nothing here catches a <see cref="RegexMatchTimeoutException"/>: a text that was not read to the end is not a text
/// without a number or a date. <see cref="OfficeNoticeDetector.Recognise"/> catches it once and gives it an outcome of its own.</para>
/// </remarks>
internal static class OfficeNoticeReader
{
    // ---------- numbers ----------

    /// <summary>The numbers a notice labels as its own, in order of appearance, without duplicates (at most <see cref="MaxNumbers"/>).</summary>
    internal static IReadOnlyList<OfficeNumberRef> Numbers(string office, string? subject, string scan, OfficeNoticePatterns patterns)
    {
        var found = new List<(int At, OfficeNumberRef Number)>();

        void Collect(Regex pattern, string text, OfficeNumberKind kind, int offset)
        {
            foreach (Match match in pattern.Matches(text))
            {
                if (NamesAnotherRight(text, match.Index, patterns))
                {
                    continue;
                }

                var group = match.Groups["num"];
                var printed = group.Value.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("\t", string.Empty, StringComparison.Ordinal);
                found.Add((offset + group.Index, new OfficeNumberRef(office, printed, kind, IpTypeOfLabel(office, match.Groups["label"].Value))));
            }
        }

        Collect(patterns.LabelledApplication, scan, OfficeNumberKind.Application, 0);
        Collect(patterns.LabelledRegistration, scan, OfficeNumberKind.Registration, 0);

        // The subject is the first part of the scan; its own pattern is anchored at the end of the subject line.
        if (!string.IsNullOrWhiteSpace(subject))
        {
            var line = subject.Trim();
            Collect(patterns.SubjectApplication, line, OfficeNumberKind.Application, 0);
            Collect(patterns.SubjectRegistration, line, OfficeNumberKind.Registration, 0);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<OfficeNumberRef>();
        foreach (var (_, number) in found.OrderBy(f => f.At))
        {
            var digits = new string(number.PrintedNumber.Where(char.IsDigit).ToArray());
            if (digits.Length >= 6 && seen.Add(number.Kind + ":" + digits))
            {
                result.Add(number);
                if (result.Count == MaxNumbers)
                {
                    break;
                }
            }
        }

        return result;
    }

    /// <summary>The IP type the US labels say: an application or patent number is a patent's, a serial or registration number a trademark's. No other office is read this way.</summary>
    private static ContentIpType? IpTypeOfLabel(string office, string label)
    {
        if (office != "US")
        {
            return null;
        }

        return label.ToUpperInvariant() switch
        {
            "APPLICATION" or "PATENT" => ContentIpType.Patent,
            "SERIAL" or "REGISTRATION" or "REG." => ContentIpType.Trademark,
            _ => null,
        };
    }

    /// <summary>The IP type of a notice: the one its numbers' labels agree on; null when they disagree or none says (the signal map is then asked without one).</summary>
    internal static ContentIpType? IpTypeOf(IReadOnlyList<OfficeNumberRef> numbers)
    {
        var types = numbers.Where(n => n.IpType is not null).Select(n => n.IpType!.Value).Distinct().ToList();
        return types.Count == 1 ? types[0] : null;
    }

    /// <summary>The most distinct numbers read from one notice (each is one matcher call).</summary>
    internal const int MaxNumbers = 8;

    /// <summary>True when the words just before a label on the same line say the number is another right's ("Parent Application No.").</summary>
    internal static bool NamesAnotherRight(string text, int labelAt, OfficeNoticePatterns patterns)
    {
        var lineStart = text.LastIndexOf('\n', Math.Max(labelAt - 1, 0)) + 1;
        var before = text[Math.Max(lineStart, labelAt - 24)..labelAt];
        return patterns.OtherRightWord.IsMatch(before);
    }

    // ---------- dates ----------

    private static readonly string[] LongDateFormats = ["MMMM d, yyyy", "MMM d, yyyy", "d MMM yyyy", "d MMMM yyyy", "yyyy-MM-dd"];

    /// <summary>
    /// The office date and why it is unknown, when it is: <c>missing</c> (no labelled date), <c>unreadable</c> (labelled, not a date) or
    /// <c>conflict</c> (two different labelled dates). A specifically labelled date (<c>Mail Date</c>, <c>Issue Date</c>, ...) wins over a bare
    /// <c>Date:</c>, and a bare <c>Date:</c> in a forwarded message's header (next to <c>From:</c> or <c>Subject:</c>) is ignored.
    /// </summary>
    internal static (DateOnly? Date, string? Problem) OfficeDate(string office, string scan, OfficeNoticePatterns patterns)
    {
        var dates = new HashSet<DateOnly>();
        var labelled = false;
        foreach (Match match in patterns.SpecificDate.Matches(scan))
        {
            labelled = true;
            if (ParseDate(match.Groups["value"].Value, office, patterns) is { } date)
            {
                dates.Add(date);
            }
        }

        if (!labelled)
        {
            var lines = scan.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var match = patterns.BareDate.Match(lines[i]);
                if (!match.Success)
                {
                    continue;
                }

                var header = (i > 0 && patterns.HeaderLine.IsMatch(lines[i - 1])) || (i + 1 < lines.Length && patterns.HeaderLine.IsMatch(lines[i + 1]));
                if (header)
                {
                    continue;
                }

                labelled = true;
                if (ParseDate(match.Groups["value"].Value, office, patterns) is { } date)
                {
                    dates.Add(date);
                }
            }
        }

        return dates.Count switch
        {
            1 => (dates.First(), null),
            0 => (null, labelled ? "unreadable" : "missing"),
            _ => (null, "conflict"),
        };
    }

    internal static DateOnly? ParseDate(string value, string office, OfficeNoticePatterns patterns)
    {
        var text = value.Trim().TrimEnd('.', ';', ',').Trim();
        if (DateOnly.TryParseExact(text, LongDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
        {
            return exact;
        }

        var slash = patterns.SlashDate.Match(text);
        if (!slash.Success)
        {
            return null;
        }

        var a = int.Parse(slash.Groups["a"].Value, CultureInfo.InvariantCulture);
        var b = int.Parse(slash.Groups["b"].Value, CultureInfo.InvariantCulture);
        var year = int.Parse(slash.Groups["y"].Value, CultureInfo.InvariantCulture);
        (int Month, int Day)? order = office == "US" ? (a, b) : a > 12 && b <= 12 ? (b, a) : b > 12 && a <= 12 ? (a, b) : null;
        if (order is not { } md || md.Month is < 1 or > 12 || md.Day < 1 || md.Day > DateTime.DaysInMonth(year, md.Month))
        {
            return null;
        }

        return new DateOnly(year, md.Month, md.Day);
    }

    // ---------- text ----------

    /// <summary>The searchable text of an envelope: subject, plain body (the HTML body, tags removed, when there is none) and attachment text.</summary>
    internal static string ScanText(NormalizedMessage message, int maxCharacters, OfficeNoticePatterns patterns)
    {
        var body = !string.IsNullOrWhiteSpace(message.BodyText) ? message.BodyText : StripTags(message.BodyHtml, patterns);
        var builder = new StringBuilder();
        foreach (var part in new[] { message.Subject, body, message.AttachmentText })
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append(part);
            if (builder.Length >= maxCharacters)
            {
                break;
            }
        }

        return builder.Length > maxCharacters ? builder.ToString(0, maxCharacters) : builder.ToString();
    }

    private static string? StripTags(string? html, OfficeNoticePatterns patterns) =>
        string.IsNullOrWhiteSpace(html) ? null : System.Net.WebUtility.HtmlDecode(patterns.Tags.Replace(html, "\n"));
}
