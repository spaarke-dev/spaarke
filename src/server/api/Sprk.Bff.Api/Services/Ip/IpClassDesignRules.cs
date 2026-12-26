using System.Text.Json;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 051 (FR-12; design §5.5.6): the write rules of the trademark class rows (<c>sprk_iptrademarkclass</c>) and
/// design items (<c>sprk_ipdesignitem</c>). A class row sits on a trademark right and a design item on a design right
/// (<see cref="IpErrorCodes.IpTypeMismatch"/>); a filing basis exists only at the US office
/// (<see cref="IpRefusalCodes.FilingBasisInvalidAtOffice"/>; the basis can differ from class to class within one US right); and at an
/// office flagged one class (one design) per application a right has at most one class row (design item), so a second is
/// <see cref="IpErrorCodes.SingleClassExceeded"/> (<see cref="IpErrorCodes.SingleDesignExceeded"/>).
/// </summary>
/// <remarks>
/// <para><b>One implementation (task 029).</b> The rules are the shared core's (<see cref="IpClassDesign"/> in
/// <c>Spaarke.Dataverse.Ip</c>), which onboarding's import runs too; this class keeps the BFF's shape: the create path's
/// <see cref="Rule"/> and the caller-independent <see cref="CheckAsync"/> (<see cref="IpRuleRow"/>), and the facts read as the caller
/// by <see cref="IpRuleFactLoaders"/> (the right and its office, in that order, and the rows already on the right only at a flagged
/// office).</para>
/// <para><b>Fail closed (ADR-002).</b> A right, office or list of existing rows that cannot be read is
/// <see cref="IpErrorCodes.CheckFailed"/> (undecided), never admitted; a right or office that does not exist is the uniform not-found.
/// No sibling reader (<see cref="IpRuleRow.ClassDesignSiblings"/>) is the same as a list that could not be read.</para>
/// <para><b>Races.</b> Two creates at the same moment can both pass the pre-write count before either row lands. The create path's
/// <see cref="PostCreateRule"/> closes it: after the create the right's rows are listed again as the app, and if another row sits
/// beside this one at a flagged office the row just written is removed again and the create refuses with the same code. Both racers
/// then refuse (neither is kept by an ordering rule: the order of the rows' create times can differ from the order they became
/// visible, and an ordering rule would then let two survive), so one repeats the create and wins. The second step lists as the app,
/// so it also counts a row the caller could not read.</para>
/// <para><b>Known limit: partial visibility.</b> The pre-write check lists the existing rows as the caller, so a row the caller's Read
/// does not reach is not counted there (the post-create step counts it). As for the inventor order rule (<c>IpPartyChange</c>).</para>
/// <para><b>Updates.</b> The columns these rules decide on (the right, the class or item number and the filing basis) are fixed after
/// create (<c>RecordTableRules.Ip.cs</c>), so a stored row is never moved to another right or given another basis. The RIGHT's own key-field
/// change (office or IP type) is the other way a stored row can fall out of the rules: <c>IpKeyFieldChange</c> lists the right's rows as the
/// caller and runs <see cref="IpClassDesign.CheckRightChange"/> over them. A typed change of the basis is not built (task 051 notes).</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: nothing here logs; a refusal names codes, never a number or a title.</para>
/// </remarks>
internal static class IpClassDesignRules
{
    /// <summary>The trademark class table.</summary>
    internal const string ClassTable = IpClassDesign.ClassTable;

    /// <summary>The design item table.</summary>
    internal const string DesignItemTable = IpClassDesign.DesignItemTable;

    /// <summary>The class table's entity set.</summary>
    internal const string ClassEntitySet = "sprk_iptrademarkclasses";

    /// <summary>The design item table's entity set.</summary>
    internal const string DesignItemEntitySet = "sprk_ipdesignitems";

    /// <summary>The right a class row or design item sits on.</summary>
    internal const string RightColumn = IpClassDesign.RightColumn;

    /// <summary>The design item's normalised design number: the BFF's column (writer-only; nothing derives it yet, task 051 notes).</summary>
    internal const string DesignNumberNormColumn = "sprk_designnumbernorm";

    /// <summary>A class row's filing basis.</summary>
    internal const string FilingBasisColumn = IpClassDesign.FilingBasisColumn;

    /// <summary>
    /// The columns that decide the rules (and a row's identity) and are therefore fixed after create (<c>RecordTableRules.Ip.cs</c>):
    /// the right, and the class number and item number. The filing basis is added on the class row's entry.
    /// </summary>
    internal static readonly IReadOnlyList<string> ClassRuleColumns = [RightColumn, IpClassDesign.NiceClassColumn, FilingBasisColumn];

    /// <summary>The design item's fixed-after-create columns.</summary>
    internal static readonly IReadOnlyList<string> DesignItemRuleColumns = [RightColumn, IpClassDesign.ItemNumberColumn];

    /// <summary>
    /// The ids of the class rows (design items) of <paramref name="table"/> already on the right <paramref name="rightId"/>
    /// (<see cref="CallerSiblings"/>): <c>null</c> when they could not be listed, so the rule that asked fails closed.
    /// </summary>
    internal delegate Task<IReadOnlyList<Guid>?> Siblings(string table, Guid rightId, CancellationToken ct);

    /// <summary>The create path's pre-write rule over <see cref="CheckAsync"/>.</summary>
    internal static readonly PreWriteRule Rule = IpRuleRow.Rule(
        new NamedRule("IpClassDesign",
            "spaarke-ip-module-r1 task 051 (FR-12): a class row sits on a trademark right and a design item on a design right; a filing basis exists only at the US office; " +
            "at an office flagged one class (one design) per application a right has at most one class row (design item). Fails closed."),
        CheckAsync);

    /// <summary>
    /// The create path's post-create rule over <see cref="PostCreateAsync"/>: closes the race two concurrent creates leave at a
    /// one-class (one-design) office, where each passed the pre-write count before the other's row landed.
    /// </summary>
    internal static readonly PostCreateRule PostCreateRule = new(
        new NamedRule("IpClassDesignAfterCreate",
            "spaarke-ip-module-r1 task 051 (FR-12): after the create, the right's rows are listed again as the app; a second row at an office flagged one class " +
            "(one design) per application means a concurrent create landed too, so the row just written is removed again and the create refuses. Fails closed."),
        PostCreateAsync);

    /// <summary>
    /// The pre-write check run again on the row just created, as the app: the right, its office and the rows on the right are read
    /// app-only, and the row itself is excluded from its own siblings (<see cref="IpRuleRow.SelfId"/>). At a flagged office ANY other
    /// row on the right is a refusal, so when two creates race and both land, each sees the other and both are removed (the user
    /// repeats the create and one succeeds) instead of an ordering rule that lets two survive when the order of the rows' create times
    /// differs from the order they became visible. A refusal, an undecided answer or a missing right all remove the row (fail closed).
    /// </summary>
    internal static Task<PreWriteResult> PostCreateAsync(PostCreateRow created, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(created);
        var row = IpRuleRow.FromMapped(created.Table, created.Item) with
        {
            SelfId = created.Id,
            ClassDesignSiblings = AppSiblings(created.Entities),
        };
        return CheckAsync(row, (table, id, columns, token) => created.Entities.RetrieveAsync(table, id, columns, token)!, ct);
    }

    /// <summary><see cref="Siblings"/> as the app: one query of the table's rows on the right (ids only); <c>null</c> when the answer is paged.</summary>
    internal static Siblings AppSiblings(IGenericEntityService entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return async (table, rightId, ct) =>
        {
            var idColumn = table.ToLowerInvariant() switch
            {
                ClassTable => "sprk_iptrademarkclassid",
                DesignItemTable => "sprk_ipdesignitemid",
                _ => null,
            };
            if (idColumn is null)
                return null;

            var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(table) { ColumnSet = new Microsoft.Xrm.Sdk.Query.ColumnSet(idColumn) };
            query.Criteria.AddCondition(RightColumn, Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, rightId);
            var rows = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            return rows.MoreRecords ? null : [.. rows.Entities.Select(e => e.Id)];
        };
    }

    /// <summary>
    /// The write-path check on <paramref name="row"/> (any other table is admitted): the shared core (<see cref="IpClassDesign.Plan"/>)
    /// over the right and its office, read through <paramref name="read"/>, and the rows already on the right, listed through the
    /// row's sibling reader.
    /// </summary>
    internal static async Task<PreWriteResult> CheckAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!IpClassDesign.IsClassOrDesignTable(row.Table))
            return PreWriteResult.Admit;

        // A filing basis the body names in a form that is not a whole number is still a basis (never "none"): the office rule then
        // decides it, so a malformed value cannot slip past the US-only rule (the write would be refused by Dataverse anyway).
        var basis = row.Number(FilingBasisColumn)
            ?? (row.Values.TryGetValue(FilingBasisColumn, out var named) && named is not null ? long.MinValue : (long?)null);
        var input = new IpClassDesignRow(row.Table, row.Lookup(RightColumn), basis, row.SelfId, IpClassDesignScope.Stored);
        var step = await IpRuleFactAdapters.Loaders(read, null, row.ClassDesignSiblings)
            .RunAsync(refs => IpClassDesign.Plan(input, refs), ct).ConfigureAwait(false);
        return IpRuleFactAdapters.ToResult(step);
    }

    /// <summary>
    /// <see cref="Siblings"/> as the caller (<paramref name="user"/>'s own client): one query of the table's rows whose right is the one
    /// given, ids only. A failed, malformed or paged answer (more rows than one page) is <c>null</c>. A row the caller cannot read is not
    /// seen (the caller's own reading, as every IP read here): a known limit, with the race between two creates (see the class remarks).
    /// </summary>
    internal static Siblings CallerSiblings(IDataverseUserClient user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return async (table, rightId, ct) =>
        {
            var (entitySet, idColumn) = table.ToLowerInvariant() switch
            {
                ClassTable => (ClassEntitySet, "sprk_iptrademarkclassid"),
                DesignItemTable => (DesignItemEntitySet, "sprk_ipdesignitemid"),
                _ => (null, null),
            };
            if (entitySet is null)
                return null;

            var answer = await user.GetAsync($"{entitySet}?$select={idColumn}&$filter=_{RightColumn}_value eq {rightId:D}", ct).ConfigureAwait(false);
            if (!answer.IsSuccess
                || answer.Body is not { ValueKind: JsonValueKind.Object } body
                || !body.TryGetProperty("value", out var rows) || rows.ValueKind != JsonValueKind.Array
                || body.TryGetProperty("@odata.nextLink", out _))
            {
                return null;
            }

            var ids = new List<Guid>();
            foreach (var item in rows.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty(idColumn!, out var idValue) || !Guid.TryParse(idValue.GetString(), out var id))
                {
                    return null;
                }

                ids.Add(id);
            }

            return ids;
        };
    }
}
