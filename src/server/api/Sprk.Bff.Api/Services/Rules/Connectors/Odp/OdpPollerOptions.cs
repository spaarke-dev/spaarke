namespace Sprk.Bff.Api.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 502 (FR-30), section <c>Rules:Connectors:Odp</c>. The office's terms and quota for a product are unconfirmed
/// (U-12), so the defaults of <see cref="ConnectorOptions"/> hold.
/// </summary>
internal sealed class OdpPollerOptions : ConnectorOptions
{
    public const string SectionName = "Rules:Connectors:Odp";
}

/// <summary>The startup check of <see cref="OdpPollerOptions"/>.</summary>
internal sealed class OdpPollerOptionsValidator() : ConnectorOptionsValidator<OdpPollerOptions>(OdpPollerOptions.SectionName);
