using System.Globalization;
using System.Text.Json;
using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using IpNumberNormalizer = Sprk.Bff.Api.Services.Ip.IpNumberNormalizer;

namespace Sprk.Bff.Api.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 502: reads an ODP transactions response and maps one event to a candidate signal through the signal map. Pure.
/// </summary>
/// <remarks>
/// <para><b>Tolerant reader.</b> The response shape (<c>patentFileWrapperDataBag[].eventDataBag[]</c> with <c>eventCode</c> and
/// <c>eventDate</c>) is taken from a third-party mirror of the office's specification: unknown fields are ignored, an item without a usable
/// code or date is counted and left out, and a response without the expected bags is a failure (a shape change must be seen).</para>
/// <para>A bag is read only when it names the asked application number. A bag that names none, or one that is not text, is a failure, and so
/// is a response with no bag for the number: an empty history is only a matching bag with no events.</para>
/// </remarks>
internal static class OdpEventMapper
{
    internal const string Office = "US";
    internal const string SignalSource = "USPTO_PATENTS";
    internal const string ShapeCode = "odp.response_shape";

    /// <summary>The longest event code taken (the office's codes are short).</summary>
    internal const int MaxCodeLength = 50;

    internal static ConnectorFetch Parse(string body, string applicationNumber)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("patentFileWrapperDataBag", out var wrappers)
                || wrappers.ValueKind != JsonValueKind.Array)
            {
                return ConnectorFetch.Of(ConnectorFetchState.Failed, ShapeCode);
            }

            var events = new List<OfficeEvent>();
            var malformed = 0;
            var matched = false;
            foreach (var wrapper in wrappers.EnumerateArray())
            {
                if (wrapper.ValueKind != JsonValueKind.Object || Text(wrapper, "applicationNumberText") is not { } number)
                    return ConnectorFetch.Of(ConnectorFetchState.Failed, ShapeCode);

                if (IpNumberNormalizer.Normalise(number) != applicationNumber)
                    continue;
                matched = true;

                if (!wrapper.TryGetProperty("eventDataBag", out var items) || items.ValueKind != JsonValueKind.Array)
                    return ConnectorFetch.Of(ConnectorFetchState.Failed, ShapeCode);

                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object
                        && Text(item, "eventCode")?.Trim() is { Length: > 0 and <= MaxCodeLength } code
                        && DateOnly.TryParseExact(Text(item, "eventDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    {
                        events.Add(new OfficeEvent(code, date));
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

    /// <summary>
    /// The candidate signal of one event, or null when the signal map does not place it. An ambiguous entry keeps the map's red trust, so the
    /// gate puts it in the manual queue; the gate alone decides the band.
    /// </summary>
    internal static CandidateSignal? ToSignal(SignalMapResolver resolver, WatchedAsset asset, OfficeEvent officeEvent, CandidateSource source)
    {
        var resolution = resolver.Resolve(new SignalInput(
            Office,
            LocalDate.FromDateOnly(officeEvent.Date),
            Source: SignalSource,
            IpType: asset.IpType,
            FilingTypeCode: asset.FilingTypeCode,
            Code: officeEvent.Code,
            CodeKind: SignalMapKind.TransactionCode));

        return resolution.Entry is not { } entry
            ? null
            : new CandidateSignal
            {
                Source = source,
                RightId = asset.RightId,
                RightMatch = asset.SharedNumber ? RightMatch.Weak : RightMatch.Exact,
                Resolution = new CandidateResolution(entry.ActionTypeCode, ResolutionMethod.Code),
                OfficeDate = officeEvent.Date,
                Trust = resolution.Trust,
            };
    }

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
