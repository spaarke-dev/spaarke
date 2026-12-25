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
/// (<c>K</c>, <c>zzz</c>) keeps its moment and is written in the source's zone. A date without a time is midnight.</para>
/// <para>The zone is an IANA name (<c>Europe/Berlin</c>) or <c>UTC</c>: the job's image has no table for Windows names. An hour the clock
/// repeats in autumn is taken at the standard offset. An hour it skips in spring is no time and fails, except midnight, which stands for
/// the day and moves to the day's first moment.</para>
/// </remarks>
internal sealed partial class ParseDateFunction : ITransformFunction
{
    private static readonly DateTime Sample = new(2001, 2, 3, 16, 0, 0, DateTimeKind.Unspecified);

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
        else if (!NamesADay(format))
        {
            reasons.Add("argument 2, the format, does not state the day, the month and the year, or states a 12-hour clock without AM and PM");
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

    private static bool NamesADay(string format)
    {
        try
        {
            return TryParse(Sample.ToString(format, CultureInfo.InvariantCulture), format, out var read)
                && (read.Kind == DateTimeKind.Utc ? Math.Abs((read - Sample).TotalHours) <= 14 : read.Date == Sample.Date && (read.Hour == Sample.Hour || read.TimeOfDay == TimeSpan.Zero));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static TimeZoneInfo? Zone(string id) =>
        id == "UTC" || AreaAndPlace().IsMatch(id) ? TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : null : null;

    [GeneratedRegex(@"^[A-Za-z]+(/[A-Za-z0-9_+-]+){1,2}\z", RegexOptions.CultureInvariant)]
    private static partial Regex AreaAndPlace();
}
