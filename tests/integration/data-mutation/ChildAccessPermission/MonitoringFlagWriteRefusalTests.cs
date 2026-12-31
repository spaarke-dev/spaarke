// spaarke-data-onboarding-r1 task 041 (owner D-ON-23) - the Don't Monitor flag (sprk_dontmonitor) is refused by every generic writer and by
// field mapping, on each of its ten tables.
//
// WHAT IS REAL: RecordColumnSets, RecordTableRules, InheritedAccessPermission.RefuseAppOnlyWrite, UpdateRecordActionCore (the Update Record
// node), DataverseUpdateHandler (a playbook's output mapping), RecordCreationService's create refusal and its mapping protection,
// PushRuleSelection (a field-mapping push), and the table list of scripts/dataverse/Setup-OnboardingLandingSchema.ps1.
// SUBSTITUTED at the module boundaries only: the Dataverse write seam (IFieldMappingDataverseService), the app-only reader, the owner
// resolver and the stamp world (as in PlaybookRunDecisionColumnsWriterOnlyTests, whose harness this mirrors).
// KEEP path: data-mutation (ADR-038): who may write the column.

using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ChildAccessPermission;

/// <summary>
/// The column is on two refusal lists of each table's rule: <see cref="RecordTableRule.TableServerOwnedColumns"/> (create, and a mapping at
/// create or repair) and <see cref="RecordTableRule.WriterOnlyColumns"/> (every generic update, as the application or as the person, and a
/// push). Must fire: each of the ten tables, in every key form. Must not fire: an ordinary column of the ten, and a table outside them. The
/// writers that write AS the person are in <c>SecureChildOwnershipAiToolTests.MonitoringFlagColumn</c>, the system principal's and the
/// engine's create in <c>RecordCreationServicePipelineSeamTests.MonitoringFlag</c>.
/// </summary>
public sealed class MonitoringFlagWriteRefusalTests
{
    private const string Flag = "sprk_dontmonitor";

    /// <summary>The ten tables, written out: the test does not read them from the lists it checks.</summary>
    private static readonly string[] Tables =
    [
        "sprk_matter", "sprk_project", "sprk_communication", "sprk_event", "sprk_todo", "sprk_workassignment", "sprk_invoice",
        "sprk_servicerequest", "sprk_budget", "sprk_budgetrevision",
    ];

    private const string WriterOnlyCode = RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode;

    private static readonly Guid Caller = Guid.Parse("0410a0b0-0000-4000-8000-0000000000ca");

    private static readonly Guid Row = Guid.Parse("0410a0b0-0000-4000-8000-00000000e401");

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    public static TheoryData<string> EachTable() => new(Tables);

    /// <summary>Tables that do not carry the flag; the first two are the ones the design leaves out by name.</summary>
    public static TheoryData<string> TablesOutside() => new("sprk_billingevent", "sprk_memo", "sprk_document", "contact");

    /// <summary>Each table, in every form a writer sends the column.</summary>
    public static TheoryData<string, string> EachTableAndKeyForm()
    {
        var data = new TheoryData<string, string>();
        foreach (var table in Tables)
        {
            data.Add(table, Flag);
            data.Add(table, " SPRK_DontMonitor ");
            data.Add(table, $"{Flag}@odata.bind");
        }

        return data;
    }

    // ── The set itself ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "041: the refused tables are exactly the ten, on the update side and on the create side")]
    public void TheRefusedTables_AreExactlyTheTen()
    {
        RecordColumnSets.MonitoringFlagColumn.Should().Be(Flag);
        RecordTableRules.All.Where(r => r.WriterOnlyColumns.Contains(Flag)).Select(r => r.Table).Should().BeEquivalentTo(Tables);
        RecordTableRules.All.Where(r => r.TableServerOwnedColumns.Contains(Flag)).Select(r => r.Table).Should().BeEquivalentTo(Tables);
        InheritedAccessPermission.AccessColumns.Where(e => e.Value.Contains(Flag)).Should().BeEmpty("the flag decides no access");
    }

    [Fact(DisplayName = "041: the schema script creates the column on exactly the tables that refuse it")]
    public void TheScriptsTables_AreTheRefusedTables()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "dataverse", "Setup-OnboardingLandingSchema.ps1"));
        var list = Regex.Match(script, @"^\$MonitoringFlagTables = @\(([^)\r\n]*)\)\r?$", RegexOptions.Multiline);

        list.Success.Should().BeTrue("the list is one single-line assignment");
        Regex.Matches(list.Groups[1].Value, "'([^']+)'").Select(m => m.Groups[1].Value).Should().Equal(Tables);
    }

    // ── Generic update ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "041 must-fire: a generic write naming the flag is refused on each table for every write identity, beside an ordinary column too")]
    [MemberData(nameof(EachTableAndKeyForm))]
    public void AGenericWrite_IsRefused_ForEveryIdentity(string table, string key)
    {
        foreach (var identity in new[]
                 {
                     InheritedAccessPermission.WriteIdentity.AppOnly, InheritedAccessPermission.WriteIdentity.Caller,
                     InheritedAccessPermission.WriteIdentity.Playbook,
                 })
        {
            var refused = InheritedAccessPermission.RefuseAppOnlyWrite(table, ["sprk_description", key], identity);

            refused.Should().NotBeNull($"{table} {key} as {identity}");
            refused!.RefusalCode.Should().Be(WriterOnlyCode, $"{table} {key} as {identity}");
            refused.Reason.Should().StartWith($"{Flag} of a {table} ").And.Contain("changed only by Spaarke itself");
        }
    }

    [Theory(DisplayName = "041 must-fire: the Update Record node is refused the flag, set or cleared, and nothing is written")]
    [MemberData(nameof(EachTable))]
    public async Task TheUpdateRecordNode_IsRefused(string table)
    {
        foreach (var value in new[] { "true", "false", "" })
        {
            var write = () => Core(table).UpdateAsync(
                new UpdateRecordActionInput(table, Row, FieldMappings: null,
                    LegacyFields: new Dictionary<string, string?> { [Flag] = value }, Lookups: null),
                CancellationToken.None);

            (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(WriterOnlyCode);
        }

        _writes.Invocations.Should().BeEmpty(table);
    }

    [Theory(DisplayName = "041 must-fire: a proposal confirmed and written as its person is refused the flag, set or cleared, and nothing is written")]
    [MemberData(nameof(EachTable))]
    public async Task AConfirmedProposalWrittenAsItsPerson_IsRefused(string table)
    {
        foreach (var value in new[] { "true", "false", "" })
        {
            var write = () => Core(table).UpdateAsync(
                new UpdateRecordActionInput(table, Row, FieldMappings: null,
                    LegacyFields: new Dictionary<string, string?> { ["sprk_description"] = "x", [Flag] = value }, Lookups: null,
                    ImpersonateSystemUserId: Caller, PayloadSource: UpdateRecordPayloadSource.ConfirmedProposal),
                CancellationToken.None);

            (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(WriterOnlyCode);
        }

        _writes.Invocations.Should().BeEmpty(table);
    }

    [Theory(DisplayName = "041 must-fire: a playbook's output mapping is refused the flag, set or cleared, and nothing is written")]
    [MemberData(nameof(EachTable))]
    public async Task TheOutputMapping_IsRefused(string table)
    {
        foreach (var value in new object?[] { true, false, null })
        {
            var write = () => Handler(table).UpdateAsync(
                table, Row, new Dictionary<string, object?> { [Flag] = value }, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);

            (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(WriterOnlyCode);
        }

        _writes.Invocations.Should().BeEmpty(table);
    }

    // ── Generic create ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "041 must-fire: a create naming the flag is refused on each table")]
    [MemberData(nameof(EachTable))]
    public void ACreate_IsRefused(string table)
    {
        foreach (var key in new[] { Flag, Flag.ToUpperInvariant() })
        {
            var refused = RecordCreationService.CallerBlockedColumnRefusal(RecordTableRules.Get(table), "record", ["sprk_description", key]);

            refused.Should().NotBeNull(table);
            refused!.Kind.Should().Be(RecordCreationRefusalKind.BlockedColumn);
            refused.Code.Should().Be(RecordCreationRefusal.BlockedColumnCode);
            refused.Detail.Should().ContainEquivalentOf(Flag);
        }
    }

    // ── Field mapping ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "041 must-fire: no field-mapping rule fills the flag, at create, at repair or by a push")]
    [MemberData(nameof(EachTable))]
    public void AFieldMappingRule_IsRefused(string table)
    {
        RecordCreationService.ProtectedFromMapping(table, RecordTableRules.Get(table), serverSetLookupColumns: null).Should().Contain(Flag);
        PushRuleSelection.TypedWriterTargetRefusal(table, Flag).Should().Be(WriterOnlyCode);
        PushRuleSelection.TypedWriterTargetRefusal(table, " SPRK_DontMonitor ").Should().Be(WriterOnlyCode);
    }

    // ── Must not fire ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "041 must-not-fire: an ordinary column of each table is not refused by the lists the flag joined")]
    [MemberData(nameof(EachTable))]
    public void AnOrdinaryColumn_IsNotRefused(string table)
    {
        foreach (var column in new[] { "sprk_description", "sprk_dontmonitored" })
        {
            RecordTableRules.RefuseWriterOnlyColumns(table, [column]).Should().BeNull();
            InheritedAccessPermission.RefuseAppOnlyWrite(table, [column], InheritedAccessPermission.WriteIdentity.Caller).Should().BeNull();
            RecordCreationService.CallerBlockedColumnRefusal(RecordTableRules.Get(table), "record", [column]).Should().BeNull();
            RecordCreationService.ProtectedFromMapping(table, RecordTableRules.Get(table), serverSetLookupColumns: null).Should().NotContain(column);
        }
    }

    [Theory(DisplayName = "041 must-not-fire: a table outside the ten is unaffected by the name")]
    [MemberData(nameof(TablesOutside))]
    public async Task ATableOutsideTheTen_IsUnaffected(string table)
    {
        InheritedAccessPermission.RefuseAppOnlyWrite(table, [Flag]).Should().BeNull();
        RecordTableRules.RefuseWriterOnlyColumns(table, [Flag]).Should().BeNull();
        PushRuleSelection.TypedWriterTargetRefusal(table, Flag).Should().BeNull();
        if (RecordTableRules.Find(table) is { } rule)
        {
            RecordCreationService.CallerBlockedColumnRefusal(rule, "record", [Flag]).Should().BeNull();
            RecordCreationService.ProtectedFromMapping(table, rule, serverSetLookupColumns: null).Should().NotContain(Flag);
        }

        await Handler(table).UpdateAsync(
            table, Row, new Dictionary<string, object?> { [Flag] = true }, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);
        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            table, Row, It.Is<Dictionary<string, object?>>(f => f.Count == 1 && f.ContainsKey(Flag)), null, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── Harness (as PlaybookRunDecisionColumnsWriterOnlyTests) ───────────────────────────────────────────────────────────────────

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "scripts", "dataverse")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("The repository root was not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The app-only reader: the stored row, with no parents.</summary>
    private static IGenericEntityService TheRow(string table)
    {
        var app = new Mock<IGenericEntityService>();
        app.Setup(a => a.RetrieveAsync(table, Row, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(table, Row));
        app.Setup(a => a.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        app.Setup(a => a.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, CancellationToken _) => EntitySetNameFixtures.SetOf(name));
        return app.Object;
    }

    private UpdateRecordActionCore Core(string table) => new(
        _writes.Object,
        new ServiceCollection()
            .AddSingleton(TheRow(table))
            .AddSingleton(new StampWorld().Restamper)
            .AddSingleton<IRecordOwnershipResolver>(new RecordOwnershipResolverDouble())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>(),
        NullLogger.Instance);

    private DataverseUpdateHandler Handler(string table) =>
        new(_writes.Object, TheRow(table), new StampWorld().Restamper, new RecordOwnershipResolverDouble(),
            SecureRootFilingGateFixtures.NothingSecure(), NullLogger<DataverseUpdateHandler>.Instance,
            SecureChildReconcilerFixtures.OverEmptyWorld());
}
