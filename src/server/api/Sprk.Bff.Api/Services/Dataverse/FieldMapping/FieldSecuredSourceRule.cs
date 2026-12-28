using System.Text.Json;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;

namespace Sprk.Bff.Api.Services.Dataverse.FieldMapping;

/// <summary>
/// The field-secured SOURCE rule of field mapping (owner 2026-10-27 boundary 3, task 064 on create, DI-051 / #3258 on push;
/// narrowed by the owner 2026-11-26, task 065): a value read from a field-secured source column is not copied by field mapping
/// unless the row it is copied into is filed under the source. A rule that reads such a column is not applied and the column it
/// would have filled is named in a warning. Anything other than an explicit <c>IsSecured == false</c> counts as secured (fail
/// closed).
/// </summary>
/// <remarks>
/// <para>Lifted only for rows filed under the source: on create, when the mapping source is the new row's filing parent (table
/// and id); on push, for rows filed under the source by a listed Filing edge (family mode, or an ordinary push whose parent
/// lookup is that edge's column). Other related rows keep the rule. Task 067 (owner 2026-11-27): a lifted value is read past the
/// caller's column view too (<see cref="MappingSourceCallerMask.ApplyOrLiftForFilingParentAsync"/>; the push's app-only read of
/// the one source row), after the caller's Read on the source record, so it copies whether or not the caller can read the
/// column; a copied value is then readable by whoever can read the target column.</para>
/// <para>The Repair pass (system principal) copies a field-secured column of the row's filing parent too (task 067).</para>
/// <para>On every surface the <see cref="AccessModelSourceColumns"/> keep the caller's view (create, send, push) or the
/// not-copied rule (Repair).</para>
/// <para>The ONE definition, asked by both writers that apply mapping rules: the unified create (<c>RecordCreationService</c>,
/// step 3) and the field-mapping push (<c>FieldMappingEndpoints.PushFieldMappingsAsync</c>, step 2a).
/// <c>FieldSecuredSourceRuleGuardTests</c> keeps both on it and keeps a second copy of the predicate out of the field-mapping
/// sources.</para>
/// <para>Pure: it reads nothing. Each writer reads its source table's attribute metadata (<c>IsSecured</c>) as the caller and
/// hands the answer here.</para>
/// </remarks>
internal static class FieldSecuredSourceRule
{
    /// <summary>The metadata property this rule reads.</summary>
    internal const string IsSecuredProperty = "IsSecured";

    /// <summary>Why a value copied from a field-secured source column is not written: words for the caller, never the value.</summary>
    internal const string NotCopiedReason = "the column it would be copied from is field-secured";

    /// <summary>
    /// DI-052 (#3280): why a value is not copied from a source column the table's metadata does not name at all (a rule aimed
    /// at a column that does not exist, or was renamed). Nothing is copied, as for a field-secured column (fail closed); only
    /// the words differ, so the caller is not told a missing column is field-secured.
    /// </summary>
    internal const string SourceColumnNotFoundReason = "the column it would be copied from was not found";

    /// <summary>
    /// The answer of the source table's attribute metadata for the columns the rules read. <see cref="Secured"/> is every column
    /// that is NOT copied (an explicit or unstated <c>IsSecured</c>, and every column the answer does not name: fail closed);
    /// <see cref="NotFound"/> is the subset of those the answer does not name. It decides the words only, never what is copied.
    /// </summary>
    internal sealed record SourceColumnSecurity(IReadOnlySet<string> Secured, IReadOnlySet<string> NotFound);

    /// <summary>
    /// The words for the column <paramref name="targetColumn"/> that the not-copied <paramref name="securedSourcedRules"/> would
    /// have filled: <see cref="SourceColumnNotFoundReason"/> when every source column that kept them from being copied is missing
    /// from the metadata, otherwise <see cref="NotCopiedReason"/> (field-secured, or its security unstated). Pure.
    /// </summary>
    internal static string NotCopiedReasonFor(
        IEnumerable<FieldMappingRuleEntity> securedSourcedRules, string targetColumn, SourceColumnSecurity? answer)
    {
        if (answer is null)
            return NotCopiedReason;

        var blocking = securedSourcedRules
            .Where(r => string.Equals(r.TargetField?.Trim(), targetColumn, StringComparison.OrdinalIgnoreCase))
            .SelectMany(r => CreateTimeFieldMapping.CollectSourceColumns([r]))
            .Select(c => c.Trim().ToLowerInvariant())
            .Where(answer.Secured.Contains)
            .ToList();

        return blocking.Count > 0 && blocking.All(answer.NotFound.Contains) ? SourceColumnNotFoundReason : NotCopiedReason;
    }

    /// <summary>
    /// Whether a column whose metadata answered <paramref name="isSecured"/> counts as field-secured: anything but an explicit
    /// JSON <c>false</c> (a missing, null, non-boolean or <c>true</c> answer) does. The one predicate.
    /// </summary>
    internal static bool CountsAsSecured(JsonElement? isSecured) =>
        isSecured is not { ValueKind: JsonValueKind.False };

    /// <summary>
    /// <paramref name="rules"/> split into the rules field mapping may apply and the rules that read a column of
    /// <paramref name="securedSourceColumns"/> (never applied). The source columns of a rule are the engine's own
    /// (<see cref="CreateTimeFieldMapping.CollectSourceColumns"/>), so a Concat or Template rule is caught by any placeholder.
    /// An empty or absent set applies every rule; a caller that could not read the set maps nothing and does not ask. Asked
    /// only when the target row is not filed under the source. Pure.
    /// </summary>
    internal static (List<FieldMappingRuleEntity> Copyable, List<FieldMappingRuleEntity> SecuredSourced) Split(
        IReadOnlyList<FieldMappingRuleEntity> rules, IReadOnlySet<string>? securedSourceColumns)
    {
        if (securedSourceColumns is not { Count: > 0 })
            return ([.. rules], []);

        var copyable = new List<FieldMappingRuleEntity>(rules.Count);
        var securedSourced = new List<FieldMappingRuleEntity>();
        foreach (var candidate in rules)
        {
            if (CreateTimeFieldMapping.CollectSourceColumns([candidate]).Any(securedSourceColumns.Contains))
                securedSourced.Add(candidate);
            else
                copyable.Add(candidate);
        }

        return (copyable, securedSourced);
    }
}
