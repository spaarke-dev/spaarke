using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 "last changed by" (owner 2026-12-23; uac-r2's ten rulings of the same day): the ONE definition of
/// <c>sprk_ipright.sprk_keychangebyid</c>, the person whose change of the right's stage, key details or dates the APPLICATION wrote. An
/// application write's Modified By and audit row name the application, so every application write that changes a watched column
/// (<see cref="WatchedColumns"/>) also names the checked person (<see cref="Set"/>), or clears the name when no person made the change
/// (<see cref="Clear"/>), in the SAME request under the same row version.
/// </summary>
/// <remarks>
/// <para><b>How the audit history is read (ruling 2).</b> The audit row's own user is a person: that person made the change. It is the application:
/// the name is this column's value in that row, or, when the row does not list the column, its latest value before it. That value is empty: an
/// automatic change or an import.</para>
/// <para><b>A write that changes no watched value leaves the name (ruling 1)</b>: <see cref="Changes"/>.</para>
/// <para><b>The person</b> is the server's own <c>systemuserid</c> of the checked caller, never a request value (the column is writer-only and
/// mapping-protected, <c>RecordTableRules.Ip.cs</c>). A write made AS THE CALLER sets nothing: its audit row names them.</para>
/// <para>Enforced by: <c>IpKeyChangePersonGuardTests</c> (ArchTests), which lists every application write of a watched column.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>RecordCreatorPerson</c> stamps who a row was made for, at create only, on
/// its own tables. (2) Extension: that column never changes after create, while this one follows every change. (3) Cost of doing nothing: the audit
/// history of a right's stage and dates names the application for every change a person makes.</para>
/// </remarks>
internal static class IpKeyChangePerson
{
    /// <summary>The lookup to <c>systemuser</c> on <c>sprk_ipright</c>.</summary>
    internal const string Column = "sprk_keychangebyid";

    /// <summary>Its single-valued navigation property (case-sensitive in the Web API).</summary>
    internal const string NavigationProperty = "sprk_KeyChangeById";

    private const string UserTable = "systemuser";

    /// <summary>
    /// The columns of a right whose change this column follows: the stage, closed reason and derived status, the filing approval, the base dates,
    /// and the key fields with the parent and family links. The family stamp and the normalised numbers are derived copies of a watched column and
    /// are written with it, so they are not listed.
    /// </summary>
    internal static readonly IReadOnlySet<string> WatchedColumns = ((string[])
    [
        IpClassificationRules.StageColumn, IpStatusRules.ClosedReasonColumn, .. IpStatusRules.DerivedColumns,
        IpStageChange.UserApproverColumn, IpStageChange.ContactApproverColumn, IpStageChange.ApprovedOnColumn,
        .. IpBaseDateRule.BaseDateColumns,
        .. IpKeyFieldChange.KeyColumns(IpFamilyInvariant.RightTable),
    ]).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Names <paramref name="person"/> (the checked caller's <c>systemuserid</c>) in an application update of a right.</summary>
    /// <exception cref="ArgumentException"><paramref name="person"/> is empty: a write never goes out with an unresolved person.</exception>
    internal static void Set(IDictionary<string, object> fields, Guid person) =>
        fields[Column] = new EntityReference(UserTable, Known(person));

    /// <summary>Clears the name in an application update that no person made (call it only when the update changes a watched value).
    /// <see cref="DBNull.Value"/> clears; a <c>null</c> is skipped.</summary>
    internal static void Clear(IDictionary<string, object> fields) => fields[Column] = DBNull.Value;

    /// <summary>The Web API bind that names <paramref name="person"/> (the checked requester) in the application's create of a right.</summary>
    /// <exception cref="ArgumentException"><paramref name="person"/> is empty.</exception>
    internal static (string Key, string Value) CreateBind(Guid person) =>
        ($"{NavigationProperty}@odata.bind", $"/systemusers({Known(person):D})");

    private static Guid Known(Guid person) =>
        person != Guid.Empty ? person : throw new ArgumentException("The person who made the change must be known.", nameof(person));

    /// <summary>
    /// Whether <paramref name="fields"/> (an application update) gives any watched column another value than <paramref name="storedRow"/> (the right
    /// as read by the Web API) holds. A watched column that is not on the row was not read, so it counts as changed: the write then names the person
    /// who asked for it, and an earlier person's name is never left on it.
    /// </summary>
    internal static bool Changes(JsonElement storedRow, IReadOnlyDictionary<string, object> fields) =>
        fields.Any(f => WatchedColumns.Contains(f.Key) && !Same(storedRow, f.Key, f.Value));

    private static bool Same(JsonElement row, string column, object? value)
    {
        if (!row.TryGetProperty(column, out var stored) && !row.TryGetProperty($"_{column}_value", out stored))
            return false;

        var text = stored.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => stored.GetString(),
            _ => stored.GetRawText(),
        };
        return value switch
        {
            null or DBNull => string.IsNullOrEmpty(text),
            EntityReference reference => Guid.TryParse(text, out var id) && id == reference.Id,
            OptionSetValue option => text == option.Value.ToString(CultureInfo.InvariantCulture),
            // Date-only columns: the Web API answers yyyy-MM-dd.
            DateTime date => text is { Length: >= 10 } && text[..10] == date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => string.Equals(text, Convert.ToString(value, CultureInfo.InvariantCulture), StringComparison.Ordinal),
        };
    }
}
