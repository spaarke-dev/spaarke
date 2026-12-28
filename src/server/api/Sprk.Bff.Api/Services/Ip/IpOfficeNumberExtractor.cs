using System.Text.RegularExpressions;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>An office number found in text: the office (ST.3 code), the number as printed and which number it is, when the words around it say.</summary>
/// <param name="OfficeSt3Code">The office, upper case.</param>
/// <param name="PrintedNumber">The number as printed (<c>17/123,456</c>), never normalised.</param>
/// <param name="Kind">Which number it is; null when the text does not say.</param>
public sealed record IpOfficeNumberCandidate(string OfficeSt3Code, string PrintedNumber, IpNumberKind? Kind);

/// <summary>
/// spaarke-ip-module-r1 task 033 (FR-18; design 10.1): finds office numbers in an inbound email (application, registration or
/// international) with the office each belongs to, for <see cref="IpRightNumberMatcher"/>. Pure: it reads only the text and the sender,
/// and never logs or stores either (ADR-015).
/// </summary>
/// <remarks>
/// <para><b>Office.</b> Two sources, the text first. (1) An office code next to the number (<c>US 17/123,456</c>,
/// <c>EP23123456.7</c>, <c>U.S. Pat. No. 11,234,567</c>, <c>PCT/US2025/000100</c>, which is the WO office). The code must be a known office
/// (the ST.3 codes of <c>sprk_countryregion_ref</c>, passed in), and is upper-case in the text: "us 123456" is a word, not an office. (2) A
/// labelled number with no code (<c>Application No. 17/123,456</c>) takes the office of the sender's domain (<see cref="OfficeOfDomain"/>,
/// a short list of the offices' own mail domains). A number whose own office the text names is never read as the sender's.
/// A number with no office is not returned: an office number is office plus number.</para>
/// <para><b>Number.</b> Starts and ends with a digit, with the separators offices print (<c>/ , . -</c>) between; at least six digits; a date
/// (<c>01/12/2023</c>, <c>2023-01-15</c>) is not a number. A trailing kind code (<c>B2</c>) is not part of it.</para>
/// <para><b>Known limits (K).</b> A long-form office name ("European Patent Application No.") and a number with a space inside
/// ("12 345 678") are not recognised; the email then falls through to the next rung. At most <see cref="MaxCandidates"/> distinct
/// numbers are returned, in the order they appear.</para>
/// </remarks>
public static class IpOfficeNumberExtractor
{
    /// <summary>The most distinct numbers returned for one email (a cost cap: each is one Dataverse query).</summary>
    public const int MaxCandidates = 8;

    /// <summary>The most characters scanned.</summary>
    public const int MaxScanLength = 200_000;

    private const int MinDigits = 6;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private const string NumberBody = @"\d[\d/.,\-]{3,28}\d(?!\d)";
    private const string Marker = @"(?i:no\b\.?|nr\b\.?|number|#)";
    private const string LabelWords =
        @"(?i:(?:international|int\.?|ir|pct|patent|pat\.?|application|appl\.?|serial|registration|reg\.?|trademark|tm|design)\b\.?[ \t]*)";

    /// <summary>The office code (upper case) or <c>U.S.</c>, optional label words, optional marker, then the number.</summary>
    private static readonly Regex OfficeNumber = new(
        @"(?<![A-Za-z0-9])(?<office>[A-Z]{2}|U\.S\.)[ \t\u00A0]*(?<label>" + LabelWords + @"*" + Marker + @"?)[ \t:]*(?<num>" + NumberBody + ")",
        Options, Timeout);

    /// <summary>A number the words label (the marker is required) with no office code.</summary>
    private static readonly Regex LabelledNumber = new(
        @"(?<![A-Za-z0-9])(?<label>" + LabelWords + @"+" + Marker + @")[ \t:]*(?<num>" + NumberBody + ")",
        Options, Timeout);

    /// <summary>A PCT application number, <c>PCT/US2025/000100</c>: office WO, international.</summary>
    private static readonly Regex Pct = new(
        @"(?<![A-Za-z0-9])(?<num>PCT[ \t]*/[ \t]*[A-Z]{2}[ \t]*\d{2,4}[ \t]*/[ \t]*\d{4,7})(?![\d])",
        Options, Timeout);

    /// <summary>
    /// The kind code that follows a printed number (<c>B2</c>, <c>A1</c>, or a letter attached to it), anchored at the end of the number; a bare letter after a space is a word ("A copy"), not a code. A <c>B</c> code is a granted
    /// patent (a registration number); an <c>A</c> code is a PUBLICATION number, which no right stores, so it is never matched (a cited
    /// third-party document or a publication notice must not file to the firm's right with the same digits).
    /// </summary>
    private static readonly Regex KindCode = new(@"\G(?:[ \t]?(?<k>[AB])[1-9]|(?<k>[AB]))(?![A-Za-z0-9])", Options, Timeout);

    private static readonly Regex DateShape = new(
        @"^(?:\d{1,2}[/.-]\d{1,2}[/.-]\d{2,4}|\d{4}[/.-]\d{1,2}[/.-]\d{1,2})$",
        Options | RegexOptions.ExplicitCapture, Timeout);

    /// <summary>The offices' own mail domains (a sender's domain or any of its sub-domains). Content, not logic: a firm's own list would replace it.</summary>
    private static readonly (string Domain, string Office)[] OfficeDomains =
    [
        ("uspto.gov", "US"),
        ("epo.org", "EP"),
        ("wipo.int", "WO"),
        ("euipo.europa.eu", "EM"),
        ("ipo.gov.uk", "GB"),
        ("dpma.de", "DE"),
        ("inpi.fr", "FR"),
        ("cnipa.gov.cn", "CN"),
        ("jpo.go.jp", "JP"),
        ("kipo.go.kr", "KR"),
        ("ised-isde.canada.ca", "CA"),
        ("ipaustralia.gov.au", "AU"),
    ];

    /// <summary>The office whose own mail domain <paramref name="senderAddress"/> is on; null when none.</summary>
    public static string? OfficeOfDomain(string? senderAddress)
    {
        if (string.IsNullOrWhiteSpace(senderAddress))
        {
            return null;
        }

        var at = senderAddress.LastIndexOf('@');
        if (at < 0)
        {
            return null;
        }

        var domain = senderAddress[(at + 1)..].Trim(' ', '>', '\t').ToLowerInvariant();
        foreach (var (officeDomain, office) in OfficeDomains)
        {
            if (domain == officeDomain || domain.EndsWith("." + officeDomain, StringComparison.Ordinal))
            {
                return office;
            }
        }

        return null;
    }

    /// <summary>The distinct office numbers in <paramref name="text"/> (subject, body and attachment text joined by the caller), in order of appearance.</summary>
    /// <param name="text">The text to scan; scanned up to <see cref="MaxScanLength"/> characters.</param>
    /// <param name="senderAddress">The sender, for the office of a number that names none.</param>
    /// <param name="knownOfficeCodes">The ST.3 codes of the office reference table (upper case).</param>
    /// <param name="reportFailedLookup">Told when numbers are missing from the answer: more than <see cref="MaxCandidates"/>, the text is
    /// longer than <see cref="MaxScanLength"/>, or the scan timed out.</param>
    public static IReadOnlyList<IpOfficeNumberCandidate> Extract(
        string? text, string? senderAddress, IReadOnlySet<string> knownOfficeCodes, Action? reportFailedLookup = null)
    {
        ArgumentNullException.ThrowIfNull(knownOfficeCodes);
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var scan = text;
        if (text.Length > MaxScanLength)
        {
            scan = text[..MaxScanLength];
            reportFailedLookup?.Invoke();
        }

        var senderOffice = OfficeOfDomain(senderAddress);
        var found = new List<(int At, IpOfficeNumberCandidate Candidate)>();

        try
        {
            var pctSpans = new List<(int Start, int End)>();
            foreach (Match m in Pct.Matches(scan))
            {
                pctSpans.Add((m.Index, m.Index + m.Length));
                if (knownOfficeCodes.Contains("WO"))
                {
                    found.Add((m.Index, new IpOfficeNumberCandidate("WO", m.Groups["num"].Value, IpNumberKind.International)));
                }
            }

            var namesItsOffice = new HashSet<int>();
            foreach (Match m in OfficeNumber.Matches(scan))
            {
                // PCT/US2025/000100 is one WO number: the US2025/000100 inside it is not a US number.
                if (pctSpans.Any(p => m.Index >= p.Start && m.Index < p.End))
                {
                    continue;
                }

                var office = m.Groups["office"].Value == "U.S." ? "US" : m.Groups["office"].Value;
                if (!knownOfficeCodes.Contains(office))
                {
                    continue;
                }

                namesItsOffice.Add(m.Groups["num"].Index);
                if (IsNumber(m.Groups["num"].Value)
                    && Refine(scan, m.Groups["num"], office, KindOf(m.Groups["label"].Value)) is (true, var kind))
                {
                    found.Add((m.Index, new IpOfficeNumberCandidate(office, m.Groups["num"].Value, kind)));
                }
            }

            if (senderOffice is not null && knownOfficeCodes.Contains(senderOffice))
            {
                foreach (Match m in LabelledNumber.Matches(scan))
                {
                    if (!namesItsOffice.Contains(m.Groups["num"].Index) && IsNumber(m.Groups["num"].Value)
                        && Refine(scan, m.Groups["num"], senderOffice, KindOf(m.Groups["label"].Value)) is (true, var kind))
                    {
                        found.Add((m.Index, new IpOfficeNumberCandidate(senderOffice, m.Groups["num"].Value, kind)));
                    }
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // A pathological text yields what was found so far (never a throw into the capture path).
            reportFailedLookup?.Invoke();
        }

        var seen = new HashSet<(string, string?, IpNumberKind?)>();
        var result = new List<IpOfficeNumberCandidate>();
        foreach (var (_, candidate) in found.OrderBy(f => f.At))
        {
            if (seen.Add((candidate.OfficeSt3Code, IpNumberNormalizer.Normalise(candidate.PrintedNumber), candidate.Kind)))
            {
                if (result.Count == MaxCandidates)
                {
                    reportFailedLookup?.Invoke();
                    break;
                }

                result.Add(candidate);
            }
        }

        return result;
    }

    /// <summary>
    /// Whether a printed number is kept, and the kind it is matched as. A trailing <c>A</c> kind code (a publication number) drops it; a
    /// <c>B</c> code makes an unlabelled number a registration; an unlabelled US number printed as <c>NN/NNN,NNN</c> is an application
    /// (a patent number has no slash). Any other unlabelled number keeps the unnarrowed (null) kind.
    /// </summary>
    private static (bool Keep, IpNumberKind? Kind) Refine(string scan, Group number, string office, IpNumberKind? labelled)
    {
        var code = KindCode.Match(scan, number.Index + number.Length);
        if (code.Success)
        {
            if (code.Groups["k"].Value == "A")
            {
                return (false, null);
            }

            if (labelled is null)
            {
                return (true, IpNumberKind.Registration);
            }
        }

        if (labelled is null && office == "US" && number.Value.Contains('/', StringComparison.Ordinal))
        {
            return (true, IpNumberKind.Application);
        }

        return (true, labelled);
    }

    private static bool IsNumber(string printed) =>
        printed.Count(char.IsAsciiDigit) >= MinDigits && !DateShape.IsMatch(printed);

    private static IpNumberKind? KindOf(string label)
    {
        var words = label.ToLowerInvariant();
        if (words.Contains("international", StringComparison.Ordinal) || words.Contains("pct", StringComparison.Ordinal)
            || Regex.IsMatch(words, @"\b(?:ir|int)\b", Options, Timeout))
        {
            return IpNumberKind.International;
        }

        if (words.Contains("appl", StringComparison.Ordinal) || words.Contains("serial", StringComparison.Ordinal))
        {
            return IpNumberKind.Application;
        }

        if (words.Contains("pat", StringComparison.Ordinal) || words.Contains("reg", StringComparison.Ordinal))
        {
            return IpNumberKind.Registration;
        }

        return null;
    }
}
