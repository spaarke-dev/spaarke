using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Reads the <see cref="MappingPlan"/>s of one load and keeps what it could tell (spaarke-data-onboarding-r1 task 015 slice 4d-4). One
/// instance per load, shared by <see cref="MappingPlanLoader"/> and <see cref="MappingParentLoader"/>, so a plan is read once however many
/// chunks ask for it.
/// </summary>
/// <remarks>
/// <para><b>Only an answer is kept.</b> No profile, several profiles and a found plan are answers. What could not be told is
/// <see cref="MappingPlan.Undetermined"/> for this chunk, and the next one asks again; so is a list of access-conferring columns that was
/// not received, while the rest of its plan is kept.</para>
/// <para><b>A read is an answer only when it is whole.</b> A further page, a rule that came back without its id or its active flag, a table
/// without metadata, and a fault are not. Cancellation propagates.</para>
/// <para><b>Nothing where something is always held is no answer either.</b> With a Read narrower than Global, Dataverse leaves rows out and
/// says nothing. So these are not whole:</para>
/// <list type="bullet">
/// <item>a record-type catalog without any row (<see cref="RecordTypeTableLoader"/> then fails its call);</item>
/// <item>a catalog without the table that is loaded, which every environment holds;</item>
/// <item>a profile without any rule. The rules are read whatever their flag, so a profile whose rules are all inactive is told from it: that
/// one maps nothing, which is an answer.</item>
/// </list>
/// <para>A source table without a record type stays an answer, because not every table has one: no profile can name it.</para>
/// <para><b>The identity needs Read at Global</b> on <c>sprk_recordtype_ref</c>, <c>sprk_fieldmappingprofile</c> and
/// <c>sprk_fieldmappingrule</c>. Without any Read the query fails, which is told. A profile, a source's record type or some of a profile's
/// rules left out of an answer cannot be told here: the check of the identity's role proves the depth.</para>
/// <para><b>The general profile only.</b> A profile with a purpose key (spaarke-ip-module-r1 task 034) is for a create whose flow names that
/// purpose. A load names none, so it reads the blank key only, as every pair read of <c>DataverseWebApiService</c> does.</para>
/// <para><b>"Active" is Repair's:</b> a profile by its <c>statecode</c>, a rule by <c>sprk_isactive</c>. No state of a record type is looked at.</para>
/// <para>One ask at a time: chunks that ask together wait for the first one's answer instead of reading again.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>DataverseWebApiService.GetFieldMappingProfileWithRulesAsync</c>.
/// Extension: it answers a single profile or null, and its callers rely on that. Cost of doing nothing: a load could not tell a pair of
/// tables that maps nothing from one whose rules were not read.</para>
/// </remarks>
public sealed class MappingPlanSource
{
    private const string RecordTypeTable = "sprk_recordtype_ref";
    private const string RecordTypeTableColumn = "sprk_recordlogicalname";
    private const string ProfileTable = "sprk_fieldmappingprofile";
    private const string RuleTable = "sprk_fieldmappingrule";

    private static readonly IReadOnlyDictionary<string, ColumnMetadata> NoColumns = new Dictionary<string, ColumnMetadata>();

    private readonly IGenericEntityService _entities;
    private readonly Func<string, CancellationToken, Task<IReadOnlySet<string>?>> _conferringColumns;
    private readonly ILogger<MappingPlanSource> _logger;
    private readonly SemaphoreSlim _oneAsk = new(1, 1);
    private readonly Dictionary<(string Target, string Source), MappingPlan> _plans = [];
    private readonly Dictionary<string, IReadOnlyDictionary<string, ColumnMetadata>> _metadata = [];

    /// <summary>The catalog, while every plan asked for with it could be told.</summary>
    private RecordTypes? _types;

    /// <summary>The source of one load.</summary>
    /// <param name="entities">The load's own Dataverse connection.</param>
    /// <param name="conferringColumns">The access-conferring columns of a target table, from Spaarke's own answer; null when they were not
    /// received (<see cref="MappingPlan.ConferringColumns"/>).</param>
    /// <param name="logger">Receives the table and the kind of a fault, never an id or a value.</param>
    public MappingPlanSource(
        IGenericEntityService entities,
        Func<string, CancellationToken, Task<IReadOnlySet<string>?>> conferringColumns,
        ILogger<MappingPlanSource> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _conferringColumns = conferringColumns ?? throw new ArgumentNullException(nameof(conferringColumns));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The plan of every key.</summary>
    internal async Task<IReadOnlyDictionary<MappingPlanKey, MappingPlan>> ReadAsync(
        IReadOnlyCollection<MappingPlanKey> keys, CancellationToken ct)
    {
        await _oneAsk.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var plans = new Dictionary<MappingPlanKey, MappingPlan>();
            var asked = new Dictionary<(string, string), MappingPlan>();
            var types = await Told(async () => await TypesAsync(ct).ConfigureAwait(false), RecordTypeTable, ct).ConfigureAwait(false);
            foreach (var key in keys)
            {
                // A record type the catalog does not hold names no table, so nothing says which rules are meant.
                var source = key.SourceTable ?? (key.RecordTypeId is { } id ? types?.TableOf.GetValueOrDefault(id) : null);
                if (types is null || source is null)
                {
                    plans[key] = MappingPlan.Undetermined;
                    continue;
                }

                var pair = (key.TargetTable, source);
                if (!asked.TryGetValue(pair, out var plan))
                {
                    asked[pair] = plan = await PlanAsync(pair, types, ct).ConfigureAwait(false);
                }

                plans[key] = plan;
            }

            if (plans.Values.Any(plan => plan.State == MappingPlanState.Undetermined))
            {
                _types = null; // the catalog may be why, so the next chunk reads it again
            }

            return plans;
        }
        finally
        {
            _oneAsk.Release();
        }
    }

    /// <summary>The table every record type names, by id; a type that names none is left out. Throws when the catalog was not read whole.</summary>
    internal async Task<IReadOnlyDictionary<Guid, string>> RecordTypeTablesAsync(CancellationToken ct)
    {
        await _oneAsk.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return (await TypesAsync(ct).ConfigureAwait(false)).TableOf;
        }
        finally
        {
            _oneAsk.Release();
        }
    }

    private async Task<MappingPlan> PlanAsync((string Target, string Source) pair, RecordTypes types, CancellationToken ct)
    {
        if (!_plans.TryGetValue(pair, out var plan))
        {
            plan = await Told(() => ReadPlanAsync(pair, types, ct), ProfileTable, ct).ConfigureAwait(false) ?? MappingPlan.Undetermined;
        }

        // The list is asked for until it is received: without it only an Update is undecided.
        if (plan.State == MappingPlanState.Found && !plan.Rules.IsEmpty && plan.ConferringColumns is null
            && await Told(() => _conferringColumns(pair.Target, ct), pair.Target, ct).ConfigureAwait(false) is { } conferring)
        {
            plan = MappingPlan.Found(pair.Source, plan.Rules, plan.SourceColumns, plan.TargetColumns, conferring, plan.ProfileId);
        }

        if (plan.State != MappingPlanState.Undetermined)
        {
            _plans[pair] = plan;
        }

        return plan;
    }

    private async Task<MappingPlan?> ReadPlanAsync((string Target, string Source) pair, RecordTypes types, CancellationToken ct)
    {
        var (targets, sources) = (types.Of(pair.Target), types.Of(pair.Source));
        if (targets.Count != 1 || sources.Count > 1)
        {
            return MappingPlan.Undetermined; // the table that is loaded has one record type everywhere
        }

        if (sources.Count == 0)
        {
            // A profile names both tables by their record types. A type without a table could be the missing one.
            return types.EveryTypeNamesATable ? MappingPlan.NoProfile : MappingPlan.Undetermined;
        }

        var profiles = await WholeAsync(ProfileTable, [ProfileTable + "id"], ct,
            ("statecode", 0), ("sprk_sourcerecordtype", sources[0]), ("sprk_targetrecordtype", targets[0]),
            (FieldMappingColumns.PurposeKey, null)).ConfigureAwait(false);
        if (profiles.Count != 1)
        {
            return profiles.Count == 0 ? MappingPlan.NoProfile : MappingPlan.SeveralProfiles;
        }

        // Whatever their flag: a profile without any rule was not read whole, one with inactive rules only maps nothing.
        var held = await WholeAsync(RuleTable, FieldMappingColumns.RuleColumns, ct, (ProfileTable, profiles[0].Id)).ConfigureAwait(false);
        if (held.Count == 0)
        {
            return MappingPlan.Undetermined;
        }

        var rules = held.Select(RuleOf).Where(rule => rule.IsActive).ToList();
        return rules.Count == 0
            ? MappingPlan.Found(pair.Source, rules, NoColumns, NoColumns, null, profiles[0].Id)
            : MappingPlan.Found(
                pair.Source, rules, await ColumnsAsync(pair.Source, ct).ConfigureAwait(false), await ColumnsAsync(pair.Target, ct).ConfigureAwait(false),
                null, profiles[0].Id);
    }

    /// <summary>The catalog. Throws when it was not read whole; every environment holds record types, so one without a row was not.</summary>
    private async Task<RecordTypes> TypesAsync(CancellationToken ct)
    {
        if (_types is null)
        {
            var rows = await WholeAsync(RecordTypeTable, [RecordTypeTableColumn], ct).ConfigureAwait(false);
            _types = rows.Count > 0
                ? new RecordTypes(rows)
                : throw new InvalidOperationException($"The rows of {RecordTypeTable} were not read whole.");
        }

        return _types;
    }

    private async Task<IReadOnlyDictionary<string, ColumnMetadata>> ColumnsAsync(string table, CancellationToken ct)
    {
        if (!_metadata.TryGetValue(table, out var columns))
        {
            columns = await _entities.GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
            if (columns is not { Count: > 0 })
            {
                throw new InvalidOperationException($"The columns of {table} were not returned.");
            }

            _metadata[table] = columns;
        }

        return columns;
    }

    /// <summary>Every row of <paramref name="table"/> that meets the conditions (null: the column is blank); throws when one answer does not hold them all.</summary>
    private async Task<IReadOnlyList<Entity>> WholeAsync(
        string table, string[] columns, CancellationToken ct, params (string Column, object? Value)[] conditions)
    {
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet(columns) };
        foreach (var (column, value) in conditions)
        {
            if (value is null)
            {
                query.Criteria.AddCondition(column, ConditionOperator.Null);
            }
            else
            {
                query.Criteria.AddCondition(column, ConditionOperator.Equal, value);
            }
        }

        var read = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return read is { MoreRecords: false } && read.Entities.All(row => row.Id != Guid.Empty)
            ? [.. read.Entities]
            : throw new InvalidOperationException($"The rows of {table} were not read whole.");
    }

    /// <summary>What <paramref name="read"/> answers; null when it could not be told. Cancellation propagates.</summary>
    private async Task<T?> Told<T>(Func<Task<T?>> read, string table, CancellationToken ct)
        where T : class
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning("[ONBOARDING-MAPPING] The field-mapping rules could not be told: {Table} ({ExceptionType})", table, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>One rule row as the profile reader maps it (<see cref="DataverseWebApiService.MapToFieldMappingRuleEntity"/>).</summary>
    /// <exception cref="InvalidOperationException">The row does not state whether it is active: it was not read whole, and a rule is never
    /// dropped for that.</exception>
    internal static FieldMappingRuleEntity RuleOf(Entity row)
    {
        int Choice(string column) => row.GetAttributeValue<OptionSetValue>(column)?.Value ?? 0;
        if (row.GetAttributeValue<bool?>("sprk_isactive") is not { } isActive)
        {
            throw new InvalidOperationException("A field-mapping rule came back without its active flag.");
        }

        return new FieldMappingRuleEntity
        {
            Id = row.Id,
            Name = row.GetAttributeValue<string>("sprk_name") ?? string.Empty,
            ProfileId = row.GetAttributeValue<EntityReference>(ProfileTable)?.Id ?? Guid.Empty,
            SourceField = row.GetAttributeValue<string>("sprk_sourcefield") ?? string.Empty,
            SourceFieldType = FieldMappingColumns.NormalizeFieldType(Choice("sprk_sourcefieldtype")),
            TargetField = (row.GetAttributeValue<string>("sprk_targetfield") ?? string.Empty).Trim(),
            TargetFieldType = FieldMappingColumns.NormalizeFieldType(Choice("sprk_targetfieldtype")),
            MappingType = Choice("sprk_mapping_type"),
            CompatibilityMode = Choice("sprk_compatibilitymode"),
            IsRequired = row.GetAttributeValue<bool?>("sprk_isrequired") ?? false,
            DefaultValue = row.GetAttributeValue<string>("sprk_defaultvalue"),
            Expression = row.GetAttributeValue<string>("sprk_expression"),
            IsCascadingSource = row.GetAttributeValue<bool?>("sprk_iscascadingsource") ?? false,
            ExecutionOrder = row.GetAttributeValue<int?>("sprk_executionorder") ?? 0,
            IsActive = isActive,
            SyncMode = Choice("sprk_syncmode"),
        };
    }

    /// <summary>The whole record-type catalog.</summary>
    private sealed class RecordTypes
    {
        private readonly ILookup<string, Guid> _typesOf;

        public RecordTypes(IReadOnlyList<Entity> rows)
        {
            TableOf = rows
                .Select(row => (row.Id, Table: row.GetAttributeValue<string>(RecordTypeTableColumn)?.Trim().ToLowerInvariant()))
                .Where(type => !string.IsNullOrEmpty(type.Table))
                .ToDictionary(type => type.Id, type => type.Table!);
            _typesOf = TableOf.ToLookup(type => type.Value, type => type.Key, StringComparer.Ordinal);
            EveryTypeNamesATable = TableOf.Count == rows.Count;
        }

        public IReadOnlyDictionary<Guid, string> TableOf { get; }

        public bool EveryTypeNamesATable { get; }

        public IReadOnlyList<Guid> Of(string table) => [.. _typesOf[table]];
    }
}

/// <summary>Loads <see cref="MappingPlan.Fact"/>: every key gets an entry.</summary>
/// <remarks><b>Component justification (CLAUDE.md §11).</b> Existing: none loads this fact. Extension: a loader fills one kind. Cost of doing
/// nothing: every row of a load with a filing parent is refused as undecided.</remarks>
public sealed class MappingPlanLoader(MappingPlanSource plans) : ReferenceFactLoader<MappingPlanKey, MappingPlan>
{
    /// <inheritdoc />
    public override ReferenceFactKind<MappingPlanKey, MappingPlan> Kind => MappingPlan.Fact;

    /// <inheritdoc />
    protected override Task<IReadOnlyDictionary<MappingPlanKey, MappingPlan>> LoadAsync(
        IReadOnlyCollection<MappingPlanKey> keys, InvariantWriteContext context, CancellationToken ct) => plans.ReadAsync(keys, ct);
}

/// <summary>Loads <see cref="RegardingRecordUrlCheck.RecordTypeTable"/> from the same catalog. A type that is not in it, or names no table,
/// gets no entry; a catalog that was not read whole fails the call, because the fact has no word for "could not be told".</summary>
/// <remarks><b>Component justification (CLAUDE.md §11).</b> Existing: none loads this fact. Extension: a loader fills one kind. Cost of doing
/// nothing: a row filed by its regarding pair is refused as undecided.</remarks>
public sealed class RecordTypeTableLoader(MappingPlanSource plans) : ReferenceFactLoader<Guid, string>
{
    /// <inheritdoc />
    public override ReferenceFactKind<Guid, string> Kind => RegardingRecordUrlCheck.RecordTypeTable;

    /// <inheritdoc />
    protected override async Task<IReadOnlyDictionary<Guid, string>> LoadAsync(
        IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct)
    {
        var tables = await plans.RecordTypeTablesAsync(ct).ConfigureAwait(false);
        return keys.Where(tables.ContainsKey).ToDictionary(id => id, id => tables[id]);
    }
}
