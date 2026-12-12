// spaarke-ai-platform-consolidation-r1 task 062, uac-r2 access review (2026-12-10) - the columns the run row's read decision reads are
// writer-only: the two person columns (uac-r2's first ask) and the trigger source, input context and regarding pair (added at uac-r2's
// direction, 2026-12-10).
//
// WHAT IS REAL: RecordTableRules, InheritedAccessPermission.RefuseAppOnlyWrite, UpdateRecordActionCore (the Update Record node),
// DataverseUpdateHandler (a playbook's output mapping), RecordCreationService.RepairAsync, DataverseCreateRecordHandler's create
// refusal, and PlaybookRunRecordStore (the one writer of the run row).
// SUBSTITUTED at the module boundaries only: the Dataverse write seam (IFieldMappingDataverseService), the app-only reader, the owner
// resolver and the stamp world (as in ProcedureVersionPublishedOnWriterOnlyTests, whose harness this mirrors).
// KEEP path: data-mutation (ADR-038): who may write the columns that decide who reads a run.

using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using InMemoryDataverse = Sprk.Bff.Api.Tests.Integration.DataMutation.PlaybookRuns.PlaybookRunPersistenceTests.InMemoryDataverse;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.PlaybookRuns;

/// <summary>
/// uac-r2 review of task 062 (2026-12-10): every column <c>PlaybookRunRecordStore.DecideReadAsync</c> reads from a run row decides who reads
/// that run (FR-15), so only <see cref="PlaybookRunRecordStore"/> writes it. The person columns (<c>sprk_triggeredby</c>,
/// <c>sprk_onbehalfofuser</c>) let their person read the full output; the trigger source (a picklist), the input context (JSON text) and the
/// regarding pair (two text columns) pick whether the unattended branch applies and whose document or record access reaches the status.
/// All six are <see cref="RecordTableRule.WriterOnlyColumns"/> of the table (the 165d / DEF-061 mechanism): every generic writer that asks
/// <c>InheritedAccessPermission.RefuseAppOnlyWrite</c> is refused a payload naming one, for every <c>WriteIdentity</c>. Must fire: the Update
/// Record node and a playbook's output mapping (both app-only) for each column, in the plain, case-variant, <c>@odata.bind</c> and
/// <c>_{column}_value</c> forms. Must not fire: an ordinary column of the run row, the same names on another table. Control: the store's own
/// write still lands all six. Registering the table opens no generic create, and Repair does not touch it.
/// </summary>
public sealed class PlaybookRunDecisionColumnsWriterOnlyTests
{
    private const string Run = PlaybookRunRecordStore.RunEntity;
    private static readonly string Code = RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode;
    private static readonly string MarkerFamily = RecordTableRules.ChangedOnlyByItsWriterReasonCode;

    private static readonly Guid Row = Guid.Parse("0620a0b0-0000-4000-8000-00000000e401");
    private static readonly Guid SomeUser = Guid.Parse("0620a0b0-0000-4000-8000-00000000e4aa");
    private static readonly Guid Starter = Guid.Parse("0620a0b0-0000-4000-8000-00000000e4bb");
    private static readonly Guid OnBehalf = Guid.Parse("0620a0b0-0000-4000-8000-00000000e4cc");
    private static readonly Guid SomeDocument = Guid.Parse("0620a0b0-0000-4000-8000-00000000e4dd");
    private static readonly Guid Matter = Guid.Parse("0620a0b0-0000-4000-8000-00000000e4ee");

    /// <summary><c>sprk_triggersource</c> System (a local choice, 100000000+ values: <c>PlaybookRunRecordStore.ToTriggerSourceOption</c>).</summary>
    private static readonly int SystemSource = PlaybookRunRecordStore.ToTriggerSourceOption(PlaybookRunTriggerSource.System);

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    /// <summary>The six decision columns: the store's own constants (logical names checked in <see cref="TheColumns_AreTheStoresLogicalNames"/>).</summary>
    private static readonly string[] DecisionColumns =
    [
        PlaybookRunRecordStore.TriggeredByColumn,
        PlaybookRunRecordStore.OnBehalfOfColumn,
        PlaybookRunRecordStore.TriggerSourceColumn,
        PlaybookRunRecordStore.InputContextColumn,
        PlaybookRunRecordStore.RegardingEntityTypeColumn,
        PlaybookRunRecordStore.RegardingRecordIdColumn,
    ];

    /// <summary>Each decision column, in every form a writer sends it.</summary>
    public static TheoryData<string, string> KeyForms()
    {
        var data = new TheoryData<string, string>();
        foreach (var column in DecisionColumns)
        {
            data.Add(column, column);
            data.Add(column, $" {column.ToUpperInvariant()} ");
            data.Add(column, $"{column}@odata.bind");
            data.Add(column, $"_{column}_value");
        }

        return data;
    }

    /// <summary>A value of the column's own type, as a node's legacy field (text) sends it.</summary>
    private static string NodeValueOf(string column) => column switch
    {
        PlaybookRunRecordStore.TriggerSourceColumn => SystemSource.ToString(System.Globalization.CultureInfo.InvariantCulture),
        PlaybookRunRecordStore.InputContextColumn => $"{{\"documentIds\":[\"{SomeDocument:D}\"]}}",
        PlaybookRunRecordStore.RegardingEntityTypeColumn => "sprk_document",
        PlaybookRunRecordStore.RegardingRecordIdColumn => SomeDocument.ToString("D"),
        _ => SomeUser.ToString("D"),
    };

    /// <summary>Values of the column's own types, as an output mapping sends them (typed, text, and a clear).</summary>
    private static object?[] MappingValuesOf(string column) => column switch
    {
        PlaybookRunRecordStore.TriggerSourceColumn => [new OptionSetValue(SystemSource), SystemSource, null],
        PlaybookRunRecordStore.InputContextColumn => [NodeValueOf(column), null],
        PlaybookRunRecordStore.RegardingEntityTypeColumn => ["sprk_matter", null],
        PlaybookRunRecordStore.RegardingRecordIdColumn => [Matter.ToString("D"), null],
        _ => [new EntityReference("systemuser", SomeUser), SomeUser.ToString(), null],
    };

    // ── The set itself ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "062 uac-r2: the decision columns are the store's logical names (two systemuser lookups, the trigger-source choice, the input-context text, the regarding text pair)")]
    public void TheColumns_AreTheStoresLogicalNames()
    {
        DecisionColumns.Should().Equal(
            "sprk_triggeredby", "sprk_onbehalfofuser", "sprk_triggersource", "sprk_inputcontextjson", "sprk_regardingentitytype", "sprk_regardingrecordid");
        SystemSource.Should().Be(100000004, "a local choice; the store writes it as an OptionSetValue");
    }

    [Fact(DisplayName = "062 uac-r2: the writer-only set is exactly the columns DecideReadAsync reads from a row, so a new decision input cannot be left writable")]
    public void TheWriterOnlySet_IsExactlyTheDecisionsColumns()
    {
        var decisionColumns = (string[])typeof(PlaybookRunRecordStore)
            .GetField("ReadAccessColumns", BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null)!;

        RecordTableRules.Get(Run).WriterOnlyColumns.Should().BeEquivalentTo(decisionColumns);
        decisionColumns.Should().BeEquivalentTo(DecisionColumns);
    }

    // ── The refusal itself ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "062 uac-r2: each decision column is refused for the app-only, playbook AND caller identity, in every key form, with the marker family and the column named")]
    [MemberData(nameof(KeyForms))]
    public void ADecisionColumn_IsRefused_ForEveryIdentity(string column, string key)
    {
        foreach (var identity in new[]
                 {
                     InheritedAccessPermission.WriteIdentity.AppOnly, InheritedAccessPermission.WriteIdentity.Playbook,
                     InheritedAccessPermission.WriteIdentity.Caller,
                 })
        {
            var refused = InheritedAccessPermission.RefuseAppOnlyWrite(Run, [key], identity);

            refused.Should().NotBeNull($"{key} as {identity}");
            refused!.RefusalCode.Should().Be(Code, $"{key} as {identity}");
            refused.RefusalCode.Should().StartWith(MarkerFamily);
            refused.Reason.Should().StartWith($"{column} of a {Run} ");
        }
    }

    [Fact(DisplayName = "062 uac-r2 must-not-fire: an ordinary run-row column, the same names on other tables and a neighbouring name are not refused")]
    public void OtherWrites_AreNotRefused()
    {
        foreach (var identity in new[] { InheritedAccessPermission.WriteIdentity.AppOnly, InheritedAccessPermission.WriteIdentity.Caller })
        {
            InheritedAccessPermission.RefuseAppOnlyWrite(Run, ["sprk_summary"], identity).Should().BeNull("an ordinary column");
            InheritedAccessPermission.RefuseAppOnlyWrite(Run, [PlaybookRunRecordStore.OnBehalfOfColumn + "s"], identity).Should().BeNull("a neighbouring name");
            foreach (var column in DecisionColumns)
            {
                InheritedAccessPermission.RefuseAppOnlyWrite("sprk_playbooknoderun", [column], identity)
                    .Should().BeNull($"only the run row's {column} is writer-only");
            }
        }

        // The regarding pair is an ordinary column of other tables (the ADR-024 pair on a todo, an event, a communication): not refused there.
        RecordTableRules.RefuseWriterOnlyColumns("sprk_event", [PlaybookRunRecordStore.RegardingRecordIdColumn]).Should().BeNull();
        RecordTableRules.RefuseWriterOnlyColumns("sprk_processingjob", [PlaybookRunRecordStore.TriggeredByColumn]).Should().BeNull();
    }

    [Fact(DisplayName = "062 uac-r2: the registry declares the six decision columns writer-only; the table's generic create stays refused, its update and delete are as before, and Repair skips it")]
    public void TheRegistry_DeclaresTheSixColumns_AndOpensNothingElse()
    {
        var rule = RecordTableRules.Get(Run);

        rule.WriterOnlyColumns.Should().BeEquivalentTo(DecisionColumns);
        rule.GenericCreateRefused.Should().BeTrue("only PlaybookRunRecordStore creates a run row; registering the columns must not open a generic create");
        rule.CreatedOnlyByItsWriter.Should().BeFalse("only the six columns are refused; the table's other columns are as they were");
        rule.TableServerOwnedColumns.Should().BeEmpty();
        rule.Kind.Should().Be(RecordTableKind.Child, "not a secure root");
        RecordCreationService.NotCreatedHereTables.Should().Contain(Run);
        RecordRepairPassJob.ExcludedTables.Should().Contain(Run, "the repair pass never sweeps run rows");
        DataverseCreateRecordHandler.IsCreatedOnlyByItsWriter(Run).Should().BeTrue("the chat create tool refuses it too");
        DataverseCreateRecordHandler.CreatedOnlyByItsWriterCreateBlockedMessage(Run)
            .Should().Contain("Playbook run records are written only by Spaarke itself").And.NotContain("signal").And.NotContain("decision");
    }

    // ── Must fire: the Update Record node (UpdateRecordActionCore, app-only) ─────────────────────────────────────────────────────

    [Theory(DisplayName = "062 uac-r2 must-fire: the Update Record node is refused a write of each decision column (set and cleared), and nothing is written")]
    [MemberData(nameof(KeyForms))]
    public async Task TheUpdateRecordNode_IsRefused(string column, string key)
    {
        foreach (var value in new[] { NodeValueOf(column), "" })
        {
            var write = () => Core().UpdateAsync(
                new UpdateRecordActionInput(Run, Row, FieldMappings: null,
                    LegacyFields: new Dictionary<string, string?> { [key] = value }, Lookups: null),
                CancellationToken.None);

            var refusal = (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
            refusal.RefusalCode.Should().Be(Code, key);
            refusal.Message.Should().StartWith("The update was NOT written: ").And.Contain(column);
        }

        _writes.Invocations.Should().BeEmpty(key);
    }

    [Theory(DisplayName = "062 uac-r2 must-fire: the Update Record node's lookup bind of either person column to a user is refused, and nothing is written")]
    [InlineData("sprk_triggeredby")]
    [InlineData("sprk_onbehalfofuser")]
    public async Task TheUpdateRecordNode_LookupBind_IsRefused(string column)
    {
        var write = () => Core().UpdateAsync(
            new UpdateRecordActionInput(Run, Row, FieldMappings: null, LegacyFields: null,
                Lookups: [new RenderedLookup(column, "systemuser", SomeUser.ToString())]),
            CancellationToken.None);

        (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(Code, column);
        _writes.Invocations.Should().BeEmpty(column);
    }

    [Fact(DisplayName = "062 uac-r2 must-fire: a node payload that names a decision column beside an ordinary one is refused whole, and nothing is written")]
    public async Task TheUpdateRecordNode_MixedPayload_IsRefusedWhole()
    {
        var write = () => Core().UpdateAsync(
            new UpdateRecordActionInput(Run, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?>
                {
                    ["sprk_summary"] = "3 nodes",
                    [PlaybookRunRecordStore.TriggerSourceColumn] = NodeValueOf(PlaybookRunRecordStore.TriggerSourceColumn),
                },
                Lookups: null),
            CancellationToken.None);

        (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(Code);
        _writes.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "062 uac-r2 must-not-fire: the Update Record node still writes an ordinary column of a run row")]
    public async Task TheUpdateRecordNode_AnOrdinaryColumn_IsWritten()
    {
        await Core().UpdateAsync(
            new UpdateRecordActionInput(Run, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { ["sprk_summary"] = "3 nodes" }, Lookups: null),
            CancellationToken.None);

        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            Run, Row, It.Is<Dictionary<string, object?>>(f => f.Count == 1 && f.ContainsKey("sprk_summary")),
            null, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── Must fire: a playbook's output mapping (DataverseUpdateHandler, app-only) ────────────────────────────────────────────────

    [Theory(DisplayName = "062 uac-r2 must-fire: a playbook's output mapping is refused a write of each decision column (typed, text and a clear), and nothing is written")]
    [MemberData(nameof(KeyForms))]
    public async Task TheOutputMapping_IsRefused(string column, string key)
    {
        foreach (var value in MappingValuesOf(column))
        {
            _writes.Invocations.Clear();
            var mapping = () => Handler().UpdateAsync(
                Run, Row, new Dictionary<string, object?> { [key] = value }, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);

            var refusal = (await mapping.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
            refusal.RefusalCode.Should().Be(Code, key);
            refusal.Message.Should().Contain(column);
            _writes.Invocations.Should().BeEmpty(key);
        }
    }

    [Fact(DisplayName = "062 uac-r2 must-not-fire: a playbook's output mapping still writes an ordinary column of a run row")]
    public async Task TheOutputMapping_StillWritesOtherColumns()
    {
        await Handler().UpdateAsync(
            Run, Row, new Dictionary<string, object?> { ["sprk_summary"] = "3 nodes" }, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);

        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            Run, Row, It.Is<Dictionary<string, object?>>(f => f.Count == 1 && f.ContainsKey("sprk_summary")),
            null, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── Control: the store's own write still lands ───────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "062 uac-r2 control: PlaybookRunRecordStore still writes all six decision columns (a person run and a run no person started)")]
    public async Task TheStoresOwnWrite_StillLandsAllSix()
    {
        var rows = new InMemoryDataverse();
        var store = new PlaybookRunRecordStore(rows);
        var personRun = Guid.NewGuid();
        var scheduledRun = Guid.NewGuid();

        await store.WriteRunAsync(
            Record(personRun, PlaybookRunTriggerSource.Person) with
            {
                TriggeredBy = Starter,
                DocumentIds = [SomeDocument],
                Regarding = new PlaybookRunRegarding("sprk_matter", Matter),
            },
            CancellationToken.None);
        await store.WriteRunAsync(
            Record(scheduledRun, PlaybookRunTriggerSource.Schedule) with
            {
                OnBehalfOf = OnBehalf,
                DocumentIds = [SomeDocument],
                Regarding = new PlaybookRunRegarding("sprk_matter", Matter),
            },
            CancellationToken.None);

        var person = rows.Row(Run, personRun);
        person.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.TriggeredByColumn).Id.Should().Be(Starter);
        person.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.OnBehalfOfColumn).Id.Should().Be(Starter);
        person.GetAttributeValue<OptionSetValue>(PlaybookRunRecordStore.TriggerSourceColumn).Value
            .Should().Be(PlaybookRunRecordStore.ToTriggerSourceOption(PlaybookRunTriggerSource.Person));
        person.GetAttributeValue<string>(PlaybookRunRecordStore.InputContextColumn).Should().Contain(SomeDocument.ToString("D"));
        person.GetAttributeValue<string>(PlaybookRunRecordStore.RegardingEntityTypeColumn).Should().Be("sprk_matter");
        person.GetAttributeValue<string>(PlaybookRunRecordStore.RegardingRecordIdColumn).Should().Be(Matter.ToString("D"));
        person.Attributes.Keys.Should().Contain(DecisionColumns, "the store writes every decision column");

        var scheduled = rows.Row(Run, scheduledRun);
        scheduled.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.OnBehalfOfColumn).Id.Should().Be(OnBehalf);
        scheduled.GetAttributeValue<OptionSetValue>(PlaybookRunRecordStore.TriggerSourceColumn).Value
            .Should().Be(PlaybookRunRecordStore.ToTriggerSourceOption(PlaybookRunTriggerSource.Schedule));
        scheduled.Contains(PlaybookRunRecordStore.TriggeredByColumn).Should().BeFalse();
        scheduled.Attributes.Keys.Should().Contain(DecisionColumns.Where(c => c != PlaybookRunRecordStore.TriggeredByColumn));
    }

    // ── Repair (RecordCreationService.RepairAsync, app-only) ─────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "062 uac-r2: Repair never reads, maps into or re-owns a run row, though the table is now in the registry")]
    public async Task Repair_DoesNotTouchARunRow()
    {
        var world = new RepairWorld();
        var id = world.RowOf(Run, OwnershipDirectory.ChildBu, new Dictionary<string, object> { ["sprk_summary"] = "3 nodes" });

        var outcome = await world.RepairAsync(Run, id);

        outcome.Status.Should().Be(RecordRepairStatus.Skipped);
        outcome.ReasonCode.Should().Be(RecordRepairReason.TableUnsupported, "the neutral reason it had before it was registered");
        world.UpdateCalls.Should().Be(0);
        world.Directory.RecordQueries.Should().BeEmpty("the row is not even read");
    }

    // ── Harness (as ProcedureVersionPublishedOnWriterOnlyTests) ──────────────────────────────────────────────────────────────────

    private static PlaybookRunRecord Record(Guid runId, PlaybookRunTriggerSource source) => new()
    {
        RunId = runId,
        TriggerSource = source,
        State = PlaybookRunState.Completed,
        StartedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
        CompletedAt = DateTimeOffset.UtcNow,
    };

    /// <summary>The app-only reader: the stored run row, with no parents.</summary>
    private static IGenericEntityService TheRunRow()
    {
        var app = new Mock<IGenericEntityService>();
        app.Setup(a => a.RetrieveAsync(Run, Row, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(Run, Row));
        app.Setup(a => a.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        app.Setup(a => a.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, CancellationToken _) => EntitySetNameFixtures.SetOf(table));
        return app.Object;
    }

    private UpdateRecordActionCore Core() => new(
        _writes.Object,
        new ServiceCollection()
            .AddSingleton(TheRunRow())
            .AddSingleton(new StampWorld().Restamper)
            .AddSingleton<IRecordOwnershipResolver>(new RecordOwnershipResolverDouble())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>(),
        NullLogger.Instance);

    private DataverseUpdateHandler Handler() =>
        new(_writes.Object, TheRunRow(), new StampWorld().Restamper, new RecordOwnershipResolverDouble(),
            SecureRootFilingGateFixtures.NothingSecure(), NullLogger<DataverseUpdateHandler>.Instance,
            SecureChildReconcilerFixtures.OverEmptyWorld());
}
