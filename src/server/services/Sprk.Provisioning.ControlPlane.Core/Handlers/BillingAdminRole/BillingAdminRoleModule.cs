// -----------------------------------------------------------------------------
// BillingAdminRoleModule.cs
//
// P3 (H11c) — DI registration of the Billing Administrator role handler and its Dataverse seam (the per-handler module
// pattern of GuestExternalFlagModule, so the Worker's Program.cs gains one line). The keyed IProvisioningHandler forwarder
// is in HandlerDispatchRegistrationModule; HandlerRegistrationCompletenessTests resolves it from the real Worker
// composition root.
//
// Depends on what the host already registers: EnvVarValuesOptions and WorkerDataverseCredentialFactory (H7/H7b — the
// seam signs in as the BFF app registration, exactly as H7b), IGuestSystemUserStore (H11b's module — the flagged-user
// list, as the L2 Worker), IAppServiceSettingsReader (H4b's ArmAppServiceSettingsWriter) and TimeProvider. No new option,
// app setting or secret.
//
// §11 justification — IBillingAdminRoleDataverse. Existing: H7b's ISecureRecordSetupDataverse (the same calls, identity and
// record types) and its DataverseWebApiSecureRecordSetup, which implements this seam too. Extension: H11c needs 14 of
// H7b's ~60 members plus three reads; taking H7b's whole seam would hand the role step create-role, create-team and
// org-settings writes it must never make (P3 build decision 5: L2 never creates the role), so a narrow interface on the
// same implementation is the extension. Cost of doing nothing: every stamp needs the Billing Administrator script run by
// hand after every release import, behind a person's -FlaggedUserPlacementConfirmed (uac-r2 condition 6).
// IGuestSystemUserStore.ListFlaggedExternalSystemUsersAsync (in H11b's store): the flag column may be named only in that
// file (NoUnclassifiedGuestFlagPathGuardTests), so the flagged-user read is added there rather than to this seam.
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

namespace Sprk.Provisioning.ControlPlane.Handlers.BillingAdminRole;

/// <summary>Registers <see cref="H11cBillingAdminRoleHandler"/> and <see cref="IBillingAdminRoleDataverse"/>.</summary>
public static class BillingAdminRoleModule
{
    /// <summary>Adds H11c's handler and its Dataverse seam (H7b's Web API implementation and named HttpClient).</summary>
    public static IServiceCollection AddH11cBillingAdminRoleHandler(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpClient(DataverseWebApiSecureRecordSetup.HttpClientName).RemoveAllLoggers(); // request paths carry systemuser ids (D15)
        services.AddScoped<IBillingAdminRoleDataverse, DataverseWebApiSecureRecordSetup>();
        services.AddScoped<H11cBillingAdminRoleHandler>();
        return services;
    }
}
