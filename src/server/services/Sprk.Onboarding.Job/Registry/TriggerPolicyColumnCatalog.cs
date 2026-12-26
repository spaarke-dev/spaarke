using System.Collections.Frozen;
using System.Globalization;
using Spaarke.Dataverse.Onboarding;

namespace Sprk.Onboarding.Job.Registry;

/// <summary>
/// The columns a trigger policy may test, as the table descriptors state them (owner D-ON-23; task 040's
/// <see cref="ITriggerPolicyColumnCatalog"/>). Every table with a descriptor is in the catalog, also one whose descriptor has no
/// <c>triggerPolicy</c> block: a policy can make all its rows live or baseline them, and can test no column of it.
/// </summary>
public sealed class TriggerPolicyColumnCatalog : ITriggerPolicyColumnCatalog
{
    private readonly TableDescriptorRegistry _descriptors;
    private readonly FrozenDictionary<string, IReadOnlyDictionary<string, TriggerPolicyColumnKind>> _columns;

    public TriggerPolicyColumnCatalog(TableDescriptorRegistry descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        _descriptors = descriptors;
        _columns = descriptors.All.ToFrozenDictionary(d => d.Table, d => KindsOf(d.TriggerPolicy ?? new TriggerPolicyFacts()), StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public IEnumerable<string> Tables => _descriptors.Tables;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, TriggerPolicyColumnKind>? ColumnsOf(string table) => _columns.GetValueOrDefault(table);

    /// <inheritdoc />
    public TriggerPolicyPresetDefaults? PresetDefaults(string table) =>
        _descriptors.Find(table)?.TriggerPolicy is { } policy
            ? new TriggerPolicyPresetDefaults(Codes(policy.ActiveStatusCodes), Codes(policy.InactiveStatusCodes), policy.RecordDateColumn)
            : null;

    private static string[] Codes(IEnumerable<int> codes) => [.. codes.Select(code => code.ToString(CultureInfo.InvariantCulture))];

    private static IReadOnlyDictionary<string, TriggerPolicyColumnKind> KindsOf(TriggerPolicyFacts policy) =>
        policy.PolicyColumns.ToFrozenDictionary(
            column => column,
            column => column == policy.StatusColumn ? TriggerPolicyColumnKind.Status
                : policy.CodeColumns.Contains(column, StringComparer.Ordinal) ? TriggerPolicyColumnKind.Code
                : TriggerPolicyColumnKind.Date,
            StringComparer.Ordinal);
}
