// -----------------------------------------------------------------------------
// EbillingIntakeRule.cs
//
// The rule for the OPTIONAL intake value ebillingEnabled (closes #2232 per-stamp eBilling file store and #1915 /
// ebilling-r1 DEF-001 Content Understanding), in ONE place: POST /api/runs applies it (400 before anything is
// written) and H2a applies it again before it sends customer.bicep's deployEbilling.
//
// MODEL 2 IS REFUSED. H12a sets up the stamp's Content Understanding analyzers over the data plane as the L2 identity,
// which needs a data-action role (Content Understanding Contributor) on the account. customer.bicep can grant it only
// on a Model 1 stamp (controlPlaneUamiPrincipalId is sent for Model 1 only: a Model 2 stamp is in the customer's
// tenant, where a role assignment cannot name a Spaarke-tenant principal). The Model 2 path for every other stamp
// resource is Spaarke's Lighthouse delegation, and Azure Lighthouse does not support roles with DataActions
// (https://learn.microsoft.com/azure/lighthouse/concepts/tenants-users-roles#role-support-for-azure-lighthouse) — so a
// Model 2 eBilling stamp could be deployed but never get its analyzers. Refused at intake instead of after H0-H11.
//
// §11 justification — existing: OpenAiMonthlyLimitRule (same shape: one optional intake value, shared by the endpoint
// and a handler). Extension rejected: a different value and rule. Cost of doing nothing: a Model 2 run would build a
// stamp whose eBilling can never work, and a typo ('True', 'yes') would silently mean "no eBilling".
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Models;

namespace Sprk.Provisioning.ControlPlane.Core.Models;

/// <summary>The rule for the optional <c>ebillingEnabled</c> intake value.</summary>
public static class EbillingIntakeRule
{
    /// <summary>Rejection code: present but not exactly <c>true</c> or <c>false</c>.</summary>
    public const string InvalidRejectionCode = "intake-ebilling-enabled-invalid";

    /// <summary>Rejection code: <c>true</c> on a Model 2 run (no Model 2 path for the analyzer setup).</summary>
    public const string Model2UnsupportedRejectionCode = "intake-ebilling-model2-unsupported";

    /// <summary>
    /// Absent or empty = no eBilling. Otherwise exactly <c>true</c> or <c>false</c> (lower case, like
    /// <c>secureRecordSetupDryRun</c>). <c>true</c> is refused unless <paramref name="tenancyModel"/> is Model 1.
    /// </summary>
    public static EbillingIntakeOutcome Validate(string? tenancyModel, IDictionary<string, string>? nonSecretParameters)
    {
        string? value = null;
        nonSecretParameters?.TryGetValue(IntakeParameterCatalog.EbillingEnabled, out value);
        if (string.IsNullOrEmpty(value) || string.Equals(value, "false", StringComparison.Ordinal))
        {
            return new EbillingIntakeOutcome.Valid(false);
        }
        if (!string.Equals(value, "true", StringComparison.Ordinal))
        {
            var echo = value.Length > 16 ? value[..16] + "…" : value;
            return new EbillingIntakeOutcome.Invalid(InvalidRejectionCode,
                $"'{IntakeParameterCatalog.EbillingEnabled}' is '{echo}'; it must be 'true' or 'false' (exact, lower case). " +
                "Omit it for no eBilling.");
        }
        if (!TenancyModelParser.TryParse(tenancyModel, out var model) || model != TenancyModel.Model1)
        {
            return new EbillingIntakeOutcome.Invalid(Model2UnsupportedRejectionCode,
                $"'{IntakeParameterCatalog.EbillingEnabled}' = 'true' is supported for Model 1 stamps only (tenancyModel is " +
                $"'{tenancyModel}'). The Content Understanding analyzer setup (H12a) needs a data-action role for the L2 " +
                "identity on the stamp's account, which a Model 2 stamp cannot grant: a role assignment in the customer's " +
                "tenant cannot name Spaarke's principal, and Azure Lighthouse does not support roles with DataActions. " +
                "Omit it, or set it to 'false'.");
        }
        return new EbillingIntakeOutcome.Valid(true);
    }
}

/// <summary>Result of <see cref="EbillingIntakeRule.Validate"/>.</summary>
public abstract record EbillingIntakeOutcome
{
    private EbillingIntakeOutcome()
    {
    }

    /// <summary>Usable: <paramref name="Enabled"/> is the opt-in.</summary>
    public sealed record Valid(bool Enabled) : EbillingIntakeOutcome;

    /// <summary>Present but unusable.</summary>
    public sealed record Invalid(string RejectionCode, string Diagnostic) : EbillingIntakeOutcome;
}
