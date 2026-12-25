using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.FieldMapping;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Loads <see cref="MappingParent.Fact"/>: the records the rows of a chunk are filed under, with the columns the rules copy
/// (spaarke-data-onboarding-r1 task 015 slice 4d-4). One set read per source table and chunk; nothing of a record is kept beyond it.
/// </summary>
/// <remarks>
/// <para><b>Which columns.</b> Exactly those the judgment needs (<c>FieldMappingFromFilingParentJudgment.ColumnsToRead</c>) that the table
/// has. With no rules it needs none and settles the row before it looks at the parent, so nothing is read and the entry says
/// <see cref="MappingParent.Undetermined"/>: "no entry" would say that the record does not exist.</para>
/// <para><b>Which are readable.</b> One whose metadata says it is not field-secured, and a field-secured one with its own proof
/// (<see cref="ColumnReadProof"/>), asked once per read. A proof that failed leaves the field-secured columns unproven and no other.</para>
/// <para><b>What could not be told</b> is <see cref="MappingParent.Undetermined"/>: a plan that was not read, a failed read or one with a
/// further page, a row without its version. A record the whole read did not return, because it does not exist or this identity may not
/// read it, gets no entry; both refuse the row. Cancellation propagates.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: Repair's read of one filing parent, in the BFF. Extension: it reads one
/// row for one row, and a load cannot reference it. Cost of doing nothing: every row of a load with rules to apply is refused as
/// undecided.</para>
/// </remarks>
public sealed class MappingParentLoader : ReferenceFactLoader<MappingParentKey, MappingParent>
{
    private const string VersionColumn = "versionnumber";

    private readonly IGenericEntityService _entities;
    private readonly MappingPlanSource _plans;
    private readonly Func<CancellationToken, Task<SecureOwnerTeamAnswer>> _secureOwnerTeam;
    private readonly ILogger<MappingParentLoader> _logger;
    private readonly ConcurrentDictionary<string, FieldMappingFromFilingParentJudgment> _judgments = new(StringComparer.Ordinal);

    /// <summary>The loader of one load.</summary>
    /// <param name="entities">The load's own Dataverse connection.</param>
    /// <param name="plans">The load's plans, the same instance <see cref="MappingPlanLoader"/> has.</param>
    /// <param name="secureOwnerTeam">The answer about the environment's Secure Record owner team. A fault is passed on as one that could not
    /// be told (<see cref="SecureOwnerTeamState.Ambiguous"/>).</param>
    /// <param name="logger">Receives the table and the kind of a fault, never an id or a value.</param>
    public MappingParentLoader(
        IGenericEntityService entities,
        MappingPlanSource plans,
        Func<CancellationToken, Task<SecureOwnerTeamAnswer>> secureOwnerTeam,
        ILogger<MappingParentLoader> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _secureOwnerTeam = secureOwnerTeam ?? throw new ArgumentNullException(nameof(secureOwnerTeam));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public override ReferenceFactKind<MappingParentKey, MappingParent> Kind => MappingParent.Fact;

    /// <inheritdoc />
    protected override async Task<IReadOnlyDictionary<MappingParentKey, MappingParent>> LoadAsync(
        IReadOnlyCollection<MappingParentKey> keys, InvariantWriteContext context, CancellationToken ct)
    {
        var plans = await _plans.ReadAsync([.. keys.Select(PlanKeyOf).Distinct()], ct).ConfigureAwait(false);
        var found = new Dictionary<MappingParentKey, MappingParent>();
        var asked = new List<(MappingParentKey Key, MappingPlan Plan, IReadOnlyList<string> Columns)>();
        foreach (var key in keys)
        {
            var plan = plans[PlanKeyOf(key)];
            if (plan.State == MappingPlanState.Found && !plan.Rules.IsEmpty && ColumnsToRead(key.TargetTable, plan) is { } columns)
            {
                asked.Add((key, plan, columns));
            }
            else
            {
                found[key] = MappingParent.Undetermined;
            }
        }

        if (asked.Count == 0)
        {
            return found;
        }

        var team = await SecureOwnerTeamAsync(ct).ConfigureAwait(false);
        foreach (var ofTable in asked.GroupBy(a => a.Plan.SourceTable!, StringComparer.Ordinal))
        {
            var metadata = ofTable.First().Plan.SourceColumns;
            var columns = ofTable.SelectMany(a => a.Columns).Where(metadata.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var ids = ofTable.Select(a => a.Key.Parent.RecordId).Distinct().ToList();
            if (await ReadAsync(ofTable.Key, ids, columns, metadata, ct).ConfigureAwait(false) is not { } rows)
            {
                foreach (var (key, _, _) in ofTable)
                {
                    found[key] = MappingParent.Undetermined;
                }

                continue;
            }

            var readable = await ReadableAsync(ofTable.Key, columns, metadata, ct).ConfigureAwait(false);
            var parents = rows.ToDictionary(
                row => row.Id,
                row => RaisedAccessPermission.RowVersionOf(row) is { } version
                    ? MappingParent.Found(row, readable, team, version)
                    : MappingParent.Undetermined);
            foreach (var (key, _, _) in ofTable)
            {
                if (parents.TryGetValue(key.Parent.RecordId, out var parent))
                {
                    found[key] = parent;
                }
            }
        }

        return found;
    }

    private static MappingPlanKey PlanKeyOf(MappingParentKey key) =>
        key.Parent.RecordTypeId is { } type
            ? MappingPlanKey.OfRecordType(key.TargetTable, type)
            : MappingPlanKey.OfTable(key.TargetTable, key.Parent.Table!);

    private IReadOnlyList<string>? ColumnsToRead(string target, MappingPlan plan) =>
        _judgments.GetOrAdd(target, table => new FieldMappingFromFilingParentJudgment(table)).ColumnsToRead(plan, out _);

    /// <summary>The records that exist; null when that could not be told.</summary>
    private async Task<IReadOnlyList<Entity>?> ReadAsync(
        string table, IReadOnlyList<Guid> ids, IReadOnlyList<string> columns, IReadOnlyDictionary<string, ColumnMetadata> metadata, CancellationToken ct)
    {
        var query = new QueryExpression(table)
        {
            ColumnSet = new ColumnSet([.. columns, .. metadata.ContainsKey(VersionColumn) ? [VersionColumn] : Array.Empty<string>()]),
        };
        query.Criteria.AddCondition(table + "id", ConditionOperator.In, [.. ids.Select(id => (object)id)]);
        try
        {
            var read = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            if (read is { MoreRecords: false } && read.Entities.All(row => ids.Contains(row.Id)))
            {
                return read.Entities;
            }

            _logger.LogWarning("[ONBOARDING-MAPPING] The filing parents in {Table} were not read whole", table);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning("[ONBOARDING-MAPPING] The filing parents in {Table} could not be read ({ExceptionType})", table, ex.GetType().Name);
        }

        return null;
    }

    /// <summary>Those of <paramref name="columns"/> whose absence means that they are empty.</summary>
    private async Task<IReadOnlyCollection<string>> ReadableAsync(
        string table, IReadOnlyList<string> columns, IReadOnlyDictionary<string, ColumnMetadata> metadata, CancellationToken ct)
    {
        var open = columns.Where(c => metadata[c].IsSecured == false).ToList();
        var secured = columns.Where(c => metadata[c].IsSecured == true).ToList();
        if (secured.Count == 0)
        {
            return open;
        }

        try
        {
            var proven = await ColumnReadProof.ProvenAsync(
                new SdkColumnReadPermissionSource(_entities), table, secured, orAdministrator: true, ct).ConfigureAwait(false);
            return [.. open, .. proven];
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(
                "[ONBOARDING-MAPPING] Whether the field-secured columns of {Table} can be read could not be told ({ExceptionType})",
                table, ex.GetType().Name);
            return open;
        }
    }

    private async Task<SecureOwnerTeamAnswer> SecureOwnerTeamAsync(CancellationToken ct)
    {
        try
        {
            return await _secureOwnerTeam(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning("[ONBOARDING-MAPPING] The Secure Record owner team could not be told ({ExceptionType})", ex.GetType().Name);
            return new SecureOwnerTeamAnswer(SecureOwnerTeamState.Ambiguous);
        }
    }
}
