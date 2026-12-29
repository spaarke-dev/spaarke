// spaarke-ip-module-r1 task 064h: the renewal's office zone column is writer-only and mapping-protected.
//
// WHAT IS REAL: RecordTableRules, InheritedAccessPermission.RefuseAppOnlyWrite, UpdateRecordActionCore (the Update Record node),
// RecordCreationService.ProtectedFromMapping (create-time mapping) and PushRuleSelection.TypedWriterTargetRefusal (a field-mapping push).
// SUBSTITUTED at the module boundaries only: the Dataverse write seam, the app-only reader, the owner resolver and the stamp world (as in
// IpRenewalInstructionColumnsWriterOnlyTests, whose harness this mirrors).
// KEEP path: data-mutation (ADR-038): who may write the column W5's office-local lapse-date check trusts.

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
/// Task 064h: <c>sprk_iprenewal.sprk_officetimezone</c> is the IANA zone the rules engine resolved from trusted release data, written by W3
/// alone and read by W5 to judge the office-local lapse date. A person or playbook that could set it could decide when an Abandon stops
/// being reversible. It is a <see cref="RecordTableRule.WriterOnlyColumns"/> and <see cref="RecordTableRule.MappingProtectedColumns"/> entry of
/// the renewal. Must fire: the Update Record node (a playbook) is refused it, set and cleared; a create-time mapping rule and a field-mapping
/// push aimed at it. Must not fire: an ordinary renewal column the user may edit, and the same name on a table that does not hold it.
/// </summary>
public sealed class IpRenewalOfficeZoneColumnWriterOnlyTests
{
    private static readonly Guid Row = Guid.Parse("064b4f00-0000-4000-8000-0000000000a1");
    private const string Table = "sprk_iprenewal";
    private const string Column = "sprk_officetimezone";

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    [Fact(DisplayName = "064h: the column is W3's own constant, the same logical name as the engine Task's stamp")]
    public void TheColumn_IsTheLogicalName() => IpRenewalPeriodWriter.OfficeZoneColumn.Should().Be(Column);

    [Fact(DisplayName = "064h: the column is writer-only and mapping-protected on the renewal")]
    public void TheRegistry_ProtectsTheColumn()
    {
        var rule = RecordTableRules.Get(Table);

        rule.WriterOnlyColumns.Should().Contain(Column);
        rule.MappingProtectedColumns.Should().Contain(Column);
        RecordCreationService.ProtectedFromMapping(Table, rule, null).Should().Contain(Column, "a create-time mapping rule never fills it");
    }

    [Fact(DisplayName = "064h must-fire: a generic app-only write that names the column is refused as writer-only (a playbook, set and cleared)")]
    public void AWriterOnlyRefusal_NamesTheColumn()
    {
        InheritedAccessPermission.RefuseAppOnlyWrite(Table, [Column], InheritedAccessPermission.WriteIdentity.Playbook)
            .Should().NotBeNull().And.Subject.As<RecordOwnerResolution>().RefusalCode
            .Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
    }

    [Fact(DisplayName = "064h must-fire: a playbook's Update Record node is refused the column (set and cleared), and nothing is written")]
    public async Task TheUpdateRecordNode_IsRefused()
    {
        foreach (var value in new[] { "Pacific/Auckland", "" })
        {
            var write = () => Core().UpdateAsync(
                new UpdateRecordActionInput(Table, Row, FieldMappings: null,
                    LegacyFields: new Dictionary<string, string?> { [Column] = value }, Lookups: null),
                CancellationToken.None);

            var refusal = (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
            refusal.Message.Should().Contain(Column);
        }

        _writes.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "064h must-fire: a field-mapping push rule aimed at the column is refused at rule selection")]
    public void AMappingPushRule_IsRefused()
    {
        PushRuleSelection.TypedWriterTargetRefusal(Table, Column).Should().NotBeNull();
    }

    [Fact(DisplayName = "064h must-not-fire: an ordinary user-editable renewal column, and the same name on a table without it, are not refused")]
    public void OtherWrites_AreNotRefused()
    {
        InheritedAccessPermission.RefuseAppOnlyWrite(Table, ["sprk_payerreference"], InheritedAccessPermission.WriteIdentity.Playbook)
            .Should().BeNull("a user-editable renewal column");
        PushRuleSelection.TypedWriterTargetRefusal(Table, "sprk_payerreference").Should().BeNull();
        InheritedAccessPermission.RefuseAppOnlyWrite("sprk_matter", [Column], InheritedAccessPermission.WriteIdentity.Playbook)
            .Should().BeNull("only the renewal's zone is writer-only");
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
