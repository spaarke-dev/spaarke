namespace Sprk.Onboarding.Job.Sources.Excel;

/// <summary>
/// Whether a number cell is a date, which only its number format says, and which date a serial number is.
/// </summary>
internal static class ExcelDates
{
    private const long MillisecondsPerDay = 86_400_000;

    // The day the 1900 system counts and the calendar does not have: 29 February 1900.
    private const long FictitiousDay = 60;

    /// <summary>Null when the format is no date; otherwise whether it shows a time.</summary>
    /// <param name="id">The number format's id.</param>
    /// <param name="code">The format's code when the workbook defines it, otherwise null for a built-in format.</param>
    public static bool? ShowsTime(uint id, string? code) => code is null ? BuiltIn(id) : FromCode(code);

    /// <summary>The date and time of <paramref name="serial"/>, to the millisecond, or null when it is no date of the calendar.</summary>
    public static DateTime? FromSerial(double serial, bool date1904)
    {
        if (!double.IsFinite(serial) || serial < 0 || serial > 2_958_466)
        {
            return null;
        }

        var milliseconds = (long)Math.Round(serial * MillisecondsPerDay, MidpointRounding.AwayFromZero);
        var days = milliseconds / MillisecondsPerDay;
        if (!date1904 && days == FictitiousDay)
        {
            return null;
        }

        var start = date1904 ? new DateTime(1904, 1, 1) : days < FictitiousDay ? new DateTime(1899, 12, 31) : new DateTime(1899, 12, 30);
        return days > (DateTime.MaxValue - start).Days
            ? null
            : start.AddDays(days).AddTicks(milliseconds % MillisecondsPerDay * TimeSpan.TicksPerMillisecond);
    }

    // ECMA-376 18.8.30. 34, 35, 55 and 56 are a date in one locale and a time in another: taken as a date, a time that is there is kept.
    private static bool? BuiltIn(uint id) => id switch
    {
        >= 18 and <= 22 or 32 or 33 or 45 or 47 => true,
        >= 14 and <= 17 or >= 27 and <= 31 or >= 34 and <= 36 or >= 50 and <= 58 => false,
        _ => null, // a number; 46 ([h]:mm:ss) is a duration
    };

    /// <summary>The first section of a format code, without quoted text, escapes and <c>[..]</c> sections; <c>[h]</c> is a duration.</summary>
    private static bool? FromCode(string code)
    {
        var date = false;
        var time = false;
        for (var i = 0; i < code.Length && code[i] != ';'; i++)
        {
            switch (code[i])
            {
                case '"':
                    var quote = code.IndexOf('"', i + 1);
                    i = quote < 0 ? code.Length : quote;
                    break;
                case '\\' or '_' or '*':
                    i++;
                    break;
                case '[':
                    var close = code.IndexOf(']', i + 1);
                    if (close > i + 1 && code[(i + 1)..close].All(c => char.ToLowerInvariant(c) is 'h' or 'm' or 's'))
                    {
                        return null;
                    }

                    i = close < 0 ? code.Length : close;
                    break;
                case 'y' or 'Y' or 'd' or 'D' or 'm' or 'M':
                    date = true;
                    break;
                case 'h' or 'H' or 's' or 'S':
                    time = true;
                    break;
            }
        }

        return time ? true : date ? false : null;
    }
}
