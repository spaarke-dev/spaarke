// spaarke-rules-engine-r1 task 418, uac-r2 pass 1 item 2 - the columns of sprk_policy and sprk_policyversion that decide which rule is in
// force are writer-only for every generic writer.
//
// WHAT IS REAL: RecordTableRules, InheritedAccessPermission.RefuseAppOnlyWrite, UpdateRecordActionCore (the Update Record node),
// DataverseUpdateHandler (a playbook's output mapping), RecordCreationService.RepairAsync and DataverseCreateRecordHandler's create refusal.
// SUBSTITUTED at the module boundaries only: the Dataverse write seam (IFieldMappingDataverseService), the app-only reader, the owner
// resolver and the stamp world (as in PlaybookRunDecisionColumnsWriterOnlyTests, whose harness this mirrors).
// KEEP path: data-mutation (ADR-038): who may put a rule or settings version in force.

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.Rules;

/// <summary>
/// uac-r2 pass 1 on task 418, item 2: a <c>sprk_policy</c> row's current-version pointer, code and domain, and a <c>sprk_policyversion</c>
/// row's body, in-force dates, number, rule type and policy, decide which rule (or docketing settings version) is in force. They are
/// <see cref="RecordTableRule.WriterOnlyColumns"/>: every generic writer that asks <c>InheritedAccessPermission.RefuseAppOnlyWrite</c> is refused
/// a payload naming one, for every <c>WriteIdentity</c>. Must fire: the Update Record node and a playbook's output mapping for each column, in
/// the plain, case-variant, <c>@odata.bind</c> and <c>_{column}_value</c> forms. Must not fire: <c>sprk_name</c> of either table, the same names
/// on another table. Registering the tables opens no generic create, and Repair does not touch them. Columns, not the whole table: the
/// Billing and Ontology Administrator roles write both tables natively (the "native write hardening" guard admits no person-role write on a
/// writer-only table).
/// </summary>
public sealed class PolicyRuleColumnsWriterOnlyTests
{
    private const string Policy = DocketingSettingsStore.PolicyTable;
    private const string Version = DocketingSettingsStore.VersionTable;
    private static readonly string Code = RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode;
    private static readonly string MarkerFamily = RecordTableRules.ChangedOnlyByItsWriterReasonCode;

    private static readonly Guid Row = Guid.Parse("04180a0b-0000-4000-8000-00000000f401");
    private static readonly Guid OtherVersion = Guid.Parse("04180a0b-0000-4000-8000-00000000f4aa");

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    private static readonly string[] PolicyColumns =
    [
        DocketingSettingsStore.CurrentVersionColumn, DocketingSettingsStore.PolicyCodeColumn, RuleDomains.PolicyDomainColumn,
        "sprk_enabled", "sprk_ruleset", "sprk_matter", "statecode", "statuscode",
    ];

    private static readonly string[] VersionColumns =
    [
        DocketingSettingsStore.RuleBodyColumn, DocketingSettingsStore.InForceFromColumn, DocketingSettingsStore.InForceToColumn,
        DocketingSettingsStore.VersionNumberColumn, DocketingSettingsStore.RuleTypeColumn, DocketingSettingsStore.VersionPolicyColumn,
        "sprk_publishstate", "sprk_procedureversion", "sprk_basedonversion", "sprk_proposalstatus", DocketingSettingsStore.AuthoredByColumn,
        "statecode", "statuscode",
    ];

    private static IEnumerable<(string Table, string Column)> All() =>
        PolicyColumns.Select(c => (Policy, c)).Concat(VersionColumns.Select(c => (Version, c)));

    /// <summary>Each rule column, in every form a writer sends it.</summary>
    public static TheoryData<string, string, string> KeyForms()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (table, column) in All())
        {
            data.Add(table, column, column);
            data.Add(table, column, $" {column.ToUpperInvariant()} ");
            data.Add(table, column, $"{column}@odata.bind");
            data.Add(table, column, $"_{column}_value");
        }

        return data;
    }

    // ── The set itself ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "418 uac-r2 item 2: the rule columns are the writers' logical names")]
    public void TheColumns_AreTheWritersLogicalNames()
    {
        // uac-r2 ruling A.2: every column that changes what is in force (state and status included). There is no Mandatory column.
        PolicyColumns.Should().Equal(
            "sprk_currentversion", "sprk_policycode", "sprk_domain", "sprk_enabled", "sprk_ruleset", "sprk_matter", "statecode", "statuscode");
        VersionColumns.Should().Equal(
            "sprk_rulebody", "sprk_inforcefrom", "sprk_inforceto", "sprk_versionnumber", "sprk_ruletype", "sprk_policy",
            "sprk_publishstate", "sprk_procedureversion", "sprk_basedonversion", "sprk_proposalstatus", "sprk_authoredby", "statecode", "statuscode");
    }

    [Fact(DisplayName = "418 uac-r2 item 2: the registry declares the rule columns writer-only; the generic create stays refused, the tables are not writer-only tables, and Repair skips them")]
    public void TheRegistry_DeclaresTheColumns_AndOpensNothingElse()
    {
        foreach (var (table, columns) in new[] { (Policy, PolicyColumns), (Version, VersionColumns) })
        {
            var rule = RecordTableRules.Get(table);

            rule.WriterOnlyColumns.Should().BeEquivalentTo(columns, table);
            rule.GenericCreateRefused.Should().BeTrue($"{table} is created only by its typed writers; registering the columns must not open a generic create");
            rule.CreatedOnlyByItsWriter.Should().BeFalse($"the administrator roles write {table} natively; only the rule columns are refused");
            rule.TableServerOwnedColumns.Should().BeEmpty();
            rule.Kind.Should().Be(RecordTableKind.Child, "not a secure root");
            RecordCreationService.NotCreatedHereTables.Should().Contain(table);
            RecordRepairPassJob.ExcludedTables.Should().Contain(table, "the repair pass never sweeps policy rows");
            rule.GenericDeleteRefused.Should().BeTrue($"uac-r2 A.1: no generic path removes a {table} row");
            RecordTableRules.RefuseWriterOnlyTableDelete($" {table.ToUpperInvariant()} ")!.RefusalCode.Should().Be(RecordTableRules.RemovedOnlyByItsWriterReasonCode);
            RecordTableRules.RefuseWriterOnlyTableUpdate(table).Should().BeNull("only the rule columns are refused on update, not the table");
            DataverseCreateRecordHandler.IsCreatedOnlyByItsWriter(table).Should().BeTrue("the chat create tool refuses it too");
            DataverseCreateRecordHandler.CreatedOnlyByItsWriterCreateBlockedMessage(table)
                .Should().Contain("administration pages").And.NotContain("signal").And.NotContain("decision");
        }
    }

    // ── The refusal itself ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "418 uac-r2 item 2: each rule column is refused for the app-only, playbook AND caller identity, in every key form, with the marker family and the column named")]
    [MemberData(nameof(KeyForms))]
    public void ARuleColumn_IsRefused_ForEveryIdentity(string table, string column, string key)
    {
        foreach (var identity in new[]
                 {
                     InheritedAccessPermission.WriteIdentity.AppOnly, InheritedAccessPermission.WriteIdentity.Playbook,
                     InheritedAccessPermission.WriteIdentity.Caller,
                 })
        {
            var refused = InheritedAccessPermission.RefuseAppOnlyWrite(table, [key], identity);

            refused.Should().NotBeNull($"{key} as {identity}");
            refused!.RefusalCode.Should().Be(Code, $"{key} as {identity}");
            refused.RefusalCode.Should().StartWith(MarkerFamily);
            refused.Reason.Should().StartWith($"{column} of a {table} ");
        }
    }

    [Fact(DisplayName = "418 uac-r2 item 2 must-not-fire: sprk_name of either table, a neighbouring name and the same names on another table are not refused")]
    public void OtherWrites_AreNotRefused()
    {
        foreach (var identity in new[] { InheritedAccessPermission.WriteIdentity.AppOnly, InheritedAccessPermission.WriteIdentity.Caller })
        {
            InheritedAccessPermission.RefuseAppOnlyWrite(Policy, ["sprk_name"], identity).Should().BeNull("an ordinary column");
            InheritedAccessPermission.RefuseAppOnlyWrite(Version, ["sprk_name"], identity).Should().BeNull("an ordinary column");
            InheritedAccessPermission.RefuseAppOnlyWrite(Version, [DocketingSettingsStore.RuleBodyColumn + "s"], identity).Should().BeNull("a neighbouring name");
            foreach (var (_, column) in All())
            {
                InheritedAccessPermission.RefuseAppOnlyWrite("sprk_todo", [column], identity).Should().BeNull($"only the policy tables' {column} is writer-only");
            }
        }

        // The version's policy lookup and the policy's domain are writer-only on their own table only.
        RecordTableRules.RefuseWriterOnlyColumns(Policy, [DocketingSettingsStore.RuleBodyColumn]).Should().BeNull("the body is the version's column");
        RecordTableRules.RefuseWriterOnlyColumns("sprk_procedureassignment", [DocketingSettingsStore.VersionPolicyColumn]).Should().BeNull();
    }

    // ── Must fire: the Update Record node (UpdateRecordActionCore, app-only) ─────────────────────────────────────────────────────

    [Theory(DisplayName = "418 uac-r2 item 2 must-fire: the Update Record node is refused a write of each rule column (set and cleared), and nothing is written")]
    [MemberData(nameof(KeyForms))]
    public async Task TheUpdateRecordNode_IsRefused(string table, string column, string key)
    {
        foreach (var value in new[] { "x", "" })
        {
            var write = () => Core(table).UpdateAsync(
                new UpdateRecordActionInput(table, Row, FieldMappings: null,
                    LegacyFields: new Dictionary<string, string?> { [key] = value }, Lookups: null),
                CancellationToken.None);

            var refusal = (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
            refusal.RefusalCode.Should().Be(Code, key);
            refusal.Message.Should().StartWith("The update was NOT written: ").And.Contain(column);
        }

        _writes.Invocations.Should().BeEmpty(key);
    }

    [Theory(DisplayName = "418 uac-r2 A.2 must-fire: deactivating a policy or a policy version (statecode and statuscode) through the Update Record node is refused, and nothing is written")]
    [InlineData(Policy)]
    [InlineData(Version)]
    public async Task TheUpdateRecordNode_Deactivation_IsRefused(string table)
    {
        foreach (var fields in new[]
                 {
                     new Dictionary<string, string?> { ["statecode"] = "1", ["statuscode"] = "2" },
                     new Dictionary<string, string?> { ["statecode"] = "1" },
                     new Dictionary<string, string?> { ["sprk_name"] = "renamed", ["StateCode"] = "0" },
                 })
        {
            var write = () => Core(table).UpdateAsync(new UpdateRecordActionInput(table, Row, FieldMappings: null, LegacyFields: fields, Lookups: null), CancellationToken.None);

            var refusal = (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
            refusal.RefusalCode.Should().Be(Code);
            refusal.Message.Should().Contain("statecode");
        }

        _writes.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "418 uac-r2 A.2 must-fire: moving the in-force pointer (sprk_currentversion) through the Update Record node is refused, and nothing is written")]
    public async Task TheUpdateRecordNode_InForcePointer_IsRefused()
    {
        var write = () => Core(Policy).UpdateAsync(
            new UpdateRecordActionInput(Policy, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { [DocketingSettingsStore.CurrentVersionColumn] = OtherVersion.ToString("D") }, Lookups: null),
            CancellationToken.None);

        var refusal = (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        refusal.RefusalCode.Should().Be(Code);
        refusal.Message.Should().Contain(DocketingSettingsStore.CurrentVersionColumn);
        _writes.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "418 uac-r2 item 2 must-fire: the Update Record node's lookup bind of the policy's current version is refused, and nothing is written")]
    public async Task TheUpdateRecordNode_LookupBind_IsRefused()
    {
        var write = () => Core(Policy).UpdateAsync(
            new UpdateRecordActionInput(Policy, Row, FieldMappings: null, LegacyFields: null,
                Lookups: [new RenderedLookup(DocketingSettingsStore.CurrentVersionColumn, Version, OtherVersion.ToString())]),
            CancellationToken.None);

        (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(Code);
        _writes.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "418 uac-r2 item 2 must-not-fire: the Update Record node still writes sprk_name of a policy version")]
    public async Task TheUpdateRecordNode_AnOrdinaryColumn_IsWritten()
    {
        await Core(Version).UpdateAsync(
            new UpdateRecordActionInput(Version, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { ["sprk_name"] = "v2" }, Lookups: null),
            CancellationToken.None);

        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            Version, Row, It.Is<Dictionary<string, object?>>(f => f.Count == 1 && f.ContainsKey("sprk_name")),
            null, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── Must fire: a playbook's output mapping (DataverseUpdateHandler, app-only) ────────────────────────────────────────────────

    [Theory(DisplayName = "418 uac-r2 item 2 must-fire: a playbook's output mapping is refused a write of each rule column (typed, text and a clear), and nothing is written")]
    [MemberData(nameof(KeyForms))]
    public async Task TheOutputMapping_IsRefused(string table, string column, string key)
    {
        foreach (var value in new object?[] { new EntityReference(Version, OtherVersion), "x", 2, null })
        {
            _writes.Invocations.Clear();
            var mapping = () => Handler(table).UpdateAsync(
                table, Row, new Dictionary<string, object?> { [key] = value }, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);

            var refusal = (await mapping.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
            refusal.RefusalCode.Should().Be(Code, key);
            refusal.Message.Should().Contain(column);
            _writes.Invocations.Should().BeEmpty(key);
        }
    }

    [Fact(DisplayName = "418 uac-r2 item 2 must-not-fire: a playbook's output mapping still writes sprk_name of a policy")]
    public async Task TheOutputMapping_StillWritesOtherColumns()
    {
        await Handler(Policy).UpdateAsync(
            Policy, Row, new Dictionary<string, object?> { ["sprk_name"] = "Docketing settings" }, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);

        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            Policy, Row, It.Is<Dictionary<string, object?>>(f => f.Count == 1 && f.ContainsKey("sprk_name")),
            null, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── Repair (RecordCreationService.RepairAsync, app-only) ─────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "418 uac-r2 item 2: Repair never reads, maps into or re-owns a policy row, though the tables are now in the registry")]
    [InlineData(Policy)]
    [InlineData(Version)]
    public async Task Repair_DoesNotTouchAPolicyRow(string table)
    {
        var world = new RepairWorld();
        var id = world.RowOf(table, OwnershipDirectory.ChildBu, new Dictionary<string, object> { ["sprk_name"] = "DK-SETTINGS" });

        var outcome = await world.RepairAsync(table, id);

        outcome.Status.Should().Be(RecordRepairStatus.Skipped);
        outcome.ReasonCode.Should().Be(RecordRepairReason.TableUnsupported, "the neutral reason it had before it was registered");
        world.UpdateCalls.Should().Be(0);
        world.Directory.RecordQueries.Should().BeEmpty("the row is not even read");
    }

    // ── Harness (as PlaybookRunDecisionColumnsWriterOnlyTests) ───────────────────────────────────────────────────────────────────

    /// <summary>The app-only reader: the stored row, with no parents.</summary>
    private static IGenericEntityService TheRow(string table)
    {
        var app = new Mock<IGenericEntityService>();
        app.Setup(a => a.RetrieveAsync(table, Row, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(table, Row));
        app.Setup(a => a.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        app.Setup(a => a.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string t, CancellationToken _) => EntitySetNameFixtures.SetOf(t));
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
