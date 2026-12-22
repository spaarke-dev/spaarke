// spaarke-ip-module-r1 task 064a, uac-r2 review 1 F4 (2026-12-21): the standing renewal instruction columns are writer-only and
// mapping-protected on the family and the right. Task 064 (uac-r2) adds the service start date and who set the instruction, and when.
//
// WHAT IS REAL: RecordTableRules, InheritedAccessPermission.RefuseAppOnlyWrite, UpdateRecordActionCore (the Update Record node),
// RecordCreationService.ProtectedFromMapping (create-time mapping) and PushRuleSelection.TypedWriterTargetRefusal (a field-mapping push).
// SUBSTITUTED at the module boundaries only: the Dataverse write seam, the app-only reader, the owner resolver and the stamp world (as in
// PlaybookRunDecisionColumnsWriterOnlyTests, whose harness this mirrors).
// KEEP path: data-mutation (ADR-038): who may write the columns that decide W5's standing decisions.

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings;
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
/// uac-r2 review 1 of task 064a, F4: <c>sprk_renewalinstruction</c>, <c>sprk_renewalinstructionfromperiod</c> and <c>sprk_renewalscope</c>
/// decide what W5 writes on every open period they reach; a family set to DO_NOT_RENEW abandons every right in it. Task 064 (uac-r2) adds
/// <c>sprk_renewalservicestartdate</c> (periods before it are another provider's), <c>sprk_renewalinstructionsetby</c> and
/// <c>sprk_renewalinstructionseton</c> (the instruction's audit). On <c>sprk_ipfamily</c> and <c>sprk_ipright</c> they are <see cref="RecordTableRule.WriterOnlyColumns"/> and <see cref="RecordTableRule.MappingProtectedColumns"/>: the
/// typed instruction path (task 064c) is their only writer. Must fire: the Update Record node (a playbook), for each table and column, set and
/// cleared; a create-time mapping rule and a field-mapping push aimed at one. Must not fire: an ordinary column of each table, and the same
/// names on a table that does not hold the instruction.
/// </summary>
public sealed class IpRenewalInstructionColumnsWriterOnlyTests
{
    private static readonly string Code = RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode;
    private static readonly Guid Row = Guid.Parse("064a4f00-0000-4000-8000-0000000000a1");
    private static readonly string[] Tables = ["sprk_ipfamily", "sprk_ipright"];

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    public static TheoryData<string, string> TableColumns()
    {
        var data = new TheoryData<string, string>();
        foreach (var table in Tables)
        {
            foreach (var column in IpRenewalDecisionWriter.InstructionColumns)
                data.Add(table, column);
        }

        return data;
    }

    private static string NodeValueOf(string column) =>
        column == IpRenewalDecisionWriter.FromPeriodColumn ? "1" : "659490002"; // DO_NOT_RENEW / Off, as a node's text field sends it

    [Fact(DisplayName = "064a F4, 064: the six standing-instruction columns, by their logical names")]
    public void TheColumns_AreTheLogicalNames()
    {
        IpRenewalDecisionWriter.InstructionColumns.Should().Equal(
            "sprk_renewalinstruction", "sprk_renewalinstructionfromperiod", "sprk_renewalscope",
            "sprk_renewalservicestartdate", "sprk_renewalinstructionsetby", "sprk_renewalinstructionseton");
    }

    [Theory(DisplayName = "064a F4: each instruction column is writer-only and mapping-protected on the family and the right")]
    [MemberData(nameof(TableColumns))]
    public void TheRegistry_ProtectsTheColumn(string table, string column)
    {
        var rule = RecordTableRules.Get(table);

        rule.WriterOnlyColumns.Should().Contain(column);
        rule.MappingProtectedColumns.Should().Contain(column);
        RecordCreationService.ProtectedFromMapping(table, rule, null).Should().Contain(column, "a create-time mapping rule never fills it");
    }

    [Theory(DisplayName = "064a F4 must-fire: a playbook's Update Record node is refused each instruction column (set and cleared), and nothing is written")]
    [MemberData(nameof(TableColumns))]
    public async Task TheUpdateRecordNode_IsRefused(string table, string column)
    {
        foreach (var value in new[] { NodeValueOf(column), "" })
        {
            var write = () => Core(table).UpdateAsync(
                new UpdateRecordActionInput(table, Row, FieldMappings: null,
                    LegacyFields: new Dictionary<string, string?> { [column] = value }, Lookups: null),
                CancellationToken.None);

            var refusal = (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
            refusal.RefusalCode.Should().Be(Code, $"{table}.{column}");
            refusal.Message.Should().Contain(column);
        }

        _writes.Invocations.Should().BeEmpty();
    }

    [Theory(DisplayName = "064a F4 must-fire: a field-mapping push rule aimed at an instruction column is refused at rule selection")]
    [MemberData(nameof(TableColumns))]
    public void AMappingPushRule_IsRefused(string table, string column)
    {
        PushRuleSelection.TypedWriterTargetRefusal(table, column).Should().NotBeNull($"{table}.{column}");
        InheritedAccessPermission.RefuseAppOnlyWrite(table, [column], InheritedAccessPermission.WriteIdentity.Playbook)
            .Should().NotBeNull().And.Subject.As<RecordOwnerResolution>().RefusalCode.Should().Be(Code);
    }

    [Fact(DisplayName = "064a F4 must-not-fire: an ordinary column of each table, and the same names on a table without the instruction, are not refused")]
    public void OtherWrites_AreNotRefused()
    {
        foreach (var table in Tables)
        {
            InheritedAccessPermission.RefuseAppOnlyWrite(table, ["sprk_description"], InheritedAccessPermission.WriteIdentity.Playbook)
                .Should().BeNull($"an ordinary column of {table}");
            PushRuleSelection.TypedWriterTargetRefusal(table, "sprk_description").Should().BeNull();
        }

        foreach (var column in IpRenewalDecisionWriter.InstructionColumns)
        {
            InheritedAccessPermission.RefuseAppOnlyWrite("sprk_matter", [column], InheritedAccessPermission.WriteIdentity.Playbook)
                .Should().BeNull($"only the family's and the right's {column} is writer-only");
        }
    }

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
}
