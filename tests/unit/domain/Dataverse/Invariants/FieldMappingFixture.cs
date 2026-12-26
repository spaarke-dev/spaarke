using System.Collections.Frozen;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using static Spaarke.Dataverse.FieldMapping.CreateTimeFieldMapping;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// A row that goes through every entry of <see cref="RecordInvariants.Entries"/> with a filing parent whose values the field-mapping
/// rules copy (data-onboarding task 015 slice 4d-4). By default the parent is an ordinary, Standard matter owned by a team, every
/// column is readable, and every fact about it carries one row version.
/// </summary>
public sealed class FieldMappingFixture
{
    public const string Event = "sprk_event";
    public const string Message = "sprk_communication";
    public const string Document = "sprk_document";
    public const string Matter = "sprk_matter";
    public const string Attorney = "sprk_assignedattorney1";

    public static readonly Guid MatterId = Guid.Parse("f1000000-0000-0000-0000-00000000000f");
    public static readonly Guid ProjectId = Guid.Parse("f2000000-0000-0000-0000-00000000000f");
    public static readonly Guid InvoiceId = Guid.Parse("f3000000-0000-0000-0000-00000000000f");
    public static readonly Guid PersonId = Guid.Parse("f4000000-0000-0000-0000-00000000000f");
    public static readonly Guid FirmId = Guid.Parse("f5000000-0000-0000-0000-00000000000f");
    public static readonly Guid MatterType = Guid.Parse("f6000000-0000-0000-0000-00000000000f");
    public static readonly Guid InvoiceType = Guid.Parse("f6100000-0000-0000-0000-00000000000f");
    public static readonly Guid ServiceRequestType = Guid.Parse("f6200000-0000-0000-0000-00000000000f");
    public static readonly Guid SecureTeam = Guid.Parse("f9000000-0000-0000-0000-00000000000f");
    public static readonly Guid Batch = Guid.Parse("fa000000-0000-0000-0000-00000000000f");
    public static readonly Guid StoredId = Guid.Parse("fb000000-0000-0000-0000-00000000000f");
    public const string StoredVersion = "88";

    /// <summary>The record types and the tables they name. A test may add one.</summary>
    public Dictionary<Guid, string> Types { get; } = new()
    {
        [MatterType] = Matter,
        [InvoiceType] = "sprk_invoice",
        [ServiceRequestType] = "sprk_servicerequest",
    };

    /// <summary>The parent's columns, by default those the owner, Secure and Restricted rules read.</summary>
    public Entity Parent { get; init; } = new(Matter, MatterId)
    {
        ["ownerid"] = OwnerFixture.Team(OwnerFixture.OwnerTeam),
        ["sprk_issecure"] = false,
        ["sprk_accesspermission"] = new OptionSetValue(AccessPermissionLevels.Standard),
    };

    /// <summary>The rules from the parent's table to the row's.</summary>
    public List<FieldMappingRuleEntity> Rules { get; init; } = [];

    /// <summary>Metadata that differs from the default (text, or the rule's type; not field-secured). Null takes the column out.</summary>
    public Dictionary<string, ColumnMetadata?> SourceOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, ColumnMetadata?> TargetOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string>? Conferring { get; set; } = [];

    /// <summary>Instead of the plan of <see cref="Rules"/>.</summary>
    public MappingPlan? Plan { get; set; }

    /// <summary>Whether the parent's own fact is loaded; and what it says instead of <see cref="Parent"/>.</summary>
    public bool LoadsParent { get; set; } = true;

    public MappingParent? ParentAnswer { get; set; }

    public HashSet<string> Unreadable { get; } = new(StringComparer.OrdinalIgnoreCase);

    public SecureOwnerTeamAnswer? SecureOwnerTeam { get; set; } = new(SecureOwnerTeamState.Known, SecureTeam);

    public string? ParentVersion { get; set; } = OwnerFixture.ParentVersion;

    public string? LevelVersion { get; set; } = OwnerFixture.ParentVersion;

    public string? StampVersion { get; set; } = OwnerFixture.ParentVersion;

    /// <summary>The level the parent gives, which the level rule reads on its own.</summary>
    public int Level { get; set; } = AccessPermissionLevels.Standard;

    /// <summary>Instead of <see cref="Level"/> at <see cref="LevelVersion"/>, for every key.</summary>
    public InheritedPermission? LevelAnswer { get; set; }

    public Func<OwnerQuestion, OwnerAnswer>? Answer { get; set; }

    public Dictionary<IntermediateRowKey, CoreAncestorRowDerivation> Rows { get; } = new(IntermediateRowKey.Comparer);

    public InvariantWriteContext Context { get; init; } = new(
        new InvariantPrincipal.Migration("migration", Batch, Guid.Parse("10000000-0000-0000-0000-000000000001"), null), "corr-mapping")
    {
        LoadingIdentityId = OwnerFixture.LoadingIdentity,
    };

    /// <summary>Loaders that take the place of this world's own for the kinds they fill.</summary>
    public IReferenceFactLoader[] Instead { get; set; } = [];

    /// <summary>What the mapping came to, as a later report reads it.</summary>
    public FilingParentFill? Outcome { get; private set; }

    /// <summary>Every plan and parent asked for.</summary>
    public List<object> Asked { get; } = [];

    // ── The facts ─────────────────────────────────────────────────────────────────────────────────────────────────────

    public MappingPlan PlanFound() => MappingPlan.Found(Parent.LogicalName, Rules, SourceColumns(), TargetColumns(), Conferring);

    public Dictionary<string, ColumnMetadata> SourceColumns()
    {
        var names = Parent.Attributes.Keys.Concat(CollectSourceColumns(Rules)).Concat(["ownerid", "sprk_issecure", "sprk_accesspermission"]);
        return Overridden(names.Distinct().ToDictionary(c => c, c => RepairWorld.Typed(c, "String")), SourceOverrides);
    }

    public Dictionary<string, ColumnMetadata> TargetColumns()
    {
        var columns = new Dictionary<string, ColumnMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in Rules)
        {
            var column = rule.TargetField.Trim();
            columns[column] = RepairWorld.Typed(column, RepairWorld.AttributeTypeOf(rule.TargetFieldType)) with { IsValidForCreate = true };
        }

        return Overridden(columns, TargetOverrides);
    }

    private static Dictionary<string, ColumnMetadata> Overridden(
        Dictionary<string, ColumnMetadata> columns, Dictionary<string, ColumnMetadata?> overrides)
    {
        var all = new Dictionary<string, ColumnMetadata>(columns, StringComparer.OrdinalIgnoreCase);
        foreach (var (column, metadata) in overrides)
        {
            all.Remove(column);
            if (metadata is not null)
                all[column] = metadata;
        }

        return all;
    }

    public MappingParent ParentFound() => ParentAnswer ?? MappingParent.Found(
        Parent, SourceColumns().Keys.Where(c => !Unreadable.Contains(c)), SecureOwnerTeam, ParentVersion);

    private IReferenceFactLoader[] Loaders()
    {
        var level = LevelAnswer ?? InheritedPermission.FromTops([Level]) with { RowVersion = LevelVersion };
        return
        [
            RecordNumberFixture.NoNumberTaken,
            .. OwnerFixture.Loaders(Types, Rows, key => { Asked.Add(key); return Plan ?? PlanFound(); }, Answer),
            new OwnerFixture.FactLoader<InheritedPermissionKey, InheritedPermission>(InheritedPermission.Fact, _ => level),
            new OwnerFixture.FactLoader<Guid, string>(RegardingRecordUrlCheck.RecordTypeTable, id => Types[id]),
            new OwnerFixture.FactLoader<IntermediateRowKey, CoreAncestorRowDerivation>(
                CoreAncestorStampCheck.IntermediateRow,
                key => Rows.TryGetValue(key, out var row) ? row : new(CoreAncestorRowKind.NoStamp, []) { RowVersion = StampVersion }),
            .. LoadsParent
                ? new IReferenceFactLoader[]
                {
                    new OwnerFixture.FactLoader<MappingParentKey, MappingParent>(
                        MappingParent.Fact, key => { Asked.Add(key); return ParentFound(); }),
                }
                : [],
        ];
    }

    // ── The row ───────────────────────────────────────────────────────────────────────────────────────────────────────

    public static string MatterLookup(string table) => table == Document ? "sprk_matter" : "sprk_regardingmatter";

    public static string ProjectLookup(string table) => table == Document ? "sprk_project" : "sprk_regardingproject";

    public static EntityReference Ref(string table, Guid id) => new(table, id);

    /// <summary>A Create filed under the matter, with the columns given.</summary>
    public static InvariantRow NewUnderTheMatter(string table, params (string Column, object? Value)[] columns) =>
        New(table, [(MatterLookup(table), Ref(Matter, MatterId)), .. columns]);

    public static InvariantRow New(string table, params (string Column, object? Value)[] columns) =>
        new(Payload(table, columns), InvariantOperation.Create);

    /// <summary>An Update of a row a load filed under the matter, holding <paramref name="stored"/>, all of it read but for
    /// <paramref name="unread"/>.</summary>
    public static InvariantRow StoredUnderTheMatter(
        string table, (string Column, object? Value)[] payload, (string Column, object? Value)[]? stored = null, string[]? unread = null)
    {
        var held = Payload(table, [(MatterLookup(table), Ref(Matter, MatterId)), ("sprk_accesspermission", new OptionSetValue(AccessPermissionLevels.Standard)), .. stored ?? []]);
        held.Id = StoredId;
        held.RowVersion = StoredVersion;
        var loaded = OwnerFixture.AsLoaded(new InvariantRow(new Entity(table), InvariantOperation.Update(held))).Operation.StoredRow!;
        foreach (var column in unread ?? [])
            loaded.Attributes.Remove(column);
        var read = unread is null
            ? StoredColumns.All
            : StoredColumns.Of([.. RecordColumnSupplyTests.SchemaColumns(table).Append("versionnumber").Except(unread)]);
        return new InvariantRow(Payload(table, payload), InvariantOperation.Update(loaded, read)) { MappedCreatorId = OwnerFixture.Creator };
    }

    /// <summary>As <see cref="StoredUnderTheMatter"/>, with the matter lookup empty: filed by <paramref name="stored"/> only.</summary>
    public static InvariantRow Stored(
        string table, (string Column, object? Value)[] payload, (string Column, object? Value)[] stored, string[]? unread = null) =>
        StoredUnderTheMatter(table, payload, [(MatterLookup(table), null), .. stored], unread);

    /// <summary>The row said to be one this batch created, sent on the version that was read.</summary>
    public static InvariantRow OfThisBatch(InvariantRow row) => row with { CreatedByBatchId = Batch, ConditionalRowVersion = StoredVersion };

    private static Entity Payload(string table, (string Column, object? Value)[] columns)
    {
        var row = new Entity(table);
        foreach (var (column, value) in columns)
            row[column] = value;
        return row;
    }

    /// <summary>Through every registered entry, as the writer hands a row in: declared are the columns the row says, else all it holds.
    /// <see cref="Outcome"/> is what the mapping derivation saw.</summary>
    public async Task<InvariantRowDecision> Decide(InvariantRow row, params InvariantEntry[] extra)
    {
        Outcome = null;
        var table = row.Row.LogicalName;
        var handed = row with
        {
            SuppliedColumns = row.SuppliedColumns ?? row.Row.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        };
        if (row.Operation.Kind == InvariantOperationKind.Create)
            handed = RecordNumberFixture.WithOwnerBind(RecordNumberFixture.WithLegacyNumber(handed));
        return (await Registry(table, extra).EvaluateAsync(table, [handed], Context)).Single();
    }

    /// <summary>The registry over every registered entry and this world's facts. <see cref="Outcome"/> is the last row it judged.</summary>
    public RecordInvariantRegistry Registry(string table, params InvariantEntry[] extra) =>
        new(RecordInvariants.Entries.Concat(extra)
            .Append(new InvariantEntry(table, FieldMappingFromFilingParentDerivation.Order - 1, new Reader(this, table))),
            Loaders().Where(own => !Instead.Any(other => other.Kind == own.Kind)).Concat(Instead));

    public MappedTargetOutcome Target(string column) => Outcome!.Targets.Single(t => t.Column == column);

    // ── Rules ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    public static FieldMappingRuleEntity Copy(string source, string target, int type = FieldTypeText) => Rule(target, type, MappingTypeCopy, source);

    public static FieldMappingRuleEntity Lookup(string column) => Copy(column, column, FieldTypeLookup);

    public static FieldMappingRuleEntity Default(string target, string value, int type = FieldTypeText)
    {
        var rule = Rule(target, type, MappingTypeDefault, string.Empty);
        rule.DefaultValue = value;
        return rule;
    }

    public static FieldMappingRuleEntity Expression(int mappingType, string expression, string target, int type = FieldTypeText)
    {
        var rule = Rule(target, type, mappingType, string.Empty);
        rule.Expression = expression;
        return rule;
    }

    private static FieldMappingRuleEntity Rule(string target, int type, int mappingType, string source) => new()
    {
        Id = Guid.NewGuid(),
        Name = $"{source} -> {target}",
        SourceField = source,
        TargetField = target,
        TargetFieldType = type,
        MappingType = mappingType,
        ExecutionOrder = 1,
        IsActive = true,
    };

    /// <summary>A world whose matter names an attorney, copied into the row's own.</summary>
    public static FieldMappingFixture WithAnAttorney(string table = Event)
    {
        var column = AssignedColumn(table);
        var world = new FieldMappingFixture { Rules = [Copy(Attorney, column, FieldTypeLookup), Copy("sprk_clientname", "sprk_clientname")] };
        world.Parent[Attorney] = Ref("contact", PersonId);
        world.Parent["sprk_clientname"] = "Acme";
        return world;
    }

    /// <summary>An assigned column of <paramref name="table"/> that names a contact.</summary>
    public static string AssignedColumn(string table) => table == Event ? Attorney : "sprk_assignedtoexternal";

    /// <summary>Reads the mapping's outcome where the derivation computes it, and proposes nothing.</summary>
    private sealed class Reader(FieldMappingFixture world, string table) : IRowDerivation
    {
        public string Name => "reader";

        public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) => [];

        public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
        {
            world.Outcome = new FieldMappingFromFilingParentDerivation(table).PlanFor(row, context, refs);
            return DerivationResult.None;
        }
    }
}
