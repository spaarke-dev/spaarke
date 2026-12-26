using System.Text.Json;
using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>
/// spaarke-rules-engine-r1 task 502 (shared with TSDR by task 503): maps one office event to a candidate signal through the signal map, and the
/// small reading helper the offices' response readers share. Pure.
/// </summary>
internal static class ConnectorSignal
{
    /// <summary>The longest event code taken (the offices' codes are short).</summary>
    internal const int MaxCodeLength = 50;

    /// <summary>
    /// The candidate signal of one event, or null when the signal map does not place it. An ambiguous entry keeps the map's red trust, so the
    /// gate puts it in the manual queue; the gate alone decides the band.
    /// </summary>
    internal static CandidateSignal? Of(
        SignalMapResolver resolver, ConnectorFeed feed, WatchedAsset asset, OfficeEvent officeEvent, CandidateSource source)
    {
        var resolution = resolver.Resolve(new SignalInput(
            feed.Office,
            LocalDate.FromDateOnly(officeEvent.Date),
            Source: feed.SignalSource,
            IpType: asset.IpType,
            FilingTypeCode: asset.FilingTypeCode,
            Code: officeEvent.Code,
            CodeKind: SignalMapKind.TransactionCode,
            Title: officeEvent.Wording));

        return resolution.Entry is not { } entry
            ? null
            : new CandidateSignal
            {
                Source = source,
                RightId = asset.RightId,
                RightMatch = asset.SharedNumber ? RightMatch.Weak : RightMatch.Exact,
                Resolution = new CandidateResolution(
                    entry.ActionTypeCode, entry.SignalKind == SignalMapKind.TitlePhrase ? ResolutionMethod.Title : ResolutionMethod.Code),
                OfficeDate = officeEvent.Date,
                Trust = resolution.Trust,
            };
    }

    /// <summary>A text property, or null when it is missing or not text.</summary>
    internal static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
