using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using static Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants.FieldMappingFixture;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// The Dataverse the mapping loaders read, made from a <see cref="FieldMappingFixture"/>: its record types, one active profile from the
/// matter to the event with the fixture's rules, both tables' metadata, and the fixture's parent. The loaders take the place of the
/// fixture's own facts, so a decision comes from what they read. A query answers by its conditions; <see cref="Reads"/> holds each.
/// </summary>
public sealed class MappingWorld
{
    public const string Types = "sprk_recordtype_ref";
    public const string Profiles = "sprk_fieldmappingprofile";
    public const string RuleRows = "sprk_fieldmappingrule";
    public static readonly Guid EventType = Guid.Parse("f6300000-0000-0000-0000-00000000000f");
    public static readonly Guid ProfileId = Guid.Parse("f7000000-0000-0000-0000-00000000000f");

    public MappingWorld(FieldMappingFixture? facts = null)
    {
        Facts = facts ?? WithAnAttorney();
        Facts.Parent.RowVersion = OwnerFixture.ParentVersion;
        Heal();
        Rows[Matter] = [Facts.Parent];
        Plans = new MappingPlanSource(
            Entities, (table, _) => ConferringFault ? throw new InvalidOperationException("Test.") : Task.FromResult(Asked(table)),
            NullLogger<MappingPlanSource>.Instance);
        Facts.Instead =
        [
            new MappingPlanLoader(Plans),
            new MappingParentLoader(
                Entities, Plans, _ => TeamFault ? throw new InvalidOperationException("Test.") : Task.FromResult(Facts.SecureOwnerTeam!.Value),
                NullLogger<MappingParentLoader>.Instance),
            new RecordTypeTableLoader(Plans),
        ];
    }

    public FieldMappingFixture Facts { get; }

    public MappingPlanSource Plans { get; }

    /// <summary>The rows of each table but the rules, which are the fixture's and <see cref="MoreRules"/>.</summary>
    public Dictionary<string, List<Entity>> Rows { get; } = [];

    public List<Entity> MoreRules { get; } = [];

    /// <summary>The tables whose read fails, and those whose answer says there is a further page.</summary>
    public HashSet<string> Faults { get; } = [];

    public HashSet<string> FurtherPage { get; } = [];

    /// <summary>The tables whose metadata read fails, and those it answers nothing for.</summary>
    public HashSet<string> MetadataFaults { get; } = [];

    public HashSet<string> NoMetadata { get; } = [];

    /// <summary>The rules' table gives none of its rows.</summary>
    public bool HidesRules { get; set; }

    /// <summary>Who may read field-secured columns: "own", "team", "administrator", or nobody.</summary>
    public string? Grant { get; set; }

    public IReadOnlySet<string>? Conferring { get; set; } = new HashSet<string>();

    public bool ConferringFault { get; set; }

    public bool TeamFault { get; set; }

    /// <summary>Runs before a query is answered.</summary>
    public Func<QueryExpression, Task>? Before { get; set; }

    public List<QueryExpression> Reads { get; } = [];

    public List<string> MetadataReads { get; } = [];

    public int ConferringAsks { get; private set; }

    public IGenericEntityService Entities => _entities ??= Dataverse();

    private IGenericEntityService? _entities;

    /// <summary>The catalog, the profile and the metadata as a sound environment gives them.</summary>
    public void Heal()
    {
        Rows[Types] = [Type(MatterType, Matter), Type(InvoiceType, "sprk_invoice"), Type(EventType, Event)];
        Rows[Profiles] = [Profile(ProfileId)];
        foreach (var rule in Facts.Rules.Where(r => r.Id == Guid.Empty))
            rule.Id = Guid.NewGuid();
        foreach (var troubled in new[] { Faults, FurtherPage, MetadataFaults, NoMetadata })
            troubled.Clear();
        HidesRules = false;
    }

    public int ReadsOf(string table) => Reads.Count(q => q.EntityName == table);

    public static Entity Type(Guid id, string? table) => new(Types, id) { ["sprk_recordlogicalname"] = table };

    public static Entity Profile(Guid id, int state = 0, string? purpose = null) => new(Profiles, id)
    {
        ["sprk_sourcerecordtype"] = new EntityReference(Types, MatterType),
        ["sprk_targetrecordtype"] = new EntityReference(Types, EventType),
        ["statecode"] = new OptionSetValue(state),
        ["sprk_purposekey"] = purpose,
    };

    /// <summary>A rule as its table holds it.</summary>
    public static Entity RuleRow(FieldMappingRuleEntity rule) => new(RuleRows, rule.Id)
    {
        ["sprk_name"] = rule.Name,
        [Profiles] = new EntityReference(Profiles, ProfileId),
        ["sprk_sourcefield"] = rule.SourceField,
        ["sprk_targetfield"] = rule.TargetField,
        ["sprk_targetfieldtype"] = new OptionSetValue(rule.TargetFieldType),
        ["sprk_mapping_type"] = new OptionSetValue(rule.MappingType),
        ["sprk_defaultvalue"] = rule.DefaultValue,
        ["sprk_expression"] = rule.Expression,
        ["sprk_executionorder"] = rule.ExecutionOrder,
        ["sprk_isactive"] = rule.IsActive,
    };

    /// <summary>The facts <paramref name="keys"/> get from the loader that fills the kind.</summary>
    public async Task<Func<TKey, FactLookup<TValue>>> Load<TKey, TValue>(
        ReferenceFactKind<TKey, TValue> kind, IReadOnlyCollection<TKey> keys, CancellationToken ct = default)
        where TKey : notnull
    {
        var builder = new ReferenceSnapshot.Builder();
        await Facts.Instead.Single(l => l.Kind == kind).LoadIntoAsync([.. keys.Cast<object>()], Facts.Context, builder, ct);
        var snapshot = builder.Build();
        return key => snapshot.Lookup(kind, key);
    }

    public async Task<MappingPlan> Plan(MappingPlanKey? key = null)
    {
        var asked = key ?? MappingPlanKey.OfTable(Event, Matter);
        return (await Load(MappingPlan.Fact, [asked]))(asked).TryGetValue(out var plan)
            ? plan!
            : throw new InvalidOperationException("Every key gets an entry.");
    }

    public async Task<FactLookup<MappingParent>> Parent(MappingParentKey? key = null)
    {
        var asked = key ?? MappingParentKey.OfRecord(Event, Matter, MatterId);
        return (await Load(MappingParent.Fact, [asked]))(asked);
    }

    private IReadOnlySet<string>? Asked(string table)
    {
        ConferringAsks++;
        return table == Event ? Conferring : throw new InvalidOperationException("Test: asked for " + table);
    }

    private IGenericEntityService Dataverse()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns<QueryExpression, CancellationToken>(async (query, ct) =>
            {
                lock (Reads)
                    Reads.Add(query);
                if (Before is not null)
                    await Before(query);
                ct.ThrowIfCancellationRequested();
                return Faults.Contains(query.EntityName) ? throw new TimeoutException("Test.") : Answer(query);
            });
        entities.Setup(e => e.GetColumnMetadataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, CancellationToken>((table, _) =>
            {
                MetadataReads.Add(table);
                return MetadataFaults.Contains(table) ? throw new TimeoutException("Test.")
                    : Task.FromResult<IReadOnlyDictionary<string, ColumnMetadata>>(
                        NoMetadata.Contains(table) ? new Dictionary<string, ColumnMetadata>()
                        : table == Event ? Facts.TargetColumns() : Facts.SourceColumns());
            });
        return entities.Object;
    }

    private EntityCollection Answer(QueryExpression query)
    {
        IEnumerable<Entity> rows = query.EntityName switch
        {
            "systemuser" => [new Entity("systemuser", OwnerFixture.LoadingIdentity)],
            "role" => Grant == "administrator" ? [new Entity("role", Guid.NewGuid())] : [],
            "fieldpermission" => Grant == (query.LinkEntities.Single().LinkToEntityName == "teamprofiles" ? "team" : "own")
                ? query.Criteria.Conditions.Single(c => c.AttributeName == "attributelogicalname").Values
                    .Select(c => new Entity("fieldpermission", Guid.NewGuid()) { ["attributelogicalname"] = c, ["entityname"] = Matter })
                : [],
            RuleRows => HidesRules ? [] : Facts.Rules.Select(RuleRow).Concat(MoreRules).Where(r => Meets(r, query)),
            _ => Rows.GetValueOrDefault(query.EntityName, []).Where(r => Meets(r, query)),
        };
        return new EntityCollection([.. rows.Select(r => Projected(r, query))]) { MoreRecords = FurtherPage.Contains(query.EntityName) };
    }

    private static bool Meets(Entity row, QueryExpression query) => query.Criteria.Conditions.All(condition =>
    {
        var held = condition.AttributeName == row.LogicalName + "id" ? row.Id : row.GetAttributeValue<object>(condition.AttributeName) switch
        {
            EntityReference reference => reference.Id,
            OptionSetValue option => option.Value,
            var value => value,
        };
        return condition.Operator == ConditionOperator.Null ? held is null : condition.Values.Contains(held);
    });

    /// <summary>The row as Dataverse returns it: the asked columns that hold a value, with their labels.</summary>
    private static Entity Projected(Entity row, QueryExpression query)
    {
        if (query.EntityName is "systemuser" or "role" or "fieldpermission")
            return row;
        var read = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
        foreach (var column in query.ColumnSet.Columns)
        {
            if (row.Attributes.TryGetValue(column, out var value) && value is not null)
                read[column] = value;
            if (row.FormattedValues.TryGetValue(column, out var label))
                read.FormattedValues[column] = label;
        }

        return read;
    }
}
