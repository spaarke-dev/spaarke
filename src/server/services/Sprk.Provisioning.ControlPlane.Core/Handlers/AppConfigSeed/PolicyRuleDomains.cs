// -----------------------------------------------------------------------------
// PolicyRuleDomains.cs
//
// #2300: the sprk_policy.sprk_domain allowlist for the control plane's Web API reads. A PORT, not a new rule: the rule is the BFF's
// RuleDomains.IsOntologyPolicy (src/server/api/Sprk.Bff.Api/Services/Signals/RuleDomain.cs, ebilling-r1 task 070 / ontology-r1 review
// of task 019). sprk_policy is shared by the rule domains (global choice sprk_policydomain: Billing 100000000, Ontology 100000001,
// Docketing 100000002, spaarke-rules-engine-r1 task 302); an Ontology reader treats a row as its own only when sprk_domain is EMPTY (no backfill: empty reads as
// Ontology) or Ontology. Billing, Docketing and any value added later are excluded, and so is a value of the wrong type (fail closed).
//
// WHY A COPY: the control plane has no project reference to the BFF, and the BFF's RuleDomains works on Xrm SDK types (Entity,
// OptionSetValue, QueryExpression); this reads a Dataverse Web API JSON row. Keep the two in step: a change to the allowlist there is a
// change here.
//
// The class keeps the BFF's name so the model 7.2 ratchet (tests/Spaarke.ArchTests/CurrentVersionReaderRatchetTests.cs) sees every
// reader of sprk_currentversion here apply it.
// -----------------------------------------------------------------------------

using System.Text.Json;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>The <c>sprk_policy.sprk_domain</c> allowlist of an Ontology reader, over a Web API row (see the file header).</summary>
internal static class RuleDomains
{
    /// <summary>The <c>sprk_policy</c> column holding the global choice <c>sprk_policydomain</c>.</summary>
    internal const string PolicyDomainColumn = "sprk_domain";

    /// <summary><c>sprk_policydomain</c> Billing.</summary>
    internal const int PolicyDomainBilling = 100000000;

    /// <summary><c>sprk_policydomain</c> Ontology. Empty reads as this value.</summary>
    internal const int PolicyDomainOntology = 100000001;

    /// <summary><c>sprk_policydomain</c> Docketing (spaarke-rules-engine-r1 task 302). Never an Ontology policy; named in messages only.</summary>
    internal const int PolicyDomainDocketing = 100000002;

    /// <summary>
    /// True when the row's <c>sprk_domain</c> is absent, JSON null or the number Ontology (100000001). Any other number, or any other
    /// JSON kind, is not an Ontology policy (fail closed); so is a row that is not a JSON object. The reader must select
    /// <see cref="PolicyDomainColumn"/>.
    /// </summary>
    internal static bool IsOntologyPolicy(JsonElement policyRow)
    {
        if (policyRow.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!policyRow.TryGetProperty(PolicyDomainColumn, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var domain) && domain == PolicyDomainOntology;
    }
}
