using System.Globalization;
using System.Text.Json;
using NodaTime;
using Spaarke.Rules;
using IpNumberNormalizer = Sprk.Bff.Api.Services.Ip.IpNumberNormalizer;

namespace Sprk.Bff.Api.Services.Rules.Connectors.Tsdr;

/// <summary>
/// spaarke-rules-engine-r1 task 503: reads a TSDR case-status response. Pure. <see cref="ConnectorSignal"/> maps the entries: the US trademark
/// signal map places them by the office's wording of the entry.
/// </summary>
/// <remarks>
/// <para><b>Tolerant reader.</b> The response shape (<c>trademarks[]</c> with <c>status.serialNumber</c> and <c>prosecutionHistory[]</c> of
/// <c>entryCode</c>, <c>entryDate</c> and <c>entryDesc</c>) is taken from a third-party mirror of the office's specification and its sample
/// response: unknown fields are ignored, an entry without a usable code, date or wording is counted and left out, and a response without the
/// expected parts is a failure (a shape change must be seen).</para>
/// <para>A case is read only when it names the asked serial number. A case that names none is a failure, and so is a response with no case for
/// the number: an empty history is only a matching case with no entries.</para>
/// <para><b>Dates.</b> The sample gives an entry's date as an instant, midnight in the office's own time zone; the entry's day is the day of
/// that instant there. A plain date is taken as it is.</para>
/// <para>The response also names the owner and the correspondent: nothing but the entries and the serial number is read.</para>
/// </remarks>
internal static class TsdrStatusMapper
{
    internal const string ShapeCode = "tsdr.response_shape";

    /// <summary>The longest entry wording taken.</summary>
    internal const int MaxWordingLength = 500;

    private static readonly string[] InstantFormats = ["yyyy-MM-dd'T'HH:mm:ss.FFFzzz", "yyyy-MM-dd'T'HH:mm:ss.FFF'Z'"];

    private static readonly DateTimeZone OfficeZone = PinnedTimeZoneData.Zones["America/New_York"];

    internal static ConnectorFetch Parse(string body, string serialNumber)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("trademarks", out var cases)
                || cases.ValueKind != JsonValueKind.Array)
            {
                return ConnectorFetch.Of(ConnectorFetchState.Failed, ShapeCode);
            }

            var events = new List<OfficeEvent>();
            var malformed = 0;
            var matched = false;
            foreach (var trademark in cases.EnumerateArray())
            {
                if (trademark.ValueKind != JsonValueKind.Object
                    || !trademark.TryGetProperty("status", out var status)
                    || status.ValueKind != JsonValueKind.Object
                    || SerialOf(status) is not { } number)
                {
                    return ConnectorFetch.Of(ConnectorFetchState.Failed, ShapeCode);
                }

                if (number != serialNumber)
                    continue;
                matched = true;

                if (!trademark.TryGetProperty("prosecutionHistory", out var entries) || entries.ValueKind != JsonValueKind.Array)
                    return ConnectorFetch.Of(ConnectorFetchState.Failed, ShapeCode);

                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.Object
                        && ConnectorSignal.Text(entry, "entryCode")?.Trim() is { Length: > 0 and <= ConnectorSignal.MaxCodeLength } code
                        && ConnectorSignal.Text(entry, "entryDesc")?.Trim() is { Length: > 0 and <= MaxWordingLength } wording
                        && DayOf(ConnectorSignal.Text(entry, "entryDate")) is { } day)
                    {
                        events.Add(new OfficeEvent(code, day, wording));
                    }
                    else
                    {
                        malformed++;
                    }
                }
            }

            return matched
                ? new ConnectorFetch(ConnectorFetchState.Ok, events, malformed)
                : ConnectorFetch.Of(ConnectorFetchState.Failed, ShapeCode);
        }
        catch (JsonException)
        {
            return ConnectorFetch.Of(ConnectorFetchState.Failed, ShapeCode);
        }
    }

    /// <summary>The case's serial number, a JSON number in the sample; text is taken too.</summary>
    private static string? SerialOf(JsonElement status) =>
        status.TryGetProperty("serialNumber", out var value) && value.ValueKind is JsonValueKind.Number or JsonValueKind.String
            ? IpNumberNormalizer.Normalise(value.ToString())
            : null;

    private static DateOnly? DayOf(string? value)
    {
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return day;

        return DateTimeOffset.TryParseExact(value, InstantFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var instant)
            ? Instant.FromDateTimeOffset(instant).InZone(OfficeZone).Date.ToDateOnly()
            : null;
    }
}
