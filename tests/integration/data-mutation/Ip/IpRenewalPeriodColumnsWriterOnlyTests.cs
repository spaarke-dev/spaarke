// spaarke-ip-module-r1 task 064, uac-r2 ruling: the renewal period's due date, grace end, periods covered, right, design item and period
// number are writer-only and mapping-protected.
//
// WHAT IS REAL: RecordTableRules, InheritedAccessPermission.RefuseAppOnlyWrite, UpdateRecordActionCore (the Update Record node),
// RecordCreationService.ProtectedFromMapping (create-time mapping) and PushRuleSelection.TypedWriterTargetRefusal (a field-mapping push).
// SUBSTITUTED at the module boundaries only: the Dataverse write seam, the app-only reader, the owner resolver and the stamp world (as in
// IpRenewalOfficeZoneColumnWriterOnlyTests, whose harness this mirrors). W3 still writing the three is in IpRenewalPeriodWriterTests;
// a caller's create is in RecordCreationServiceIpNumberSeamTests.
// KEEP path: data-mutation (ADR-038): who may write the engine's period values and identity.

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// Task 064 (uac-r2): <c>sprk_iprenewal.sprk_duedate</c>, <c>sprk_graceperiodend</c>, <c>sprk_periodscovered</c>, <c>sprk_rightid</c>,
/// <c>sprk_designitemid</c> and <c>sprk_periodnumber</c> are the engine's values, written by W3 alone. They are <see cref="RecordTableRule.WriterOnlyColumns"/> and <see cref="RecordTableRule.MappingProtectedColumns"/>
/// entries of the renewal, as the office zone is. Must fire: the Update Record node (a playbook), set and cleared; a create-time mapping rule
/// and a field-mapping push. Must not fire: a user-editable renewal column, and the same names on a table that does not hold them.
/// </summary>
public sealed class IpRenewalPeriodColumnsWriterOnlyTests
{
    private static readonly Guid Row = Guid.Parse("06404f00-0000-4000-8000-0000000000a1");
    private const string Table = "sprk_iprenewal";

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    public static TheoryData<string, string> Columns() => new()
    {
        { "sprk_duedate", "2027-01-01" },
        { "sprk_graceperiodend", "2027-07-01" },
        { "sprk_periodscovered", "2" },
        { "sprk_rightid", "06404f00-0000-4000-8000-0000000000b1" },
        { "sprk_designitemid", "06404f00-0000-4000-8000-0000000000c1" },
        { "sprk_periodnumber", "5" },
    };

    [Theory]
    [MemberData(nameof(Columns))]
    public void TheRegistry_ProtectsTheColumn(string column, string value)
    {
        var rule = RecordTableRules.Get(Table);

        rule.WriterOnlyColumns.Should().Contain(column, $"set to {value} by W3 alone");
        rule.MappingProtectedColumns.Should().Contain(column);
        RecordCreationService.ProtectedFromMapping(Table, rule, null).Should().Contain(column, "a create-time mapping rule never fills it");
        RecordTableRules.RefuseWriterOnlyColumns(Table, [column]).Should().NotBeNull("a caller's create that names it");
    }

    [Theory]
    [MemberData(nameof(Columns))]
    public async Task TheUpdateRecordNode_IsRefusedAsWriterOnly(string column, string value)
    {
        foreach (var sent in new[] { value, "" })
        {
            var write = () => Core().UpdateAsync(
                new UpdateRecordActionInput(Table, Row, FieldMappings: null,
                    LegacyFields: new Dictionary<string, string?> { [column] = sent }, Lookups: null),
                CancellationToken.None);

            var refusal = (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
            refusal.RefusalCode.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
            refusal.Message.Should().Contain(column);
        }

        _writes.Invocations.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Columns))]
    public void AMappingPushRule_IsRefused(string column, string value)
    {
        PushRuleSelection.TypedWriterTargetRefusal(Table, column).Should().NotBeNull($"a rule that would copy {value} into {column}");
        InheritedAccessPermission.RefuseAppOnlyWrite(Table, [column], InheritedAccessPermission.WriteIdentity.Playbook)
            .Should().NotBeNull().And.Subject.As<RecordOwnerResolution>().RefusalCode
            .Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
    }

    [Fact]
    public void OtherWrites_AreNotRefused()
    {
        InheritedAccessPermission.RefuseAppOnlyWrite(Table, ["sprk_payerreference"], InheritedAccessPermission.WriteIdentity.Playbook)
            .Should().BeNull("a user-editable renewal column");
        InheritedAccessPermission.RefuseAppOnlyWrite("sprk_ipdesignitem", ["sprk_rightid"], InheritedAccessPermission.WriteIdentity.Playbook)
            .Should().BeNull("only the renewal's right is writer-only");
        foreach (var table in new[] { "sprk_event", "sprk_todo" })
        {
            InheritedAccessPermission.RefuseAppOnlyWrite(table, ["sprk_duedate"], InheritedAccessPermission.WriteIdentity.Playbook)
                .Should().BeNull($"the due date of a {table} is an ordinary column");
            PushRuleSelection.TypedWriterTargetRefusal(table, "sprk_duedate").Should().BeNull();
        }
    }

    private static IGenericEntityService TheRow()
    {
        var app = new Mock<IGenericEntityService>();
        app.Setup(a => a.RetrieveAsync(Table, Row, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(Table, Row));
        app.Setup(a => a.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        app.Setup(a => a.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string t, CancellationToken _) => EntitySetNameFixtures.SetOf(t));
        return app.Object;
    }

    private UpdateRecordActionCore Core() => new(
        _writes.Object,
        new ServiceCollection()
            .AddSingleton(TheRow())
            .AddSingleton(new StampWorld().Restamper)
            .AddSingleton<IRecordOwnershipResolver>(new RecordOwnershipResolverDouble())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>(),
        NullLogger.Instance);
}
