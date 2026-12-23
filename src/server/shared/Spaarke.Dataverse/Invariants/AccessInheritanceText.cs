using System.Text.Json;
using System.Text.Json.Serialization;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The stored text of an access record (<see cref="RecordColumnSets.DocumentAccessRecordColumn"/>): what a row's Access Permission
/// was last derived from. The one shape, writer and reader (spaarke-data-onboarding-r1 task 015 slice 4d-3), moved unchanged from
/// the BFF's <c>AccessInheritance</c>, whose <c>Serialize</c> and <c>Parse</c> call it.
/// </summary>
/// <remarks>
/// <para><b>What stays in the BFF.</b> The rules for what is a row's own and what it inherits, and the two markers on an own value
/// (provisional, until-return) with their factories and guards. <see cref="Write"/> takes markers only because the BFF's record
/// can carry them: <c>AccessInheritanceTextWriterGuardTests</c> holds its callers to the BFF's <c>Serialize</c> and
/// <see cref="PlainInherited"/>.</para>
/// <para><b>What a load writes.</b> Only <see cref="PlainInherited"/>: the row's real parents and the level they give it, no own
/// value, neither marker.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's private stored shape, which this is. Extension: the
/// onboarding job cannot reference the BFF. Cost of doing nothing: a migrated row whose parent loosens before the reconcile job
/// first reads it keeps the stricter level for good.</para>
/// </remarks>
public static class AccessInheritanceText
{
    private const int Version = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>The stored shape. A marker is written only when true, so every other record's text has none; a text without one
    /// reads as not marked, and the version stays 1.</summary>
    private sealed record Stored(
        int V, IReadOnlyList<string>? Parents, bool FloorSecure, int FloorPermission, bool OwnSecure, int? OwnPermission,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool OwnProvisional,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool OwnUntilReturn);

    /// <summary>The column's text for <paramref name="facts"/>.</summary>
    public static string Write(AccessInheritanceFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return JsonSerializer.Serialize(
            new Stored(
                Version, facts.Parents, facts.FloorSecure, facts.FloorPermission, facts.OwnSecure, facts.OwnPermission,
                facts.OwnProvisional, facts.OwnUntilReturn),
            Json);
    }

    /// <summary>The facts in <paramref name="text"/>: <c>(null, false)</c> when there are none yet, <c>(null, true)</c> when it
    /// cannot be read: not JSON, another version, a level that is not known, a marker that is not a JSON boolean, or an
    /// until-return marker on anything but an own Restricted without the provisional one.</summary>
    public static (AccessInheritanceFacts? Value, bool Unreadable) Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, false);
        }

        try
        {
            var stored = JsonSerializer.Deserialize<Stored>(text, Json);
            if (stored is null || stored.V != Version || stored.Parents is null
                || AccessPermissionLevels.RankOf(stored.FloorPermission) < 0
                || (stored.OwnPermission is { } own && AccessPermissionLevels.RankOf(own) < 0)
                || (stored.OwnUntilReturn
                    && (stored.OwnProvisional || stored.OwnPermission != AccessPermissionLevels.Restricted)))
            {
                return (null, true);
            }

            return (new AccessInheritanceFacts(
                stored.Parents, stored.FloorSecure, stored.FloorPermission, stored.OwnSecure, stored.OwnPermission,
                stored.OwnProvisional, stored.OwnUntilReturn), false);
        }
        catch (JsonException)
        {
            return (null, true);
        }
    }

    /// <summary>The record's parent list: "table:id" per parent, distinct, in ordinal order.</summary>
    public static IReadOnlyList<string> ParentList(IEnumerable<(string Table, Guid Id)> parents)
    {
        ArgumentNullException.ThrowIfNull(parents);
        return parents
            .Select(p => $"{p.Table.Trim().ToLowerInvariant()}:{p.Id:D}")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The text of a row that only inherits: its filing parents and the level they give it.</summary>
    /// <exception cref="ArgumentException">There is no parent, or <paramref name="level"/> is no known level.</exception>
    public static string PlainInherited(IReadOnlyCollection<(string Table, Guid Id)> parents, int level)
    {
        ArgumentNullException.ThrowIfNull(parents);
        if (parents.Count == 0)
        {
            throw new ArgumentException("A row that inherits has a filing parent.", nameof(parents));
        }

        if (AccessPermissionLevels.RankOf(level) < 0)
        {
            throw new ArgumentException("The level is not Standard, Limited or Restricted.", nameof(level));
        }

        return Write(new AccessInheritanceFacts(ParentList(parents), false, level, false, null, false, false));
    }
}

/// <summary>The facts an access record holds (<see cref="AccessInheritanceText"/>).</summary>
/// <param name="Parents">The filing parents, "table:id".</param>
/// <param name="FloorSecure">Whether a parent was Secure (work assignments and projects only).</param>
/// <param name="FloorPermission">The level the parents gave.</param>
/// <param name="OwnSecure">Whether the Secure flag is the row's own (work assignments and projects only).</param>
/// <param name="OwnPermission">The row's own level, or null when it follows its parents.</param>
/// <param name="OwnProvisional">The own value is the save-time Restricted of an email that could not be identified.</param>
/// <param name="OwnUntilReturn">The own value is the hold an intake harness lifts at the request's Return.</param>
public sealed record AccessInheritanceFacts(
    IReadOnlyList<string> Parents, bool FloorSecure, int FloorPermission, bool OwnSecure, int? OwnPermission,
    bool OwnProvisional, bool OwnUntilReturn);
