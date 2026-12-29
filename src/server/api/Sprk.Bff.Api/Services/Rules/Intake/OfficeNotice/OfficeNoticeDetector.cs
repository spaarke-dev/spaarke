using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Sprk.Bff.Api.Services.Communication.Engine.Detectors;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;

/// <summary>What the detector made of one email (task 505, FR-31).</summary>
internal enum OfficeNoticeKind
{
    /// <summary>Not an office notice and not an instruction or report: the engine carries on as before.</summary>
    NotOffice,

    /// <summary>An office notice the signal map placed on an Action type (a document code, a form number, a standard title or a template fingerprint).</summary>
    OfficeNotice,

    /// <summary>Plainly an office notice (the office's mail or name, a number and a date it prints) that no signal-map entry places: for the AI interpreter (task 508), never guessed here. Also an office's own mail that was not read to the end in time (<see cref="OfficeNoticeDetector.TimedOutCode"/>).</summary>
    OfficeNoticeUnclassified,

    /// <summary>A foreign associate's report or a client's instruction: not an office event, handed to the docketing intake harness (task 511).</summary>
    RoutedToIntake,

    /// <summary>The text was not read to the end within the time limit and its sender is no office's: nothing is known about it, so a person looks. Never the same as <see cref="NotOffice"/>.</summary>
    Undetermined,
}

/// <summary>The request types of the docketing intake harness (design 9.2).</summary>
internal enum DocketIntakeRequestType
{
    /// <summary>A client instruction ("abandon in Brazil", "file a continuation").</summary>
    IpInstruction,

    /// <summary>An associate's report ("response filed 2026-12-01").</summary>
    IpReport,
}

/// <summary>Why a notice is recognised and what it names; the facts the processor and the matcher need (ids and codes, never text).</summary>
internal sealed record OfficeNoticeRecognition
{
    public required OfficeNoticeKind Kind { get; init; }

    /// <summary>A stable code of why (logs and tests).</summary>
    public required string Code { get; init; }

    public string? Office { get; init; }

    /// <summary>The signal map's answer for the best signal; null unless <see cref="Kind"/> is <see cref="OfficeNoticeKind.OfficeNotice"/>.</summary>
    public SignalResolution? Resolution { get; init; }

    /// <summary>How the winning signal was recognised (the candidate's resolution method).</summary>
    public ResolutionMethod? Method { get; init; }

    public IReadOnlyList<OfficeNumberRef> Numbers { get; init; } = [];

    public DateOnly? OfficeDate { get; init; }

    /// <summary>Why the office date is unknown: missing, unreadable or conflict.</summary>
    public string? DateProblem { get; init; }

    public DocketIntakeRequestType? RequestType { get; init; }
}

/// <summary>
/// spaarke-rules-engine-r1 task 505 (FR-31; design 9.1 step 1): recognises an inbound email as an office notice from the signal map (document
/// codes, form numbers, standard title phrases, template fingerprints), the office it comes from (sender domain, or the office's name in the
/// text) and the numbers it prints. It is the rung-3 structural detector of the shared Communication engine and, with the same
/// <see cref="Recognise"/>, the first step of <see cref="OfficeNoticeProcessor"/>.
/// </summary>
/// <remarks>
/// <para><b>Identity is by code, never by label.</b> A notice is placed only by a whole-value signal-map match (the resolver compares codes
/// and form numbers exactly and titles and fingerprints as a whole folded phrase; no containment, no edit distance). Nothing here matches on
/// a word inside prose except the office's own name and the routing phrases, and those never produce an Action type.</para>
/// <para><b>Trust.</b> An email never earns green (task 115): the resolution's trust is capped at yellow here and again by the gate (task 500).
/// An ambiguous map answer stays red with its alternatives (Q-115-1).</para>
/// <para><b>Fail closed.</b> The detector is off until <c>Rules:OfficeNotice:Enabled</c> (ADR-018) and silent until a release's signal maps
/// have been published to <see cref="OfficeSignalMapSource"/>; a cold or disabled detector answers null, which is what the engine had before
/// it existed. It reads no store; the answer carries codes only (ADR-015).</para>
/// <para><b>A time-out is not an answer.</b> When a pattern reaches its time limit, everything read so far is dropped and the outcome says so
/// (<see cref="TimedOutCode"/>): mail from an office's own domain is unclassified, any other mail is undetermined. It is never "not an office
/// notice", never placed and never routed. <see cref="Detect"/> logs it once, with the message id and the code.</para>
/// <para><b>Pure.</b> <see cref="Detect"/> is synchronous like every <see cref="IStructuralDetector"/>. The asset match needs Dataverse and is
/// the processor's, not the detector's.</para>
/// </remarks>
internal sealed class OfficeNoticeDetector : IStructuralDetector
{
    internal const string Category = "office-notice";

    /// <summary>The rung-3 confidence of a notice the signal map placed (inside the 0.70-0.95 band; a person still confirms).</summary>
    internal const double PlacedConfidence = 0.85;

    /// <summary>The rung-3 confidence of a notice nothing placed.</summary>
    internal const double UnclassifiedConfidence = 0.70;

    /// <summary>The code of an email that was not read to the end within the time limit.</summary>
    internal const string TimedOutCode = "rules.office.timed_out";

    private readonly IOptions<OfficeNoticeOptions> _options;
    private readonly OfficeSignalMapSource _maps;
    private readonly TimeProvider _time;
    private readonly OfficeNoticePatterns _patterns;
    private readonly ILogger<OfficeNoticeDetector> _logger;

    public OfficeNoticeDetector(IOptions<OfficeNoticeOptions> options, OfficeSignalMapSource maps, TimeProvider time, ILogger<OfficeNoticeDetector> logger)
        : this(options, maps, time, logger, OfficeNoticePatterns.Default)
    {
    }

    /// <summary>With patterns of the caller's choice (tests: no time limit, or a time-out at one chosen place).</summary>
    internal OfficeNoticeDetector(
        IOptions<OfficeNoticeOptions> options, OfficeSignalMapSource maps, TimeProvider time, ILogger<OfficeNoticeDetector> logger, OfficeNoticePatterns patterns)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _maps = maps ?? throw new ArgumentNullException(nameof(maps));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _patterns = patterns ?? throw new ArgumentNullException(nameof(patterns));
    }

    public string Name => "office-notice";

    public StructuralMatch? Detect(NormalizedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!_options.Value.Enabled || _maps.Current is not { } resolver || message.Direction != CommunicationDirection.Incoming)
        {
            return null;
        }

        var recognition = Recognise(message, resolver);
        if (recognition.Code == TimedOutCode)
        {
            _logger.LogWarning("[RULES-OFFICE] message {MessageId} was not read in time ({Code}, {Kind}).", message.InternetMessageId, recognition.Code, recognition.Kind);
        }

        return recognition.Kind switch
        {
            OfficeNoticeKind.OfficeNotice => new StructuralMatch
            {
                Category = Category,
                Obligations = ["deadline-response"],
                Confidence = PlacedConfidence,
                Provenance = "structural:office-notice:" + recognition.Code,
            },
            OfficeNoticeKind.OfficeNoticeUnclassified => new StructuralMatch
            {
                Category = Category,
                Obligations = ["deadline-response"],
                Confidence = UnclassifiedConfidence,
                Provenance = "structural:office-notice:" + recognition.Code,
            },
            _ => null,
        };
    }

    /// <summary>Recognises one email against the signal maps of a release. Pure; never throws for content.</summary>
    internal OfficeNoticeRecognition Recognise(NormalizedMessage message, SignalMapResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(resolver);

        var options = _options.Value;
        var sender = OfficeOfSender(message.From, options.EffectiveOffices);
        try
        {
            return Read(message, resolver, options, sender);
        }
        catch (RegexMatchTimeoutException)
        {
            // What was read so far is dropped: half a text can name the wrong right or the wrong date.
            return new OfficeNoticeRecognition
            {
                Kind = sender is null ? OfficeNoticeKind.Undetermined : OfficeNoticeKind.OfficeNoticeUnclassified,
                Code = TimedOutCode,
                Office = sender,
            };
        }
    }

    private OfficeNoticeRecognition Read(NormalizedMessage message, SignalMapResolver resolver, OfficeNoticeOptions options, string? sender)
    {
        var scan = OfficeNoticeReader.ScanText(message, Math.Max(options.MaxScanCharacters, 1_000), _patterns);
        if (scan.Length == 0)
        {
            return new OfficeNoticeRecognition { Kind = OfficeNoticeKind.NotOffice, Code = "rules.office.empty" };
        }

        var office = sender ?? OfficeNamedIn(scan, options.EffectiveOffices);
        if (office is null)
        {
            return Route(scan, senderIsOffice: false);
        }

        var numbers = OfficeNoticeReader.Numbers(office, message.Subject, scan, _patterns);
        var (date, dateProblem) = OfficeNoticeReader.OfficeDate(office, scan, _patterns);

        var asOf = AsOf(message);
        var ipType = OfficeNoticeReader.IpTypeOf(numbers);
        var picked = PlaceText(resolver, office, asOf, ipType, message.Subject, scan, options.MaxSignalLines, _patterns);
        if (picked is { } placed)
        {
            return new OfficeNoticeRecognition
            {
                Kind = OfficeNoticeKind.OfficeNotice,
                Code = placed.Method.ToString().ToLowerInvariant(),
                Office = office,
                Resolution = placed.Resolution,
                Method = placed.Method,
                Numbers = numbers,
                OfficeDate = date,
                DateProblem = dateProblem,
            };
        }

        // The office's own letter or its sender, a number it prints and a date it prints, but nothing the map places: the interpreter's, never guessed.
        if (numbers.Count > 0 && date is not null)
        {
            return new OfficeNoticeRecognition
            {
                Kind = OfficeNoticeKind.OfficeNoticeUnclassified,
                Code = "unclassified",
                Office = office,
                Numbers = numbers,
                OfficeDate = date,
            };
        }

        return Route(scan, senderIsOffice: sender is not null);
    }

    private OfficeNoticeRecognition Route(string scan, bool senderIsOffice)
    {
        var request = senderIsOffice ? null : OfficeNoticeRouting.Classify(scan, _patterns);
        return request is { } type
            ? new OfficeNoticeRecognition { Kind = OfficeNoticeKind.RoutedToIntake, Code = "rules.office.routed_" + (type == DocketIntakeRequestType.IpInstruction ? "instruction" : "report"), RequestType = type }
            : new OfficeNoticeRecognition { Kind = OfficeNoticeKind.NotOffice, Code = "rules.office.not_office" };
    }

    private LocalDate AsOf(NormalizedMessage message)
    {
        var at = message.SentAt ?? _time.GetUtcNow();
        var utc = at.UtcDateTime;
        return new LocalDate(utc.Year, utc.Month, utc.Day);
    }

    /// <summary>The office whose domain (or a sub-domain of it) the sender mails from; null when it is no office's.</summary>
    private static string? OfficeOfSender(string? from, IReadOnlyList<OfficeNoticeOffice> offices)
    {
        var domain = DomainOf(from);
        return domain is null ? null : offices.FirstOrDefault(o => o.SenderDomains.Any(d => IsDomainOrSub(domain, d)))?.Office.ToUpperInvariant();
    }

    /// <summary>The first office whose name the text holds; null when it names none.</summary>
    private static string? OfficeNamedIn(string scan, IReadOnlyList<OfficeNoticeOffice> offices) =>
        offices.FirstOrDefault(o => o.NamePhrases.Any(p => ContainsWord(scan, p)))?.Office.ToUpperInvariant();

    private static string? DomainOf(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        var at = address.LastIndexOf('@');
        return at < 0 ? null : address[(at + 1)..].Trim(' ', '>', '\t').ToLowerInvariant();
    }

    private static bool IsDomainOrSub(string domain, string officeDomain)
    {
        var candidate = officeDomain.Trim().ToLowerInvariant();
        return candidate.Length > 0 && (domain == candidate || domain.EndsWith("." + candidate, StringComparison.Ordinal));
    }

    private static bool ContainsWord(string text, string phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase))
        {
            return false;
        }

        var at = 0;
        while ((at = text.IndexOf(phrase, at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var before = at == 0 || !char.IsLetterOrDigit(text[at - 1]);
            var end = at + phrase.Length;
            var after = end >= text.Length || !char.IsLetterOrDigit(text[end]);
            if (before && after)
            {
                return true;
            }

            at = end;
        }

        return false;
    }

    /// <summary>The signal the map placed a text by.</summary>
    internal sealed record Picked(SignalResolution Resolution, ResolutionMethod Method);

    /// <summary>
    /// Lifts every signal the text can carry (labelled and bracketed codes, form numbers, each line as a title and a fingerprint), lets the map
    /// resolve each, and keeps the best tier. Two different Action types at the best tier are a conflict: nothing is picked (a person decides).
    /// <paramref name="text"/> is the plain text to place; <paramref name="subject"/> is an email's subject, or null for a text that has none.
    /// A pattern time-out throws.
    /// </summary>
    internal static Picked? PlaceText(
        SignalMapResolver resolver, string office, LocalDate asOf, ContentIpType? ipType, string? subject, string text, int maxLines, OfficeNoticePatterns patterns)
    {
        var results = new List<(SignalResolution Resolution, ResolutionMethod Method)>();

        void Try(SignalInput input, ResolutionMethod method)
        {
            var resolution = resolver.Resolve(input);
            if (resolution.IsResolved)
            {
                results.Add((resolution, method));
            }
            else if (resolution.Diagnostics.FirstOrDefault(d => d.Id == SignalMapResolver.PatternTimeoutId) is { } timeout)
            {
                // Without the signal that was not read, a weaker one could win or a conflict stay hidden.
                throw new RegexMatchTimeoutException(string.Empty, "signal map entry " + timeout.EntryId, SignalMapResolver.DefaultPatternTimeout);
            }
        }

        foreach (var code in Codes(subject, text, patterns))
        {
            Try(new SignalInput(office, asOf, IpType: ipType, Code: code, CodeKind: SignalMapKind.IfwDocumentCode), ResolutionMethod.Code);
        }

        foreach (var form in Forms(text, patterns))
        {
            Try(new SignalInput(office, asOf, IpType: ipType, FormNumber: form), ResolutionMethod.Form);
        }

        foreach (var line in Lines(subject, text, maxLines, patterns))
        {
            Try(new SignalInput(office, asOf, IpType: ipType, Title: line, TemplateFingerprint: line), ResolutionMethod.Title);
        }

        if (results.Count == 0)
        {
            return null;
        }

        var best = results.Min(r => r.Resolution.Entry!.Precedence);
        var tier = results.Where(r => r.Resolution.Entry!.Precedence == best).ToList();
        var codes = tier.Select(r => r.Resolution.ActionTypeCode).Distinct(StringComparer.Ordinal).ToList();
        if (codes.Count > 1)
        {
            // Two signals of the same tier place the notice on different Action types: red, both ids kept, nothing picked.
            var first = tier[0].Resolution;
            var ids = tier.SelectMany(r => r.Resolution.AlternativeEntryIds.Append(r.Resolution.Entry!.Id)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var conflict = new SignalResolution(first.Entry, first.Confidence, SignalMapTrust.Red, true, ids, first.Diagnostics);
            return new Picked(conflict, tier[0].Method);
        }

        var winner = tier.OrderBy(r => r.Resolution.IsAmbiguous).ThenBy(r => r.Resolution.Confidence).First();
        return new Picked(CapForEmail(winner.Resolution), winner.Method);
    }

    /// <summary>An email never earns green (task 115): the trust is held at yellow.</summary>
    private static SignalResolution CapForEmail(SignalResolution resolution) =>
        resolution.Trust == SignalMapTrust.Green ? resolution with { Trust = SignalMapTrust.Yellow } : resolution;

    private static IEnumerable<string> Codes(string? subject, string scan, OfficeNoticePatterns patterns)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in patterns.DocumentCodeLine.Matches(scan))
        {
            var code = match.Groups["code"].Value.TrimEnd('.', '-', '/');
            if (code.Length > 0 && seen.Add(code))
            {
                yield return code;
            }
        }

        if (!string.IsNullOrWhiteSpace(subject))
        {
            foreach (Match match in patterns.BracketCode.Matches(subject))
            {
                var code = match.Groups["code"].Value.TrimEnd('.', '-', '/');
                if (code.Length > 0 && seen.Add(code))
                {
                    yield return code;
                }
            }
        }
    }

    private static IEnumerable<string> Forms(string scan, OfficeNoticePatterns patterns)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in patterns.FormNumber.Matches(scan))
        {
            if (seen.Add(match.Groups["form"].Value))
            {
                yield return match.Groups["form"].Value;
            }
        }
    }

    /// <summary>The subject (whole, and each " - " part, reply prefixes removed) and the first non-empty lines of the text, each trimmed and bounded.</summary>
    private static IEnumerable<string> Lines(string? subject, string scan, int maxLines, OfficeNoticePatterns patterns)
    {
        const int MaxLength = 200;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        IEnumerable<string> SubjectForms()
        {
            if (string.IsNullOrWhiteSpace(subject))
            {
                yield break;
            }

            var bare = patterns.ReplyPrefix.Replace(subject.Trim(), string.Empty).Trim();
            yield return bare;
            foreach (var part in bare.Split([" - ", " – ", " — "], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                yield return part;
            }
        }

        foreach (var candidate in SubjectForms())
        {
            if (candidate.Length is > 0 and <= MaxLength && seen.Add(candidate))
            {
                yield return candidate;
            }
        }

        var taken = 0;
        foreach (var raw in scan.Split('\n'))
        {
            var line = raw.Trim().TrimStart('>').Trim();
            if (line.Length is 0 or > MaxLength)
            {
                continue;
            }

            if (seen.Add(line))
            {
                yield return line;
            }

            if (++taken >= maxLines)
            {
                yield break;
            }
        }
    }
}
