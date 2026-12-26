using System.Globalization;
using System.Text.RegularExpressions;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary>
/// <c>parse_date(column, {const: format}, {const: time zone})</c>: the date and time the text states, as
/// <c>yyyy-MM-ddTHH:mm:sszzz</c> with the offset the source's time zone had at that moment. The value so keeps both the day the source
/// shows and the moment it means: a date-only column takes the date part as it stands, any other column takes the moment.
/// </summary>
/// <remarks>
/// <para>The format is a .NET custom format, read by the invariant rules, so month names are English. A text whose format reads an offset
/// (<c>K</c>, <c>zzz</c>) keeps its moment and is written in the source's zone. A <c>Z</c> in quotes or after a backslash is fixed text and
/// reads no offset, so the format may hold one only where the zone is <c>UTC</c>. A date without a time is midnight, and a year of two
/// digits lies between 1950 and 2049.</para>
/// <para>The zone is an IANA name (<c>Europe/Berlin</c>) or <c>UTC</c>: the job's image has no table for Windows names. An hour the clock
/// repeats in autumn is taken at the standard offset. An hour it skips in spring is no time and fails, except midnight, which stands for
/// the day and moves to the day's first moment.</para>
/// </remarks>
internal sealed partial class ParseDateFunction : ITransformFunction
{
    // The first has a day and a month of one digit, the second one of two and minutes that are no month. UTC, so that an offset reads back as zero.
    private static readonly DateTime[] Samples = [new(2001, 2, 3, 16, 0, 0, DateTimeKind.Utc), new(2034, 12, 25, 17, 48, 0, DateTimeKind.Utc)];

    private const string Utc = "UTC";

    public string Name => "parse_date";

    public int MinArguments => 3;

    public int? MaxArguments => 3;

    public IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments)
    {
        var reasons = new List<string>();
        if (TransformValues.IsNoColumn(arguments, 0, out var reason))
        {
            reasons.Add(reason);
        }

        if (TransformValues.ConstantText(arguments, 1) is not { } format)
        {
            reasons.Add("argument 2, the format, must be a constant text such as \"dd.MM.yyyy\"");
        }
        else if (!Samples.All(sample => ReadsBack(sample, format)))
        {
            reasons.Add("argument 2, the format, does not state the day, the month and the year, or states a time that cannot be read back: a 12-hour clock without AM and PM, or the month (MM) in the place of the minutes (mm)");
        }
        else if (TransformValues.ConstantText(arguments, 2) != Utc && HoldsZAsText(format))
        {
            reasons.Add("argument 2, the format, holds a Z in quotes or after a backslash, which reads no offset, so a time in UTC would be taken as the source's own; write K, which reads the Z");
        }

        if (TransformValues.ConstantText(arguments, 2) is not { } zone || Zone(zone) is null)
        {
            reasons.Add("argument 3, the time zone, must be a constant that names an IANA time zone such as Europe/Berlin, or UTC");
        }

        return reasons;
    }

    public TransformResult Apply(IReadOnlyList<object?> arguments)
    {
        if (TransformValues.Trimmed(arguments[0]) is not { } text)
        {
            return TransformResult.Of(null);
        }

        var format = (string)arguments[1]!;
        var zone = Zone((string)arguments[2]!)!;
        if (!TryParse(text, format, out var read))
        {
            return TransformResult.Failed(TransformErrorCodes.DateInvalid, $"The value is not a date in the format {format}.");
        }

        var local = read.Kind == DateTimeKind.Utc ? TimeZoneInfo.ConvertTimeFromUtc(read, zone) : read;
        if (read.Kind != DateTimeKind.Utc && zone.IsInvalidTime(local))
        {
            if (local.TimeOfDay != TimeSpan.Zero)
            {
                return TransformResult.Failed(TransformErrorCodes.DateNotInZone, $"The clock in {zone.Id} skips the hour the value states.");
            }

            while (zone.IsInvalidTime(local))
            {
                local = local.AddMinutes(1);
            }
        }

        var offset = read.Kind == DateTimeKind.Utc ? local - read : zone.GetUtcOffset(local);
        return TransformResult.Of(FormattableString.Invariant(
            $"{local:yyyy-MM-ddTHH:mm:ss}{(offset < TimeSpan.Zero ? '-' : '+')}{offset:hh\\:mm}"));
    }

    // Without an offset in the text the result has no kind; with one it is UTC. Never the machine's own zone.
    private static bool TryParse(string text, string format, out DateTime read) =>
        DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out read);

    /// <summary>Whether the format states the day of <paramref name="sample"/>, and its time where it states one.</summary>
    private static bool ReadsBack(DateTime sample, string format)
    {
        string text;
        try
        {
            text = sample.ToString(format, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            return false;
        }

        // An hour may stand without minutes, but not beside a second month: that one was meant to be the minutes.
        return TryParse(text, format, out var read)
            && read.Date == sample.Date
            && (read.TimeOfDay == TimeSpan.Zero
                || (read.Hour == sample.Hour && (read.Minute == sample.Minute || (read.Minute == 0 && December().Count(text) == 1))));
    }

    private static bool HoldsZAsText(string format)
    {
        var text = Samples[0].ToString(format, CultureInfo.InvariantCulture);
        return ZAlone().IsMatch(text) && TryParse(text, format, out var read) && read.Kind != DateTimeKind.Utc;
    }

    private static TimeZoneInfo? Zone(string id) =>
        id == Utc || AreaAndPlace().IsMatch(id) ? TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : null : null;

    [GeneratedRegex(@"^[A-Za-z]+(/[A-Za-z0-9_+-]+){1,2}\z", RegexOptions.CultureInvariant)]
    private static partial Regex AreaAndPlace();

    [GeneratedRegex("12|Dec", RegexOptions.CultureInvariant)]
    private static partial Regex December();

    [GeneratedRegex("(?<![A-Za-z])Z(?![A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex ZAlone();
}
