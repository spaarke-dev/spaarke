// spaarke-ip-module-r1: a right's priority claim (sprk_priorityclaim) is a key detail. The create takes it; afterwards it changes only through the
// typed key-field change, and the person who changes it is named.
//
// WHAT IS REAL: RecordTableRules (the right's registry entry), UpdateRecordActionCore (the Update Record node), FieldMappingEndpoints.PushMayWrite,
// IpKeyChangePerson and IpKeyFieldChange's column lists. SUBSTITUTED at the module boundaries only: the Dataverse write seam, the app-only reader,
// the owner resolver and the stamp world (the harness of IpBaseDateGenericPathTests).
// KEEP path: data-mutation (ADR-038): who may change a key detail of a right.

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

public sealed class IpPriorityClaimColumnTests
{
    private const string Table = "sprk_ipright";
    private const string Column = "sprk_priorityclaim";
    private static readonly Guid Row = Guid.Parse("0b400000-0000-4000-8000-00000000b404");

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    [Fact]
    public void ThePriorityClaim_IsAKeyFieldOfARight_FixedAfterCreate_AndTheCreateTakesIt()
    {
        var rule = RecordTableRules.Get(Table);

        IpKeyFieldChange.KeyColumns(Table).Should().Contain(Column);
        IpKeyFieldChange.ApplicationColumns.Should().Contain(Column);
        rule.FixedAfterCreateColumns.Should().Contain(Column);
        rule.WriterOnlyColumns.Should().NotContain(Column, "a create sets it");
        rule.TableServerOwnedColumns.Should().NotContain(Column, "a create sets it");
    }

    [Fact]
    public void AChangeOfThePriorityClaim_NamesThePerson()
    {
        IpKeyChangePerson.WatchedColumns.Should().Contain(Column);
    }

    [Fact]
    public void ThePush_SkipsThePriorityClaim() => FieldMappingEndpoints.PushMayWrite(Table, Column).Should().BeFalse();

    [Theory]
    [InlineData("100000001")]
    [InlineData("")]
    public async Task TheUpdateRecordNode_IsRefusedThePriorityClaim_SetOrCleared_AndNothingIsWritten(string value)
    {
        var write = () => Core().UpdateAsync(
            new UpdateRecordActionInput(Table, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { [Column] = value, ["sprk_name"] = "Renamed" }, Lookups: null),
            CancellationToken.None);

        (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode
            .Should().Be(RecordTableRules.FixedAfterCreateReasonCode);
        _writes.Invocations.Should().BeEmpty();
    }

    // ── Harness (as IpRenewalUserPathTests) ──────────────────────────────────────────────────────────────────────────────────────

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
