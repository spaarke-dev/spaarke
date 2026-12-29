using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Rows;
using Sprk.Onboarding.Job.Stages.Rows.Facts;
using Sprk.Onboarding.Job.Tests.Mapping.CodeLists;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>
/// What the record rules read of Dataverse: the business units, the teams, the record types and the records that rows name. The job stands in
/// a unit below the root; the four reserved units are beside it. All data is synthetic.
/// </summary>
internal sealed class RuleWorld
{
    public const string UnitTable = "businessunit";
    public const string TeamTable = "team";
    public const string RecordTypes = "sprk_recordtype_ref";
    public const string Profiles = "sprk_fieldmappingprofile";
    public const string MappingRules = "sprk_fieldmappingrule";

    public static readonly Guid Me = Guid.Parse("03400000-0000-4000-8000-0000000000e1");
    public static readonly Guid SecureTeam = Guid.Parse("03400000-0000-4000-8000-0000000000e2");

    private readonly ConcurrentQueue<QueryExpression> _reads = [];

    public RuleWorld()
    {
        Root = Unit("Root", null);
        Own = Unit("Sample customer", Root);
        Below = Unit("Sample office", Own);
        Beside = Unit("Another customer", Root);
        Secure = Unit(Units.SecureRecord!, Root);
        Messages = Unit(Units.DirectMessages!, Root);
        External = Unit(BusinessUnitScopes.ExternalCollaborators, Root);
        Ontology = Unit(BusinessUnitScopes.OntologyWriter, Root);
        Team(AnswersRoutes.OwnTeam, Own);
        Team(SecureTeam, Secure);
        Records.Add(new Entity(TeamTable, Guid.NewGuid()) { ["businessunitid"] = Ref(Secure), ["teamtype"] = new OptionSetValue(0), ["isdefault"] = true });
        foreach (var table in new[] { "sprk_matter", "sprk_project", "sprk_event", "sprk_communication", "sprk_document" })
        {
            Records.Add(new Entity(RecordTypes, Guid.NewGuid()) { ["sprk_recordlogicalname"] = table });
        }

        Dataverse = new ReadOnlyDataverse
        {
            Reads = Answer,
            Retrieves = (table, id) => new Entity(table, id) { ["businessunitid"] = Home == Guid.Empty ? null : Ref(Home) },
        };
        Home = Own;
    }

    public ReservedUnitOptions Units { get; } = new() { SecureRecord = "Sample secure", DirectMessages = "Sample messages" };

    public Guid Root { get; }

    public Guid Own { get; }

    public Guid Below { get; }

    public Guid Beside { get; }

    public Guid Secure { get; }

    public Guid Messages { get; }

    public Guid External { get; }

    public Guid Ontology { get; }

    /// <summary>The unit the job's own user is in.</summary>
    public Guid Home { get; set; }

    public List<Entity> Records { get; } = [];

    /// <summary>The tables whose read fails, and those whose answer says there is more and gives nothing.</summary>
    public HashSet<string> Faults { get; } = [];

    public HashSet<string> Partial { get; } = [];

    /// <summary>Whether the job may read the Access Permission, which is field-secured.</summary>
    public bool MayReadLevels { get; set; } = true;

    public ReadOnlyDataverse Dataverse { get; }

    public IReadOnlyList<QueryExpression> Reads => [.. _reads];

    public Entity UnitNamed(string name) => Records.Single(record => record.LogicalName == UnitTable && (string)record["name"] == name);

    public Guid Unit(string name, Guid? parent)
    {
        var unit = new Entity(UnitTable, Guid.NewGuid()) { ["name"] = name, ["parentbusinessunitid"] = parent is { } id ? Ref(id) : null };
        Records.Add(unit);
        return unit.Id;
    }

    public Guid Team(Guid id, Guid unit)
    {
        Records.Add(new Entity(TeamTable, id) { ["businessunitid"] = Ref(unit), ["teamtype"] = new OptionSetValue(0), ["isdefault"] = false });
        return id;
    }

    /// <summary>A record that Dataverse has, at a version, with the ordinary Access Permission stated.</summary>
    public Guid Record(string table, Guid? id = null, params (string Column, object? Value)[] columns)
    {
        var record = new Entity(table, id ?? Guid.NewGuid()) { RowVersion = "7001", ["sprk_accesspermission"] = new OptionSetValue(AccessPermissionLevels.Standard) };
        foreach (var (column, value) in columns)
        {
            record[column] = value;
        }

        Records.Add(record);
        return record.Id;
    }

    /// <summary>An active field-mapping profile from one table to another.</summary>
    public Guid Profile(string source, string target)
    {
        EntityReference TypeOf(string table) => Records.Single(record => record.LogicalName == RecordTypes && (string)record["sprk_recordlogicalname"] == table).ToEntityReference();
        var profile = new Entity(Profiles, Guid.NewGuid()) { ["sprk_sourcerecordtype"] = TypeOf(source), ["sprk_targetrecordtype"] = TypeOf(target), ["statecode"] = new OptionSetValue(0) };
        Records.Add(profile);
        return profile.Id;
    }

    /// <summary>A rule of a profile; without another mapping type it copies <paramref name="source"/>.</summary>
    public Guid MappingRule(
        Guid profile, string target, string? source = null, int type = CreateTimeFieldMapping.FieldTypeText, int mapping = CreateTimeFieldMapping.MappingTypeCopy,
        string? value = null, string? expression = null, int order = 1, bool isActive = true)
    {
        var rule = new Entity(MappingRules, Guid.NewGuid())
        {
            ["sprk_name"] = "Gecko-Rule",
            [Profiles] = new EntityReference(Profiles, profile),
            ["sprk_sourcefield"] = source,
            ["sprk_sourcefieldtype"] = new OptionSetValue(type),
            ["sprk_targetfield"] = target,
            ["sprk_targetfieldtype"] = new OptionSetValue(type),
            ["sprk_mapping_type"] = new OptionSetValue(mapping),
            ["sprk_defaultvalue"] = value,
            ["sprk_expression"] = expression,
            ["sprk_executionorder"] = order,
            ["sprk_isactive"] = isActive,
        };
        Records.Add(rule);
        return rule.Id;
    }

    /// <summary>The columns of the loaded tables, each lookup with its target and the rest as text.</summary>
    public void Describe(TableDescriptorRegistry tables)
    {
        foreach (var table in tables.All)
        {
            Dataverse.Column(table.Table, Text("sprk_sourceid"));
            foreach (var column in table.Columns)
            {
                Dataverse.Column(table.Table, Text(column));
            }

            foreach (var lookup in table.ParentLookups)
            {
                Dataverse.Column(table.Table, new ColumnMetadata(lookup.Column, "Lookup", true, false, null, Targets: [lookup.TargetTable], IsValidForCreate: true));
            }

            foreach (var column in new[] { "sprk_issecure", "sprk_containerid", "sprk_searchindexname", "sprk_regardingrecordid", "sprk_externaltenantid" })
            {
                Dataverse.Column(table.Table, column == "sprk_issecure" ? new ColumnMetadata(column, "Boolean", true, false, null, IsValidForCreate: true) : Text(column));
            }

            Dataverse.Column(table.Table, new ColumnMetadata("sprk_accesspermission", "Picklist", true, true, null));
        }

        static ColumnMetadata Text(string column) => new(column, "String", true, false, 200, IsValidForCreate: true);
    }

    private static EntityReference Ref(Guid unit) => new(UnitTable, unit);

    public EntityCollection Answer(QueryExpression query)
    {
        _reads.Enqueue(new QueryExpression(query.EntityName) { ColumnSet = query.ColumnSet, Criteria = query.Criteria });
        if (Faults.Contains(query.EntityName))
        {
            throw new TimeoutException("Sample fault.");
        }

        if (Partial.Contains(query.EntityName))
        {
            return new EntityCollection { MoreRecords = true, PagingCookie = "page 1" };
        }

        return new EntityCollection([.. query.EntityName switch
        {
            "systemuser" => [new Entity("systemuser", Me)],
            "role" => [],
            "fieldpermission" => MayReadLevels
                ? query.Criteria.Conditions.Single(condition => condition.AttributeName == "attributelogicalname").Values
                    .SelectMany(column => new[] { "sprk_matter", "sprk_project" }.Select(table => new Entity("fieldpermission", Guid.NewGuid()) { ["entityname"] = table, ["attributelogicalname"] = column }))
                : [],
            _ => (IEnumerable<Entity>)[.. Records.Where(record => record.LogicalName == query.EntityName && query.Criteria.Conditions.All(condition => Meets(record, condition)))],
        }]);
    }

    private static bool Meets(Entity record, ConditionExpression condition)
    {
        var held = condition.AttributeName == record.LogicalName + "id" ? record.Id : record.GetAttributeValue<object>(condition.AttributeName) switch
        {
            EntityReference reference => reference.Id,
            OptionSetValue option => option.Value,
            var value => value,
        };
        return condition.Operator switch
        {
            ConditionOperator.Null => held is null,
            ConditionOperator.Equal or ConditionOperator.In => held is string text
                ? condition.Values.OfType<string>().Contains(text.Trim(), StringComparer.OrdinalIgnoreCase)
                : held is not null && condition.Values.Contains(held),
            _ => throw new NotSupportedException(condition.Operator.ToString()),
        };
    }
}

/// <summary>The job's registries, but with every table that has rules open to loads. The rules themselves are the job's own.</summary>
internal sealed class OpenRegistries(IGenericEntityService dataverse, IOptions<ReservedUnitOptions> units, ILoggerFactory loggers)
    : RecordRuleRegistries(dataverse, units, loggers)
{
    /// <summary>What stands in for the registry of the rows under a row of the batch.</summary>
    public Func<IRecordInvariantRegistry, IRecordInvariantRegistry> UnderBatchParent { get; init; } = registry => registry;

    /// <summary>The answer for every table that has rules.</summary>
    public RecordTableAdmission Admission { get; init; } = RecordTableAdmission.Admitted;

    public override async Task<RecordRules> OfRunAsync(
        Func<IReadOnlyCollection<OwnerQuestion>, CancellationToken, Task<IReadOnlyDictionary<OwnerQuestion, OwnerAnswer>>> owners,
        Func<string, IReadOnlySet<string>?> conferringColumns, CancellationToken ct)
    {
        var rules = await base.OfRunAsync(owners, conferringColumns, ct);
        return rules with { Whole = new Admitting(rules.Whole, Admission), UnderBatchParent = UnderBatchParent(new Admitting(rules.UnderBatchParent, Admission)) };
    }

    private sealed class Admitting(IRecordInvariantRegistry inner, RecordTableAdmission admission) : IRecordInvariantRegistry
    {
        public RecordTableAdmission GetTableAdmission(string tableLogicalName) =>
            inner.GetTableAdmission(tableLogicalName) is RecordTableAdmission.Unregistered ? RecordTableAdmission.Unregistered : admission;

        public Task<IReadOnlyList<InvariantRowDecision>> EvaluateAsync(
            string tableLogicalName, IReadOnlyList<InvariantRow> rows, InvariantWriteContext context, CancellationToken ct = default) =>
            inner.EvaluateAsync(tableLogicalName, rows, context, ct);
    }
}

/// <summary>Refuses every row as the registry does when a rule throws.</summary>
internal sealed class FailsAll : IRecordInvariantRegistry
{
    public RecordTableAdmission GetTableAdmission(string tableLogicalName) => RecordTableAdmission.Admitted;

    public Task<IReadOnlyList<InvariantRowDecision>> EvaluateAsync(
        string tableLogicalName, IReadOnlyList<InvariantRow> rows, InvariantWriteContext context, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<InvariantRowDecision>>([.. rows.Select(_ => InvariantRowDecision.Reject(RecordInvariantRegistry.FaultCode, null, "failed"))]);
}

/// <summary>Accepts every row, as no registry may do for a row whose owner is not known.</summary>
internal sealed class AcceptsAll : IRecordInvariantRegistry
{
    public RecordTableAdmission GetTableAdmission(string tableLogicalName) => RecordTableAdmission.Admitted;

    public Task<IReadOnlyList<InvariantRowDecision>> EvaluateAsync(
        string tableLogicalName, IReadOnlyList<InvariantRow> rows, InvariantWriteContext context, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<InvariantRowDecision>>([.. rows.Select(_ => InvariantRowDecision.Accept())]);
}
