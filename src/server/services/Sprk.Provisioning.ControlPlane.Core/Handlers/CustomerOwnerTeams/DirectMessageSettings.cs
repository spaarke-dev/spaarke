// -----------------------------------------------------------------------------
// DirectMessageSettings.cs
//
// The two BFF settings of the Direct message setup and their one value each: the names of the business unit and the owner
// team H7c sets up (CustomerOwnerTeamsProcedure.DirectMessage.cs). H9 writes both in one merge, on both slots, and is the only
// step that writes them first; H2a's redeploy keeps them with every other setting; H13 reads both slots. Here, beside H7c, so the
// settings cannot name anything but what H7c creates.
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;

namespace Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams;

/// <summary>The BFF's Direct message settings (App Service form: <c>:</c> → <c>__</c>), pinned to the BFF's keys by H7cDirectMessageSetupTests.</summary>
public static class DirectMessageSettings
{
    /// <summary>The setting naming the Direct-message business unit.</summary>
    public const string BusinessUnitName = "DirectMessage__BusinessUnitName";

    /// <summary>The setting naming the owner team in that unit.</summary>
    public const string OwnerTeamName = "DirectMessage__OwnerTeamName";

    /// <summary>Both settings with their values: written together or not at all.</summary>
    public static IReadOnlyDictionary<string, string> Values() => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [BusinessUnitName] = CustomerOwnerTeamsProcedure.DefaultDirectMessageBusinessUnitName,
        [OwnerTeamName] = CustomerOwnerRoleSet.Embedded.DirectMessage.TeamName!,
    };

    /// <summary>
    /// What a stamp holds now: production's pair when both settings are set there, null when neither is (a blank setting is not
    /// set), or why a redeploy must stop: exactly one of the two is set on a slot, the slots hold different pairs, or staging holds
    /// a pair production lacks (every step that writes the pair writes production first). A pair on production alone is fine. The
    /// text names settings and slots, never a value.
    /// </summary>
    public static (IReadOnlyDictionary<string, string>? Pair, string? Stop) Current(AppServiceSettingsReadResult.Read read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var pairs = new Dictionary<string, (string Unit, string Team)?>(StringComparer.Ordinal);
        var half = new List<string>();
        foreach (var slot in new[] { ArmAppServiceSettingsWriter.ProductionSlotName, ArmAppServiceSettingsWriter.StagingSlotName })
        {
            var (unit, team) = (ValueOf(read.Slots.GetValueOrDefault(slot), BusinessUnitName), ValueOf(read.Slots.GetValueOrDefault(slot), OwnerTeamName));
            var (hasUnit, hasTeam) = (!string.IsNullOrWhiteSpace(unit), !string.IsNullOrWhiteSpace(team));
            if (hasUnit != hasTeam)
            {
                half.Add($"on the {slot} slot {(hasUnit ? BusinessUnitName : OwnerTeamName)} is set and " +
                         $"{(hasUnit ? OwnerTeamName : BusinessUnitName)} is not");
            }
            pairs[slot] = hasUnit && hasTeam ? (unit!, team!) : null;
        }
        if (half.Count > 0)
        {
            return (null, string.Join("; ", half));
        }
        var production = pairs[ArmAppServiceSettingsWriter.ProductionSlotName];
        var staging = pairs[ArmAppServiceSettingsWriter.StagingSlotName];
        if (staging is not null && staging != production)
        {
            return (null, $"{BusinessUnitName} and {OwnerTeamName} are " + (production is null
                ? "set on the staging slot and not on the production slot"
                : "not the same on the production and staging slots"));
        }
        return (production is { } pair
            ? new Dictionary<string, string>(StringComparer.Ordinal) { [BusinessUnitName] = pair.Unit, [OwnerTeamName] = pair.Team }
            : null, null);
    }

    /// <summary>A slot's value of one setting; names are compared case-insensitively, as App Service and the BFF's configuration do.</summary>
    private static string? ValueOf(IReadOnlyDictionary<string, string>? settings, string name)
        => settings?.FirstOrDefault(s => string.Equals(s.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>
    /// The settings that are set to another value than <see cref="Values"/>, on either slot. A blank or absent setting is not
    /// one of them. Names settings and slots, never a value.
    /// </summary>
    public static IReadOnlyList<string> SetToAnotherValue(AppServiceSettingsReadResult.Read read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return
        [
            .. from slot in read.Slots
               from expected in Values()
               let value = ValueOf(slot.Value, expected.Key)
               where !string.IsNullOrWhiteSpace(value) && !string.Equals(value, expected.Value, StringComparison.Ordinal)
               select $"{expected.Key} on the {slot.Key} slot",
        ];
    }

    /// <summary>
    /// Every difference from <see cref="Values"/> on the production and staging slots (empty = both slots hold both values). A
    /// slot the read did not return is a difference. Names settings and slots, never a value.
    /// </summary>
    public static IReadOnlyList<string> Problems(AppServiceSettingsReadResult.Read read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var problems = new List<string>();
        foreach (var slot in new[] { ArmAppServiceSettingsWriter.ProductionSlotName, ArmAppServiceSettingsWriter.StagingSlotName })
        {
            var settings = read.Slots.GetValueOrDefault(slot);
            foreach (var (name, expected) in Values())
            {
                var value = ValueOf(settings, name);
                if (!string.Equals(value, expected, StringComparison.Ordinal))
                {
                    problems.Add($"DIRECT SETTING: {name} is {(string.IsNullOrWhiteSpace(value) ? "not set" : "set to another value")} on the {slot} slot.");
                }
            }
        }
        return problems;
    }
}
