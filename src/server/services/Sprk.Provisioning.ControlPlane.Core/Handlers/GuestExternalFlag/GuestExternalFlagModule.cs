// -----------------------------------------------------------------------------
// GuestExternalFlagModule.cs
//
// P2 B (H11b) — DI registration of the Model 1 guest external flag handler and its two typed-HttpClient seams (the
// per-handler module pattern of CustomerOwnerTeamsModule, so the Worker's Program.cs gains one line). The keyed
// IProvisioningHandler forwarder is in HandlerDispatchRegistrationModule; HandlerRegistrationCompletenessTests resolves it
// from the real Worker composition root.
//
// No new option, app setting or secret: the timeouts are H11's (H11UserProvisioningOptions — the same identity, the
// same environment), ReservedTenantsOptions is the host's, and TransientHttpRetryHandler is registered by the host.
//
// §11 justification — Existing: H11's DataverseWebApiGuestUserWriter and GraphRest* seams (same identity and idiom).
// Extension: H11's writer creates users and assigns roles; flagging is a separate step after H11 (its own DAG node, its
// own gate and clean-pass record), so it gets its own small seams rather than widening H11's. Cost of doing nothing: on a
// Model 1 stamp an outsider guest keeps a blank sprk_isexternal (= internal) until someone runs the script by hand.
//
// P2-C §11 — IExternalAccessSwitchDataverseReader. Existing: H11b's guest store (systemusers only) and the scripts
// Set-AccessMarkerFieldSecurity.ps1 -Verify (IsSecured) — no L2 seam reads business rows or attribute metadata for a
// freshness or field-security decision. Extension: widening the guest store would give a systemuser store metadata and
// business-table reads with a different reason to change; this is a small read-only seam beside it, on the same identity
// and idiom. Cost of doing nothing: H11b could not prove a stamp fresh or the marker lock in place, so it could only
// never write the switches (every stamp by hand) or write them unproven.
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Infrastructure.Http;

namespace Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;

/// <summary>Registers <see cref="H11bGuestExternalFlagHandler"/> and its seams.</summary>
public static class GuestExternalFlagModule
{
    /// <summary>Adds H11b's handler, its Dataverse store and its Graph domain resolver.</summary>
    public static IServiceCollection AddH11bGuestExternalFlagHandler(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpClient<IGuestSystemUserStore, DataverseWebApiGuestSystemUserStore>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        services.AddHttpClient<IDomainTenantResolver, GraphRestDomainTenantResolver>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        // P2-C: the read-only Dataverse checks before the external-access switch write. The switch write itself goes
        // through H4b's IAppServiceSettingsWriter / IAppServiceSettingsReader (registered by the host with H4b).
        services.AddHttpClient<IExternalAccessSwitchDataverseReader, DataverseWebApiExternalAccessSwitchReader>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        services.AddScoped<H11bGuestExternalFlagHandler>();
        return services;
    }
}
