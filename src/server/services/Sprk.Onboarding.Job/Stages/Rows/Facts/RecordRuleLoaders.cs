using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Stages.Validate;

namespace Sprk.Onboarding.Job.Stages.Rows.Facts;

/// <summary>Gives the record rules the owner answers that the caller has asked for.</summary>
/// <param name="ask">Answers the questions. The load gives its own, so that no answer of the validation reaches it.</param>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="OwnerAnswer.Fact"/>, which no loader filled. Extension: none.
/// Cost of doing nothing: every row is refused as undecided.</remarks>
internal sealed class OwnerAnswerLoader(
    Func<IReadOnlyCollection<OwnerQuestion>, CancellationToken, Task<IReadOnlyDictionary<OwnerQuestion, OwnerAnswer>>> ask)
    : ReferenceFactLoader<OwnerQuestion, OwnerAnswer>
{
    public override ReferenceFactKind<OwnerQuestion, OwnerAnswer> Kind => OwnerAnswer.Fact;

    protected override Task<IReadOnlyDictionary<OwnerQuestion, OwnerAnswer>> LoadAsync(
        IReadOnlyCollection<OwnerQuestion> keys, InvariantWriteContext context, CancellationToken ct) => ask(keys, ct);
}

/// <summary>Gives in which business unit a team stands. A team that Dataverse does not give is undetermined. Each team is read once.</summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="OwnerScopeCheck.TeamScope"/>, which no loader filled.
/// Extension: none. Cost of doing nothing: every row is refused as undecided.</remarks>
internal sealed class OwnerTeamScopeLoader(IGenericEntityService dataverse, BusinessUnitScopes units) : ReferenceFactLoader<Guid, OwnerTeamScope>
{
    private readonly ConcurrentDictionary<Guid, OwnerTeamScope> _scopes = new();

    public override ReferenceFactKind<Guid, OwnerTeamScope> Kind => OwnerScopeCheck.TeamScope;

    protected override async Task<IReadOnlyDictionary<Guid, OwnerTeamScope>> LoadAsync(
        IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct)
    {
        Guid[] open = [.. keys.Where(team => !_scopes.ContainsKey(team))];
        if (open.Length > 0)
        {
            var query = new QueryExpression(BusinessUnitScopes.TeamTable) { ColumnSet = new ColumnSet(BusinessUnitScopes.UnitColumn) };
            query.Criteria.AddCondition("teamid", ConditionOperator.In, [.. open.Cast<object>()]);
            var found = new Dictionary<Guid, OwnerTeamScope>();
            await foreach (var team in WholeAnswer.ReadAsync(dataverse, query, ct).ConfigureAwait(false))
            {
                found[team.Id] = units.ScopeOf(team.GetAttributeValue<EntityReference>(BusinessUnitScopes.UnitColumn)?.Id);
            }

            foreach (var team in open)
            {
                _scopes[team] = found.GetValueOrDefault(team); // undetermined when it was not given
            }
        }

        return keys.ToDictionary(team => team, team => _scopes[team]);
    }
}

/// <summary>Gives which record has a record number, in any state, compared as Dataverse compares it.</summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="RecordNumberCheck.RecordNumberTaken"/>, which no loader
/// filled. Extension: <see cref="ParentRecords"/> looks for parents, and counts the rows of the batch with them. Cost of doing nothing: an
/// event takes the number of another one.</remarks>
internal sealed class RecordNumberTakenLoader(IGenericEntityService dataverse) : ReferenceFactLoader<RecordNumberKey, RecordNumberHolders>
{
    public override ReferenceFactKind<RecordNumberKey, RecordNumberHolders> Kind => RecordNumberCheck.RecordNumberTaken;

    protected override async Task<IReadOnlyDictionary<RecordNumberKey, RecordNumberHolders>> LoadAsync(
        IReadOnlyCollection<RecordNumberKey> keys, InvariantWriteContext context, CancellationToken ct)
    {
        var asked = keys.ToHashSet(RecordNumberKey.Comparer);
        var holders = new Dictionary<RecordNumberKey, RecordNumberHolders>(RecordNumberKey.Comparer);
        foreach (var table in keys.GroupBy(key => key.Table, StringComparer.Ordinal))
        {
            var column = KeyColumn.NumberOf(table.Key)!.Column;
            var query = new QueryExpression(table.Key) { ColumnSet = new ColumnSet(column) };
            query.Criteria.AddCondition(column, ConditionOperator.In, [.. table.Select(key => key.Number)]);
            await foreach (var record in WholeAnswer.ReadAsync(dataverse, query, ct).ConfigureAwait(false))
            {
                var key = RecordNumberCheck.NumberKey(table.Key, record.GetAttributeValue<string>(column) ?? string.Empty);
                if (!asked.Contains(key))
                {
                    throw new InvalidDataException("A record came for a number that was not asked for."); // some number is taken, and it is not known which
                }

                holders[key] = holders.ContainsKey(key) ? RecordNumberHolders.Several : RecordNumberHolders.One(record.Id);
            }
        }

        return holders;
    }
}

/// <summary>
/// Gives the Access Permission that a matter or a project hands down: nothing files these, so one read of the record tells it. Of any other
/// parent it says undetermined; the walk above one is task 037's. A record that Dataverse does not have gets no entry.
/// </summary>
/// <param name="dataverse">Reads the parents.</param>
/// <param name="recordTypes">Gives the table that a record type names.</param>
/// <remarks>
/// <para>An empty value counts as empty only when the job is proven to read the column; else it is undetermined.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="InheritedPermission.Fact"/>, which no loader filled. Extension:
/// the BFF's walk cannot be referenced. Cost of doing nothing: every row under a matter is refused as undecided.</para>
/// </remarks>
internal sealed class InheritedPermissionLoader(IGenericEntityService dataverse, IReferenceFactLoader recordTypes)
    : ReferenceFactLoader<InheritedPermissionKey, InheritedPermission>
{
    private const string Column = RecordColumnSets.AccessPermissionColumn;
    private const string Version = "versionnumber";

    private readonly ConcurrentDictionary<string, bool> _isReadable = new(StringComparer.Ordinal);

    public override ReferenceFactKind<InheritedPermissionKey, InheritedPermission> Kind => InheritedPermission.Fact;

    protected override async Task<IReadOnlyDictionary<InheritedPermissionKey, InheritedPermission>> LoadAsync(
        IReadOnlyCollection<InheritedPermissionKey> keys, InvariantWriteContext context, CancellationToken ct)
    {
        var types = new ReferenceSnapshot.Builder();
        await recordTypes.LoadIntoAsync([.. keys.Select(key => key.RecordTypeId).OfType<Guid>().Cast<object>()], context, types, ct).ConfigureAwait(false);
        var tables = types.Build();
        var answers = new Dictionary<InheritedPermissionKey, InheritedPermission>();
        foreach (var parents in keys.GroupBy(TableOf, StringComparer.OrdinalIgnoreCase))
        {
            if (!RecordColumnSets.R1SecureRootTables.Contains(parents.Key))
            {
                foreach (var key in parents)
                {
                    answers[key] = InheritedPermission.Undetermined;
                }

                continue;
            }

            var found = await ReadAsync(parents.Key, [.. parents.Select(key => key.RecordId).Distinct()], ct).ConfigureAwait(false);
            foreach (var key in parents.Where(key => found.ContainsKey(key.RecordId)))
            {
                answers[key] = found[key.RecordId];
            }
        }

        return answers;

        string TableOf(InheritedPermissionKey key) =>
            key.Table ?? (tables.Lookup(RegardingRecordUrlCheck.RecordTypeTable, key.RecordTypeId!.Value).TryGetValue(out var table) ? table : string.Empty);
    }

    private async Task<Dictionary<Guid, InheritedPermission>> ReadAsync(string table, List<Guid> ids, CancellationToken ct)
    {
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet(Column, Version) };
        query.Criteria.AddCondition($"{table}id", ConditionOperator.In, [.. ids.Cast<object>()]);
        var found = new Dictionary<Guid, InheritedPermission>();
        await foreach (var record in WholeAnswer.ReadAsync(dataverse, query, ct).ConfigureAwait(false))
        {
            var level = record.GetAttributeValue<OptionSetValue>(Column)?.Value;
            var version = record.RowVersion ?? Convert.ToString(record.GetAttributeValue<object>(Version), CultureInfo.InvariantCulture);
            found[record.Id] = string.IsNullOrWhiteSpace(version) || (level is null && !await IsReadableAsync(table, ct).ConfigureAwait(false))
                ? InheritedPermission.Undetermined
                : InheritedPermission.FromTops([level]) with { RowVersion = version };
        }

        return found;
    }

    private async Task<bool> IsReadableAsync(string table, CancellationToken ct)
    {
        if (!_isReadable.TryGetValue(table, out var isReadable))
        {
            isReadable = (await dataverse.GetColumnMetadataAsync(table, ct).ConfigureAwait(false)).GetValueOrDefault(Column)?.IsSecured == false
                || (await ColumnReadProof.ProvenAsync(new SdkColumnReadPermissionSource(dataverse), table, [Column], orAdministrator: true, ct)
                    .ConfigureAwait(false)).Contains(Column);
            _isReadable[table] = isReadable;
        }

        return isReadable;
    }
}
