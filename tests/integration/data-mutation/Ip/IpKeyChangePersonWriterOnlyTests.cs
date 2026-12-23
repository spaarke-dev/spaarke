// spaarke-ip-module-r1 "last changed by": who changed a right is the server's own record, so no generic path writes it, and Repair clears it.
//
// WHAT IS REAL: RecordTableRules, InheritedAccessPermission.RefuseAppOnlyWrite, UpdateRecordActionCore (the Update Record node),
// RecordCreationService.ProtectedFromMapping and RepairAsync, and PushRuleSelection.TypedWriterTargetRefusal (a field-mapping push).
// SUBSTITUTED at the module boundaries only (as in IpRenewalOfficeZoneColumnWriterOnlyTests, whose harness this mirrors; Repair in RepairWorld).
// KEEP path: data-mutation (ADR-038): who may write the column the change history names people by.

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// <see cref="IpKeyChangePerson.Column"/> is a <see cref="RecordTableRule.WriterOnlyColumns"/> and
/// <see cref="RecordTableRule.MappingProtectedColumns"/> entry of the right. Must fire: a playbook's Update Record node, a create-time mapping rule
/// and a field-mapping push aimed at it. Must not fire: an ordinary column of the right. Repair, which no person asked for, clears the name in the write
/// that fills a watched column and leaves it in one that fills none.
/// </summary>
public sealed class IpKeyChangePersonWriterOnlyTests
{
    private static readonly Guid Row = Guid.Parse("1a57c000-0000-4000-8000-0000000000a1");
    private const string Table = "sprk_ipright";
    private const string Column = "sprk_keychangebyid";

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    [Fact(DisplayName = "Key change person: the column is writer-only and mapping-protected on the right")]
    public void TheRegistry_ProtectsTheColumn()
    {
        var rule = RecordTableRules.Get(Table);

        IpKeyChangePerson.Column.Should().Be(Column);
        rule.WriterOnlyColumns.Should().Contain(Column);
        rule.MappingProtectedColumns.Should().Contain(Column);
        RecordCreationService.ProtectedFromMapping(Table, rule, null).Should().Contain(Column, "a create-time mapping rule never fills it");
        PushRuleSelection.TypedWriterTargetRefusal(Table, Column).Should().NotBeNull("nor does a push");
        PushRuleSelection.TypedWriterTargetRefusal(Table, "sprk_title").Should().BeNull("an ordinary column stays open (must not fire)");
    }

    [Fact(DisplayName = "Key change person: a playbook's Update Record node is refused the column, set and cleared, and nothing is written")]
    public async Task TheUpdateRecordNode_IsRefused()
    {
        foreach (var value in new[] { Guid.NewGuid().ToString("D"), "" })
        {
            var write = () => Core().UpdateAsync(
                new UpdateRecordActionInput(Table, Row, FieldMappings: null,
                    LegacyFields: new Dictionary<string, string?> { [Column] = value }, Lookups: null),
                CancellationToken.None);

            (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.Message.Should().Contain(Column);
        }

        _writes.Invocations.Should().BeEmpty();
        InheritedAccessPermission.RefuseAppOnlyWrite(Table, [Column], InheritedAccessPermission.WriteIdentity.Playbook)
            .Should().NotBeNull().And.Subject.As<RecordOwnerResolution>().RefusalCode
            .Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
    }

    [Theory(DisplayName = "Key change person: Repair clears the name in the write that fills a watched column, and leaves it when it fills another")]
    [InlineData("sprk_approvedtofileon", true)]
    [InlineData("sprk_title", false)]
    public async Task Repair_ClearsTheName_OnlyWithAWatchedColumn(string filled, bool clears)
    {
        var world = new RepairWorld();
        var family = Guid.NewGuid();
        world.Directory.WithIpOwnerTeams()
            .WithRecord("sprk_ipfamily", family, OwnershipDirectory.ChildBu, isSecure: false, owningTeam: OwnershipDirectory.IpOwnerTeam)
            .WithRecord(Table, Row, OwnershipDirectory.ChildBu, isSecure: false, owningTeam: OwnershipDirectory.IpOwnerTeam,
                extra: new Dictionary<string, object> { ["sprk_familyid"] = new EntityReference("sprk_ipfamily", family) });
        world.Map("sprk_ipfamily", Table, RepairWorld.DefaultText(filled, "from the family", 1));

        await world.RepairAsync(Table, Row);

        var written = world.Writes.Should().ContainSingle().Subject.Fields;
        written.Should().ContainKey(filled);
        if (clears)
            written.Should().Contain(Column, DBNull.Value);
        else
            written.Should().NotContainKey(Column);
    }

    [Fact(DisplayName = "Key change person: an unresolved person is never written")]
    public void AnEmptyPerson_IsRefused()
    {
        var set = () => IpKeyChangePerson.Set(new Dictionary<string, object>(), Guid.Empty);
        var bind = () => IpKeyChangePerson.CreateBind(Guid.Empty);

        set.Should().Throw<ArgumentException>();
        bind.Should().Throw<ArgumentException>();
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
