using System.Text;
using System.Text.RegularExpressions;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using IpNumberNormalizer = Sprk.Bff.Api.Services.Ip.IpNumberNormalizer;

namespace Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;

/// <summary>One office number of the text: how the extractor read it and where it counts.</summary>
/// <param name="Office">ST.3 code; empty when the text does not say which office's number it is.</param>
/// <param name="Form">The normalised number.</param>
/// <param name="Candidates">The readings of it to match; none for a number past the extractor's limit, which only marks its line.</param>
/// <param name="Places">Where the text prints it as a number the document is about.</param>
/// <param name="OtherPlaces">Where the words before it say it is another right's.</param>
internal sealed record DocketingNumber(string Office, string Form, IReadOnlyList<IpOfficeNumberCandidate> Candidates, IReadOnlyList<int> Places,
    IReadOnlyList<int> OtherPlaces)
{
    /// <summary>The words around it say that it is an office number, so it is an item also when no right holds it.</summary>
    public bool IsLabelled { get; init; }

    /// <summary>The rights it matched; empty when it matched nothing.</summary>
    public IReadOnlyList<Guid> Rights { get; init; } = [];
}

/// <summary>One of our reference numbers, as the sender quotes it ("Your ref").</summary>
/// <param name="Key">The normalised reference.</param>
/// <param name="Places">Where the text prints it.</param>
internal sealed record DocketingReference(string Key, IReadOnlyList<int> Places)
{
    /// <summary>The key without the initials a sender appended after a slash ("P2099-0001/JS"); null when it ends in none.</summary>
    public string? ShortKey { get; init; }

    /// <summary>It stands only in an earlier message below a reply, where "your" can be the other side: it counts only when a right holds it.</summary>
    public bool IsQuoted { get; init; }

    /// <summary>The rights it matched; empty when it matched nothing.</summary>
    public IReadOnlyList<Guid> Rights { get; init; } = [];
}

/// <summary>What the text names.</summary>
/// <param name="Numbers">The office numbers.</param>
/// <param name="References">Our references.</param>
/// <param name="IsCut">There are more numbers or references than are read.</param>
internal sealed record DocketingMentions(IReadOnlyList<DocketingNumber> Numbers, IReadOnlyList<DocketingReference> References, bool IsCut = false);

/// <summary>One item before its Action and date: a right, or a reason why there is none.</summary>
/// <param name="Reason">Why there is none; null when there is one.</param>
/// <param name="RightId">The right.</param>
/// <param name="Among">The rights it can be, when there are several.</param>
internal sealed record DocketingFound(string? Reason, Guid? RightId = null, IReadOnlyList<Guid>? Among = null);

/// <summary>
/// spaarke-rules-engine-r1 task 511: from the text and what its numbers and references matched to the items (one per IP right, in the order
/// first named) and each right's own text. Pure. A pattern time-out throws; the caller decides what it means.
/// </summary>
internal static class DocketingItemFinder
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    /// <summary>A number as a text prints it, a PCT application number included.</summary>
    private static readonly Regex NumberToken = new(
        @"PCT[ \t]*/[ \t]*[A-Z]{2}[ \t]*\d{2,4}[ \t]*/[ \t]*\d{4,7}|(?<!\d)\d(?:[\d/.,\-]*\d)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    private const string LabelWords =
        @"(?:(?:international|patent|application|appl\.?|serial|registration|reg\.?|trademark|design)[ \t]+)";

    private const string Marker = @"(?:nos?\b\.?|nr\b\.?|numbers?\b|\#)[ \t]*[:\#]?[ \t]*";

    /// <summary>A number after words that say what it is, whatever its office ("Application No. 4020231234567").</summary>
    private static readonly Regex LabelledNumber = new(
        "(?<![A-Za-z0-9])(?<label>" + LabelWords + "+)" + Marker
        + @"(?<value>\d{1,2}[ \t]*/[ \t]*\d{3}[ ,]?\d{3}(?!\d)|\d[\d/.,\-]{3,28}\d(?!\d))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Timeout);

    /// <summary>The office code, label words and marker in front of a number, at the end of the text before it.</summary>
    private static readonly Regex LabelBefore = new(
        @"(?:(?<![A-Za-z0-9])(?-i:[A-Z]{2}|U\.S\.)[ \t]*)?" + LabelWords + "*(?:" + Marker + @")?[ \t]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Timeout);

    /// <summary>
    /// A group of digits with the separators an office prints, at most one space or mark between two of them, and the letters that belong to it
    /// ("23 123 456.7", "D987,654", "2023 1 0123456.7").
    /// </summary>
    private static readonly Regex DigitGroup = new(
        @"(?<![A-Za-z0-9])(?:[A-Z]{1,3})?\d+(?:(?:[ \t]?/[ \t]?|[ .,\-\u2013])\d+)*(?:\.?X(?![A-Za-z0-9]))?", RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    /// <summary>A number printed as only an office prints one, whatever stands around it ("18/222,222", "23 123 456.7", "202310123456.X").</summary>
    private static readonly Regex OfficeShape = new(
        @"^(?:\d{2}[ \t]?/[ \t]?\d{3}[ ,]?\d{3}|\d{2} \d{4} \d{3} \d{3}(?:\.\d)?|\d{2} \d{3} \d{3}(?:\.\d)|\d{8}\.\d|\d{12}\.[\dX])$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    private static readonly Regex OfficeNumberWord = new(
        @"\b(?:patents?|pat|applications?|appln?|registrations?|reg|serial|ser|trade[ \-]?marks?|tm|designs?)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Timeout);

    /// <summary>Printed as a date without separators or a US phone number.</summary>
    private static readonly Regex DateOrPhone = new(
        @"^(?:(?:19|20)\d{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12]\d|3[01])|\d{3}[\-.]\d{3}[\-.]\d{4})$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    /// <summary>Printed as a reference: letters no office puts before a number.</summary>
    private static readonly Regex ReferenceShape = new(
        @"^(?:(?![A-Z]{2}\d|[DHT]\d)[A-Z]+\d.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    /// <summary>What goes on as a reference does ("12345-0001US01", "12345-0001-US").</summary>
    private static readonly Regex ReferenceAfter = new(@"\G-?[A-Z]{2}(?![a-z])", RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    private static readonly Regex ReferenceBefore = new(
        @"\b(?:ref|reference|file|docket)\b[^\n\d]{0,12}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Timeout);

    /// <summary>Words before a number that say it is a phone, company, tax or bank number, or an amount.</summary>
    private static readonly Regex NoOfficeNumberBefore = new(
        @"(?:\+[\d \t()]{0,6}|\(\d{2,4}\)[ \t]*|[$\u20AC\u00A3\u00A5][ \t]?|\b(?:USD|EUR|GBP|JPY|tel|telephone|phone|fax|mobile|direct|call|[TFMP]:|ABN|ACN|RCS|SIREN|SIRET|VAT|USt|UID|HRB|IBAN|BIC|account|konto)\b[^\n\d]{0,16}|\b[TFMP]:[ \t]*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Timeout);

    private static readonly Regex MoneyAfter = new(
        @"\G[ \t]?(?:USD|EUR|GBP|JPY|yen|euros?|dollars?)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Timeout);

    /// <summary>A US publication number, or the kind code of a publication after a number: cited, and it marks nothing.</summary>
    private static readonly Regex Publication = new(@"^(?:19|20)\d{2}[ \t]?/[ \t]?\d{7}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    /// <summary>A bare letter after a space is a word ("A copy"), not a code.</summary>
    private static readonly Regex PublicationCodeAfter = new(@"\G(?:A\d?|[ \t]A\d)(?![A-Za-z0-9])", RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    /// <summary>"Our earlier letter": the word is not about the number that follows.</summary>
    private static readonly Regex EarlierLetter = new(
        @"\b(?:earlier|prior|related|cited)[ \t]+(?:letters?|e-?mails?|messages?|reports?|communications?|correspondence|notices?|actions?)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Timeout);

    /// <summary>After another right's number: the number it was granted under.</summary>
    private static readonly Regex NowGrantedAs = new(
        @"^[^\n]{0,24}\b(?:now|issued|granted|patented)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Timeout);

    /// <summary>The first lines of an earlier message below a reply.</summary>
    private static readonly Regex ReplyHeader = new(
        @"^[ \t>]*(?:From[ \t]*:[^\n]*\n(?:[^\n]*\n){0,2}?[ \t>]*(?:Sent|Date|To)[ \t]*:|-+[ \t]*Original Message)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Multiline, Timeout);

    /// <summary>An office code in front of a number ("EP 3 456 789").</summary>
    private static readonly Regex OfficeCodeWord = new(
        @"(?<![A-Za-z0-9])[A-Z]{2}[ \t]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    private static readonly Regex SlashedNumber = new(
        @"\d{1,2}[ \t]*/[ \t]*\d{3}[ ,]?\d{3}(?!\d)", RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    /// <summary>The initials after a reference ("/JS").</summary>
    private static readonly Regex Initials = new(@"(?<=\d)/[A-Za-z]{1,3}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    /// <summary>A US postcode after the letters of its state ("CA 94105-2482").</summary>
    private static readonly Regex Postcode = new(@"^\d{5}-\d{4}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    private static readonly Regex DateShape = new(
        @"^(?:\d{1,2}[/.\-]\d{1,2}[/.\-]\d{2,4}|\d{4}[/.\-]\d{1,2}[/.\-]\d{1,2})$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    private const int MaxLabelLength = 80;
    private const int MaxNear = 120;
    private const int MinReferenceLength = 4;

    /// <summary>The most numbers without an office that are read.</summary>
    internal const int MaxWithoutOffice = 8;

    /// <summary>The most references that are read; each costs up to four queries.</summary>
    internal const int MaxReferences = 8;

    /// <summary>Our number, as a sender quotes it, one or several. "Our ref" is the sender's own and is not read.</summary>
    private static readonly Regex YourReference = new(
        @"(?<![A-Za-z])Your[ \t]+(?:references?|refs?|files?|dockets?)\b\.?[ \t]*(?:(?:numbers?|nos?\b\.?)[ \t]*)?[:#]?[ \t]*(?<value>[A-Za-z0-9][A-Za-z0-9._/\-]*)"
        + @"(?:[ \t]*(?:,|;|&|\band\b)[ \t]*(?<value>(?=[A-Za-z._/\-]*\d)[A-Za-z0-9][A-Za-z0-9._/\-]{3,}))*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Timeout);

    /// <summary>The numbers and our references <paramref name="text"/> names, not yet matched. <paramref name="offices"/> are the known office codes.</summary>
    internal static DocketingMentions Mentions(
        string text, IReadOnlyList<IpOfficeNumberCandidate> candidates, IReadOnlySet<string> offices, OfficeNoticePatterns patterns)
    {
        var tokens = NumberToken.Matches(text)
            .Select(m => (At: m.Index, Form: IpNumberNormalizer.Normalise(m.Value)))
            .ToLookup(t => t.Form, t => t.At);

        DocketingNumber Number(string office, string form, IReadOnlyList<IpOfficeNumberCandidate> read, IEnumerable<int> places)
        {
            var isAnothers = places.Distinct().Order().ToLookup(at => NamesAnotherRight(text, at, patterns) || IsGrantOfAnother(text, at, patterns));
            return new DocketingNumber(office, form, read, [.. isAnothers[false]], [.. isAnothers[true]]);
        }

        var numbers = new List<DocketingNumber>();
        foreach (var group in candidates
                     .Where(c => c.Kind is not null || !Postcode.IsMatch(c.PrintedNumber))
                     .GroupBy(c => (c.OfficeSt3Code, Form: IpNumberNormalizer.Normalise(c.PrintedNumber) ?? c.PrintedNumber)))
        {
            var places = tokens[group.Key.Form].ToList();
            if (places.Count == 0)
            {
                // The extractor read it inside a longer run of digits and separators: take its own printing.
                places = [.. group.SelectMany(c => Occurrences(text, c.PrintedNumber, StringComparison.Ordinal, char.IsDigit))];
            }

            numbers.Add(Number(group.Key.OfficeSt3Code, group.Key.Form, [.. group], places) with { IsLabelled = group.Any(c => c.Kind is not null) });
        }

        // Once the extractor's list is full, a number may be one it left out: which office it names is not known.
        var isFull = candidates.Count == IpOfficeNumberExtractor.MaxCandidates;
        var forms = numbers.Select(n => n.Form).ToHashSet(StringComparer.Ordinal);
        var labelled = LabelledNumber.Matches(text)
            .Select(m => (Value: m.Groups["value"], Label: m.Groups["label"].Value))
            .Where(m => IsNumber(m.Value.Value, digits: 6) && !PublicationCodeAfter.IsMatch(text, m.Value.Index + m.Value.Length))
            .Select(m => (Printed: m.Value.Value, At: m.Value.Index, Kind: KindOf(m.Label)))
            .Where(m => !forms.Contains(FormOf(m.Printed)))
            .GroupBy(m => FormOf(m.Printed), StringComparer.Ordinal)
            .ToList();
        foreach (var group in isFull ? labelled : labelled.Take(MaxWithoutOffice))
        {
            var first = group.First();
            var office = OfficeBefore(text, first.At);
            IReadOnlyList<IpOfficeNumberCandidate> read = isFull || (office.Length > 0 && !offices.Contains(office))
                ? []
                : [new IpOfficeNumberCandidate(office, first.Printed, first.Kind)];
            numbers.Add(Number(office, group.Key, read, tokens[group.Key].Concat(group.Select(m => m.At))) with { IsLabelled = !isFull });
        }

        // A quoted value that is an office's number is read as one, whatever the word in front of it ("Your ref: P2099-0001, 18/111,111").
        var known = numbers.SelectMany(n => n.Places.Concat(n.OtherPlaces)).Select(at => (At: at, End: at + LengthAt(text, at))).ToList();
        var shaped = known.Select(n => (n.At, Length: n.End - n.At))
            .Concat(DigitGroup.Matches(text).Where(m => OfficeShape.IsMatch(m.Value)).Select(m => (At: m.Index, m.Length)))
            .ToList();
        var header = ReplyHeader.Match(text);
        var quotes = YourReference.Matches(text)
            .SelectMany(m => m.Groups["value"].Captures.Select(c => (
                At: c.Index, Printed: c.Value.TrimEnd('.', '-', '/', '_'),
                IsQuoted: (header.Success && m.Index > header.Index) || text[FirstOfLine(text, m.Index)] == '>')))
            .Where(r => r.Printed.Length >= MinReferenceLength && r.Printed.Any(char.IsAsciiDigit) && !DateShape.IsMatch(r.Printed)
                && !shaped.Any(n => Overlaps(r.At, r.Printed.Length, n.At, n.Length)))
            .ToList();
        var references = new List<DocketingReference>();
        foreach (var quoted in quotes.GroupBy(r => IpNumberPattern.Normalize(r.Printed), StringComparer.Ordinal))
        {
            var places = quoted.Select(r => r.Printed).Distinct(StringComparer.OrdinalIgnoreCase)
                .SelectMany(v => Occurrences(text, v, StringComparison.OrdinalIgnoreCase, char.IsLetterOrDigit))
                .Concat(quoted.Select(r => r.At))
                .Distinct()
                .Order()
                .ToList();
            var printed = quoted.First().Printed;
            references.Add(new DocketingReference(quoted.Key, places)
            {
                IsQuoted = quoted.All(r => r.IsQuoted),
                ShortKey = Initials.Match(printed) is { Success: true } initials ? IpNumberPattern.Normalize(printed[..initials.Index]) : null,
            });
        }

        // Whatever else looks like an office's number is another right's until a right is found that holds it: it is asked for, and it marks its line.
        var others = UnreadGroups(text, known, offices)
            .Where(m => !quotes.Any(q => Overlaps(q.At, q.Printed.Length, m.At, m.Printed.Length)))
            .ToList();
        var likely = others.GroupBy(m => FormOf(m.Printed), StringComparer.Ordinal).ToList();
        foreach (var group in likely)
        {
            var office = OfficeBefore(text, group.First().At);
            IReadOnlyList<IpOfficeNumberCandidate> read = isFull || likely.Count > MaxWithoutOffice || (office.Length > 0 && !offices.Contains(office))
                ? []
                : [new IpOfficeNumberCandidate(office, group.First().Printed, null)];
            numbers.Add(Number(office, group.Key, read, group.Select(m => m.At)));
        }

        return new DocketingMentions(
            numbers, [.. references.Take(MaxReferences)], labelled.Count > (isFull ? 0 : MaxWithoutOffice) || references.Count > MaxReferences);
    }

    /// <summary>
    /// The groups of six or more digits outside <paramref name="known"/> that can be an office's number: printed as one, on a line that speaks of
    /// one, or alone on their line. Not a date, a postcode, an amount, a cited publication, or a phone, company or bank number, and a reference only
    /// when it is printed as an office's number.
    /// </summary>
    private static IEnumerable<(int At, string Printed)> UnreadGroups(
        string text, IReadOnlyList<(int At, int End)> known, IReadOnlySet<string> offices)
    {
        // The numbers already read end a group: one in the next column of a table stays its own.
        var open = new StringBuilder(text);
        foreach (var (at, end) in known)
        {
            for (var i = at; i < end; i++)
            {
                open[i] = '\u0001';
            }
        }

        foreach (Match m in DigitGroup.Matches(open.ToString()))
        {
            if (!IsNumber(m.Value, digits: 6) || Postcode.IsMatch(m.Value))
            {
                continue;
            }

            var end = m.Index + m.Length;
            var before = text[NearStart(text, m.Index)..m.Index];
            var after = text[end..NearEnd(text, end)];
            var line = before + m.Value + after;

            var isOffices = OfficeShape.IsMatch(m.Value)
                || (OfficeCodeWord.Match(before + m.Value[..DigitAt(m.Value)]) is { Success: true } code && offices.Contains(code.Value.Trim()));
            var isElse = NoOfficeNumberBefore.IsMatch(before) || MoneyAfter.IsMatch(text, end) || DateOrPhone.IsMatch(m.Value)
                || Publication.IsMatch(m.Value) || PublicationCodeAfter.IsMatch(text, end);
            var isReference = ReferenceBefore.IsMatch(before) || ReferenceShape.IsMatch(m.Value) || ReferenceAfter.IsMatch(text, end);
            if (isElse || (isReference && !isOffices))
            {
                continue;
            }

            if (isOffices || OfficeNumberWord.IsMatch(line) || DocketingText.OfficeOfWord(line) is not null || !(before + after).Any(char.IsLetterOrDigit))
            {
                yield return (m.Index, m.Value);
            }
        }
    }

    private static int DigitAt(string value) => value.TakeWhile(char.IsAsciiLetter).Count();

    private static bool Overlaps(int at, int length, int otherAt, int otherLength) => at < otherAt + otherLength && otherAt < at + length;

    /// <summary>The length of the number that begins at <paramref name="at"/>.</summary>
    private static int LengthAt(string text, int at) =>
        new[] { NumberToken.Match(text, at), SlashedNumber.Match(text, at) }.Where(m => m.Success && m.Index == at).Select(m => m.Length).DefaultIfEmpty(1).Max();

    private static string FormOf(string printed) => IpNumberNormalizer.Normalise(printed) ?? printed;

    private static IpNumberKind? KindOf(string label) =>
        label.Contains("international", StringComparison.OrdinalIgnoreCase) ? IpNumberKind.International
        : label.Contains("appl", StringComparison.OrdinalIgnoreCase) || label.Contains("serial", StringComparison.OrdinalIgnoreCase) ? IpNumberKind.Application
        : label.Contains("patent", StringComparison.OrdinalIgnoreCase) || label.Contains("reg", StringComparison.OrdinalIgnoreCase) ? IpNumberKind.Registration
        : null;

    /// <summary>The office the words just before the number name, by its code or by word ("EP 23 123 456.7", "European Patent No."); empty when none.</summary>
    private static string OfficeBefore(string text, int at)
    {
        var label = LabelAt(text, at);
        var words = text[label..at].TrimStart();
        if (words.StartsWith("U.S.", StringComparison.Ordinal))
            return "US";
        if (words.Length >= 2 && char.IsAsciiLetterUpper(words[0]) && char.IsAsciiLetterUpper(words[1]) && (words.Length == 2 || !char.IsLetterOrDigit(words[2])))
            return words[..2] is "NO" or "NR" ? string.Empty : words[..2];
        return DocketingText.OfficeOfWord(text[Math.Max(LineStart(text, label), label - 20)..label]) ?? string.Empty;
    }

    private static bool IsNumber(string printed, int digits) => printed.Count(char.IsAsciiDigit) >= digits && !DateShape.IsMatch(printed);

    /// <summary>
    /// The items of a matched text, in the order first named; at least one. A number that matched nothing is an item only when it is
    /// labelled; a reference that matched nothing always is. A reference naming another right than the only office
    /// number does leaves one ambiguous item.
    /// </summary>
    internal static IReadOnlyList<DocketingFound> Find(DocketingMentions mentions)
    {
        var items = new Dictionary<string, (int At, DocketingFound Found)>(StringComparer.Ordinal);

        void Add(string key, int at, DocketingFound found)
        {
            items[key] = items.TryGetValue(key, out var held) ? (Math.Min(held.At, at), held.Found) : (at, found);
        }

        var numbers = mentions.Numbers.Where(n => n.Places.Count > 0).ToList();
        var references = mentions.References.Where(Counts).ToList();
        foreach (var number in numbers)
        {
            switch (number.Rights.Count)
            {
                case 1:
                    Add(number.Rights[0].ToString("D"), number.Places[0], new DocketingFound(null, number.Rights[0]));
                    break;
                case > 1:
                    Add("ambiguous:" + string.Join(',', number.Rights.Order()), number.Places[0],
                        new DocketingFound(DocketingReasons.RightAmbiguous, Among: [.. number.Rights.Order()]));
                    break;
                default:
                    if (number.IsLabelled)
                    {
                        Add($"number:{number.Office}:{number.Form}", number.Places[0], new DocketingFound(DocketingReasons.RightNotFound));
                    }

                    break;
            }
        }

        foreach (var reference in references)
        {
            switch (reference.Rights.Count)
            {
                case 1:
                    Add(reference.Rights[0].ToString("D"), reference.Places[0], new DocketingFound(null, reference.Rights[0]));
                    break;
                case > 1:
                    Add("ambiguous:" + string.Join(',', reference.Rights.Order()), reference.Places[0],
                        new DocketingFound(DocketingReasons.RightAmbiguous, Among: [.. reference.Rights.Order()]));
                    break;
                default:
                    Add("reference:" + reference.Key, reference.Places[0], new DocketingFound(DocketingReasons.RightNotFound));
                    break;
            }
        }

        var byNumber = numbers.Where(n => n.Rights.Count == 1).Select(n => n.Rights[0]).Distinct().ToList();
        if (byNumber.Count == 1 && !numbers.Any(n => n.Rights.Count > 1))
        {
            var others = mentions.References.Where(r => r.Rights.Count == 1 && r.Rights[0] != byNumber[0])
                .Select(r => r.Rights[0])
                .Distinct()
                .ToList();
            if (others.Count > 0)
            {
                var at = int.MaxValue;
                foreach (var right in others.Append(byNumber[0]))
                {
                    var key = right.ToString("D");
                    at = Math.Min(at, items[key].At);
                    items.Remove(key);
                }

                items["conflict"] = (at, new DocketingFound(DocketingReasons.RightAmbiguous, Among: [.. others.Append(byNumber[0]).Order()]));
            }
        }

        return items.Count == 0
            ? [new DocketingFound(DocketingReasons.RightNotFound)]
            : [.. items.OrderBy(i => i.Value.At).ThenBy(i => i.Key, StringComparer.Ordinal).Select(i => i.Value.Found)];
    }

    /// <summary>
    /// The text that is <paramref name="rightId"/>'s own. Read whole, with every number and reference in it naming that right alone: the whole
    /// text. A number said to be another right's takes everything between the lines around it that name the right, or the rest of a line that names
    /// both: whether a heading above it or the text below it is its own is not known. With any other number or reference: only the lines that print one of the right's own and name nothing else. Empty when the
    /// text does not name the right.
    /// </summary>
    internal static string TextOf(string text, DocketingMentions mentions, Guid rightId, bool readWhole)
    {
        var namings = mentions.Numbers.SelectMany(n => n.Places.Select(at => (At: at, Own: IsOnly(n.Rights, rightId))))
            .Concat(mentions.References.Where(Counts).SelectMany(r => r.Places.Select(at => (At: at, Own: IsOnly(r.Rights, rightId)))))
            .ToList();
        var ownLines = namings.Where(n => n.Own).Select(n => LineStart(text, n.At)).ToHashSet();
        var others = mentions.Numbers.Where(n => !IsOnly(n.Rights, rightId)).SelectMany(n => n.OtherPlaces).Order().ToList();
        if (ownLines.Count == 0)
        {
            return string.Empty;
        }

        if (readWhole && namings.All(n => n.Own))
        {
            var kept = new StringBuilder();
            var from = 0;
            foreach (var other in others)
            {
                if (other < from)
                {
                    continue; // inside a part already left out
                }

                var line = LineStart(text, other);
                var last = ownLines.Where(own => own < line).Select(own => LineEnd(text, own)).DefaultIfEmpty(0).Max();
                kept.Append(text, from, Math.Max(ownLines.Contains(line) ? other : last, from) - from);
                from = ownLines.Contains(line)
                    ? LineEnd(text, other)
                    : ownLines.Where(own => own > line).DefaultIfEmpty(text.Length).Min();
            }

            return kept.Append(text, from, text.Length - from).ToString();
        }

        var foreignLines = namings.Where(n => !n.Own).Select(n => n.At).Concat(others).Select(at => LineStart(text, at)).ToHashSet();
        return string.Join('\n', ownLines.Where(line => !foreignLines.Contains(line)).Order().Select(line => LineOf(text, line)));
    }

    private static bool IsOnly(IReadOnlyList<Guid> rights, Guid rightId) => rights.Count == 1 && rights[0] == rightId;

    private static int LineStart(string text, int at) => at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;

    private static int LineEnd(string text, int at) => text.IndexOf('\n', at) is >= 0 and var end ? end : text.Length;

    /// <summary>The first character of the line that is no space.</summary>
    private static int FirstOfLine(string text, int at)
    {
        var first = LineStart(text, at);
        while (first < at && char.IsWhiteSpace(text[first]))
        {
            first++;
        }

        return first;
    }

    private static string LineOf(string text, int at) => text[LineStart(text, at)..LineEnd(text, at)].TrimEnd('\r');

    /// <summary>Where the words before the place begin that can be about it: on its line, and not far away (a text can be one long line).</summary>
    private static int NearStart(string text, int at)
    {
        var from = Math.Max(0, at - MaxNear);
        return at == from ? at : Math.Max(from, text.LastIndexOf('\n', at - 1, at - from) + 1);
    }

    private static int NearEnd(string text, int at)
    {
        var to = Math.Min(text.Length, at + MaxNear);
        return text.IndexOf('\n', at, to - at) is >= 0 and var end ? end : to;
    }

    /// <summary>Where the label in front of the number begins; the number's own place when there is none.</summary>
    private static int LabelAt(string text, int at)
    {
        var from = Math.Max(LineStart(text, at), at - MaxLabelLength);
        return LabelBefore.Match(text[from..at]) is { Success: true } label ? from + label.Index : at;
    }

    /// <summary>The words before the number's label say it is another right's ("Parent Application No.").</summary>
    private static bool NamesAnotherRight(string text, int at, OfficeNoticePatterns patterns)
    {
        var start = NearStart(text, at);
        var before = EarlierLetter.Replace(text[start..at], m => new string(' ', m.Length));
        return OfficeNoticeReader.NamesAnotherRight(before, LabelAt(text, at) - start, patterns);
    }

    /// <summary>The number is the one another right was granted under ("a continuation of US 15/333,333, now US Patent No. 11,711,072").</summary>
    private static bool IsGrantOfAnother(string text, int at, OfficeNoticePatterns patterns)
    {
        var start = NearStart(text, at);
        return NumberToken.Matches(text[start..at])
            .Where(m => IsNumber(m.Value, digits: 6) && NamesAnotherRight(text, start + m.Index, patterns))
            .Any(m => NowGrantedAs.IsMatch(text[(start + m.Index + m.Length)..at]));
    }

    private static bool Counts(DocketingReference reference) => !reference.IsQuoted || reference.Rights.Count > 0;

    /// <summary>Where <paramref name="value"/> stands on its own: nothing that <paramref name="joinsBefore"/> accepts before it, no letter or digit after.</summary>
    private static IEnumerable<int> Occurrences(string text, string value, StringComparison comparison, Func<char, bool> joinsBefore)
    {
        for (var at = text.IndexOf(value, comparison); at >= 0; at = text.IndexOf(value, at + 1, comparison))
        {
            var end = at + value.Length;
            if ((at == 0 || !joinsBefore(text[at - 1])) && (end >= text.Length || !char.IsLetterOrDigit(text[end])))
            {
                yield return at;
            }
        }
    }
}
