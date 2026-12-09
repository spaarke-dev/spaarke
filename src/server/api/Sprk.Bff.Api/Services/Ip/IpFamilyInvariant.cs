using System.Text.Json;
using System.Text.Json.Nodes;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021 (FR-09; D-IP-03): every right belongs to exactly one family. The ONE owner of that invariant
/// (ADR-002): the check (<see cref="CheckAsync"/>, registered on the right as <see cref="Rule"/>), and the shapes the create
/// path uses to give a family-less right a one-member family (<see cref="NamesNoFamily"/>, <see cref="OneMemberFamilyPayload"/>,
/// <see cref="WithFamily"/>; the orchestration is <c>RecordCreationService.CreateRightWithOneMemberFamilyAsync</c>).
/// </summary>
/// <remarks>
/// <para><b>Owner 2026-12-08 (E2).</b> In task 021 the family is created first through the same create path, then the right;
/// when the right is refused or faults the family is deleted again. Task 030 makes the pair one atomic transaction once the
/// family is a secure root.</para>
/// <para><b>Updates.</b> A generic update path cannot clear or change a right's family: <c>sprk_familyid</c> is a
/// fixed-after-create column of the right (<c>RecordTableRules.Ip.cs</c>; <c>RecordTableRules.RefuseFixedAfterCreateColumns</c>).
/// The key-field change (<see cref="IpKeyFieldChange"/>) moves a right to another family and runs <see cref="CheckAsync"/>, so
/// a clear is refused with <see cref="IpErrorCodes.FamilyMissing"/>.</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: nothing here logs.</para>
/// </remarks>
internal static class IpFamilyInvariant
{
    /// <summary>The right table.</summary>
    internal const string RightTable = "sprk_ipright";

    /// <summary>The family table.</summary>
    internal const string FamilyTable = "sprk_ipfamily";

    /// <summary>The family table's entity set.</summary>
    internal const string FamilyEntitySet = "sprk_ipfamilies";

    /// <summary>The right's family lookup.</summary>
    internal const string FamilyColumn = "sprk_familyid";

    /// <summary>The right's family navigation property (schema-cased; <c>scripts/Set-IpRecordSchema.ps1</c>).</summary>
    internal const string FamilyNavigationProperty = "sprk_FamilyId";

    /// <summary>Task 030: the family stamp (ADR-034; <c>CoreAncestorResolver.CoreAncestorLookups</c>), always equal to the family.</summary>
    internal const string StampColumn = "sprk_regardingipfamily";

    /// <summary>Task 030: the stamp's navigation property on a right (schema-cased; <c>scripts/Set-IpRecordSchema.ps1</c>).</summary>
    internal const string StampNavigationProperty = "sprk_RegardingIPFamily";

    /// <summary>The columns a one-member family copies from its right: the title and the IP type.</summary>
    private static readonly string[] CopiedColumns = ["sprk_name", "sprk_iptype"];

    /// <summary>The create path's pre-write rule over <see cref="CheckAsync"/>.</summary>
    internal static readonly PreWriteRule Rule = IpRuleRow.Rule(
        new NamedRule("IpFamilyRequired",
            "spaarke-ip-module-r1 FR-09 (D-IP-03): every right belongs to exactly one family. A caller's family-less right gets a " +
            "one-member family first (owner 2026-12-08, E2); any other right with no family is refused."),
        CheckAsync);

    /// <summary>
    /// The family check: a right that names no family is refused with <see cref="IpErrorCodes.FamilyMissing"/>; every other
    /// row is admitted. Caller-independent and reads nothing.
    /// </summary>
    internal static Task<PreWriteResult> CheckAsync(IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!string.Equals(row.Table, RightTable, StringComparison.OrdinalIgnoreCase) || row.Lookup(FamilyColumn) is not null)
            return Task.FromResult(PreWriteResult.Admit);

        return Task.FromResult(PreWriteResult.Refuse(PreWriteRefusal.Refused(IpErrorCodes.FamilyMissing,
            "every IP right belongs to exactly one family, and this one names none")));
    }

    /// <summary>
    /// Whether a right create's <paramref name="payload"/> names no family: no key for <c>sprk_familyid</c> in any form a
    /// writer sends (<c>sprk_FamilyId@odata.bind</c>, <c>_sprk_familyid_value</c>, any case), or a <c>null</c> one. A Web API
    /// body that is not an object answers <c>false</c>. Pure.
    /// </summary>
    internal static bool NamesNoFamily(RecordCreationPayload payload) => payload switch
    {
        // A body that is not an object is no right at all: the create path refuses it as an invalid payload, with no family made.
        RecordCreationPayload.WebApi webApi => webApi.Body.ValueKind == JsonValueKind.Object && !webApi.Body.EnumerateObject().Any(
            p => IsFamilyKey(p.Name) && p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)),
        RecordCreationPayload.Mapped mapped => !mapped.Item.Lookups.Any(
            l => string.Equals(l.Column, FamilyColumn, StringComparison.OrdinalIgnoreCase) && l.RecordId != Guid.Empty),
        _ => false,
    };

    /// <summary>
    /// The one-member family a family-less right gets: a Web API body with the right's title and IP type, when it sends them.
    /// The family is created by the same caller through the same create path, so every check applies to it.
    /// </summary>
    internal static RecordCreationPayload OneMemberFamilyPayload(RecordCreationPayload rightPayload)
    {
        ArgumentNullException.ThrowIfNull(rightPayload);
        var source = rightPayload switch
        {
            RecordCreationPayload.WebApi webApi when webApi.Body.ValueKind == JsonValueKind.Object => JsonNode.Parse(webApi.Body.GetRawText())!.AsObject(),
            RecordCreationPayload.Mapped mapped => JsonNode.Parse(mapped.Item.JsonBody)!.AsObject(),
            _ => new JsonObject(),
        };

        var family = new JsonObject();
        foreach (var column in CopiedColumns)
        {
            var key = source.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, column, StringComparison.OrdinalIgnoreCase));
            if (key is not null && source[key] is { } value)
                family[column] = value.DeepClone();
        }

        using var doc = JsonDocument.Parse(family.ToJsonString());
        return new RecordCreationPayload.WebApi(doc.RootElement.Clone());
    }

    /// <summary>
    /// <paramref name="payload"/> naming <paramref name="familyId"/> as its family: any key the payload held for
    /// <c>sprk_familyid</c> (a null bind) is replaced by the bind <c>sprk_FamilyId@odata.bind</c>. Pure.
    /// </summary>
    internal static RecordCreationPayload WithFamily(RecordCreationPayload payload, Guid familyId)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (familyId == Guid.Empty)
            throw new ArgumentException("A family id is required.", nameof(familyId));

        var bind = $"/{FamilyEntitySet}({familyId:D})";
        switch (payload)
        {
            case RecordCreationPayload.WebApi webApi:
                {
                    var body = webApi.Body.ValueKind == JsonValueKind.Object
                        ? JsonNode.Parse(webApi.Body.GetRawText())!.AsObject()
                        : new JsonObject();
                    foreach (var key in body.Select(p => p.Key).Where(IsFamilyKey).ToList())
                        body.Remove(key);
                    body[$"{FamilyNavigationProperty}@odata.bind"] = bind;
                    using var doc = JsonDocument.Parse(body.ToJsonString());
                    return new RecordCreationPayload.WebApi(doc.RootElement.Clone());
                }

            case RecordCreationPayload.Mapped mapped:
                {
                    var item = mapped.Item;
                    var body = JsonNode.Parse(item.JsonBody)!.AsObject();
                    foreach (var key in body.Select(p => p.Key).Where(IsFamilyKey).ToList())
                        body.Remove(key);
                    body[$"{FamilyNavigationProperty}@odata.bind"] = bind;
                    return new RecordCreationPayload.Mapped(new DataverseWriteItemMapper.MappedItem(
                        body.ToJsonString(),
                        item.Columns.Where(c => !IsFamilyKey(c)).Append(FamilyColumn).ToArray())
                    {
                        Lookups = item.Lookups.Where(l => !IsFamilyKey(l.Column))
                            .Append(new DataverseWriteItemMapper.MappedLookup(FamilyColumn, FamilyTable, FamilyEntitySet, familyId))
                            .ToArray(),
                        ClearedColumns = item.ClearedColumns.Where(c => !IsFamilyKey(c)).ToArray(),
                    });
                }

            default:
                throw new ArgumentException("An unknown payload shape.", nameof(payload));
        }
    }

    private static bool IsFamilyKey(string key) =>
        string.Equals(SecureRootInheritance.NormalizeColumn(key).Trim(), FamilyColumn, StringComparison.Ordinal);
}
