using System.Collections.Frozen;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;
using RunKind = Spaarke.Dataverse.Invariants.EngineRunKind;
using SinglePathRunKind = Sprk.Bff.Api.Services.Rules.Execution.EngineRunKind;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// The rules engine's rows of the parity corpus (rules-engine-r1 task 417 part 1; contract §2.5): (table, row, principal) gives
/// accept, or a code and a column. Each row goes through every entry of <see cref="RecordInvariants.Entries"/> for
/// <c>sprk_event</c> under each kind of engine run, and under a person and a migration batch for comparison: a write by an engine
/// run is judged by the same invariants as any other write.
/// </summary>
/// <remarks>
/// <para><b>The engine's stamp columns.</b> The registry refuses them whoever writes
/// (<see cref="RecordColumnSets.EventWriterOnlyColumns"/>). Only the BFF single path's engine route lifts that refusal
/// (<see cref="TheEnginesStamps_AreTheStatedDifference_TheSinglePathsEngineRouteLiftsThem_TheRegistryDoesNot"/>).</para>
/// <para><b>The origin.</b> The ordinary engine Task does not name <c>sprk_source</c>: the bulk writer sets it (contract §2.6).</para>
/// <para><b>Guard.</b> <see cref="EveryCheckTheRegistryHasForSprkEvent_HasARowItRefuses"/> fails when a check is registered for
/// <c>sprk_event</c> with no row here, and <see cref="EachRefusal_IsGone_WhenTheChecksThatHoldItAreLeftOut"/> when a row is
/// refused by something other than the checks it names.</para>
/// </remarks>
public partial class InvariantParityTests
{
    private const string EventTable = "sprk_event";
    private const string Ordinary = "an ordinary engine Task";

    private static readonly string[] EngineKinds =
        [.. Enum.GetNames<RunKind>().Select(kind => "EngineRun:" + kind)];

    /// <summary>Every kind of engine run, then the two principals each row is compared under.</summary>
    private static readonly string[] Principals = [.. EngineKinds, "Person", "Migration"];

    private static readonly Guid OtherMatter = Guid.Parse("f1000000-0000-0000-0000-0000000000a1");
    private static readonly Guid OtherTeam = Guid.Parse("e2000000-0000-0000-0000-0000000000a2");

    private sealed record EngineRow(string? Code, string? Column, Type[] RefusedBy, Func<InvariantRow> Build)
    {
        public Func<OwnerQuestion, OwnerAnswer>? Answer { get; init; }

        public InheritedPermission? Level { get; init; }

        /// <summary>The field-mapping rules and filing parent of the row; none when the row maps nothing.</summary>
        public Func<FieldMappingFixture>? Mapping { get; init; }
    }

    private static readonly IReadOnlyDictionary<string, EngineRow> EngineRows = new Dictionary<string, EngineRow>
    {
        // Accepted.
        [Ordinary] = new(null, null, [], () => NewTask()),
        ["an update of an ordinary engine Task"] = new(null, null, [],
            () => StoredTask(("sprk_duedate", new DateTime(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc)))),

        // Refused: at least one row for every check the registry has for sprk_event, in the checks' order.
        ["a server-owned column"] = new(Blocked, "createdonbehalfby", [typeof(ServerOwnedColumnsCheck)],
            () => NewTask(("createdonbehalfby", new EntityReference("systemuser", OtherTeam)))),

        ["a parent named by key"] = new(ParentByIdCheck.NotByIdCode, "sprk_regardingmatter", [typeof(ParentByIdCheck)],
            () => NewTask(("sprk_regardingmatter", new EntityReference("sprk_matter", "sprk_matternumber", "M-1")))),

        ["a Task somebody changed since the load"] = new(UnchangedSinceLoadCheck.ChangedCode, "modifiedby",
            [typeof(UnchangedSinceLoadCheck)],
            () => WithStored(StoredTask(("sprk_description", "d")), "modifiedby", new EntityReference("systemuser", OtherTeam))),

        ["a re-file"] = new(FilingNotMovedCheck.ReparentCode, "sprk_regardingmatter", [typeof(FilingNotMovedCheck)],
            () => StoredTask(("sprk_regardingmatter", new EntityReference("sprk_matter", OtherMatter)))),

        ["a creator column"] = new(AppOnlyColumnRule.Codes.Creator, "sprk_createdbycontact", [typeof(AccessColumnsCheck)],
            () => NewTask(("sprk_createdbycontact", new EntityReference("contact", OtherTeam)))),

        ["a column no source supplies"] = new(ColumnSupplyCheck.NotFromSourceCode, "sprk_containerid", [typeof(ColumnSupplyCheck)],
            () => NewTask(("sprk_containerid", "value"))),

        ["a search index column"] = new(SearchIndexColumnsCheck.ServerOnlyCode, "sprk_searchindexname",
            [typeof(SearchIndexColumnsCheck)], () => NewTask(("sprk_searchindexname", "value"))),

        ["no record number"] = new(RecordNumberCheck.NumberRequiredCode, RecordColumnSets.EventNumberColumn,
            [typeof(RecordNumberCheck)], () => NewTask((RecordColumnSets.EventNumberColumn, null))),

        ["half a regarding pair"] = new(TypeOnlyRegardingPairCheck.TypeOnlyPairCode, RecordColumnSets.RegardingPairTypeColumn,
            [typeof(TypeOnlyRegardingPairCheck)],
            () => NewTask((RecordColumnSets.RegardingPairTypeColumn, RecordType(FieldMappingFixture.MatterType)))),

        ["a record URL with no pair"] = new(RegardingRecordUrlCheck.RecordUrlMismatchCode, RecordColumnSets.RegardingRecordUrlColumn,
            [typeof(RegardingRecordUrlCheck)], () => NewTask((RecordColumnSets.RegardingRecordUrlColumn, "value"))),

        ["a core stamp that differs from the pair"] = new(CoreAncestorStampCheck.StampMismatchCode, "sprk_regardingmatter",
            [typeof(CoreAncestorStampCheck)],
            () => NewTask(
                (RecordColumnSets.RegardingPairTypeColumn, RecordType(FieldMappingFixture.MatterType)),
                (RecordColumnSets.RegardingPairIdColumn, OtherMatter.ToString("D")))),

        ["a new Task under a Secure matter"] = new(SecureSinglePathCheck.SecureCode, "ownerid",
            [typeof(SecureSinglePathCheck), typeof(OwnerCheck)], () => NewTask())
        {
            Answer = _ => OwnerAnswer.Secure([("sprk_matter", FieldMappingFixture.MatterId)]),
        },

        ["an update of a Task under a Secure matter"] = new(SecureSinglePathCheck.SecureCode, "ownerid",
            [typeof(SecureSinglePathCheck)], () => StoredTask(("sprk_description", "d")))
        {
            Answer = _ => OwnerAnswer.Secure([("sprk_matter", FieldMappingFixture.MatterId)]),
        },

        ["an Access Permission that could not be told"] = new(InheritedAccessPermissionCheck.UndecidedCode, "sprk_regardingmatter",
            [typeof(InheritedAccessPermissionCheck)], () => NewTask())
        {
            Level = InheritedPermission.Undetermined,
        },

        ["an owner that is not the answered team"] = new(OwnerCheck.MismatchCode, "ownerid", [typeof(OwnerCheck)],
            () => WithOwner(NewTask(), OtherTeam)),

        ["an owner whose unit could not be told"] = new(OwnerScopeCheck.UndecidedCode, "ownerid", [typeof(OwnerScopeCheck)],
            () => WithOwner(NewTask(), OtherTeam))
        {
            Answer = question => OwnerAnswer.Owned(OtherTeam, OwnerFixture.ParentsAtTheEnd(question, null, null)),
        },

        ["a mapped value from a Secure record"] = new(FieldMappingFromFilingParentCheck.SourceSecureCode, "ownerid",
            [typeof(FieldMappingFromFilingParentCheck)], () => NewTask())
        {
            Mapping = () =>
            {
                var world = FieldMappingFixture.WithAnAttorney(EventTable);
                world.Parent["sprk_issecure"] = true;
                return world;
            },
        },
    };

    public static TheoryData<string, string, string, string?, string?> EngineCorpus()
    {
        var corpus = new TheoryData<string, string, string, string?, string?>();
        foreach (var (name, row) in EngineRows)
        {
            foreach (var principal in Principals)
                corpus.Add(EventTable, name, principal, row.Code, row.Column);
        }

        // An engine run may name the origin Engine.
        foreach (var principal in EngineKinds)
            corpus.Add(EventTable, "an engine Task naming its origin", principal, null, null);

        return corpus;
    }

    [Theory]
    [MemberData(nameof(EngineCorpus))]
    public async Task AnEngineRun_IsJudgedByTheSameInvariants_AsAnyOtherWriter(
        string table, string row, string principal, string? expectedCode, string? expectedColumn)
    {
        var judged = EngineRows.TryGetValue(row, out var known)
            ? known
            : new EngineRow(null, null, [],
                () => NewTask((RecordColumnSets.EventSourceColumn, new OptionSetValue(EngineEventColumns.EngineSourceValue))));

        var decision = await Decide(table, judged, principal, RecordInvariants.Entries);

        (decision.Code, decision.Column).Should().Be((expectedCode, expectedColumn), decision.Reason);
    }

    public static TheoryData<string> RefusedRows() => new(EngineRows.Where(r => r.Value.Code is not null).Select(r => r.Key));

    [Theory]
    [MemberData(nameof(RefusedRows))]
    public async Task EachRefusal_IsGone_WhenTheChecksThatHoldItAreLeftOut(string row)
    {
        var refused = EngineRows[row];
        var without = RecordInvariants.Entries.Where(e => !refused.RefusedBy.Contains(e.Invariant.GetType()));

        var decision = await Decide(EventTable, refused, EngineKinds[0], without);

        decision.Code.Should().NotBe(refused.Code);
    }

    [Fact]
    public void EveryCheckTheRegistryHasForSprkEvent_HasARowItRefuses()
    {
        var registered = RecordInvariants.Entries
            .Where(e => e.TableLogicalName == EventTable && e.Invariant is IRowCheck)
            .Select(e => e.Invariant.GetType());

        EngineRows.Values.SelectMany(r => r.RefusedBy).Distinct().Should().BeEquivalentTo(registered);
    }

    [Theory]
    [MemberData(nameof(EnginePrincipals))]
    public async Task AnOrdinaryEngineTask_GetsTheSameDerivedValues_WhoeverWritesIt(string principal)
    {
        var decision = await Decide(EventTable, EngineRows[Ordinary], principal, RecordInvariants.Entries);

        decision.DerivedValues.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            [RecordColumnSets.AccessPermissionColumn] = new OptionSetValue(AccessPermissionLevels.Standard),
        });
    }

    public static TheoryData<string> EnginePrincipals() => new(Principals);

    public static TheoryData<string, string> StampsByPrincipal()
    {
        var corpus = new TheoryData<string, string>();
        foreach (var stamp in RecordColumnSets.EventWriterOnlyColumns.Order(StringComparer.Ordinal))
        {
            foreach (var principal in Principals)
                corpus.Add(stamp, principal);
        }

        return corpus;
    }

    /// <summary>Two checks hold this refusal (rows 1 and 2), with the same code and column.</summary>
    [Theory]
    [MemberData(nameof(StampsByPrincipal))]
    public async Task EveryEngineStamp_IsRefusedByTheRegistry_WhoeverWritesIt(string stamp, string principal)
    {
        var row = new EngineRow(WriterOnly, stamp, [], () => NewTask((stamp, "value")));

        var decision = await Decide(EventTable, row, principal, RecordInvariants.Entries);
        var rowTwo = await Decide(EventTable, row, principal,
            RecordInvariants.Entries.Where(e => e.Invariant is not ServerOwnedColumnsCheck));

        (decision.Code, decision.Column).Should().Be((WriterOnly, stamp));
        (rowTwo.Code, rowTwo.Column).Should().Be((WriterOnly, stamp), "row 2 holds the same refusal");
    }

    [Fact]
    public void TheEnginesStamps_AreTheStatedDifference_TheSinglePathsEngineRouteLiftsThem_TheRegistryDoesNot()
    {
        using var body = JsonDocument.Parse("{}");
        var request = new RecordCreationRequest(EventTable, new RecordCreationPayload.WebApi(body.RootElement))
        {
            EngineRoute = new EngineRunRoute(SinglePathRunKind.Evaluation, Guid.Parse("e5000000-0000-0000-0000-00000000000e")),
        };
        string[] columns = ["sprk_eventname", .. RecordColumnSets.EventWriterOnlyColumns, "createdonbehalfby"];

        var asked = RecordCreationService.WriterOnlyColumnsAsked(EventTable, request, columns);

        // Only the stamps are lifted: every other column, a server-owned one included, is still asked about.
        asked.Should().BeEquivalentTo("sprk_eventname", "createdonbehalfby");
        RecordTableRules.RefuseWriterOnlyColumns(EventTable, asked).Should().BeNull();
        RecordTableRules.RefuseWriterOnlyColumns(
                EventTable, RecordCreationService.WriterOnlyColumnsAsked(EventTable, request with { EngineRoute = null }, columns))!
            .RefusalCode.Should().Be(WriterOnly, "with no engine route the single path refuses them, as the registry does");
    }

    // ── Rows ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A new Task filed under an ordinary matter, as the Create seam hands it in: the source's columns declared, then
    /// <c>ownerid</c> bound. <paramref name="columns"/> add or replace a column; a null value takes it out.
    /// </summary>
    private static InvariantRow NewTask(params (string Column, object? Value)[] columns)
    {
        var values = new Dictionary<string, object?>
        {
            ["sprk_eventname"] = "value",
            ["sprk_duedate"] = new DateTime(2027, 1, 4, 0, 0, 0, DateTimeKind.Utc),
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", FieldMappingFixture.MatterId),
            // The registry asks every new event for a record number, whoever writes it (row 10).
            [RecordColumnSets.EventNumberColumn] = RecordNumberFixture.LegacyNumber,
        };
        foreach (var (column, value) in columns)
            values[column] = value;

        var entity = new Entity(EventTable);
        foreach (var (column, value) in values.Where(v => v.Value is not null))
            entity[column] = value;
        var supplied = entity.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        return RecordNumberFixture.WithOwnerBind(new InvariantRow(entity, InvariantOperation.Create) { SuppliedColumns = supplied });
    }

    /// <summary>An update of a Task filed under the matter, as the writer left it.</summary>
    private static InvariantRow StoredTask(params (string Column, object? Value)[] payload) =>
        FieldMappingFixture.StoredUnderTheMatter(EventTable, payload);

    private static InvariantRow WithStored(InvariantRow update, string column, object value)
    {
        var stored = update.Operation.StoredRow!;
        var changed = new Entity(stored.LogicalName, stored.Id) { RowVersion = stored.RowVersion };
        foreach (var attribute in stored.Attributes)
            changed[attribute.Key] = attribute.Value;
        changed[column] = value;
        return update with { Operation = InvariantOperation.Update(changed) };
    }

    private static InvariantRow WithOwner(InvariantRow row, Guid team)
    {
        row.Row["ownerid"] = OwnerFixture.Team(team);
        return row;
    }

    private static EntityReference RecordType(Guid id) => new("sprk_recordtype_ref", id);

    // ── The run ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static async Task<InvariantRowDecision> Decide(
        string table, EngineRow row, string principal, IEnumerable<InvariantEntry> entries)
    {
        var types = new Dictionary<Guid, string> { [FieldMappingFixture.MatterType] = "sprk_matter" };
        var level = row.Level
                    ?? InheritedPermission.FromTops([AccessPermissionLevels.Standard]) with { RowVersion = OwnerFixture.ParentVersion };
        var world = row.Mapping?.Invoke();
        IReferenceFactLoader[] loaders =
        [
            RecordNumberFixture.NoNumberTaken,
            .. OwnerFixture.Loaders(types, plans: world is null ? null : _ => world.PlanFound(), answer: row.Answer),
            new OwnerFixture.FactLoader<InheritedPermissionKey, InheritedPermission>(InheritedPermission.Fact, _ => level),
            new OwnerFixture.FactLoader<Guid, string>(RegardingRecordUrlCheck.RecordTypeTable, id => types[id]),
            new OwnerFixture.FactLoader<IntermediateRowKey, CoreAncestorRowDerivation>(
                CoreAncestorStampCheck.IntermediateRow,
                _ => new(CoreAncestorRowKind.NoStamp, []) { RowVersion = OwnerFixture.ParentVersion }),
            .. world is null
                ? []
                : new IReferenceFactLoader[]
                {
                    new OwnerFixture.FactLoader<MappingParentKey, MappingParent>(MappingParent.Fact, _ => world.ParentFound()),
                },
        ];
        var context = new InvariantWriteContext(PrincipalOf(principal), "corr-engine-run")
        {
            LoadingIdentityId = OwnerFixture.LoadingIdentity,
        };

        return (await new RecordInvariantRegistry(entries, loaders).EvaluateAsync(table, [row.Build()], context)).Single();
    }

    private static InvariantPrincipal PrincipalOf(string name)
    {
        var id = Guid.Parse("10000000-0000-0000-0000-000000000001");
        if (name == "Person")
            return new InvariantPrincipal.Person(id, id);
        if (name == "Migration")
            return new InvariantPrincipal.Migration("migration", id, id, null);

        var kind = Enum.Parse<RunKind>(name["EngineRun:".Length..]);
        var docket = kind == RunKind.DocketBuild;
        return new InvariantPrincipal.EngineRun(
            "engine", kind, id, id, id, "hash", docket ? id : null, docket ? new DateOnly(2027, 1, 4) : null);
    }
}
