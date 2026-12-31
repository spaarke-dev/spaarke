// spaarke-ip-module-r1: a family's first filing right is chosen through the typed key-field change, which checks that the right belongs to the family. No generic path
// sets or clears it.
//
// WHAT IS REAL: RecordTableRules, InheritedAccessPermission.RefuseAppOnlyWrite, UpdateRecordActionCore (the Update Record node),
// RecordCreationService.ProtectedFromMapping and PushRuleSelection.TypedWriterTargetRefusal (a field-mapping push).
// SUBSTITUTED at the module boundaries only (as in IpKeyChangePersonWriterOnlyTests, whose harness this mirrors).
// KEEP path: data-mutation (ADR-038): who may write the column.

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
/// <c>sprk_firstfilingrightid</c> is a <see cref="RecordTableRule.WriterOnlyColumns"/> and <see cref="RecordTableRule.MappingProtectedColumns"/> entry of the family. Must
/// fire: a playbook's Update Record node, a create-time mapping rule and a field-mapping push aimed at it. Must not fire: an ordinary column of the family. The create
/// is <c>RecordCreationServiceIpNumberSeamTests</c>'.
/// </summary>
public sealed class IpFirstFilingColumnWriterOnlyTests
{
    private static readonly Guid Row = Guid.Parse("1a57c000-0000-4000-8000-0000000000b1");
    private const string Table = "sprk_ipfamily";
    private const string Column = "sprk_firstfilingrightid";

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    [Fact(DisplayName = "First filing right: the column is writer-only and mapping-protected on the family, and a key field of the typed change")]
    public void TheRegistry_ProtectsTheColumn()
    {
        var rule = RecordTableRules.Get(Table);

        rule.WriterOnlyColumns.Should().Contain(Column);
        rule.MappingProtectedColumns.Should().Contain(Column);
        IpKeyFieldChange.KeyColumns(Table).Should().BeEquivalentTo("sprk_iptype", Column);
        RecordCreationService.ProtectedFromMapping(Table, rule, null).Should().Contain(Column, "a create-time mapping rule never fills it");
        PushRuleSelection.TypedWriterTargetRefusal(Table, Column).Should().NotBeNull("nor does a push");
        PushRuleSelection.TypedWriterTargetRefusal(Table, "sprk_description").Should().BeNull("an ordinary column stays open (must not fire)");
    }

    [Theory(DisplayName = "First filing right: a playbook's Update Record node is refused the column, set and cleared, and nothing is written")]
    [InlineData("1a57c000-0000-4000-8000-0000000000b2")]
    [InlineData("")]
    public async Task TheUpdateRecordNode_IsRefused(string value)
    {
        var write = () => Core().UpdateAsync(
            new UpdateRecordActionInput(Table, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { [Column] = value }, Lookups: null),
            CancellationToken.None);

        var refusal = (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        refusal.RefusalCode.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
        refusal.Message.Should().Contain(Column);
        _writes.Invocations.Should().BeEmpty();
    }

    [Theory(DisplayName = "First filing right: every generic update is refused the column, in the forms a writer sends")]
    [InlineData("sprk_firstfilingrightid")]
    [InlineData("sprk_FirstFilingRightId@odata.bind")]
    [InlineData("_sprk_firstfilingrightid_value")]
    public void AGenericUpdate_IsRefused(string key)
    {
        foreach (var identity in Enum.GetValues<InheritedAccessPermission.WriteIdentity>())
        {
            InheritedAccessPermission.RefuseAppOnlyWrite(Table, [key], identity).Should().NotBeNull()
                .And.Subject.As<RecordOwnerResolution>().RefusalCode.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
        }

        InheritedAccessPermission.RefuseAppOnlyWrite(Table, ["sprk_description"], InheritedAccessPermission.WriteIdentity.Playbook).Should().BeNull();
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
