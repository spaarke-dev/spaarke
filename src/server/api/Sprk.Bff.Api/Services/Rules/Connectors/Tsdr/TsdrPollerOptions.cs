namespace Sprk.Bff.Api.Services.Rules.Connectors.Tsdr;

/// <summary>
/// spaarke-rules-engine-r1 task 503 (FR-30), section <c>Rules:Connectors:Tsdr</c>: <see cref="ConnectorOptions"/> with a slower default pace.
/// The office's terms for a product are unconfirmed (U-12); the pace is a cautious default, not a quota.
/// </summary>
internal sealed class TsdrPollerOptions : ConnectorOptions
{
    public const string SectionName = "Rules:Connectors:Tsdr";

    public TsdrPollerOptions() => MinRequestIntervalMilliseconds = 1500;
}

/// <summary>The startup check of <see cref="TsdrPollerOptions"/>.</summary>
internal sealed class TsdrPollerOptionsValidator() : ConnectorOptionsValidator<TsdrPollerOptions>(TsdrPollerOptions.SectionName);
