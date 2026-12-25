using System.Globalization;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The one derived value that replaces a stored one: a stricter Access Permission for a stored row a load files for the first time
/// (contract row 7; uac-r2 ruling R1, 2026-12-23). It is valid only for the row version that was judged, so a caller gets the value
/// only from <see cref="For"/>, by stating the version its update is conditional on.
/// </summary>
/// <remarks>
/// <para><b>Why a type.</b> Somebody can set a stricter level between the read and the write; an unconditional update would then
/// lower it. In <see cref="InvariantRowDecision.DerivedValues"/> this is no value a writer can send, so a writer that does not know
/// it refuses the row. One that does passes the version it sends with <c>ConcurrencyBehavior.IfRowVersionMatches</c>. On a version
/// conflict the row is read and judged again, never overwritten.</para>
/// <para><b>It only raises.</b> <see cref="Of"/>, the only way to make one, refuses a level that is not stricter than the stored
/// one, a row whose version or stored level was not read, and a Create.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the plain derived value, which is fill-only. Extension: a plain
/// value carries no condition. Cost of doing nothing: an import could lower a level a person set while it ran.</para>
/// </remarks>
public sealed record RaisedAccessPermission
{
    private readonly int _level;
    private readonly string _judgedRowVersion;

    private RaisedAccessPermission(int level, string judgedRowVersion)
    {
        _level = level;
        _judgedRowVersion = judgedRowVersion;
    }

    /// <summary>The value to send in an update that is conditional on <paramref name="conditionalRowVersion"/>.</summary>
    /// <exception cref="InvalidOperationException">That is not the row version that was judged: judge the row again.</exception>
    public OptionSetValue For(string conditionalRowVersion) =>
        string.Equals(conditionalRowVersion, _judgedRowVersion, StringComparison.Ordinal)
            ? new OptionSetValue(_level)
            : throw new InvalidOperationException(
                "The Access Permission was judged on another version of the row; read and judge the row again.");

    /// <summary>The raise of <paramref name="operation"/>'s stored row to <paramref name="level"/>; null when it would not be one.</summary>
    internal static RaisedAccessPermission? Of(InvariantOperation operation, int level)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var stored = operation.ReadStored(RecordColumnSets.AccessPermissionColumn);
        var rank = stored switch
        {
            { State: StoredValueState.KnownEmpty } => AccessPermissionLevels.RankOf(null),
            { State: StoredValueState.Known, Value: OptionSetValue { Value: var current } } => AccessPermissionLevels.RankOf(current),
            _ => -1,
        };
        return rank >= 0 && AccessPermissionLevels.RankOf(level) > rank && RowVersionOf(operation.StoredRow) is { } version
            ? new RaisedAccessPermission(level, version)
            : null;
    }

    /// <summary>The value the checks see on the working row. Never a value to send: only the registry calls it
    /// (<c>RaisedAccessPermissionGuardTests</c>).</summary>
    internal OptionSetValue ForChecks() => new(_level);

    /// <inheritdoc />
    public override string ToString() => "raised Access Permission (conditional on the judged row version)";

    /// <summary>The row version as the bulk writer reads it: the SDK property, else the <c>versionnumber</c> column.</summary>
    internal static string? RowVersionOf(Entity? row)
    {
        var version = row?.RowVersion
            ?? (row is not null && row.Attributes.TryGetValue("versionnumber", out var number) && number is not null
                ? Convert.ToString(number, CultureInfo.InvariantCulture)
                : null);
        return string.IsNullOrWhiteSpace(version) ? null : version;
    }
}
