// -----------------------------------------------------------------------------
// DocumentPointerSettingsModule.cs
//
// #4203 item 2 (H9b) — DI registration of the document-pointer settings handler and its Dataverse reader. The keyed
// IProvisioningHandler forwarder is in HandlerDispatchRegistrationModule.
//
// Depends on what the host already registers: H4b's IAppServiceSettingsWriter / IAppServiceSettingsReader, H9's
// ISlotStickyNameWriter, IHealthProbe and BffDeployOptions, H11's options (the reader's timeout),
// TransientHttpRetryHandler and TimeProvider. No new option, app setting or secret.
//
// §11 justification — H9b. Existing: H4b (writes settings before the solution import, with no Dataverse client), H9 (a
// failed check there would make a resume repeat the deploy) and H11b (guests; its gates would hold this step up).
// Extension: none of them can run this check at the right time, so it is its own small step. Cost of doing nothing: no
// step would keep the settings in place on a stamp, or report what a person still has to do.
// §11 justification — IDocumentPointerDataverseReader. Existing: H11b's IExternalAccessSwitchDataverseReader (metadata and
// $top=1 probes). Extension: a full paged pass over documents has a different reason to change. Cost of doing nothing: the
// settings could only be written without the check they stand for.
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Infrastructure.Http;

namespace Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings;

/// <summary>Registers <see cref="H9bDocumentPointerSettingsHandler"/> and its reader.</summary>
public static class DocumentPointerSettingsModule
{
    /// <summary>Adds H9b's handler and its Dataverse reader.</summary>
    public static IServiceCollection AddH9bDocumentPointerSettingsHandler(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpClient<IDocumentPointerDataverseReader, DataverseWebApiDocumentPointerReader>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>()
            .RemoveAllLoggers(); // request paths carry a systemuser id and skip tokens (D15)
        services.AddScoped<H9bDocumentPointerSettingsHandler>();
        return services;
    }
}
