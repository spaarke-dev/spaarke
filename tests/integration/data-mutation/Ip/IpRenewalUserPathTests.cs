// spaarke-ip-module-r1 task 063b - the user paths of sprk_iprenewal: the generic create and delete are refused, and the generic update
// names only the payer, money, agent confirmation and basis-fact columns (owner decision 2026-12-17, question A; uac-r2 ruling (3)).
//
// WHAT IS REAL: RecordTableRules (the registry entry and RefuseFixedAfterCreateColumns), IpRenewalRules, UpdateRecordActionCore (the Update
// Record node, one of the generic update paths that ask the check), DataverseCreateRecordHandler's create refusal.
// SUBSTITUTED at the module boundaries only: the Dataverse write seam (IFieldMappingDataverseService), the app-only reader, the owner
// resolver and the stamp world (as in PolicyRuleColumnsWriterOnlyTests, whose harness this mirrors).
// KEEP path: data-mutation (ADR-038): who may change a renewal period's columns.

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// Task 063b: a renewal row comes only from the BFF's app-only writers (W3 and onboarding's import), so a user's generic create and delete
/// of one are refused; a user's generic update may change only the four groups (<see cref="IpRenewalRules.UserEditableColumns"/>), and every
/// other column (the right, which is fixed after create, the decision, outcome, pipeline, paid date, invoice, stamps, landing and engine
/// columns) is refused with <c>ip_renewal_column_not_user_editable</c>, before anything is read, so an unknown renewal and one the caller may
/// not read get the same answer.
/// </summary>
public sealed class IpRenewalUserPathTests
{
    private const string Table = "sprk_iprenewal";
    private static readonly string Code = IpRefusalCodes.RenewalColumnNotUserEditable;
    private static readonly Guid Row = Guid.Parse("06300b0b-0000-4000-8000-00000000b001");

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    /// <summary>Columns a user may not change, each in every key form a writer sends.</summary>
    public static TheoryData<string> RefusedKeys()
    {
        var data = new TheoryData<string>();
        foreach (var column in new[]
                 {
                     "sprk_rightid", "sprk_designitemid", "sprk_decidedbyid", "sprk_regardingipfamily", "sprk_createdbyperson",
                     "sprk_decision", "sprk_decisionreason", "sprk_outcome", "sprk_pipeline", "sprk_paidon", "sprk_invoiceid",
                     "sprk_periodnumber", "sprk_periodscovered", "sprk_basisdate", "sprk_duedate", "sprk_instructiondeadline",
                     "sprk_engineruleref", "sprk_basiskind", "sprk_originalduedate", "sprk_engineruleversion", "sprk_manuallypinned", "sprk_name", "sprk_nextrenewaldate", "ownerid", "statecode",
                     // Look-alikes of allowed columns: the allow-list is an exact match, never a prefix (uac-r2 pass 2, mutant A2).
                     "sprk_officialfee_base", "sprk_payerkindx",
                 }.Concat(IpLanding.Columns))
        {
            data.Add(column);
            data.Add($" {column.ToUpperInvariant()} ");
            data.Add($"{column}@odata.bind");
            data.Add($"_{column}_value");
        }

        return data;
    }

    // ── The registry: create and delete refused, the update open for the allow-list only ────────────────────────────────────────

    [Fact(DisplayName = "063b: a user's generic create of a renewal is refused (table_unsupported, the server-only-table refusal); the child-records route does not create one")]
    public void TheGenericCreate_IsRefused()
    {
        var rule = RecordTableRules.Get(Table);

        rule.GenericCreateRefused.Should().BeTrue("renewal rows come only from W3 and the import writer");
        rule.CreatedOnlyByItsWriter.Should().BeFalse("the update stays open for the allow-list");
        DataverseCreateRecordHandler.IsCreatedOnlyByItsWriter(Table).Should().BeTrue("the chat create tool refuses it");
        DataverseCreateRecordHandler.IsCreatedOnlyByItsWriter(" SPRK_IPRENEWAL ").Should().BeTrue();
        ChildRecordEndpoints.CreateTables.Should().NotContain(Table, "the browser create route answers child_record.table_unsupported");
        RecordCreationService.NotCreatedHereTables.Should().Contain(Table, "Repair never re-owns, maps or stamps a renewal");
        RecordRepairPassJob.ExcludedTables.Should().Contain(Table);
    }

    [Fact(DisplayName = "063b: a user's generic delete of a renewal is refused (record_delete.changed_only_by_its_writer)")]
    public void TheGenericDelete_IsRefused()
    {
        var refused = RecordTableRules.RefuseWriterOnlyTableDelete($" {Table.ToUpperInvariant()} ");

        refused.Should().NotBeNull();
        refused!.RefusalCode.Should().Be(RecordTableRules.RemovedOnlyByItsWriterReasonCode);
        RecordTableRules.RefuseWriterOnlyTableUpdate(Table).Should().BeNull("the table is not writer-only: the allow-list is");
    }

    // ── The update check every generic update path asks (RefuseFixedAfterCreateColumns) ─────────────────────────────────────────

    [Theory(DisplayName = "063b must-fire: each non-editable column, in every key form, is refused with ip_renewal_column_not_user_editable")]
    [MemberData(nameof(RefusedKeys))]
    public void ANonEditableColumn_IsRefused(string key)
    {
        var refused = RecordTableRules.RefuseFixedAfterCreateColumns(Table, ["sprk_payerreference", key]);

        refused.Should().NotBeNull(key);
        refused!.RefusalCode.Should().Be(Code, key);
    }

    [Fact(DisplayName = "063b must-not-fire: each column of the four groups passes alone and together; the same names on another IP table are not this rule's")]
    public void TheFourGroups_Pass()
    {
        foreach (var column in IpRenewalRules.UserEditableColumns)
        {
            RecordTableRules.RefuseFixedAfterCreateColumns(Table, [column]).Should().BeNull(column);
            RecordTableRules.RefuseFixedAfterCreateColumns(Table, [$"{column.ToUpperInvariant()}"]).Should().BeNull(column);
        }

        RecordTableRules.RefuseFixedAfterCreateColumns(Table, ["transactioncurrencyid@odata.bind", "sprk_officialfee", "sprk_claimscount"])
            .Should().BeNull("a lookup bind of the currency is the money group");
        RecordTableRules.RefuseFixedAfterCreateColumns(Table, IpRenewalRules.UserEditableColumns).Should().BeNull();
        IpRenewalRules.RefuseNotUserEditable("sprk_ipright", ["sprk_outcome"]).Should().BeNull("only the renewal table");
        IpRenewalRules.RefuseNotUserEditable(null, ["sprk_outcome"]).Should().BeNull();
    }

    [Fact(DisplayName = "063b: the right is fixed after create on the renewal, and refused with the renewal's code, not the generic fixed-after-create code")]
    public void TheRight_IsFixedAfterCreate_WithTheRenewalCode()
    {
        RecordTableRules.Get(Table).FixedAfterCreateColumns.Should().Contain(IpRenewalRules.RightColumn);
        RecordTableRules.RefuseFixedAfterCreateColumns(Table, ["sprk_RightId@odata.bind"])!.RefusalCode.Should().Be(Code);
    }

    [Fact(DisplayName = "063b: the invoice citation is refused set AND cleared on every generic update, until a caller-checked path exists (fail closed)")]
    public void TheInvoice_IsRefused_SetOrCleared()
    {
        RecordTableRules.RefuseFixedAfterCreateColumns(Table, ["sprk_invoiceid@odata.bind"])!.RefusalCode.Should().Be(Code);
        RecordTableRules.RefuseFixedAfterCreateColumns(Table, ["sprk_invoiceid"])!.RefusalCode.Should().Be(Code, "a clear names the column too");
    }

    // ── A real generic update path: the Update Record node ──────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "063b must-fire: the Update Record node is refused a non-editable renewal column, set or cleared, and nothing is written")]
    [InlineData("sprk_outcome")]
    [InlineData("sprk_pipeline")]
    [InlineData("sprk_paidon")]
    [InlineData("sprk_duedate")]
    [InlineData("sprk_periodscovered")]
    // W3's other engine values: only the allow-list answers for them.
    [InlineData("sprk_basisdate")]
    [InlineData("sprk_basiskind")]
    [InlineData("sprk_instructiondeadline")]
    [InlineData("sprk_originalduedate")]
    [InlineData("sprk_engineruleref")]
    [InlineData("sprk_engineruleversion")]
    public async Task TheUpdateRecordNode_IsRefused(string column)
    {
        foreach (var value in new[] { "x", "" })
        {
            var write = () => Core(rowExists: true).UpdateAsync(
                new UpdateRecordActionInput(Table, Row, FieldMappings: null,
                    LegacyFields: new Dictionary<string, string?> { [column] = value, ["sprk_payerreference"] = "R-1" }, Lookups: null),
                CancellationToken.None);

            // Task 064a (uac-r2 U5): the W5 columns are writer-only too, so the writer-only check answers first for them, with its own code.
            // Task 064 (uac-r2): so do the due date, grace end and periods covered (W3's writer-only period columns).
            var expected = Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionRules.W5Columns.Contains(column)
                           || Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter.WriterOnlyPeriodColumns.Contains(column)
                ? RecordTableRules.RefuseWriterOnlyColumns(Table, [column])!.RefusalCode
                : Code;
            (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(expected, column);
        }

        _writes.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "063b: the refusal is the same for an unknown renewal as for one that exists (asked on the payload's shape, before any read)")]
    public async Task AnUnknownRenewal_GetsTheSameRefusal()
    {
        async Task<(string? Code, string Message)> Refusal(bool rowExists)
        {
            var write = () => Core(rowExists).UpdateAsync(
                new UpdateRecordActionInput(Table, Row, FieldMappings: null,
                    LegacyFields: new Dictionary<string, string?> { ["sprk_outcome"] = "100000000" }, Lookups: null),
                CancellationToken.None);
            var thrown = (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
            return (thrown.RefusalCode, thrown.Message);
        }

        (await Refusal(rowExists: false)).Should().Be(await Refusal(rowExists: true));
        _writes.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "063b must-not-fire: the Update Record node writes a payer and a basis-fact column of a renewal")]
    public async Task TheUpdateRecordNode_WritesTheAllowedColumns()
    {
        await Core(rowExists: true).UpdateAsync(
            new UpdateRecordActionInput(Table, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { ["sprk_payerreference"] = "R-1", ["sprk_claimscount"] = "21" }, Lookups: null),
            CancellationToken.None);

        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            Table, Row, It.Is<Dictionary<string, object?>>(f => f.Count == 2 && f.ContainsKey("sprk_payerreference") && f.ContainsKey("sprk_claimscount")),
            null, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── Harness (as PolicyRuleColumnsWriterOnlyTests) ───────────────────────────────────────────────────────────────────────────

    /// <summary>The app-only reader: the stored row (or none), with no parents.</summary>
    private static IGenericEntityService TheRow(bool rowExists)
    {
        var app = new Mock<IGenericEntityService>();
        app.Setup(a => a.RetrieveAsync(Table, Row, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(rowExists ? new Entity(Table, Row) : null!);
        app.Setup(a => a.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        app.Setup(a => a.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string t, CancellationToken _) => EntitySetNameFixtures.SetOf(t));
        return app.Object;
    }

    private UpdateRecordActionCore Core(bool rowExists) => new(
        _writes.Object,
        new ServiceCollection()
            .AddSingleton(TheRow(rowExists))
            .AddSingleton(new StampWorld().Restamper)
            .AddSingleton<IRecordOwnershipResolver>(new RecordOwnershipResolverDouble())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>(),
        NullLogger.Instance);
}
