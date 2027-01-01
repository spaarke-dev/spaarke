// spaarke-ip-module-r1 B4 (owner rule 2026-12-17; uac-r2 option (b)): a right's two base dates are fixed after create on every generic update
// path, so an active right's base date is changed only through the typed base-date change (IpBaseDateChange).
//
// WHAT IS REAL: RecordTableRules (the right's registry entry and RefuseFixedAfterCreateColumns), UpdateRecordActionCore (the Update Record node),
// FieldMappingEndpoints.PushMayWrite (the field-mapping push's per-column decision).
// SUBSTITUTED at the module boundaries only: the Dataverse write seam (IFieldMappingDataverseService), the app-only reader, the owner resolver
// and the stamp world (as IpRenewalUserPathTests, whose harness this mirrors).
// KEEP path: data-mutation (ADR-038): who may change a right's base dates.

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
/// B4: <c>sprk_filingdate</c> and <c>sprk_nationalphaseentrydate</c> are in the right's fixed-after-create set, so every generic update path that
/// asks <see cref="RecordTableRules.RefuseFixedAfterCreateColumns"/> refuses them (set or cleared), and the field-mapping push skips a rule aimed
/// at one. Other date columns of a right, and the same names on another table, are not this rule's. The chat update tool, the child-record update
/// core and the re-file core are in <c>SecureChildOwnershipAiToolTests.IpBaseDates</c>.
/// </summary>
public sealed class IpBaseDateGenericPathTests
{
    private const string Table = "sprk_ipright";
    private static readonly Guid Row = Guid.Parse("0b400000-0000-4000-8000-00000000b401");

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    // ── The registry pin ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "B4: the right's fixed-after-create set holds both base dates (IpBaseDateRule.BaseDateColumns)")]
    public void TheRightsFixedSet_HoldsBothBaseDates()
    {
        IpBaseDateRule.BaseDateColumns.Should().Equal("sprk_filingdate", "sprk_nationalphaseentrydate");
        RecordTableRules.Get(Table).FixedAfterCreateColumns.Should().Contain(IpBaseDateRule.BaseDateColumns);
    }

    [Theory(DisplayName = "B4 must-fire: each base date, in every key form, is refused on a generic update of a right")]
    [InlineData("sprk_filingdate")]
    [InlineData("sprk_nationalphaseentrydate")]
    [InlineData("SPRK_FilingDate")]
    [InlineData("Sprk_NationalPhaseEntryDate")]
    public void EachBaseDate_IsRefusedOnAGenericUpdate(string key)
    {
        RecordTableRules.RefuseFixedAfterCreateColumns(Table, [key])!.RefusalCode.Should().Be(RecordTableRules.FixedAfterCreateReasonCode);
        RecordTableRules.RefuseFixedAfterCreateColumns(Table, ["sprk_name", key]).Should().NotBeNull("one fixed column refuses the payload");
    }

    [Theory(DisplayName = "B4 must-not-fire: a right's other dates and its title stay open; the same names on another table are not this rule's")]
    [InlineData(Table, "sprk_publicationdate")]
    [InlineData(Table, "sprk_grantdate")]
    [InlineData(Table, "sprk_registrationdate")]
    [InlineData(Table, "sprk_name")]
    [InlineData("sprk_matter", "sprk_filingdate")]
    [InlineData("sprk_ipfamily", "sprk_nationalphaseentrydate")]
    public void OtherColumns_AreNotRefused(string table, string column) =>
        RecordTableRules.RefuseFixedAfterCreateColumns(table, [column]).Should().BeNull();

    // ── The field-mapping push: a rule aimed at a base date is skipped (the push's convention for a fixed-after-create column) ───

    [Theory(DisplayName = "B4: the field-mapping push may not write a right's base date; it may write the right's other dates")]
    [InlineData("sprk_filingdate", false)]
    [InlineData("sprk_nationalphaseentrydate", false)]
    [InlineData("sprk_publicationdate", true)]
    [InlineData("sprk_grantdate", true)]
    public void ThePush_SkipsABaseDate(string column, bool mayWrite) =>
        FieldMappingEndpoints.PushMayWrite(Table, column).Should().Be(mayWrite);

    [Theory(DisplayName = "IP family: the field-mapping push may not write a right's family, its stamp, its parent or its filing type")]
    [InlineData("sprk_familyid")]
    [InlineData("sprk_regardingipfamily")]
    [InlineData("sprk_parentrightid")]
    [InlineData("sprk_filingtypeid")]
    public void ThePush_SkipsAFilingLinkAndTheFamilyStamp(string column) =>
        FieldMappingEndpoints.PushMayWrite(Table, column).Should().BeFalse();

    // ── A real generic update path: the Update Record node ───────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "B4 must-fire: the Update Record node is refused a right's base date, set or cleared, and nothing is written")]
    [InlineData("sprk_filingdate")]
    [InlineData("sprk_nationalphaseentrydate")]
    public async Task TheUpdateRecordNode_IsRefusedABaseDate(string column)
    {
        foreach (var value in new[] { "2026-01-02", "" })
        {
            var write = () => Core().UpdateAsync(
                new UpdateRecordActionInput(Table, Row, FieldMappings: null,
                    LegacyFields: new Dictionary<string, string?> { [column] = value, ["sprk_name"] = "Renamed" }, Lookups: null),
                CancellationToken.None);

            (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode
                .Should().Be(RecordTableRules.FixedAfterCreateReasonCode, column);
        }

        _writes.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "B4 must-not-fire: the Update Record node is not refused a right's publication date by the fixed-after-create rule")]
    public async Task TheUpdateRecordNode_IsNotRefusedAnotherDate()
    {
        var write = () => Core().UpdateAsync(
            new UpdateRecordActionInput(Table, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { ["sprk_publicationdate"] = "2026-01-02" }, Lookups: null),
            CancellationToken.None);

        try
        {
            await write();
        }
        catch (RecordOwnerUnresolvedException ex)
        {
            ex.RefusalCode.Should().NotBe(RecordTableRules.FixedAfterCreateReasonCode);
        }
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
