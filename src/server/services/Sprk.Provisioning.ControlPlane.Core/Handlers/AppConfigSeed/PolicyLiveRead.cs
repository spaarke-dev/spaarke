// -----------------------------------------------------------------------------
// PolicyLiveRead.cs
//
// The read-side constants and the picklist-metadata parse for the live ontology policy tables (sprk_policy, sprk_policyversion), extracted
// so a read-only check (H13's PolicyConfigurationVerifier) reads the rows exactly as the H12b policy seeder does. Pure: no HTTP, no state.
//
// DataverseWebApiPolicySeeder reads through these same members, so the seed and the check cannot select different columns or parse
// option sets differently. One difference is deliberate: the seeder treats an empty option set as an empty map (every label then fails),
// while the check treats it as unreadable (Inconclusive).
//
// RULE DOMAINS: sprk_policy is shared by the rule domains (sprk_domain, see RuleDomains). PolicySelect reads sprk_domain, and
// ForeignDomain is the one classification of a row read with it: null for an Ontology policy (ours), otherwise the live value named.
// -----------------------------------------------------------------------------

using System.Text.Json;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>Columns, queries and the option-set parse of the live policy tables (see the file header).</summary>
internal static class PolicyLiveRead
{
    /// <summary><c>sprk_policydomain</c> Docketing (reserved): named in a message only, never ours.</summary>
    private const int DocketingDomain = 100000002;

    /// <summary>The Dataverse Web API root, relative to the environment URL.</summary>
    internal const string Api = "/api/data/v9.2/";

    /// <summary>The sprk_policy columns a read selects (the seeder's PolicySelect), with the rule domain (<see cref="RuleDomains.PolicyDomainColumn"/>).</summary>
    internal const string PolicySelect =
        "sprk_policyid,sprk_name,sprk_policycode,sprk_shortname,sprk_lane,sprk_subjecttype,sprk_worktype,sprk_severity,sprk_priority," +
        "sprk_countstowardsuppression,sprk_enabled,statecode,_sprk_currentversion_value,_ownerid_value," + RuleDomains.PolicyDomainColumn;

    /// <summary>The sprk_policyversion columns a read selects (the seeder's VersionSelect).</summary>
    internal const string VersionSelect =
        "sprk_policyversionid,sprk_name,_sprk_policy_value,sprk_versionnumber,sprk_ruletype,sprk_rulebody,sprk_shortheadline," +
        "sprk_messagetemplate,sprk_proposedaction,sprk_decisionplan,sprk_inforcefrom,sprk_inforceto,statecode,_ownerid_value";

    /// <summary>The five picklist columns the policy definitions use (the seeder's OptionMaps.Columns).</summary>
    internal static readonly (string Entity, string Column)[] OptionColumns =
    [
        ("sprk_policy", "sprk_lane"),
        ("sprk_policy", "sprk_subjecttype"),
        ("sprk_policy", "sprk_worktype"),
        ("sprk_policy", "sprk_severity"),
        ("sprk_policyversion", "sprk_ruletype"),
    ];

    /// <summary>The metadata request of one picklist column, relative to <see cref="Api"/>.</summary>
    internal static string OptionMetadataPath(string entity, string column)
        => $"EntityDefinitions(LogicalName='{entity}')/Attributes(LogicalName='{column}')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata" +
           "?$select=LogicalName&$expand=OptionSet($select=Options)";

    /// <summary>
    /// The rule domain of a sprk_policy row read with <see cref="PolicySelect"/>: null when it is an Ontology policy
    /// (<see cref="RuleDomains.IsOntologyPolicy"/>: empty or Ontology), otherwise its live sprk_domain named for a message, e.g.
    /// "100000000 (Billing)". Such a row belongs to another rule domain: the seeder never writes it and the check never passes it.
    /// </summary>
    internal static string? ForeignDomain(JsonElement policyRow)
    {
        if (RuleDomains.IsOntologyPolicy(policyRow))
        {
            return null;
        }

        if (policyRow.ValueKind != JsonValueKind.Object || !policyRow.TryGetProperty(RuleDomains.PolicyDomainColumn, out var value))
        {
            return $"unreadable (the row is a JSON {policyRow.ValueKind})";
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var domain))
        {
            return $"{value.GetRawText()} (a JSON {value.ValueKind}, not a sprk_policydomain value)";
        }

        var name = domain switch
        {
            RuleDomains.PolicyDomainBilling => "Billing",
            DocketingDomain => "Docketing, reserved",
            _ => "not a known sprk_policydomain value",
        };
        return $"{domain.ToString(System.Globalization.CultureInfo.InvariantCulture)} ({name})";
    }

    /// <summary>
    /// The label -> value map of a picklist metadata response (case-insensitive labels), or null when the response carries no option set
    /// or no option at all (unreadable: a picklist always has options).
    /// </summary>
    internal static Dictionary<string, int>? ParseOptions(JsonElement metadata)
    {
        if (!metadata.TryGetProperty("OptionSet", out var optionSet) || optionSet.ValueKind != JsonValueKind.Object
            || !optionSet.TryGetProperty("Options", out var options) || options.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in options.EnumerateArray())
        {
            if (option.TryGetProperty("Value", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
                && option.TryGetProperty("Label", out var label) && label.ValueKind == JsonValueKind.Object
                && label.TryGetProperty("UserLocalizedLabel", out var localized) && localized.ValueKind == JsonValueKind.Object
                && localized.TryGetProperty("Label", out var text) && text.GetString() is { Length: > 0 } labelText)
            {
                map.TryAdd(labelText, number);
            }
        }

        return map.Count == 0 ? null : map;
    }
}
