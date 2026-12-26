using System.Text.RegularExpressions;

namespace Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;

/// <summary>
/// spaarke-rules-engine-r1 task 505 (FR-31): every pattern the office-notice path runs over an email, with one match time limit.
/// </summary>
/// <remarks>
/// <para>The limit is measured on the clock, so a busy machine can reach it on ordinary text. A time-out therefore says nothing about the
/// email: the readers let it through and <see cref="OfficeNoticeDetector.Recognise"/> turns it into an outcome of its own.</para>
/// <para>The patterns are passed in, not held by the readers, so that a test can run out of time at one chosen place, and can run without a
/// limit everywhere else.</para>
/// </remarks>
internal sealed record OfficeNoticePatterns
{
    private const RegexOptions Exact = RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private const RegexOptions AnyCase = Exact | RegexOptions.IgnoreCase;

    // 18/412,345  18/412345  18 / 412,345  18/412 345  18412345 (an eight-digit number with no slash).
    private const string ApplicationBody = @"(?:\d{1,2}[ \t]*/[ \t]*\d{3}[ ,\t]?\d{3}|\d{8})(?!\d)";

    private const string DateLabels = @"Mail(?:ing)?[ \t]+Date|Date[ \t]+Mailed|Notice[ \t]+Date|Issue[ \t]+Date|Receipt[ \t]+Date|Registration[ \t]+Date|Notification[ \t]+Date|Date[ \t]+of[ \t]+(?:Notice|Notification|Mailing)";

    /// <summary>The patterns in use, one second each.</summary>
    internal static readonly OfficeNoticePatterns Default = Create(TimeSpan.FromSeconds(1));

    // ---------- signals ----------

    public required Regex DocumentCodeLine { get; init; }

    public required Regex BracketCode { get; init; }

    public required Regex FormNumber { get; init; }

    public required Regex ReplyPrefix { get; init; }

    // ---------- numbers ----------

    public required Regex LabelledApplication { get; init; }

    /// <summary>11,711,072  6,123,456  11934567 (a grant or registration number, with an optional "US" before it).</summary>
    public required Regex LabelledRegistration { get; init; }

    /// <summary>The subject an office's mail carries: "Notice of Abandonment - Application 18/402684", "[CTNF] Application 18522988 - Non-Final Office Action".</summary>
    public required Regex SubjectApplication { get; init; }

    /// <summary>"Maintenance Fee Reminder - Patent US 11,711,072 B2".</summary>
    public required Regex SubjectRegistration { get; init; }

    /// <summary>The words before a label that say the number is another right's ("Parent Application No.").</summary>
    public required Regex OtherRightWord { get; init; }

    // ---------- dates ----------

    public required Regex SpecificDate { get; init; }

    /// <summary>A bare "Date:". It is also the date line of a forwarded message's header (From, Date, Subject), which is not the office's date (see <see cref="OfficeNoticeReader.OfficeDate"/>).</summary>
    public required Regex BareDate { get; init; }

    public required Regex HeaderLine { get; init; }

    public required Regex SlashDate { get; init; }

    // ---------- text and routing ----------

    public required Regex Tags { get; init; }

    public required Regex AssetReference { get; init; }

    public required Regex Instruction { get; init; }

    public required Regex Report { get; init; }

    /// <summary>The patterns with a time limit of the caller's choice (<see cref="Regex.InfiniteMatchTimeout"/>: none).</summary>
    internal static OfficeNoticePatterns Create(TimeSpan timeout)
    {
        Regex Of(string pattern, RegexOptions options) => new(pattern, options, timeout);

        return new OfficeNoticePatterns
        {
            DocumentCodeLine = Of(@"^[ \t>]*Document[ \t]+Code[ \t]*:[ \t]*(?<code>[A-Za-z0-9][A-Za-z0-9./\-]{0,30})", AnyCase | RegexOptions.Multiline),
            BracketCode = Of(@"\[(?<code>[A-Z0-9][A-Za-z0-9./\-]{1,30})\]", Exact),
            FormNumber = Of(@"(?<![A-Za-z0-9])(?<form>PTOL-\d{1,4}[A-Z]?|PTO/[A-Z]{2,3}/\d{1,3}[A-Za-z]?)(?![A-Za-z0-9])", Exact),
            ReplyPrefix = Of(@"^(?:(?:RE|FW|FWD)[ \t]*:[ \t]*)+", AnyCase),

            LabelledApplication = Of(@"(?<![A-Za-z])(?<label>Application|Serial)[ \t]+(?:No\b\.?|Number|Nr\b\.?)[ \t]*[:#]?[ \t]*(?<num>" + ApplicationBody + ")", AnyCase),
            LabelledRegistration = Of(@"(?<![A-Za-z])(?<label>Registration|Reg\.|Patent)[ \t]+(?:No\b\.?|Number|Nr\b\.?)[ \t]*[:#]?[ \t]*(?:US[ \t]*)?(?<num>\d{1,2},\d{3},\d{3}|\d{7,8})(?![\d,])", AnyCase),
            SubjectApplication = Of(@"(?<![A-Za-z])(?<label>Application|Serial)[ \t]+(?<num>" + ApplicationBody + @")(?![\d,/])", AnyCase),
            SubjectRegistration = Of(@"(?<![A-Za-z])(?<label>Registration|Patent)[ \t]+(?:US[ \t]*)?(?<num>\d{1,2},\d{3},\d{3}|\d{7,8})(?![\d,])", AnyCase),
            OtherRightWord = Of(@"\b(?:parent|earlier|prior|related|family|cited|priority|continuation|divisional|benefit)\b", AnyCase),

            SpecificDate = Of(@"^[ \t>]*(?:" + DateLabels + @")[ \t]*:[ \t]*(?<value>[^\r\n]+)", AnyCase | RegexOptions.Multiline),
            BareDate = Of(@"^(?<prefix>[ \t>]*)Date[ \t]*:[ \t]*(?<value>[^\r\n]+)", AnyCase | RegexOptions.Multiline),
            HeaderLine = Of(@"^[ \t>]*(?:From|To|Cc|Subject|Sent)[ \t]*:", AnyCase),
            SlashDate = Of(@"^(?<a>\d{1,2})/(?<b>\d{1,2})/(?<y>\d{4})$", Exact),

            Tags = Of("<[^>]*>", Exact),
            AssetReference = Of(@"(?<![\d,])(?:\d{2}[ \t]*/[ \t]*\d{3}[ ,]?\d{3}|\d{1,2},\d{3},\d{3})(?![\d,])|\b(?:EP|WO|JP|CN|KR|DE|GB|BR|CA|AU|FR)[ \t]?\d{6,}\b", AnyCase),
            Instruction = Of(
                @"\b(?:please|kindly)[ \t]+(?:do[ \t]+not[ \t]+|don't[ \t]+)?(?:abandon|file|renew|respond|pay|proceed|extend|withdraw|let|instruct|docket)\b"
                + @"|\bwe[ \t]+(?:would[ \t]+like(?![ \t]+your[ \t]+instructions)|want|wish|instruct|request)\b",
                AnyCase),
            Report = Of(
                @"\b(?:was|were|has[ \t]+been|have[ \t]+been)[ \t]+(?:filed|paid|held|lodged|submitted|issued|granted|acknowledged)\b"
                + @"|\bresponse[ \t]+filed\b|\bfor[ \t]+your[ \t]+records\b|\boral[ \t]+proceedings\b|\bforeign[ \t]+(?:counterpart|office)\b"
                + @"|\blocal[ \t]+office\b|\bour[ \t]+ref\b|\bwe[ \t]+confirm\b",
                AnyCase),
        };
    }
}
